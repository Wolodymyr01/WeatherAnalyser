namespace WeatherAnalyser.Core;

public enum DiscoveryCriterionKind
{
    WinterMeanTemp,
    SummerMeanTemp,
    AnnualMeanTemp,
    AnnualRainMm,
    SummerClearPercent,
    AnnualInterannualSdC,
    AnnualDayToDayChangeC,
    AnnualSunshineHours,
    AnnualHumidityPercent,
    AnnualComfortPercent
}

public sealed record DiscoveryConstraint(
    DiscoveryCriterionKind Criterion,
    double? Minimum = null,
    double? Maximum = null)
{
    public bool Matches(double value) =>
        (!Minimum.HasValue || value >= Minimum.Value) &&
        (!Maximum.HasValue || value <= Maximum.Value);
}

public sealed record DiscoveryCriterion(
    DiscoveryCriterionKind Criterion,
    double Weight,
    double LowBound,
    double HighBound,
    bool HigherIsBetter = true)
{
    public bool IsValid => Enum.IsDefined(Criterion) && double.IsFinite(Weight) && Weight > 0 &&
        double.IsFinite(LowBound) && double.IsFinite(HighBound) && HighBound > LowBound;

    public double Normalize(double value)
    {
        var clamped = Math.Clamp(value, LowBound, HighBound);
        var ratio = (clamped - LowBound) / (HighBound - LowBound);
        return 100.0 * (HigherIsBetter ? ratio : 1.0 - ratio);
    }
}

public sealed record DiscoveryCandidateResult(
    City City,
    int? Rank,
    double? WeightedScore,
    bool IsParetoOptimal,
    bool PassedConstraints,
    string StatusReason,
    DatasetIdentity? Dataset,
    IReadOnlyDictionary<DiscoveryCriterionKind, double> RawValues,
    IReadOnlyDictionary<DiscoveryCriterionKind, double> NormalizedScores);

public sealed record ClimateDiscoveryResult(
    YearRange Range,
    DiscoveryConstraint[] Constraints,
    DiscoveryCriterion[] Criteria,
    int EligibleCount,
    int ParetoCount,
    DiscoveryCandidateResult[] Candidates,
    int[]? MatchedYears = null);

/// <summary>
/// Multi-criteria climate discovery with hard constraints, weighted scoring, and exact Pareto frontier analysis (Issue #61).
/// Reuses existing ranking aggregates and stability metrics with zero hidden imputation.
/// </summary>
public static class ClimateDiscovery
{
    public const int AlgorithmVersion = 2;

    public static ClimateDiscoveryResult Rank(
        IReadOnlyList<BulkRankingCity> cities,
        YearRange range,
        IReadOnlyList<DiscoveryConstraint> constraints,
        IReadOnlyList<DiscoveryCriterion> criteria,
        IReadOnlyDictionary<int, CityStabilitySummary>? stabilityByCity = null,
        IReadOnlyList<OptionalAnalysis>? optional = null,
        IReadOnlyDictionary<int, double>? comfortShares = null)
    {
        var activeCriteria = criteria.Where(c => c.IsValid).ToArray();
        if (activeCriteria.Length == 0)
            throw new ArgumentException("At least one valid soft criterion is required.", nameof(criteria));

        var weightScale = activeCriteria.Max(c => c.Weight);
        var totalWeight = activeCriteria.Sum(c => c.Weight / weightScale);
        var requiredKinds = constraints.Select(c => c.Criterion)
            .Concat(activeCriteria.Select(c => c.Criterion))
            .Distinct()
            .ToArray();
        var physical = requiredKinds.Where(kind => kind <= DiscoveryCriterionKind.SummerClearPercent).ToArray();
        var minimumYears = ClimateSeasonSamples.MinimumYears(range, physical.Contains(DiscoveryCriterionKind.WinterMeanTemp)
            ? ClimateSeason.Winter : ClimateSeason.Annual);
        var profiles = cities.ToDictionary(city => city.City.Id, city => physical.ToDictionary(kind => kind, kind =>
        {
            var (season, metric) = Definition(kind);
            return ClimateSeasonSamples.Values(city, range, season, metric);
        }));
        var byCityYear = profiles.ToDictionary(entry => entry.Key, entry =>
            ClimateSeasonSamples.SharedYears(entry.Value.Values.Select(years => years.Keys.AsEnumerable())));
        var sharedYears = ClimateSeasonSamples.SharedYears(byCityYear.Values.Where(years => years.Length >= minimumYears));

        var evaluated = new List<DiscoveryCandidateResult>(cities.Count);

        foreach (var city in cities)
        {
            if (!city.Complete || city.Months is null || city.Months.Length != 12)
            {
                evaluated.Add(new(city.City, null, null, false, false, "Incomplete cached period",
                    city.Dataset, new Dictionary<DiscoveryCriterionKind, double>(), new Dictionary<DiscoveryCriterionKind, double>()));
                continue;
            }

            var raw = new Dictionary<DiscoveryCriterionKind, double>();
            var missing = new List<DiscoveryCriterionKind>();
            var stab = stabilityByCity?.GetValueOrDefault(city.City.Id);
            foreach (var kind in requiredKinds)
            {
                var fullPeriod = physical.Length == 0 || sharedYears.Length == range.Count - (physical.Contains(DiscoveryCriterionKind.WinterMeanTemp) ? 1 : 0);
                var stable = stab?.Annual is { MatchedDays: { } matched } annual && matched == annual.ExpectedDays ? annual : null;
                var metric = kind switch
                {
                    DiscoveryCriterionKind.AnnualInterannualSdC => fullPeriod ? stable?.InterannualSdC : null,
                    DiscoveryCriterionKind.AnnualDayToDayChangeC => fullPeriod ? stable?.MeanAbsDayChangeC : null,
                    DiscoveryCriterionKind.AnnualSunshineHours => fullPeriod
                        ? ClimateSeasonSamples.OptionalValue(optional, city.City.Id, WeatherMetric.Sunshine, range, ClimateSeason.Annual) : null,
                    DiscoveryCriterionKind.AnnualHumidityPercent => fullPeriod
                        ? ClimateSeasonSamples.OptionalValue(optional, city.City.Id, WeatherMetric.Humidity, range, ClimateSeason.Annual) : null,
                    DiscoveryCriterionKind.AnnualComfortPercent => fullPeriod && comfortShares?.TryGetValue(city.City.Id, out var share) == true
                        ? share : null,
                    _ when sharedYears.Length >= minimumYears && byCityYear[city.City.Id].Length >= minimumYears =>
                        sharedYears.Average(year => profiles[city.City.Id][kind][year]),
                    _ => null
                };
                if (metric is double val && double.IsFinite(val))
                    raw[kind] = val;
                else
                    missing.Add(kind);
            }

            if (missing.Count > 0)
            {
                evaluated.Add(new(city.City, null, null, false, false,
                    $"Insufficient shared coverage for {string.Join(", ", missing)} ({sharedYears.Length} shared years; need {minimumYears})",
                    city.Dataset, raw, new Dictionary<DiscoveryCriterionKind, double>()));
                continue;
            }

            var failed = constraints.FirstOrDefault(c => !c.Matches(raw[c.Criterion]));
            if (failed is not null)
            {
                evaluated.Add(new(city.City, null, null, false, false,
                    $"Failed constraint on {failed.Criterion} (observed {raw[failed.Criterion]:0.##})",
                    city.Dataset, raw, new Dictionary<DiscoveryCriterionKind, double>()));
                continue;
            }

            var norm = new Dictionary<DiscoveryCriterionKind, double>();
            var weighted = 0d;
            foreach (var c in activeCriteria)
            {
                var s = c.Normalize(raw[c.Criterion]);
                norm[c.Criterion] = s;
                weighted += s * (c.Weight / weightScale / totalWeight);
            }
            evaluated.Add(new(city.City, null, weighted, false, true, "Eligible", city.Dataset, raw, norm));
        }

        // Exact Pareto dominance over normalized soft criteria among eligible candidates
        var eligible = evaluated.Where(c => c.PassedConstraints && c.WeightedScore.HasValue).ToArray();
        var paretoIds = new HashSet<int>();
        foreach (var candidate in eligible)
        {
            var dominated = eligible.Any(other =>
                other.City.Id != candidate.City.Id &&
                activeCriteria.All(c => other.NormalizedScores[c.Criterion] >= candidate.NormalizedScores[c.Criterion] - 1e-12) &&
                activeCriteria.Any(c => other.NormalizedScores[c.Criterion] > candidate.NormalizedScores[c.Criterion] + 1e-12));
            if (!dominated) paretoIds.Add(candidate.City.Id);
        }

        var ordered = evaluated
            .Select(c => paretoIds.Contains(c.City.Id) ? c with { IsParetoOptimal = true } : c)
            .OrderByDescending(c => c.PassedConstraints && c.WeightedScore.HasValue)
            .ThenByDescending(c => c.WeightedScore ?? double.NegativeInfinity)
            .ThenBy(c => c.City.Id)
            .ToArray();

        double? previous = null;
        var rank = 0;
        var count = 0;
        for (var i = 0; i < ordered.Length; i++)
        {
            if (!ordered[i].PassedConstraints || !ordered[i].WeightedScore.HasValue) continue;
            count++;
            if (previous is null || Math.Abs(ordered[i].WeightedScore!.Value - previous.Value) > 1e-12)
                rank = count;
            previous = ordered[i].WeightedScore!.Value;
            ordered[i] = ordered[i] with { Rank = rank };
        }

        return new ClimateDiscoveryResult(range, constraints.ToArray(), activeCriteria, count, paretoIds.Count, ordered, sharedYears);
    }

    private static (ClimateSeason, RankingMetricKind) Definition(DiscoveryCriterionKind kind) => kind switch
    {
        DiscoveryCriterionKind.WinterMeanTemp => (ClimateSeason.Winter, RankingMetricKind.MeanTemp),
        DiscoveryCriterionKind.SummerMeanTemp => (ClimateSeason.Summer, RankingMetricKind.MeanTemp),
        DiscoveryCriterionKind.AnnualRainMm => (ClimateSeason.Annual, RankingMetricKind.Rain),
        DiscoveryCriterionKind.SummerClearPercent => (ClimateSeason.Summer, RankingMetricKind.Clear),
        _ => (ClimateSeason.Annual, RankingMetricKind.MeanTemp)
    };
}

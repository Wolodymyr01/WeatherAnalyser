namespace WeatherAnalyser.Core;

public sealed record StabilitySettings(
    TemperatureMeasure Measure = TemperatureMeasure.Mean,
    double AbruptChangeThresholdC = 5.0,
    double StableStepThresholdC = 2.0,
    double AnomalyThresholdC = 5.0,
    int MinimumYears = 3)
{
    public bool IsValid() =>
        Enum.IsDefined(Measure) &&
        double.IsFinite(AbruptChangeThresholdC) && AbruptChangeThresholdC > 0 &&
        double.IsFinite(StableStepThresholdC) && StableStepThresholdC >= 0 &&
        double.IsFinite(AnomalyThresholdC) && AnomalyThresholdC > 0 &&
        MinimumYears >= 2;
}

public sealed record SeasonalStabilityMetrics(
    ClimateSeason Season,
    int EligibleYears,
    int ExpectedYears,
    int ValidDays,
    int ExpectedDays,
    int ConsecutivePairs,
    double? InterannualSdC,
    double? MeanAbsDayChangeC,
    double? MedianAbsDayChangeC,
    double? P90AbsDayChangeC,
    double? AbruptChangeRatePercent,
    double? MeanStableSpellDays,
    int? MaxStableSpellDays,
    int UncertainSpells,
    double? LargeAnomalyRatePercent,
    int? MatchedDays = null);

public sealed record CityStabilitySummary(
    City City,
    YearRange Range,
    StabilitySettings Settings,
    DatasetIdentity? Dataset,
    SeasonalStabilityMetrics[] Seasons)
{
    public SeasonalStabilityMetrics Annual => Seasons.Single(s => s.Season == ClimateSeason.Annual);
}

/// <summary>
/// Computes climate stability and day-to-day / interannual weather variability metrics (Issue #58).
/// Explicitly distinguishes missing date gaps from broken weather spells and aligns multi-city comparisons on common years.
/// </summary>
public static class ClimateStability
{
    public const int AlgorithmVersion = 2;

    public static CityStabilitySummary Calculate(
        ClimateCity city,
        YearRange range,
        StabilitySettings? settings = null,
        CancellationToken token = default) =>
        Calculate([city], range, settings, token)[0];

    public static CityStabilitySummary[] Calculate(
        IReadOnlyList<ClimateCity> cities,
        YearRange range,
        StabilitySettings? settings = null,
        CancellationToken token = default)
    {
        var cfg = settings ?? new StabilitySettings();
        if (!cfg.IsValid()) throw new ArgumentException("Invalid stability settings.", nameof(settings));
        if (cities.Count == 0) return [];

        var allSeries = cities.Select(c => IndexDays(c, range, cfg.Measure, token)).ToArray();
        var matchedDays = allSeries[0].Keys.ToHashSet();
        foreach (var series in allSeries.Skip(1)) matchedDays.IntersectWith(series.Keys);
        var results = new CityStabilitySummary[cities.Count];
        var seasons = Enum.GetValues<ClimateSeason>();

        // Precompute common complete years per season across all cities
        var commonYearsBySeason = new Dictionary<ClimateSeason, HashSet<int>>();
        foreach (var season in seasons)
        {
            var firstYear = range.First + (season == ClimateSeason.Winter ? 1 : 0);
            var common = Enumerable.Range(firstYear, range.Last - firstYear + 1)
                .Where(year => IsSeasonComplete(matchedDays, year, season))
                .ToHashSet();
            commonYearsBySeason[season] = common;
        }

        for (var ci = 0; ci < cities.Count; ci++)
        {
            token.ThrowIfCancellationRequested();
            var city = cities[ci];
            var series = allSeries[ci];
            var doyNorms = BuildCalendarDayNormals(series.Where(item => matchedDays.Contains(item.Key)), cfg.MinimumYears);
            var seasonalMetrics = new SeasonalStabilityMetrics[seasons.Length];
            for (var si = 0; si < seasons.Length; si++)
            {
                token.ThrowIfCancellationRequested();
                var season = seasons[si];
                seasonalMetrics[si] = ComputeSeason(series, range, season, commonYearsBySeason[season], matchedDays, doyNorms, cfg);
            }
            results[ci] = new CityStabilitySummary(city.City, range, cfg, city.Dataset, seasonalMetrics);
        }
        return results;
    }

    private static Dictionary<DateOnly, double> IndexDays(ClimateCity city, YearRange range, TemperatureMeasure measure, CancellationToken token)
    {
        var map = new Dictionary<DateOnly, double>();
        foreach (var month in city.Months)
        {
            token.ThrowIfCancellationRequested();
            foreach (var day in month.Days)
            {
                if (day.Date.Year < range.First || day.Date.Year > range.Last) continue;
                var v = day.Get(measure);
                if (double.IsFinite(v)) map[day.Date] = v;
            }
        }
        return map;
    }

    private static (DateOnly Start, DateOnly End) SeasonBounds(int year, ClimateSeason season) => season switch
    {
        ClimateSeason.Winter => (new(year - 1, 12, 1), new(year, 3, 1)),
        ClimateSeason.Spring => (new(year, 3, 1), new(year, 6, 1)),
        ClimateSeason.Summer => (new(year, 6, 1), new(year, 9, 1)),
        ClimateSeason.Autumn => (new(year, 9, 1), new(year, 12, 1)),
        _ => (new(year, 1, 1), new(year + 1, 1, 1))
    };

    private static bool IsSeasonComplete(HashSet<DateOnly> dates, int year, ClimateSeason season)
    {
        var (start, end) = SeasonBounds(year, season);
        for (var d = start; d < end; d = d.AddDays(1))
            if (!dates.Contains(d)) return false;
        return true;
    }

    private static Dictionary<(int Month, int Day), double> BuildCalendarDayNormals(IEnumerable<KeyValuePair<DateOnly, double>> series, int minYears)
    {
        return series
            .GroupBy(kv => (kv.Key.Month, kv.Key.Day))
            .Where(g => g.Count() >= minYears)
            .ToDictionary(g => g.Key, g => g.Average(kv => kv.Value));
    }

    private static SeasonalStabilityMetrics ComputeSeason(
        Dictionary<DateOnly, double> series,
        YearRange range,
        ClimateSeason season,
        HashSet<int> commonCompleteYears,
        HashSet<DateOnly> matchedDates,
        Dictionary<(int Month, int Day), double> doyNorms,
        StabilitySettings cfg)
    {
        var expectedDays = 0;
        var validDays = 0;
        var usedDays = 0;
        var seasonalMeans = new List<double>();
        var absChanges = new List<double>();
        var abruptCount = 0;
        var spellLengths = new List<int>();
        var uncertainSpells = 0;
        var anomalyEligible = 0;
        var largeAnomalies = 0;

        var firstYear = range.First + (season == ClimateSeason.Winter ? 1 : 0);
        for (var year = firstYear; year <= range.Last; year++)
        {
            var (start, end) = SeasonBounds(year, season);
            var spanDays = end.DayNumber - start.DayNumber;
            expectedDays += spanDays;

            var yearSum = 0d;
            var yearValid = 0;
            double? prevVal = null;
            DateOnly? prevDate = null;
            var currentSpell = 0;
            var spellTouchedGap = false;

            for (var d = start; d < end; d = d.AddDays(1))
            {
                var valid = series.TryGetValue(d, out var val);
                if (valid) validDays++;
                if (!valid || !matchedDates.Contains(d))
                {
                    if (currentSpell > 0)
                    {
                        spellLengths.Add(currentSpell);
                        uncertainSpells++;
                        currentSpell = 0;
                    }
                    prevVal = null;
                    prevDate = null;
                    spellTouchedGap = true;
                    continue;
                }

                usedDays++;
                yearValid++;
                yearSum += val;

                if (doyNorms.TryGetValue((d.Month, d.Day), out var normal))
                {
                    anomalyEligible++;
                    if (Math.Abs(val - normal) >= cfg.AnomalyThresholdC) largeAnomalies++;
                }

                if (prevVal.HasValue && prevDate.HasValue && d.DayNumber == prevDate.Value.DayNumber + 1)
                {
                    var step = Math.Abs(val - prevVal.Value);
                    absChanges.Add(step);
                    if (step >= cfg.AbruptChangeThresholdC) abruptCount++;
                    if (step <= cfg.StableStepThresholdC)
                    {
                        currentSpell = currentSpell == 0 ? 2 : currentSpell + 1;
                    }
                    else
                    {
                        if (currentSpell > 0)
                        {
                            spellLengths.Add(currentSpell);
                            if (spellTouchedGap) uncertainSpells++;
                        }
                        currentSpell = 1;
                        spellTouchedGap = false;
                    }
                }
                else
                {
                    currentSpell = 1;
                }

                prevVal = val;
                prevDate = d;
            }

            if (currentSpell > 0)
            {
                spellLengths.Add(currentSpell);
                if (spellTouchedGap) uncertainSpells++;
            }

            if (yearValid == spanDays && commonCompleteYears.Contains(year))
                seasonalMeans.Add(yearSum / yearValid);
        }

        var interannualSd = seasonalMeans.Count >= cfg.MinimumYears
            ? Summary.From(seasonalMeans).StandardDeviation
            : double.NaN;
        var changeSummary = absChanges.Count > 0 ? Summary.From(absChanges) : null;
        static double? Clean(double v) => double.IsFinite(v) ? v : null;

        return new SeasonalStabilityMetrics(
            season,
            commonCompleteYears.Count,
            range.Last - firstYear + 1,
            validDays,
            expectedDays,
            absChanges.Count,
            Clean(interannualSd),
            changeSummary is not null ? Clean(changeSummary.Mean) : null,
            changeSummary is not null ? Clean(changeSummary.Median) : null,
            changeSummary is not null ? Clean(changeSummary.P90) : null,
            absChanges.Count > 0 ? 100d * abruptCount / absChanges.Count : null,
            spellLengths.Count > 0 ? spellLengths.Average() : null,
            spellLengths.Count > 0 ? spellLengths.Max() : null,
            uncertainSpells,
            anomalyEligible > 0 ? 100d * largeAnomalies / anomalyEligible : null,
            usedDays);
    }
}

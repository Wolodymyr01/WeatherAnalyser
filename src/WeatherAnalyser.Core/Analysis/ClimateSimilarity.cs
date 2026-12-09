namespace WeatherAnalyser.Core;

public enum SimilarityFeatureKind
{
    MinTemp,
    MeanTemp,
    MaxTemp,
    TempSpread,
    Rain,
    Snow,
    Clear,
    InterannualSd,
    DayToDayChange,
    Humidity,
    WindSpeed,
    Sunshine
}

public sealed record SimilarityFeatureWeight(SimilarityFeatureKind Feature, double Weight)
{
    public bool IsValid => Enum.IsDefined(Feature) && double.IsFinite(Weight) && Weight >= 0;
}

public sealed record FeatureContribution(
    SimilarityFeatureKind Feature,
    string Unit,
    double ReferenceValue,
    double CandidateValue,
    double Delta,
    double ContributionSharePercent);

public sealed record ClimateAnalogueMatch(
    City City,
    int? Rank,
    double? Distance,
    bool IsComparable,
    string StatusReason,
    DatasetIdentity? Dataset,
    FeatureContribution[] Contributions);

public sealed record ClimateAnalogueResult(
    City ReferenceCity,
    ClimateSeason Season,
    YearRange Range,
    int AlgorithmVersion,
    SimilarityFeatureWeight[] Weights,
    ClimateAnalogueMatch[] Matches,
    int[]? MatchedYears = null);

/// <summary>
/// Physical climate profile similarity and seasonal climate analogues (Issue #59).
/// Uses fixed physical reference scales per variable so absolute differences are never normalized away
/// when the candidate pool changes.
/// </summary>
public static class ClimateSimilarity
{
    public const int AlgorithmVersion = 2;

    public static SimilarityFeatureWeight[] DefaultWeights { get; } =
    [
        new(SimilarityFeatureKind.MinTemp, 1.0),
        new(SimilarityFeatureKind.MeanTemp, 1.5),
        new(SimilarityFeatureKind.MaxTemp, 1.0),
        new(SimilarityFeatureKind.Rain, 1.0),
        new(SimilarityFeatureKind.Clear, 0.75)
    ];

    public static double PhysicalScale(SimilarityFeatureKind feature) => feature switch
    {
        SimilarityFeatureKind.MinTemp or SimilarityFeatureKind.MeanTemp or SimilarityFeatureKind.MaxTemp => 5.0,
        SimilarityFeatureKind.TempSpread or SimilarityFeatureKind.InterannualSd or SimilarityFeatureKind.DayToDayChange => 2.0,
        SimilarityFeatureKind.Rain => 50.0,
        SimilarityFeatureKind.Snow => 10.0,
        SimilarityFeatureKind.Clear => 20.0,
        SimilarityFeatureKind.Humidity => 15.0,
        SimilarityFeatureKind.WindSpeed => 5.0,
        SimilarityFeatureKind.Sunshine => 2.0,
        _ => 1.0
    };

    public static string UnitOf(SimilarityFeatureKind feature) => feature switch
    {
        SimilarityFeatureKind.Rain => "mm",
        SimilarityFeatureKind.Snow => "cm",
        SimilarityFeatureKind.Clear => "%",
        SimilarityFeatureKind.Humidity => "%",
        SimilarityFeatureKind.WindSpeed => "km/h",
        SimilarityFeatureKind.Sunshine => "hours/day",
        SimilarityFeatureKind.DayToDayChange => "°C/day",
        _ => "°C"
    };

    public static ClimateAnalogueResult FindAnalogues(
        BulkRankingCity reference,
        IReadOnlyList<BulkRankingCity> candidates,
        YearRange range,
        ClimateSeason season = ClimateSeason.Annual,
        IReadOnlyList<SimilarityFeatureWeight>? weights = null,
        IReadOnlyDictionary<int, CityStabilitySummary>? stabilityByCity = null,
        IReadOnlyList<OptionalAnalysis>? optional = null)
    {
        var activeWeights = (weights ?? DefaultWeights)
            .Where(w => w.IsValid && w.Weight > 0)
            .GroupBy(w => w.Feature)
            .Select(g => g.First())
            .ToArray();
        if (activeWeights.Length == 0)
            throw new ArgumentException("At least one positive feature weight is required.", nameof(weights));

        var features = activeWeights.Select(weight => weight.Feature).ToArray();
        var climateFeatures = features.Where(feature => feature <= SimilarityFeatureKind.Clear).ToArray();
        var minimumYears = ClimateSeasonSamples.MinimumYears(range, season);
        var profiles = candidates.Prepend(reference).DistinctBy(city => city.City.Id)
            .ToDictionary(city => city.City.Id, city => climateFeatures.ToDictionary(feature => feature, feature =>
                ClimateSeasonSamples.Values(city, range, season, Metric(feature), monthlyPrecipitation: true)));
        var populations = profiles.ToDictionary(entry => entry.Key, entry =>
            ClimateSeasonSamples.SharedYears(entry.Value.Values.Select(years => years.Keys.AsEnumerable())));
        var sharedYears = ClimateSeasonSamples.SharedYears(populations.Values.Where(years => years.Length >= minimumYears));
        if (populations[reference.City.Id].Length < minimumYears) sharedYears = [];
        var weightScale = activeWeights.Max(weight => weight.Weight);
        var totalWeight = activeWeights.Sum(weight => weight.Weight / weightScale);
        var evaluated = new List<ClimateAnalogueMatch>(candidates.Count);

        foreach (var cand in candidates)
        {
            if (!cand.Complete || cand.Months is null)
            {
                evaluated.Add(new(cand.City, null, null, false, "Incomplete cached period", cand.Dataset, []));
                continue;
            }

            var missing = new List<SimilarityFeatureKind>();
            var weightedTerms = new List<(SimilarityFeatureKind Feature, double RefVal, double CandVal, double Term)>();
            var sumTerms = 0d;

            foreach (var w in activeWeights)
            {
                var refValue = Value(reference.City.Id, w.Feature);
                var candValue = Value(cand.City.Id, w.Feature);
                if (refValue is not double rv || candValue is not double cv)
                {
                    missing.Add(w.Feature);
                    continue;
                }
                var scale = PhysicalScale(w.Feature);
                var scaledDiff = (cv - rv) / scale;
                var term = (w.Weight / weightScale / totalWeight) * scaledDiff * scaledDiff;
                sumTerms += term;
                weightedTerms.Add((w.Feature, rv, cv, term));
            }

            if (missing.Count > 0)
            {
                evaluated.Add(new(cand.City, null, null, false,
                    $"Insufficient shared complete seasons for {string.Join(", ", missing)} ({sharedYears.Length} shared; need {minimumYears})",
                    cand.Dataset, []));
                continue;
            }

            var distance = Math.Sqrt(Math.Max(0, sumTerms));
            var contributions = weightedTerms.Select(t => new FeatureContribution(
                t.Feature,
                UnitOf(t.Feature),
                t.RefVal,
                t.CandVal,
                t.CandVal - t.RefVal,
                sumTerms > 1e-18 ? 100d * t.Term / sumTerms : 0d)).ToArray();

            evaluated.Add(new(cand.City, null, distance, true, "Comparable", cand.Dataset, contributions));
        }

        var ordered = evaluated
            .OrderByDescending(m => m.IsComparable && m.Distance.HasValue)
            .ThenBy(m => m.Distance ?? double.PositiveInfinity)
            .ThenBy(m => m.City.Id)
            .ToArray();

        double? previous = null;
        var rank = 0;
        var count = 0;
        for (var i = 0; i < ordered.Length; i++)
        {
            if (!ordered[i].IsComparable || !ordered[i].Distance.HasValue) continue;
            count++;
            if (previous is null || Math.Abs(ordered[i].Distance!.Value - previous.Value) > 1e-12)
                rank = count;
            previous = ordered[i].Distance!.Value;
            ordered[i] = ordered[i] with { Rank = rank };
        }

        return new ClimateAnalogueResult(reference.City, season, range, AlgorithmVersion, activeWeights, ordered, sharedYears);

        double? Value(int cityId, SimilarityFeatureKind feature)
        {
            if (climateFeatures.Length > 0 && feature > SimilarityFeatureKind.Clear &&
                sharedYears.Length != range.Count - (season == ClimateSeason.Winter ? 1 : 0)) return null;
            if (feature is SimilarityFeatureKind.InterannualSd or SimilarityFeatureKind.DayToDayChange)
            {
                var variability = stabilityByCity?.GetValueOrDefault(cityId)?.Seasons.FirstOrDefault(item => item.Season == season);
                if (variability is not { MatchedDays: { } used } || used != variability.ExpectedDays) return null;
                return feature == SimilarityFeatureKind.InterannualSd ? variability?.InterannualSdC : variability?.MeanAbsDayChangeC;
            }
            if (feature is SimilarityFeatureKind.Humidity or SimilarityFeatureKind.WindSpeed or SimilarityFeatureKind.Sunshine)
                return ClimateSeasonSamples.OptionalValue(optional, cityId, feature switch
                {
                    SimilarityFeatureKind.Humidity => WeatherMetric.Humidity,
                    SimilarityFeatureKind.WindSpeed => WeatherMetric.WindSpeed,
                    _ => WeatherMetric.Sunshine
                }, range, season);
            return sharedYears.Length >= minimumYears && populations[cityId].Length >= minimumYears
                ? sharedYears.Average(year => profiles[cityId][feature][year]) : null;
        }
    }

    private static RankingMetricKind Metric(SimilarityFeatureKind feature) => feature switch
    {
        SimilarityFeatureKind.MinTemp => RankingMetricKind.MinTemp,
        SimilarityFeatureKind.MaxTemp => RankingMetricKind.MaxTemp,
        SimilarityFeatureKind.TempSpread => RankingMetricKind.TempSpread,
        SimilarityFeatureKind.Rain => RankingMetricKind.Rain,
        SimilarityFeatureKind.Snow => RankingMetricKind.Snow,
        SimilarityFeatureKind.Clear => RankingMetricKind.Clear,
        _ => RankingMetricKind.MeanTemp
    };
}

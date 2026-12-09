namespace WeatherAnalyser.Core;

public sealed record PassportSeasonRow(
    ClimateSeason Season,
    double? MinTempC,
    double? MeanTempC,
    double? MaxTempC,
    double? TotalRainMm,
    double? TotalSnowCm,
    double? ClearSkyPercent,
    double? HumidityPercent,
    double? SunshineHoursPerDay,
    double? TrendPerDecadeC,
    double? InterannualSdC,
    double? MeanAbsDayChangeC,
    int? ComfortDays = null,
    int? MatchedComfortDays = null);

public sealed record CityClimatePassport(
    City City,
    YearRange Range,
    LocalWindow Window,
    DatasetIdentity? Dataset,
    string? SourceFingerprint,
    PassportSeasonRow[] Seasons,
    double? RecordHighTXxC,
    double? RecordLowTNnC,
    double? MaxOneDayPrecipMm,
    string[] UnavailableOptionalGroups,
    string ProvenanceNote);

/// <summary>
/// Composes existing shared Core analytical results into a decision-ready city climate passport (Issue #60).
/// Never reimplements statistics or invents an opaque composite score.
/// </summary>
public static class ClimatePassport
{
    public static CityClimatePassport Build(
        ClimateCity climate,
        YearRange range,
        LocalWindow window,
        IReadOnlyList<OptionalAnalysis>? optional = null,
        IReadOnlyDictionary<ClimateSeason, CityTrend>? trendsBySeason = null,
        CityStabilitySummary? stability = null,
        ExtremeSummary? extremes = null,
        IReadOnlyDictionary<ClimateSeason, ComfortShare>? comfort = null,
        IReadOnlyList<BulkRankingCity>? comparison = null)
    {
        var seasons = Enum.GetValues<ClimateSeason>();
        var rows = new PassportSeasonRow[seasons.Length];
        var availableGroups = (optional ?? []).Select(o => o.Group).ToHashSet();
        var missingGroups = Enum.GetValues<WeatherGroup>()
            .Where(g => !availableGroups.Contains(g))
            .Select(g => g.ToString())
            .ToArray();
        comparison ??= [new(climate.City, true, climate.Months.Select(MonthlyRankingAggregate.From).ToArray(),
            climate.Dataset, false, climate.SourceFingerprint)];
        var target = comparison.Select((item, index) => (item.City.Id, index)).Single(item => item.Id == climate.City.Id).index;

        for (var i = 0; i < seasons.Length; i++)
        {
            var season = seasons[i];
            double? SharedSeason(RankingMetricKind metric)
            {
                var yearValues = comparison.Select(city => ClimateSeasonSamples.Values(city, range, season, metric)).ToArray();
                var common = ClimateSeasonSamples.SharedYears(yearValues.Select(years => years.Keys.AsEnumerable()));
                return common.Length >= ClimateSeasonSamples.MinimumYears(range, season)
                    ? common.Average(year => yearValues[target][year]) : null;
            }

            var humidity = ClimateSeasonSamples.OptionalValue(optional, climate.City.Id, WeatherMetric.Humidity, range, season);
            var sunshine = ClimateSeasonSamples.OptionalValue(optional, climate.City.Id, WeatherMetric.Sunshine, range, season);
            var trendSlope = trendsBySeason is not null && trendsBySeason.TryGetValue(season, out var tr)
                ? tr.SenPerDecade ?? tr.RegressionPerDecade : null;
            var stab = stability?.Seasons.FirstOrDefault(s => s.Season == season);
            var comfortDays = comfort?.GetValueOrDefault(season);

            rows[i] = new PassportSeasonRow(
                season, SharedSeason(RankingMetricKind.MinTemp), SharedSeason(RankingMetricKind.MeanTemp),
                SharedSeason(RankingMetricKind.MaxTemp), SharedSeason(RankingMetricKind.Rain),
                SharedSeason(RankingMetricKind.Snow), SharedSeason(RankingMetricKind.Clear), humidity, sunshine,
                trendSlope, stab?.InterannualSdC, stab?.MeanAbsDayChangeC,
                comfortDays?.Percent is not null ? comfortDays.Qualified : null,
                comfortDays?.Percent is not null ? comfortDays.Matched : null);
        }

        double? txx = extremes?.Years.Select(y => y.Get(ExtremeMetric.TXx)).Where(v => v.HasValue).Select(v => v!.Value).DefaultIfEmpty(double.NaN).Max();
        double? tnn = extremes?.Years.Select(y => y.Get(ExtremeMetric.TNn)).Where(v => v.HasValue).Select(v => v!.Value).DefaultIfEmpty(double.NaN).Min();
        double? rx1 = extremes?.Years.Select(y => y.Get(ExtremeMetric.Rx1day)).Where(v => v.HasValue).Select(v => v!.Value).DefaultIfEmpty(double.NaN).Max();
        static double? Clean(double? v) => v is double d && double.IsFinite(d) ? d : null;

        var model = climate.Dataset?.Model ?? "Unknown dataset";
        var note = $"{model} · {range} · {window}" +
            (missingGroups.Length > 0 ? $" · Optional groups not cached: {string.Join(", ", missingGroups)}" : "");

        return new CityClimatePassport(
            climate.City, range, window, climate.Dataset, climate.SourceFingerprint,
            rows, Clean(txx), Clean(tnn), Clean(rx1), missingGroups, note);
    }

}

using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal sealed class WeatherWorkflows(HistoryLoader loader)
{
    internal Task<HistoryPlan> PrepareAsync(IReadOnlyList<City> cities, YearRange range, IReadOnlyList<CityHistory> session,
        CancellationToken token) => Task.Run(() => loader.Prepare(cities, range, session, token), token);

    // The loader returns usable partial data after an interrupted download.
    internal Task<HistoryResult> LoadAsync(HistoryPlan plan, int limit, IProgress<DownloadProgress>? progress,
        CancellationToken token, bool allowDownload) => Task.Run(() => loader.LoadAsync(plan, limit, progress, token, allowDownload));

    internal Task<ClimateCity[]> AnalyseAsync(HistoryResult history, YearRange range, LocalWindow window, CancellationToken token) =>
        Task.Run(() => history.Histories.Select(city => ClimateAnalysis.Calculate(city, range, window, token)).ToArray(), token);

    internal Task<CityTrend[]> TrendsAsync(ClimateCity[] cities, YearRange range, TrendSettings settings, CancellationToken token) =>
        Task.Run(() => ClimateTrends.Calculate(cities, range, settings, token), token);

    internal Task<Dictionary<(int, int), CityPairCorrelation>> CorrelationsAsync(ClimateCity[] cities, TemperatureMeasure measure,
        CorrelationScope scope, int month, CorrelationMethod method, CancellationToken token) => Task.Run(() =>
    {
        var result = new Dictionary<(int, int), CityPairCorrelation>();
        foreach (var first in cities)
            foreach (var second in cities)
                if (first.City.Id != second.City.Id)
                    result.Add((first.City.Id, second.City.Id),
                        TemperatureCorrelation.CalculatePair(first, second, measure, scope, month, method, token: token));
        return result;
    }, token);

    internal Task<EmpiricalPeriod[]> EmpiricalAsync(ClimateCity city, YearRange range, ProbabilitySettings settings, CancellationToken token) =>
        Task.Run(() => EmpiricalProbability.Calculate(city, range, settings, token), token);

    internal Task<BacktestResult> BacktestAsync(ClimateCity city, YearRange range, ProbabilitySettings settings, CancellationToken token) =>
        Task.Run(() => ProbabilityBacktest.Calculate(city, range, settings, token), token);

    internal Task<RankingRow[]> RankAsync(IReadOnlyList<City> cities, YearRange range, LocalWindow window, int month,
        IProgress<int> progress, CancellationToken token) => Task.Run(() =>
    {
        var results = new List<RankingRow>(cities.Count);
        Parallel.ForEach(cities, city =>
        {
            token.ThrowIfCancellationRequested();
            var plan = loader.Prepare([city], range, [], token);
            results.Add(plan.CachedRange == range
                ? RankingRow.From(ClimateAnalysis.Calculate(plan.Cached.Single(), range, window, token), month)
                : RankingRow.Missing(city));
            progress.Report(results.Count);
        });
        return results.ToArray();
    }, token);
}

internal sealed record RankingRow(string City, string Coverage, double? MinTemp, double? MeanTemp, double? MaxTemp,
    double? TempSpread, double? Rain, double? Snow, double? Clear, int? Rank = null)
{
    internal static RankingRow Missing(City city) => new(city.Location, "Incomplete period", null, null, null, null, null, null, null);

    internal static RankingRow From(ClimateCity city, int index)
    {
        var month = city.Months[index];
        var mean = month.Temperature(TemperatureMeasure.Mean);
        double? Publish(double value) => double.IsFinite(value) ? value : null;
        return new(city.City.Location, "Complete", Publish(month.Temperature(TemperatureMeasure.Minimum).Mean),
            Publish(mean.Mean), Publish(month.Temperature(TemperatureMeasure.Maximum).Mean), Publish(mean.StandardDeviation),
            Publish(month.PrecipitationStats(PrecipitationMeasure.Rain).Mean),
            Publish(month.PrecipitationStats(PrecipitationMeasure.Snowfall).Mean), Publish(month.WeatherShare(WeatherType.Clear)));
    }

    internal static RankingRow[] Order(IEnumerable<RankingRow> rows, Func<RankingRow, double?> value, bool ascending)
    {
        var ordered = rows.Select(row => (Row: row, Value: value(row)))
            .OrderByDescending(item => item.Value.HasValue)
            .ThenBy(item => ascending ? item.Value : -item.Value)
            .ThenBy(item => item.Row.City, StringComparer.CurrentCultureIgnoreCase);
        double? previous = null;
        var rank = 0;
        return ordered.Select((item, index) =>
        {
            if (item.Value is null) return item.Row;
            if (item.Value != previous) rank = index + 1;
            previous = item.Value;
            return item.Row with { Rank = rank };
        }).ToArray();
    }
}

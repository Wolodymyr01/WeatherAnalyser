using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal sealed record ComparisonPlan(HistoryPlan Base, OptionalPlan Optional)
{
    internal int HttpRequests => Base.HttpRequests + Optional.Requests.Count;
    internal double EstimatedCalls => Base.EstimatedCalls + Optional.EstimatedCalls;
}

internal sealed record ExtremeCityResult(DailyWeather Daily, ExtremeSummary Summary);

internal sealed class WeatherWorkflows(HistoryLoader loader, OptionalWeatherLoader optional)
{
    internal Task<ExtremeCityResult[]> ExtremesAsync(City[] cities, YearRange range, double threshold, int duration,
        IReadOnlyList<CityHistory> session, CancellationToken token) => Task.Run(() =>
    {
        var archiveRange = new YearRange(Math.Max(HistoryLoader.FirstSupportedYear, range.First - 1),
            Math.Min(HistoryLoader.LastCacheableYear, range.Last + 1));
        // Keep adjacent cached observations for runs and cluster confirmation across the analysis boundaries.
        var first = new DateOnly(range.First - 1, 1, 1);
        var last = new DateOnly(range.Last + 1, 12, 31);
        return cities.Select(city =>
        {
            token.ThrowIfCancellationRequested();
            var history = loader.Prepare([city], archiveRange, session, token).Cached.Single();
            var identities = history.Chunks.Where(pair => pair.Key >= range.First && pair.Key <= range.Last)
                .Select(pair => pair.Value.Dataset).Distinct().ToArray();
            if (identities.Length <= 1)
            {
                var compatible = identities.SingleOrDefault();
                history = history with { Chunks = history.Chunks.Where(pair => pair.Value.Dataset == compatible).ToDictionary() };
            }
            var daily = DailyWeatherSeries.Read(history, first, last, token);
            return new ExtremeCityResult(daily, ClimateExtremes.Calculate(daily, range, threshold, duration, token));
        }).ToArray();
    }, token);

    internal Task<TravelResult> TravelAsync(City[] cities, YearRange startYears, ComfortProfile profile,
        TravelSettings settings, IReadOnlyList<CityHistory> session, OptionalLoadResult? loaded, CancellationToken token) => Task.Run(() =>
    {
        var latestEnd = new DateOnly(startYears.Last, 12, 31).AddDays(settings.Length - 1);
        var years = new YearRange(startYears.First, Math.Min(latestEnd.Year, HistoryLoader.LastCacheableYear));
        var histories = loader.Prepare(cities, years, session, token).Cached;
        var results = histories.Select(history =>
        {
            var daily = DailyWeatherSeries.Read(history, new(years.First, 1, 1), new(years.Last, 12, 31), token);
            var comfort = Comfort.Evaluate(history, years, profile,
                (group, year) => optional.ReadCached(history, group, year, loaded), token);
            return (daily, comfort);
        }).ToArray();
        return TravelPlanner.Calculate(startYears, profile, settings, results, token);
    }, token);

    internal Task<HistoryPlan> PrepareAsync(IReadOnlyList<City> cities, YearRange range, IReadOnlyList<CityHistory> session,
        CancellationToken token) => Task.Run(() => loader.Prepare(cities, range, session, token), token);

    // The loader returns usable partial data after an interrupted download.
    internal Task<HistoryResult> LoadAsync(HistoryPlan plan, int limit, IProgress<DownloadProgress>? progress,
        CancellationToken token, bool allowDownload) => Task.Run(() => loader.LoadAsync(plan, limit, progress, token, allowDownload));

    internal Task<ComparisonPlan> PrepareComparisonAsync(IReadOnlyList<City> cities, YearRange range,
        IReadOnlyList<CityHistory> session, IReadOnlyList<WeatherGroup> groups,
        OptionalLoadResult? optionalSession, CancellationToken token) => Task.Run(() =>
    {
        var baseline = loader.Prepare(cities, range, session, token);
        return new ComparisonPlan(baseline, optional.Prepare(baseline, groups, token, optionalSession));
    }, token);

    internal Task<OptionalLoadResult> DownloadOptionalAsync(OptionalPlan plan, HistoryResult baseline, int limit,
        IProgress<OptionalDownloadProgress> progress, OptionalLoadResult? session, CancellationToken token) =>
        Task.Run(() => optional.LoadAsync(plan, baseline, limit, progress, token, session));

    internal Task<(ClimateCity[] Cities, OptionalAnalysis[] Optional)> AnalyseAsync(HistoryResult history,
        YearRange range, LocalWindow window, OptionalLoadResult? loaded, CancellationToken token) => Task.Run(() =>
    {
        var cities = history.Histories.Select(city => ClimateAnalysis.Calculate(city, range, window, token)).ToArray();
        return (cities, optional.Analyse(history, range, loaded, token));
    }, token);

    internal Task<CityTrend[]> TrendsAsync(ClimateCity[] cities, YearRange range, TrendSettings settings, CancellationToken token) =>
        Task.Run(() => ClimateTrends.Calculate(cities, range, settings, token), token);

    internal Task<ComfortResult> ComfortAsync(IReadOnlyList<City> cities, YearRange range, ComfortProfile profile,
        IReadOnlyList<CityHistory> session, OptionalLoadResult? loaded, IProgress<int> progress,
        CancellationToken token, IReadOnlyList<CityHistory>? pinnedBase = null) => Task.Run(() =>
    {
        var results = new ComfortCity[cities.Count];
        var completed = 0;
        var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 };
        Parallel.For(0, cities.Count, options, index =>
        {
            var history = pinnedBase?[index] ?? loader.Prepare([cities[index]], range, session, token).Cached.Single();
            results[index] = Comfort.Evaluate(history, range, profile,
                (group, year) => optional.ReadCached(history, group, year, loaded), token);
            progress.Report(Interlocked.Increment(ref completed));
        });
        return new ComfortResult(profile, range, results);
    }, token);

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
        var results = new RankingRow[cities.Count];
        var completed = 0;
        var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 4 };
        Parallel.For(0, cities.Count, options, index =>
        {
            var city = cities[index];
            var plan = loader.Prepare([city], range, [], token);
            results[index] = plan.CachedRange == range
                ? RankingRow.From(ClimateAnalysis.Calculate(plan.Cached.Single(), range, window, token), month)
                : RankingRow.Missing(city);
            progress.Report(Interlocked.Increment(ref completed));
        });
        return results;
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

namespace WeatherAnalyser.Core;

public sealed class RankingEngine(WeatherCache cache, HistoryLoader loader, AnalyticalCache? analytical = null)
{
    private readonly AnalyticalCache analytical = analytical ?? new AnalyticalCache(cache.Root);

    public AnalyticalCache Cache => analytical;

    public BulkRankingCity[] ComputeAllMonths(
        IReadOnlyList<City> cities,
        YearRange range,
        LocalWindow window,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default,
        bool useAnalyticalCache = true)
    {
        var results = new BulkRankingCity[cities.Count];
        var completed = 0;
        var options = new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 4 };
        Parallel.For(0, cities.Count, options, index =>
        {
            results[index] = ComputeCity(cities[index], range, window, useAnalyticalCache, cancellationToken);
            progress?.Report(Interlocked.Increment(ref completed));
        });
        return results;
    }

    private BulkRankingCity ComputeCity(City city, YearRange range, LocalWindow window, bool useAnalyticalCache,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RankingAggregateKey? key = null;
        if (useAnalyticalCache)
        {
            if (!cache.TryInspectCompleteRange(city, range, out var dataset, out var fingerprint) ||
                dataset is null || fingerprint is null)
                return new BulkRankingCity(city, false, null, null, FromCache: true);

            key = new RankingAggregateKey(city.Id, city.TimeZone, dataset, range, window,
                AnalyticalCache.RankingAlgorithmVersion, fingerprint);
            if (analytical.TryRead(key, out var cached) && cached is not null)
                return new BulkRankingCity(city, true, cached.Months, cached.Key.Dataset, FromCache: true);
        }

        var plan = loader.Prepare([city], range, [], cancellationToken);
        if (plan.CachedRange != range)
            return new BulkRankingCity(city, false, null, null, FromCache: false);

        var history = plan.Cached.Single();
        var climate = ClimateAnalysis.Calculate(history, range, window, cancellationToken);
        var effectiveKey = key ?? new RankingAggregateKey(
            city.Id,
            city.TimeZone,
            climate.Dataset ?? history.Chunks[range.First].Dataset,
            range,
            window,
            AnalyticalCache.RankingAlgorithmVersion,
            string.Empty);
        var aggregate = CityRankingAggregate.From(climate, effectiveKey);
        if (useAnalyticalCache && key is not null)
        {
            try { analytical.Store(aggregate); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return new BulkRankingCity(city, true, aggregate.Months, effectiveKey.Dataset, FromCache: false);
    }
}

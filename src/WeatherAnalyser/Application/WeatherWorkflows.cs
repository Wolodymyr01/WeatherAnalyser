using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal sealed record ComparisonPlan(HistoryPlan Base, OptionalPlan Optional)
{
    internal int HttpRequests => Base.HttpRequests + Optional.Requests.Count;
    internal double EstimatedCalls => Base.EstimatedCalls + Optional.EstimatedCalls;
}

internal sealed record ExtremeCityResult(DailyWeather Daily, ExtremeSummary Summary, AnalysisDataSource Source);

internal sealed class WeatherWorkflows(HistoryLoader loader, OptionalWeatherLoader optional, RankingEngine rankings)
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
            var source = new AnalysisDataSource(city, daily.Dataset, SourceFingerprint.ForHistory(history, archiveRange));
            return new ExtremeCityResult(daily, ClimateExtremes.Calculate(daily, range, threshold, duration, token), source);
        }).ToArray();
    }, token);

    internal Task<TravelResult> TravelAsync(City[] cities, YearRange startYears, ComfortProfile profile,
        TravelSettings settings, IReadOnlyList<CityHistory> session, OptionalLoadResult? loaded, CancellationToken token) => Task.Run(() =>
    {
        var latestEnd = new DateOnly(startYears.Last, 12, 31).AddDays(settings.Length - 1);
        var years = new YearRange(startYears.First, Math.Min(latestEnd.Year, HistoryLoader.LastCacheableYear));
        var histories = loader.Prepare(cities, years, session, token).Cached;
        var sources = new List<AnalysisDataSource>(histories.Count);
        var results = histories.Select(history =>
        {
            var daily = DailyWeatherSeries.Read(history, new(years.First, 1, 1), new(years.Last, 12, 31), token);
            var comfort = Comfort.Evaluate(history, years, profile,
                (group, year) => optional.ReadCached(history, group, year, loaded), token);
            sources.Add(new(history.City, daily.Dataset, comfort.SourceFingerprint, comfort.OptionalSources));
            return (daily, comfort);
        }).ToArray();
        return TravelPlanner.Calculate(startYears, profile, settings, results, token) with { Sources = sources.ToArray() };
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

    internal Task<BulkRankingCity[]> RankAllMonthsAsync(IReadOnlyList<City> cities, YearRange range, LocalWindow window,
        IProgress<int>? progress, CancellationToken token) =>
        Task.Run(() => rankings.ComputeAllMonths(cities, range, window, progress, token), token);

    internal async Task<RankingRow[]> RankAsync(IReadOnlyList<City> cities, YearRange range, LocalWindow window, int month,
        IProgress<int> progress, CancellationToken token)
    {
        var all = await RankAllMonthsAsync(cities, range, window, progress, token);
        return all.Select(item => RankingRow.FromBulk(item, month)).ToArray();
    }

    internal void PruneAnalyticalCache(IReadOnlyList<City> activeCities) =>
        rankings.Cache.Prune(activeCities.Select(city => city.Id).ToHashSet());

    internal Task<(Dictionary<int, CityStabilitySummary>? Stability, OptionalAnalysis[] Optional, Dictionary<int, double>? Comfort)>
        PrepareResearchMetricsAsync(
            IReadOnlyList<BulkRankingCity> ranked,
            YearRange range,
            LocalWindow window,
            bool needStability,
            IReadOnlyCollection<WeatherGroup> optionalGroups,
            ComfortProfile? comfortProfile,
            IReadOnlyList<ClimateCity> existingComparison,
            IReadOnlyList<OptionalAnalysis> existingOptional,
            ComfortResult? existingComfort,
            IReadOnlyList<CityHistory>? session,
            OptionalLoadResult? optionalSession,
            CancellationToken token) => Task.Run(() =>
    {
        var complete = ranked.Where(city => city.Complete).ToArray();
        var historyCache = new Dictionary<int, CityHistory>();
        CityHistory GetHistory(City city)
        {
            if (historyCache.TryGetValue(city.Id, out var cached)) return cached;
            var loaded = loader.Prepare([city], range, session ?? [], token).Cached.Single();
            historyCache[city.Id] = loaded;
            return loaded;
        }

        Dictionary<int, CityStabilitySummary>? stability = null;
        if (needStability)
        {
            stability = new Dictionary<int, CityStabilitySummary>();
            var existingById = existingComparison.ToDictionary(item => item.City.Id);
            foreach (var item in complete)
            {
                token.ThrowIfCancellationRequested();
                if (existingById.TryGetValue(item.City.Id, out var existing) && existing.Dataset == item.Dataset)
                {
                    stability[item.City.Id] = ClimateStability.Calculate(existing, range, token: token);
                    continue;
                }
                var history = GetHistory(item.City);
                var analysed = ClimateAnalysis.Calculate(history, range, window, token);
                stability[item.City.Id] = ClimateStability.Calculate(analysed, range, token: token);
            }
        }

        var optionalResults = new List<OptionalAnalysis>();
        foreach (var group in optionalGroups.Distinct())
        {
            var existingGroup = existingOptional.FirstOrDefault(item => item.Group == group);
            var existingDatasetById = existingComparison.ToDictionary(item => item.City.Id, item => item.Dataset);
            var series = new List<OptionalMetricSeries>();
            foreach (var item in complete)
            {
                token.ThrowIfCancellationRequested();
                if (existingGroup is not null &&
                    existingDatasetById.TryGetValue(item.City.Id, out var existingDataset) &&
                    existingDataset == item.Dataset)
                {
                    var reused = existingGroup.Series.Where(s => s.CityId == item.City.Id).ToArray();
                    if (reused.Length > 0 && reused.All(s => s.Months.All(m => m.Years is not null && m.ComparableDays == m.EligibleDays)))
                    {
                        series.AddRange(reused);
                        continue;
                    }
                }
                var history = GetHistory(item.City);
                var calculated = OptionalClimate.Calculate(group, [history], range,
                    (h, year) => optional.ReadCached(h, group, year, optionalSession), token);
                if (calculated.Series.Length > 0) series.AddRange(calculated.Series);
            }
            if (series.Count > 0) optionalResults.Add(new OptionalAnalysis(group, series.ToArray()));
        }

        Dictionary<int, double>? comfortShares = null;
        if (comfortProfile is not null)
        {
            comfortShares = new Dictionary<int, double>();
            var existingCities = existingComfort is not null &&
                                 existingComfort.Range == range &&
                                 existingComfort.Profile == comfortProfile
                ? existingComfort.Cities.ToDictionary(c => c.CityId)
                : new Dictionary<int, ComfortCity>();
            var allComfortCities = new List<ComfortCity>(complete.Length);
            foreach (var item in complete)
            {
                token.ThrowIfCancellationRequested();
                if (existingCities.TryGetValue(item.City.Id, out var reused))
                {
                    allComfortCities.Add(reused);
                    continue;
                }
                var history = GetHistory(item.City);
                allComfortCities.Add(Comfort.Evaluate(history, range, comfortProfile,
                    (g, year) => optional.ReadCached(history, g, year, optionalSession), token));
            }
            var combined = new ComfortResult(comfortProfile, range, allComfortCities.ToArray());
            var months = ComfortComparison.Calendar(combined, comfortProfile.Levels.Length, cumulative: true, seasonal: false, token);
            for (var index = 0; index < combined.Cities.Length; index++)
            {
                var shares = months.Select(month => month.Cities[index]).ToArray();
                if (shares.Any(share => share.Matched != share.Expected || share.Expected == 0)) continue;
                comfortShares[combined.Cities[index].CityId] = 100d * shares.Sum(share => share.Qualified) / shares.Sum(share => share.Matched);
            }
        }

        return (stability, optionalResults.ToArray(), comfortShares);
    }, token);
}

internal sealed record RankingRow(
    string City,
    string Coverage,
    double? MinTemp,
    double? MeanTemp,
    double? MaxTemp,
    double? TempSpread,
    double? Rain,
    double? Snow,
    double? Clear,
    int? Rank = null,
    int CityId = 0,
    string Country = "",
    string CountryCode = "",
    double Latitude = 0,
    double Longitude = 0,
    double? GridLatitude = null,
    double? GridLongitude = null,
    double? Elevation = null,
    int ValidTempDays = 0,
    int ExpectedTempDays = 0,
    RankingCoverageStatus CoverageStatus = RankingCoverageStatus.IncompleteArchive,
    string CoverageDetail = "")
{
    public bool IsComplete => CoverageStatus == RankingCoverageStatus.Comparable;

    internal static RankingRow Missing(City city) => new(
        city.Location, "Incomplete period", null, null, null, null, null, null, null,
        CityId: city.Id, Country: city.Country, CountryCode: city.CountryCode,
        Latitude: city.Latitude, Longitude: city.Longitude,
        CoverageStatus: RankingCoverageStatus.IncompleteArchive,
        CoverageDetail: "Incomplete cached period");

    internal static RankingRow FromEvaluated(RankingEvaluatedCity item)
    {
        var source = item.Source;
        var month = source.Complete && source.Months is not null && source.Months.Length > 0 ? source.Months[0] : null;
        var label = FormatCoverageLabel(item.Coverage);
        var detail = FormatCoverageDetail(item.Coverage);
        return new(
            source.City.Location,
            label,
            item.MinTemp,
            item.MeanTemp,
            item.MaxTemp,
            item.TempSpread,
            item.Rain,
            item.Snow,
            item.Clear,
            Rank: item.Rank,
            CityId: source.City.Id,
            Country: source.City.Country,
            CountryCode: source.City.CountryCode,
            Latitude: source.City.Latitude,
            Longitude: source.City.Longitude,
            GridLatitude: source.Dataset?.Latitude,
            GridLongitude: source.Dataset?.Longitude,
            Elevation: source.Dataset?.Elevation,
            ValidTempDays: month?.ValidTempDays ?? 0,
            ExpectedTempDays: month?.ExpectedTempDays ?? 0,
            CoverageStatus: item.Coverage.Status,
            CoverageDetail: detail);
    }

    private static string FormatCoverageLabel(MetricCoverageSummary coverage) => coverage.Status switch
    {
        RankingCoverageStatus.Comparable => coverage.ExpectedCount > 0
            ? $"Comparable ({coverage.ValidCount}/{coverage.ExpectedCount})"
            : "Comparable",
        RankingCoverageStatus.InsufficientCoverage => coverage.ExpectedCount > 0
            ? $"Insufficient ({coverage.ValidCount}/{coverage.ExpectedCount})"
            : "Insufficient",
        RankingCoverageStatus.NonComparable => "Noncomparable",
        _ => "Incomplete period"
    };

    private static string FormatCoverageDetail(MetricCoverageSummary coverage) => coverage.Status switch
    {
        RankingCoverageStatus.Comparable => coverage.ExpectedYears > 0
            ? $"Comparable · {coverage.ValidCount}/{coverage.ExpectedCount} valid {coverage.UnitLabel} · {coverage.MatchedCount} used across {coverage.MatchedYears}/{coverage.ExpectedYears} shared years"
            : $"Comparable · {coverage.ValidCount}/{coverage.ExpectedCount} {coverage.UnitLabel}",
        RankingCoverageStatus.InsufficientCoverage or RankingCoverageStatus.NonComparable =>
            coverage.ExclusionReason ?? FormatCoverageLabel(coverage),
        _ => "Incomplete cached period"
    };

    internal static RankingRow FromBulk(BulkRankingCity item, int index)
    {
        if (!item.Complete || item.Months is null || (uint)index >= (uint)item.Months.Length)
            return Missing(item.City);
        var month = item.Months[index];
        return new(
            item.City.Location, "Comparable",
            month.MinTemp, month.MeanTemp, month.MaxTemp, month.TempSpread,
            month.Rain, month.Snow, month.Clear,
            CityId: item.City.Id, Country: item.City.Country, CountryCode: item.City.CountryCode,
            Latitude: item.City.Latitude, Longitude: item.City.Longitude,
            GridLatitude: item.Dataset?.Latitude, GridLongitude: item.Dataset?.Longitude,
            Elevation: item.Dataset?.Elevation,
            ValidTempDays: month.ValidTempDays, ExpectedTempDays: month.ExpectedTempDays,
            CoverageStatus: RankingCoverageStatus.Comparable);
    }

    internal static RankingRow From(ClimateCity city, int index)
    {
        var month = MonthlyRankingAggregate.From(city.Months[index]);
        return new(
            city.City.Location, "Comparable",
            month.MinTemp, month.MeanTemp, month.MaxTemp, month.TempSpread,
            month.Rain, month.Snow, month.Clear,
            CityId: city.City.Id, Country: city.City.Country, CountryCode: city.City.CountryCode,
            Latitude: city.City.Latitude, Longitude: city.City.Longitude,
            GridLatitude: city.Dataset?.Latitude, GridLongitude: city.Dataset?.Longitude,
            Elevation: city.Dataset?.Elevation,
            ValidTempDays: month.ValidTempDays, ExpectedTempDays: month.ExpectedTempDays,
            CoverageStatus: RankingCoverageStatus.Comparable);
    }

    internal double? MetricValue(string field) => field switch
    {
        nameof(MinTemp) => MinTemp,
        nameof(MeanTemp) => MeanTemp,
        nameof(MaxTemp) => MaxTemp,
        nameof(TempSpread) => TempSpread,
        nameof(Rain) => Rain,
        nameof(Snow) => Snow,
        nameof(Clear) => Clear,
        _ => null
    };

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

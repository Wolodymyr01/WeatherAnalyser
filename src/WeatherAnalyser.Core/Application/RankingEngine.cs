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
                return new BulkRankingCity(city, true, cached.Months, cached.Key.Dataset, FromCache: true, cached.Key.SourceFingerprint);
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
            climate.SourceFingerprint ?? string.Empty);
        var aggregate = CityRankingAggregate.From(climate, effectiveKey);
        if (useAnalyticalCache && key is not null)
        {
            try { analytical.Store(aggregate); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return new BulkRankingCity(city, true, aggregate.Months, effectiveKey.Dataset, FromCache: false,
            string.IsNullOrEmpty(effectiveKey.SourceFingerprint) ? null : effectiveKey.SourceFingerprint);
    }

    public const double MinimumCoverageRatio = 0.80;

    public static RankingCohortResult EvaluateCohort(
        IReadOnlyList<BulkRankingCity> cities,
        int monthIndex,
        RankingMetricKind metric,
        bool ascending)
    {
        var candidates = new List<Candidate>(cities.Count);
        foreach (var item in cities)
        {
            if (!item.Complete || item.Months is null || (uint)monthIndex >= (uint)item.Months.Length)
            {
                candidates.Add(new Candidate(item, null, RankingCoverageStatus.IncompleteArchive, 0, 0, 0,
                    UnitLabel(metric), [], "Incomplete cached period"));
                continue;
            }

            var month = item.Months[monthIndex];
            var (valid, expected, expectedYears, eligibleYears, sufficient, reason) = InspectMetric(month, metric);
            var status = sufficient ? RankingCoverageStatus.Comparable : RankingCoverageStatus.InsufficientCoverage;
            candidates.Add(new Candidate(item, month, status, valid, expected, expectedYears, UnitLabel(metric), eligibleYears, reason));
        }

        var cohort = candidates.Where(c => c.Status == RankingCoverageStatus.Comparable).ToList();
        var cohortExpectedYears = cohort.Count > 0 ? cohort.Max(c => c.ExpectedYears) : 0;
        var minMatchedYears = cohortExpectedYears > 0
            ? Math.Max(1, (int)Math.Ceiling(cohortExpectedYears * MinimumCoverageRatio - 1e-12))
            : 0;

        var sharedYears = IntersectYears(cohort);
        while (cohort.Count > 1 && cohortExpectedYears > 0 && sharedYears.Count < minMatchedYears)
        {
            Candidate? toDrop = null;
            var bestSharedAfterDrop = -1;
            foreach (var candidate in cohort)
            {
                var remainingShared = IntersectYears(cohort.Where(c => !ReferenceEquals(c, candidate))).Count;
                if (remainingShared > bestSharedAfterDrop ||
                    (remainingShared == bestSharedAfterDrop && toDrop is not null &&
                     (candidate.EligibleYears.Count < toDrop.EligibleYears.Count ||
                      (candidate.EligibleYears.Count == toDrop.EligibleYears.Count &&
                       candidate.Source.City.Id > toDrop.Source.City.Id))))
                {
                    bestSharedAfterDrop = remainingShared;
                    toDrop = candidate;
                }
            }
            if (toDrop is null) break;
            toDrop.Status = RankingCoverageStatus.NonComparable;
            toDrop.ExclusionReason = $"Noncomparable cohort ({sharedYears.Count}/{cohortExpectedYears} shared years < 80%)";
            cohort.Remove(toDrop);
            sharedYears = IntersectYears(cohort);
        }

        // If a single remaining city still has 0 shared years (defensive), mark insufficient
        if (cohort.Count == 1 && cohortExpectedYears > 0 && sharedYears.Count < minMatchedYears)
        {
            cohort[0].Status = RankingCoverageStatus.InsufficientCoverage;
            cohort[0].ExclusionReason = $"Insufficient coverage ({sharedYears.Count}/{cohortExpectedYears} valid years < 80%)";
            cohort.Clear();
            sharedYears.Clear();
        }

        var evaluated = new List<RankingEvaluatedCity>(candidates.Count);
        foreach (var c in candidates)
        {
            var isComparable = c.Status == RankingCoverageStatus.Comparable;
            double? minT = null, meanT = null, maxT = null, spreadT = null, rain = null, snow = null, clear = null;
            double? activeVal = null;

            if (c.Month is { } m)
            {
                // Populate display metrics when individually sufficient; align active metric to sharedYears for comparable cities
                if (isComparable && sharedYears.Count > 0)
                {
                    var (cMin, cMean, cMax, cSpread) = ComputeCohortTemperature(m, sharedYears);
                    var (cRain, cSnow) = ComputeCohortPrecipitation(m, sharedYears);
                    var cClear = ComputeCohortClear(m, sharedYears);
                    minT = MetricSufficient(m, RankingMetricKind.MinTemp) ? (IsTempMetric(metric) ? cMin : m.MinTemp) : null;
                    meanT = MetricSufficient(m, RankingMetricKind.MeanTemp) ? (IsTempMetric(metric) ? cMean : m.MeanTemp) : null;
                    maxT = MetricSufficient(m, RankingMetricKind.MaxTemp) ? (IsTempMetric(metric) ? cMax : m.MaxTemp) : null;
                    spreadT = MetricSufficient(m, RankingMetricKind.TempSpread) ? (IsTempMetric(metric) ? cSpread : m.TempSpread) : null;
                    rain = MetricSufficient(m, RankingMetricKind.Rain) ? (metric == RankingMetricKind.Rain ? cRain : m.Rain) : null;
                    snow = MetricSufficient(m, RankingMetricKind.Snow) ? (metric == RankingMetricKind.Snow ? cSnow : m.Snow) : null;
                    clear = MetricSufficient(m, RankingMetricKind.Clear) ? (metric == RankingMetricKind.Clear ? cClear : m.Clear) : null;
                    activeVal = metric switch
                    {
                        RankingMetricKind.MinTemp => cMin,
                        RankingMetricKind.MeanTemp => cMean,
                        RankingMetricKind.MaxTemp => cMax,
                        RankingMetricKind.TempSpread => cSpread,
                        RankingMetricKind.Rain => cRain,
                        RankingMetricKind.Snow => cSnow,
                        RankingMetricKind.Clear => cClear,
                        _ => null
                    };
                }
                else
                {
                    minT = MetricSufficient(m, RankingMetricKind.MinTemp) ? m.MinTemp : null;
                    meanT = MetricSufficient(m, RankingMetricKind.MeanTemp) ? m.MeanTemp : null;
                    maxT = MetricSufficient(m, RankingMetricKind.MaxTemp) ? m.MaxTemp : null;
                    spreadT = MetricSufficient(m, RankingMetricKind.TempSpread) ? m.TempSpread : null;
                    rain = MetricSufficient(m, RankingMetricKind.Rain) ? m.Rain : null;
                    snow = MetricSufficient(m, RankingMetricKind.Snow) ? m.Snow : null;
                    clear = MetricSufficient(m, RankingMetricKind.Clear) ? m.Clear : null;
                    if (isComparable)
                    {
                        activeVal = metric switch
                        {
                            RankingMetricKind.MinTemp => minT,
                            RankingMetricKind.MeanTemp => meanT,
                            RankingMetricKind.MaxTemp => maxT,
                            RankingMetricKind.TempSpread => spreadT,
                            RankingMetricKind.Rain => rain,
                            RankingMetricKind.Snow => snow,
                            RankingMetricKind.Clear => clear,
                            _ => null
                        };
                    }
                }
            }

            if (isComparable && (!activeVal.HasValue || !double.IsFinite(activeVal.Value)))
            {
                c.Status = RankingCoverageStatus.InsufficientCoverage;
                c.ExclusionReason ??= "No eligible observations";
                isComparable = false;
                activeVal = null;
            }

            var coverage = new MetricCoverageSummary(
                c.Status,
                c.ValidCount,
                c.ExpectedCount,
                isComparable ? sharedYears.Count : 0,
                c.ExpectedYears,
                c.UnitLabel,
                c.ExclusionReason,
                isComparable && c.Month is { } covered ? MatchedCount(covered, metric, sharedYears) : 0);

            evaluated.Add(new RankingEvaluatedCity(
                c.Source,
                Rank: null,
                isComparable ? activeVal : null,
                coverage,
                minT, meanT, maxT, spreadT, rain, snow, clear));
        }

        var ordered = evaluated
            .OrderByDescending(item => item.Coverage.IsComparable && item.MetricValue.HasValue)
            .ThenBy(item => item.Coverage.IsComparable && item.MetricValue.HasValue
                ? (ascending ? item.MetricValue.Value : -item.MetricValue.Value)
                : double.PositiveInfinity)
            .ThenBy(item => (int)item.Coverage.Status)
            .ThenBy(item => item.Source.City.Location, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        double? previous = null;
        var rank = 0;
        var rankedCount = 0;
        for (var i = 0; i < ordered.Length; i++)
        {
            var item = ordered[i];
            if (!item.Coverage.IsComparable || !item.MetricValue.HasValue) continue;
            rankedCount++;
            if (previous is null || Math.Abs(item.MetricValue.Value - previous.Value) > 1e-12)
                rank = rankedCount;
            previous = item.MetricValue.Value;
            ordered[i] = item with { Rank = rank };
        }

        return new RankingCohortResult(
            metric,
            ascending,
            monthIndex,
            rankedCount,
            rankedCount > 0 ? sharedYears.Count : 0,
            cohortExpectedYears,
            ordered,
            rankedCount > 0 ? sharedYears.Order().ToArray() : []);
    }

    private static bool IsTempMetric(RankingMetricKind metric) =>
        metric is RankingMetricKind.MinTemp or RankingMetricKind.MeanTemp or RankingMetricKind.MaxTemp or RankingMetricKind.TempSpread;

    private static string UnitLabel(RankingMetricKind metric) => metric switch
    {
        RankingMetricKind.Rain or RankingMetricKind.Snow => "years",
        RankingMetricKind.Clear => "hours",
        _ => "days"
    };

    private static bool MetricSufficient(MonthlyRankingAggregate m, RankingMetricKind metric) =>
        InspectMetric(m, metric).Sufficient;

    private static (int Valid, int Expected, int ExpectedYears, HashSet<int> EligibleYears, bool Sufficient, string? Reason)
        InspectMetric(MonthlyRankingAggregate m, RankingMetricKind metric)
    {
        switch (metric)
        {
            case RankingMetricKind.MinTemp:
            case RankingMetricKind.MeanTemp:
            case RankingMetricKind.MaxTemp:
            case RankingMetricKind.TempSpread:
            {
                var valid = m.ValidTempDays;
                var expected = m.ExpectedTempDays;
                var years = m.TempYears ?? [];
                // Only complete local calendar months share the same daily population.
                var eligible = years.Where(y => y.ValidDays == DateTime.DaysInMonth(y.Year, m.Month))
                    .Select(y => y.Year).ToHashSet();
                var ratioOk = expected > 0 && valid > 0 && (double)valid / expected >= MinimumCoverageRatio;
                var yearsOk = years.Length == 0 || (double)eligible.Count / years.Length >= MinimumCoverageRatio;
                var spreadOk = metric != RankingMetricKind.TempSpread || valid >= 2;
                var sufficient = ratioOk && yearsOk && spreadOk;
                var reason = sufficient ? null : valid == 0
                    ? "No valid temperature days"
                    : !spreadOk
                        ? "Requires at least 2 valid days for SD"
                        : $"Insufficient temperature coverage ({valid}/{expected} days, {eligible.Count}/{years.Length} complete months)";
                return (valid, expected, years.Length, eligible, sufficient, reason);
            }
            case RankingMetricKind.Rain:
            {
                var valid = m.ValidRainMonths;
                var expected = m.ExpectedRainMonths > 0 ? m.ExpectedRainMonths : (m.PrecipYears?.Length ?? 0);
                var years = m.PrecipYears ?? [];
                var eligible = years.Where(y => y.Rain.HasValue && double.IsFinite(y.Rain.Value))
                    .Select(y => y.Year).ToHashSet();
                var sufficient = expected > 0 && valid > 0 && (double)valid / expected >= MinimumCoverageRatio;
                var reason = sufficient ? null : valid == 0
                    ? "No valid rain months"
                    : $"Insufficient rain coverage ({valid}/{expected} years)";
                return (valid, expected, expected, eligible, sufficient, reason);
            }
            case RankingMetricKind.Snow:
            {
                var valid = m.ValidSnowMonths;
                var expected = m.ExpectedSnowMonths > 0 ? m.ExpectedSnowMonths : (m.PrecipYears?.Length ?? 0);
                var years = m.PrecipYears ?? [];
                var eligible = years.Where(y => y.Snow.HasValue && double.IsFinite(y.Snow.Value))
                    .Select(y => y.Year).ToHashSet();
                var sufficient = expected > 0 && valid > 0 && (double)valid / expected >= MinimumCoverageRatio;
                var reason = sufficient ? null : valid == 0
                    ? "No valid snowfall months"
                    : $"Insufficient snowfall coverage ({valid}/{expected} years)";
                return (valid, expected, expected, eligible, sufficient, reason);
            }
            case RankingMetricKind.Clear:
            {
                var valid = m.ValidWeatherHours;
                var expected = m.ExpectedWeatherHours;
                var years = m.WeatherYears ?? [];
                var eligible = years.Where(y => y.ExpectedHours > 0 && y.ValidHours == y.ExpectedHours)
                    .Select(y => y.Year).ToHashSet();
                var ratioOk = expected > 0 && valid > 0 && (double)valid / expected >= MinimumCoverageRatio;
                var yearsOk = years.Length == 0 || (double)eligible.Count / years.Length >= MinimumCoverageRatio;
                var sufficient = ratioOk && yearsOk;
                var reason = sufficient ? null : valid == 0
                    ? "No valid weather observations"
                        : $"Insufficient weather coverage ({valid}/{expected} hours, {eligible.Count}/{years.Length} complete months)";
                return (valid, expected, years.Length, eligible, sufficient, reason);
            }
            default:
                return (0, 0, 0, [], false, "Unsupported metric");
        }
    }

    private static HashSet<int> IntersectYears(IEnumerable<Candidate> cohort)
    {
        HashSet<int>? shared = null;
        foreach (var item in cohort)
        {
            if (shared is null) shared = [.. item.EligibleYears];
            else shared.IntersectWith(item.EligibleYears);
        }
        return shared ?? [];
    }

    private static int MatchedCount(MonthlyRankingAggregate month, RankingMetricKind metric, HashSet<int> years)
    {
        if (IsTempMetric(metric))
            return month.TempYears?.Where(item => years.Contains(item.Year)).Sum(item => item.ValidDays) ?? 0;
        if (metric == RankingMetricKind.Clear)
            return month.WeatherYears?.Where(item => years.Contains(item.Year)).Sum(item => item.ValidHours) ?? 0;
        return years.Count;
    }

    private static (double? Min, double? Mean, double? Max, double? Spread) ComputeCohortTemperature(
        MonthlyRankingAggregate m, HashSet<int> sharedYears)
    {
        if (m.TempYears is null || m.TempYears.Length == 0)
            return (m.MinTemp, m.MeanTemp, m.MaxTemp, m.TempSpread);

        var n = 0;
        var sumMin = 0d;
        var sumMax = 0d;
        var mean = 0d;
        var m2 = 0d;
        foreach (var b in m.TempYears)
        {
            if (!sharedYears.Contains(b.Year) || b.ValidDays <= 0) continue;
            sumMin += b.SumMin;
            sumMax += b.SumMax;
            if (n == 0)
            {
                n = b.ValidDays;
                mean = b.Mean;
                m2 = b.M2;
            }
            else
            {
                var total = n + b.ValidDays;
                var delta = b.Mean - mean;
                mean += delta * b.ValidDays / total;
                m2 += b.M2 + delta * delta * n * b.ValidDays / total;
                n = total;
            }
        }
        if (n == 0) return (null, null, null, null);
        return (sumMin / n, mean, sumMax / n, n > 1 ? Math.Sqrt(Math.Max(0, m2 / (n - 1))) : null);
    }

    private static (double? Rain, double? Snow) ComputeCohortPrecipitation(
        MonthlyRankingAggregate m, HashSet<int> sharedYears)
    {
        if (m.PrecipYears is null || m.PrecipYears.Length == 0)
            return (m.Rain, m.Snow);

        double rainSum = 0, snowSum = 0;
        int rainN = 0, snowN = 0;
        foreach (var b in m.PrecipYears)
        {
            if (!sharedYears.Contains(b.Year)) continue;
            if (b.Rain.HasValue && double.IsFinite(b.Rain.Value)) { rainSum += b.Rain.Value; rainN++; }
            if (b.Snow.HasValue && double.IsFinite(b.Snow.Value)) { snowSum += b.Snow.Value; snowN++; }
        }
        return (rainN > 0 ? rainSum / rainN : null, snowN > 0 ? snowSum / snowN : null);
    }

    private static double? ComputeCohortClear(MonthlyRankingAggregate m, HashSet<int> sharedYears)
    {
        if (m.WeatherYears is null || m.WeatherYears.Length == 0)
            return m.Clear;

        long clearHours = 0, validHours = 0;
        foreach (var b in m.WeatherYears)
        {
            if (!sharedYears.Contains(b.Year) || b.ValidHours <= 0) continue;
            clearHours += b.ClearHours;
            validHours += b.ValidHours;
        }
        return validHours > 0 ? 100d * clearHours / validHours : null;
    }

    private sealed class Candidate(
        BulkRankingCity source,
        MonthlyRankingAggregate? month,
        RankingCoverageStatus status,
        int validCount,
        int expectedCount,
        int expectedYears,
        string unitLabel,
        HashSet<int> eligibleYears,
        string? exclusionReason)
    {
        public BulkRankingCity Source { get; } = source;
        public MonthlyRankingAggregate? Month { get; } = month;
        public RankingCoverageStatus Status { get; set; } = status;
        public int ValidCount { get; } = validCount;
        public int ExpectedCount { get; } = expectedCount;
        public int ExpectedYears { get; } = expectedYears;
        public string UnitLabel { get; } = unitLabel;
        public HashSet<int> EligibleYears { get; } = eligibleYears;
        public string? ExclusionReason { get; set; } = exclusionReason;
    }
}

namespace WeatherAnalyser.Core;

public sealed record TravelLimit(double Threshold, int MaximumDays);

public sealed record TravelSettings(int Length, DateOnly FirstStart, DateOnly LastStart, int MinimumLevel,
    int MinimumComfortDays, TravelLimit? HeavyRain = null, TravelLimit? HotDays = null)
{
    public bool IsValid(ComfortProfile profile) => Length >= 1 && MinimumLevel >= 1 && MinimumLevel <= profile.Levels.Length &&
        MinimumComfortDays >= 0 && MinimumComfortDays <= Length &&
        Valid(HeavyRain) && HeavyRain is not { Threshold: < 0 } && Valid(HotDays);

    private bool Valid(TravelLimit? limit) => limit is null ||
        double.IsFinite(limit.Threshold) && limit.MaximumDays >= 0 && limit.MaximumDays <= Length;
}

public sealed record TravelCandidate(int CityId, DateOnly Start, int Eligible, int Matched, int Successes,
    double? Percent, double? Low, double? High)
{
    public bool LeapOnly => Start.Month == 2 && Start.Day == 29;
}

public enum TravelComparisonStatus
{
    Better,
    Indistinguishable,
    Worse,
    InsufficientEvidence
}

public sealed record TravelPairwiseComparison(
    int ReferenceCityId,
    DateOnly ReferenceStart,
    int CandidateCityId,
    DateOnly CandidateStart,
    int SharedYears,
    int ReferenceEligibleYears,
    int CandidateEligibleYears,
    double? ReferencePercent,
    double? CandidatePercent,
    double? DifferencePercent,
    double? Low95,
    double? High95,
    int BlockYears,
    int BootstrapSeed,
    int BootstrapDraws,
    TravelComparisonStatus Status,
    string Summary);

public sealed record TravelResult(
    YearRange StartYears,
    TravelSettings Settings,
    TravelCandidate[] Candidates,
    IReadOnlyDictionary<(int CityId, DateOnly Start), IReadOnlyDictionary<int, bool>>? YearlyOutcomes = null,
    TravelPairwiseComparison[]? ShortlistComparisons = null,
    AnalysisDataSource[]? Sources = null);

public static class TravelPlanner
{
    public const int MinimumYears = 3;
    public const int MinimumIntervalYears = 8;
    public const int MinimumCoveragePercent = 80;
    public const int BootstrapSeed = 23161;
    public const int BootstrapDraws = 1000;

    public static TravelResult Calculate(YearRange startYears, ComfortProfile profile, TravelSettings settings,
        IReadOnlyList<(DailyWeather Weather, ComfortCity Comfort)> cities, CancellationToken token = default)
    {
        if (!settings.IsValid(profile)) throw new ArgumentException("Invalid travel settings.", nameof(settings));
        var dates = CandidateDates(settings.FirstStart, settings.LastStart).ToArray();
        var candidates = new List<TripSamples>();
        foreach (var (weather, comfort) in cities)
        {
            token.ThrowIfCancellationRequested();
            if (comfort.Days.Length != weather.Days.Length || !comfort.Days.Select(day => day.Date).SequenceEqual(weather.Days.Select(day => day.Date)))
                throw new ArgumentException("Travel input dates must be aligned.");
            var prefix = new TripCounts[comfort.Days.Length + 1];
            for (var index = 0; index < comfort.Days.Length; index++)
            {
                if (index % 366 == 0) token.ThrowIfCancellationRequested();
                var day = comfort.Days[index];
                var observed = weather.Days[index];
                var missing = !day.LevelNumber.HasValue || settings.HeavyRain is not null && observed.Precipitation is null ||
                    settings.HotDays is not null && observed.Maximum is null;
                var hit = Comfort.Qualifies(day, settings.MinimumLevel, cumulative: true);
                var rain = settings.HeavyRain is { } wet && observed.Precipitation >= wet.Threshold;
                var hot = settings.HotDays is { } heat && observed.Maximum >= heat.Threshold;
                prefix[index + 1] = prefix[index].Add(missing, hit, rain, hot);
            }
            foreach (var date in dates)
            {
                token.ThrowIfCancellationRequested();
                var outcomes = new Dictionary<int, bool>();
                for (var year = startYears.First; year <= startYears.Last; year++)
                {
                    if (date.Day > DateTime.DaysInMonth(year, date.Month) || comfort.Days.Length == 0) continue;
                    var actual = new DateOnly(year, date.Month, date.Day);
                    var first = actual.DayNumber - comfort.Days[0].Date.DayNumber;
                    if (first < 0 || first >= prefix.Length || settings.Length > prefix.Length - first - 1) continue;
                    var start = prefix[first];
                    var end = prefix[first + settings.Length];
                    if (end.Missing != start.Missing) continue;
                    outcomes[year] = end.Comfort - start.Comfort >= settings.MinimumComfortDays &&
                        (settings.HeavyRain is null || end.Rain - start.Rain <= settings.HeavyRain.MaximumDays) &&
                        (settings.HotDays is null || end.Hot - start.Hot <= settings.HotDays.MaximumDays);
                }
                candidates.Add(new(weather.City.Id, date, outcomes));
            }
        }

        var results = new List<TravelCandidate>();
        int[] lastYears = [];
        int[][] draws = [];
        foreach (var group in candidates.GroupBy(item => item.Start))
        {
            token.ThrowIfCancellationRequested();
            var start = group.Key;
            var possible = start.Month == 2 && start.Day == 29
                ? Enumerable.Range(startYears.First, startYears.Count).Count(DateTime.IsLeapYear)
                : startYears.Count;
            var minimum = Math.Max(MinimumYears, (possible * MinimumCoveragePercent + 99) / 100);
            var comparable = group.Where(item => item.Outcomes.Count >= minimum).ToArray();
            var years = comparable.Length == 0 ? [] : comparable[0].Outcomes.Keys
                .Where(year => comparable.All(item => item.Outcomes.ContainsKey(year))).Order().ToArray();
            if (years.Length >= minimum && !years.SequenceEqual(lastYears))
            {
                lastYears = years;
                draws = BuildDraws(years);
            }
            foreach (var item in group)
            {
                token.ThrowIfCancellationRequested();
                var eligible = item.Outcomes.Count;
                if (eligible < minimum || years.Length < minimum)
                {
                    results.Add(new(item.CityId, item.Start, eligible, eligible < minimum ? 0 : years.Length, 0, null, null, null));
                    continue;
                }
                var outcomes = years.Select(year => item.Outcomes[year]).ToArray();
                var hits = outcomes.Count(hit => hit);
                var interval = hits == 0 || hits == years.Length ? default : Interval(outcomes, draws, token);
                results.Add(new(item.CityId, item.Start, eligible, years.Length, hits, 100d * hits / years.Length, interval.Low, interval.High));
            }
        }
        var outcomeMap = candidates.ToDictionary(
            item => (item.CityId, item.Start),
            item => (IReadOnlyDictionary<int, bool>)item.Outcomes);
        var candidateArray = results.ToArray();
        var shortlist = BuildShortlistComparisons(candidateArray, outcomeMap, token);
        return new(startYears, settings, candidateArray, outcomeMap, shortlist);
    }

    public static TravelPairwiseComparison ComparePair(
        TravelResult result,
        int referenceCityId,
        DateOnly referenceStart,
        int candidateCityId,
        DateOnly candidateStart,
        CancellationToken token = default)
    {
        if (result.YearlyOutcomes is null ||
            !result.YearlyOutcomes.TryGetValue((referenceCityId, referenceStart), out var refOutcomes) ||
            !result.YearlyOutcomes.TryGetValue((candidateCityId, candidateStart), out var candOutcomes))
        {
            return new TravelPairwiseComparison(
                referenceCityId, referenceStart, candidateCityId, candidateStart,
                0, 0, 0, null, null, null, null, null, 0, BootstrapSeed, BootstrapDraws,
                TravelComparisonStatus.InsufficientEvidence,
                "Yearly outcome data unavailable for pairwise comparison.");
        }
        return CompareOutcomes(referenceCityId, referenceStart, refOutcomes, candidateCityId, candidateStart, candOutcomes, token);
    }

    private static TravelPairwiseComparison[] BuildShortlistComparisons(
        TravelCandidate[] candidates,
        IReadOnlyDictionary<(int CityId, DateOnly Start), IReadOnlyDictionary<int, bool>> outcomeMap,
        CancellationToken token)
    {
        var comparisons = new List<TravelPairwiseComparison>();
        foreach (var leapOnly in new[] { false, true })
        {
            var ranked = candidates
                .Where(c => c.LeapOnly == leapOnly && c.Percent.HasValue)
                .OrderByDescending(c => c.Percent)
                .ThenBy(c => c.Start)
                .ThenBy(c => c.CityId)
                .Take(12)
                .ToArray();
            if (ranked.Length < 2) continue;
            var best = ranked[0];
            if (!outcomeMap.TryGetValue((best.CityId, best.Start), out var bestOutcomes)) continue;
            for (var i = 1; i < ranked.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var other = ranked[i];
                if (!outcomeMap.TryGetValue((other.CityId, other.Start), out var otherOutcomes)) continue;
                comparisons.Add(CompareOutcomes(best.CityId, best.Start, bestOutcomes, other.CityId, other.Start, otherOutcomes, token));
            }
        }
        return comparisons.ToArray();
    }

    private static TravelPairwiseComparison CompareOutcomes(
        int referenceCityId,
        DateOnly referenceStart,
        IReadOnlyDictionary<int, bool> refOutcomes,
        int candidateCityId,
        DateOnly candidateStart,
        IReadOnlyDictionary<int, bool> candOutcomes,
        CancellationToken token)
    {
        var sharedYears = refOutcomes.Keys.Where(candOutcomes.ContainsKey).Order().ToArray();
        var refEligible = refOutcomes.Count;
        var candEligible = candOutcomes.Count;
        if (sharedYears.Length < MinimumYears)
        {
            return new TravelPairwiseComparison(
                referenceCityId, referenceStart, candidateCityId, candidateStart,
                sharedYears.Length, refEligible, candEligible, null, null, null, null, null,
                0, BootstrapSeed, BootstrapDraws,
                TravelComparisonStatus.InsufficientEvidence,
                $"Insufficient shared years ({sharedYears.Length}/{MinimumYears} min).");
        }

        var refHits = 0;
        var candHits = 0;
        var diffs = new double[sharedYears.Length];
        for (var i = 0; i < sharedYears.Length; i++)
        {
            var y = sharedYears[i];
            var r = refOutcomes[y] ? 1 : 0;
            var c = candOutcomes[y] ? 1 : 0;
            refHits += r;
            candHits += c;
            diffs[i] = 100d * (c - r);
        }

        var refPct = 100d * refHits / sharedYears.Length;
        var candPct = 100d * candHits / sharedYears.Length;
        var diffPct = candPct - refPct;

        if (sharedYears.Length < MinimumIntervalYears)
        {
            return new TravelPairwiseComparison(
                referenceCityId, referenceStart, candidateCityId, candidateStart,
                sharedYears.Length, refEligible, candEligible, refPct, candPct, diffPct, null, null,
                0, BootstrapSeed, BootstrapDraws,
                TravelComparisonStatus.InsufficientEvidence,
                $"Insufficient shared years for uncertainty ({sharedYears.Length}/{MinimumIntervalYears} min).");
        }

        var block = BlockLength(sharedYears);
        var hasVariation = diffs.Any(d => d != diffs[0]);
        if (!hasVariation)
        {
            var status = Math.Abs(diffPct) < 1e-12
                ? TravelComparisonStatus.Indistinguishable
                : diffPct > 0 ? TravelComparisonStatus.Better : TravelComparisonStatus.Worse;
            var summary = status == TravelComparisonStatus.Indistinguishable
                ? $"Tied on all {sharedYears.Length} shared years (0.0 pp)."
                : $"Identical difference on all {sharedYears.Length} shared years ({diffPct:+0.0;-0.0;0.0} pp; zero observed variance).";
            return new TravelPairwiseComparison(
                referenceCityId, referenceStart, candidateCityId, candidateStart,
                sharedYears.Length, refEligible, candEligible, refPct, candPct, diffPct, diffPct, diffPct,
                block, BootstrapSeed, BootstrapDraws, status, summary);
        }

        var draws = BuildDraws(sharedYears);
        var resampled = new double[draws.Length];
        for (var s = 0; s < draws.Length; s++)
        {
            if (s % 128 == 0) token.ThrowIfCancellationRequested();
            var draw = draws[s];
            var sum = 0d;
            for (var i = 0; i < draw.Length; i++) sum += diffs[draw[i]];
            resampled[s] = sum / draw.Length;
        }
        Array.Sort(resampled);
        var low = resampled[24];
        var high = resampled[974];

        var pairStatus = low > 0
            ? TravelComparisonStatus.Better
            : high < 0
                ? TravelComparisonStatus.Worse
                : TravelComparisonStatus.Indistinguishable;
        var pairSummary = pairStatus switch
        {
            TravelComparisonStatus.Better => $"Higher ({diffPct:+0.0;-0.0;0.0} pp; 95% CI {low:+0.0;-0.0;0.0} to {high:+0.0;-0.0;0.0} pp; {sharedYears.Length} shared yrs)",
            TravelComparisonStatus.Worse => $"Lower ({diffPct:+0.0;-0.0;0.0} pp; 95% CI {low:+0.0;-0.0;0.0} to {high:+0.0;-0.0;0.0} pp; {sharedYears.Length} shared yrs)",
            _ => $"Indistinguishable ({diffPct:+0.0;-0.0;0.0} pp; 95% CI {low:+0.0;-0.0;0.0} to {high:+0.0;-0.0;0.0} pp; {sharedYears.Length} shared yrs)"
        };

        return new TravelPairwiseComparison(
            referenceCityId, referenceStart, candidateCityId, candidateStart,
            sharedYears.Length, refEligible, candEligible, refPct, candPct, diffPct, low, high,
            block, BootstrapSeed, BootstrapDraws, pairStatus, pairSummary);
    }

    private static int BlockLength(int[] years) =>
        years.Length >= 20 && years[^1] - years[0] + 1 == years.Length ? 2 : 1;

    private static IEnumerable<DateOnly> CandidateDates(DateOnly first, DateOnly last)
    {
        var start = new DateOnly(2000, first.Month, first.Day);
        var end = new DateOnly(2000, last.Month, last.Day);
        var firstDay = new DateOnly(2000, 1, 1);
        var distance = (end.DayNumber - start.DayNumber + 366) % 366;
        for (var offset = 0; offset <= distance; offset++)
            yield return firstDay.AddDays((start.DayOfYear - 1 + offset) % 366);
    }

    private static int[][] BuildDraws(int[] years)
    {
        if (years.Length < MinimumIntervalYears) return [];
        var block = BlockLength(years);
        var random = new Random(BootstrapSeed);
        var draws = new int[BootstrapDraws][];
        for (var sample = 0; sample < draws.Length; sample++)
        {
            var draw = new int[years.Length];
            for (var index = 0; index < draw.Length; index += block)
            {
                var origin = random.Next(years.Length);
                for (var offset = 0; offset < block && index + offset < draw.Length; offset++)
                    draw[index + offset] = (origin + offset) % years.Length;
            }
            draws[sample] = draw;
        }
        return draws;
    }

    private static (double? Low, double? High) Interval(bool[] outcomes, int[][] draws, CancellationToken token)
    {
        if (draws.Length == 0) return default;
        var shares = new double[draws.Length];
        for (var index = 0; index < shares.Length; index++)
        {
            if (index % 128 == 0) token.ThrowIfCancellationRequested();
            shares[index] = 100d * draws[index].Count(sample => outcomes[sample]) / outcomes.Length;
        }
        Array.Sort(shares);
        return (shares[24], shares[974]);
    }

    private sealed record TripSamples(int CityId, DateOnly Start, Dictionary<int, bool> Outcomes);

    private readonly record struct TripCounts(int Missing, int Comfort, int Rain, int Hot)
    {
        public TripCounts Add(bool missing, bool hit, bool rain, bool hot) =>
            new(Missing + (missing ? 1 : 0), Comfort + (hit ? 1 : 0), Rain + (rain ? 1 : 0), Hot + (hot ? 1 : 0));
    }
}

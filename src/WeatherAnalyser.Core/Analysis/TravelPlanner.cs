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

public sealed record TravelResult(YearRange StartYears, TravelSettings Settings, TravelCandidate[] Candidates);

public static class TravelPlanner
{
    public const int MinimumYears = 3;
    public const int MinimumIntervalYears = 8;
    public const int MinimumCoveragePercent = 80;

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
        return new(startYears, settings, results.ToArray());
    }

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
        var block = years.Length >= 20 && years[^1] - years[0] + 1 == years.Length ? 2 : 1;
        var random = new Random(23161);
        var draws = new int[1000][];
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

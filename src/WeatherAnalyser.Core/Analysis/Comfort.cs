namespace WeatherAnalyser.Core;

public enum ComfortVariable
{
    Temperature = 1, Rain = 2, Humidity = 3, DewPoint = 4, WindSpeed = 5, WindGust = 6,
    ApparentTemperature = 7, CloudCover = 8, SolarIrradiance = 9, Sunshine = 10
}

public enum ComfortWindowMode { AnyHour = 1, EveryHour = 2, Fraction = 3 }

public sealed record ComfortRule(ComfortVariable Variable, double? Minimum, double? Maximum)
{
    internal bool IsValid => Enum.IsDefined(Variable) && (Minimum.HasValue || Maximum.HasValue) &&
        (!Minimum.HasValue || double.IsFinite(Minimum.Value)) && (!Maximum.HasValue || double.IsFinite(Maximum.Value)) &&
        !(Minimum > Maximum);

    internal bool Matches(double value) => !(value < Minimum || value > Maximum);
}

// Rules within a clause must all match. Any clause can satisfy the level at a given timestamp.
public sealed record ComfortClause(ComfortRule[] Rules);
public sealed record ComfortLevel(Guid Id, string Name, ComfortClause[] Alternatives);
public sealed record ComfortProfile(Guid Id, string Name, LocalWindow Window, ComfortWindowMode Mode,
    int RequiredPercent, ComfortLevel[] Levels)
{
    public bool IsValid() => Id != Guid.Empty && !string.IsNullOrWhiteSpace(Name) && Name.Length <= 80 &&
        (Window.AllDay || Window.Start != Window.End) && Enum.IsDefined(Mode) && RequiredPercent is >= 1 and <= 100 &&
        Levels is { Length: >= 1 and <= 8 } &&
        Levels.All(level => level is not null && level.Id != Guid.Empty && !string.IsNullOrWhiteSpace(level.Name) &&
            level.Name.Length <= 40 && level.Alternatives is { Length: >= 1 and <= 8 } &&
            level.Alternatives.All(clause => clause?.Rules is { Length: >= 1 and <= 12 } &&
                clause.Rules.All(rule => rule is not null && rule.IsValid))) &&
        Levels.Select(level => level.Id).Distinct().Count() == Levels.Length &&
        Levels.Select(level => level.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() == Levels.Length;
}

// LevelNumber is one-based, in preference order. Zero means no match and null means unavailable.
public sealed record ComfortDay(DateOnly Date, int? LevelNumber, int ExpectedHours, int ValidHours);
public sealed record ComfortCity(int CityId, ComfortDay[] Days, DatasetIdentity? Dataset = null,
    string? SourceFingerprint = null, OptionalSourceFingerprint[]? OptionalSources = null);
public sealed record ComfortResult(ComfortProfile Profile, YearRange Range, ComfortCity[] Cities);

public static class Comfort
{
    private static readonly Dictionary<ComfortVariable, WeatherMetric> OptionalMetrics = new()
    {
        [ComfortVariable.Humidity] = WeatherMetric.Humidity, [ComfortVariable.DewPoint] = WeatherMetric.DewPoint,
        [ComfortVariable.WindSpeed] = WeatherMetric.WindSpeed, [ComfortVariable.WindGust] = WeatherMetric.WindGust,
        [ComfortVariable.ApparentTemperature] = WeatherMetric.ApparentTemperature, [ComfortVariable.CloudCover] = WeatherMetric.CloudCover,
        [ComfortVariable.SolarIrradiance] = WeatherMetric.SolarEnergy, [ComfortVariable.Sunshine] = WeatherMetric.Sunshine
    };

    private static readonly Dictionary<ComfortVariable, (WeatherGroup Group, int Column, WeatherField Field)> OptionalFields =
        Enum.GetValues<WeatherGroup>().SelectMany(group => OptionalWeather.Fields(group)
            .Select((field, index) => (Group: group, Column: index, Field: field)))
            .ToDictionary(item => OptionalMetrics.Single(pair => pair.Value == item.Field.Metric).Key);

    public static string Unit(ComfortVariable variable) =>
        OptionalFields.TryGetValue(variable, out var item) ? item.Field.SourceUnit : variable == ComfortVariable.Rain ? "mm" : "°C";

    public static WeatherGroup[] RequiredGroups(ComfortProfile profile) =>
        Rules(profile).Where(rule => OptionalFields.ContainsKey(rule.Variable))
            .Select(rule => OptionalFields[rule.Variable].Group).Distinct().ToArray();

    private static IEnumerable<ComfortRule> Rules(ComfortProfile profile) =>
        profile.Levels.SelectMany(level => level.Alternatives).SelectMany(clause => clause.Rules);

    public static ComfortCity Evaluate(CityHistory history, YearRange range, ComfortProfile profile,
        Func<WeatherGroup, int, OptionalChunk?> readOptional, CancellationToken token = default)
    {
        if (!profile.IsValid()) throw new ArgumentException("Invalid comfort profile.", nameof(profile));
        var firstDate = new DateOnly(range.First, 1, 1);
        var lastDate = new DateOnly(range.Last, 12, 31);
        var count = lastDate.DayNumber - firstDate.DayNumber + 1;
        var expected = new int[count];
        var valid = new int[count];
        var hits = new int[profile.Levels.Length, count];
        var variables = Rules(profile).Select(rule => rule.Variable).Distinct().ToArray();
        var indices = variables.Select((variable, index) => (variable, index)).ToDictionary(item => item.variable, item => item.index);
        var levels = profile.Levels.Select(level => level.Alternatives.Select(clause => clause.Rules
            .Select(rule => (Index: indices[rule.Variable], Rule: rule)).ToArray()).ToArray()).ToArray();
        var values = new double[variables.Length];
        var groups = RequiredGroups(profile);
        var identity = history.Chunks.GetValueOrDefault(range.Last)?.Dataset ?? history.Chunks.Values.FirstOrDefault()?.Dataset;
        var sourceChunks = new Dictionary<int, ArchiveChunk>();
        var optionalSources = new List<OptionalSourceFingerprint>();
        using var clock = new CityClock(history.City.TimeZone);
        for (var year = range.First - 1; year <= range.Last + 1; year++)
        {
            token.ThrowIfCancellationRequested();
            var chunk = history.Chunks.GetValueOrDefault(year);
            if (identity?.IsSupported != true || chunk?.Dataset != identity) chunk = null;
            if (chunk is not null) sourceChunks.Add(year, chunk);
            var optional = groups.ToDictionary(group => group, group =>
            {
                var data = readOptional(group, year);
                if (identity is null || data?.Group != group || !data.MatchesBase(identity)) return null;
                if (chunk is not null) optionalSources.Add(new(group, year, SourceFingerprint.ForOptionalChunk(data, token)));
                return data;
            });
            var (first, end) = HistoryLoader.RequestedUtcRange(range, year);
            for (var utc = first; utc < end; utc += 3600)
            {
                if (utc % 86400 == 0) token.ThrowIfCancellationRequested();
                if (profile.Window.AnalysisDate(clock.LocalTime(utc)) is not { } date) continue;
                var day = date.DayNumber - firstDate.DayNumber;
                if ((uint)day >= (uint)count) continue;
                expected[day]++;
                if (chunk is null || utc < chunk.StartUtc || utc >= chunk.EndUtc) continue;
                var hour = chunk.Hours[(utc - chunk.StartUtc) / 3600];
                var complete = true;
                for (var index = 0; index < variables.Length; index++)
                {
                    var value = Read(variables[index], hour, utc, optional);
                    if (!double.IsFinite(value)) { complete = false; break; }
                    values[index] = value;
                }
                if (!complete) continue;
                valid[day]++;
                for (var level = 0; level < levels.Length; level++)
                    if (levels[level].Any(clause => clause.All(item => item.Rule.Matches(values[item.Index]))))
                        hits[level, day]++;
            }
        }
        var days = new ComfortDay[count];
        for (var day = 0; day < count; day++)
        {
            int? best = null;
            if (expected[day] > 0 && valid[day] == expected[day])
            {
                best = 0;
                var required = profile.Mode switch
                {
                    ComfortWindowMode.AnyHour => 1,
                    ComfortWindowMode.EveryHour => expected[day],
                    _ => (expected[day] * profile.RequiredPercent + 99) / 100
                };
                for (var level = 0; level < levels.Length; level++)
                    if (hits[level, day] >= required) { best = level + 1; break; }
            }
            days[day] = new(firstDate.AddDays(day), best, expected[day], valid[day]);
        }
        return new(history.City.Id, days, identity?.IsSupported == true ? identity : null,
            sourceChunks.Count == 0 ? null : SourceFingerprint.ForHistory(history with { Chunks = sourceChunks },
                range, includeBoundaryYears: true, token),
            optionalSources.Count == 0 ? null : optionalSources.ToArray());
    }

    private static double Read(ComfortVariable variable, Hour hour, long utc, Dictionary<WeatherGroup, OptionalChunk?> optional)
    {
        if (variable == ComfortVariable.Temperature) return hour.Temperature;
        if (variable == ComfortVariable.Rain) return hour.Rain >= 0 ? hour.Rain : double.NaN;
        var (group, column, field) = OptionalFields[variable];
        var chunk = optional[group];
        if (chunk is null || utc < chunk.StartUtc || utc >= chunk.EndUtc) return double.NaN;
        var value = chunk.Columns[column][(utc - chunk.StartUtc) / 3600];
        return field.IsValid(value) ? value : double.NaN;
    }

    public static bool Qualifies(ComfortDay day, int level, bool cumulative) =>
        day.LevelNumber is int match && match > 0 && (cumulative ? match <= level : match == level);
}

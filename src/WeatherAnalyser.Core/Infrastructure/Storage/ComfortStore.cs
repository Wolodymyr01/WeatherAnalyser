using System.Text.Json;

namespace WeatherAnalyser.Core;

public sealed record ComfortSnapshot(City[] Cities, ComfortResult Result);

public static class ComfortStore
{
    private const int Version = 1;
    public const long MaxProfileBytes = 2L * 1024 * 1024;
    public const long MaxSnapshotBytes = 16L * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, MaxDepth = 64 };
    private sealed record FileContents(int Version, ComfortProfile Profile);
    private sealed record SnapshotFile(int Version, ComfortSnapshot Snapshot);

    public static void Save(string path, ComfortProfile profile)
    {
        if (!profile.IsValid()) throw new InvalidDataException("Invalid comfort profile.");
        WeatherCache.WriteAtomically(path, file => JsonSerializer.Serialize(file, new FileContents(Version, profile), Options));
    }

    public static ComfortProfile Read(string path)
    {
        using var file = File.OpenRead(path);
        using var bounded = new BoundedReadStream(file, MaxProfileBytes);
        try
        {
            var stored = JsonSerializer.Deserialize<FileContents>(bounded, Options);
            if (stored is { Version: Version, Profile: { } profile } && profile.IsValid()) return profile;
            throw new InvalidDataException("Unsupported or invalid comfort profile.");
        }
        catch (JsonException exception) { throw new InvalidDataException("Invalid comfort profile file.", exception); }
    }

    public static void SaveSnapshot(string path, ComfortSnapshot snapshot)
    {
        if (!ValidSnapshot(snapshot)) throw new InvalidDataException("Invalid comfort results.");
        WeatherCache.WriteAtomically(path, file => JsonSerializer.Serialize(file, new SnapshotFile(Version, snapshot)));
    }

    public static ComfortSnapshot ReadSnapshot(string path)
    {
        using var file = File.OpenRead(path);
        using var bounded = new BoundedReadStream(file, MaxSnapshotBytes);
        try
        {
            var value = JsonSerializer.Deserialize<SnapshotFile>(bounded, Options);
            if (value is { Version: Version, Snapshot: { } snapshot } && ValidSnapshot(snapshot)) return snapshot;
            throw new InvalidDataException("Unsupported or invalid comfort results.");
        }
        catch (JsonException exception) { throw new InvalidDataException("Invalid comfort results file.", exception); }
    }

    private static bool ValidSnapshot(ComfortSnapshot snapshot) =>
        snapshot.Cities is { Length: >= 1 and <= 4 } && snapshot.Cities.All(city => city is not null &&
            !string.IsNullOrWhiteSpace(city.Name) && !string.IsNullOrWhiteSpace(city.TimeZone)) &&
        snapshot.Cities.Select(city => city.Id).Distinct().Count() == snapshot.Cities.Length &&
        snapshot.Result is not null && snapshot.Result.Cities?.Length == snapshot.Cities.Length &&
        ValidResult(snapshot.Result, snapshot.Cities.Select(city => city.Id).ToHashSet());

    internal static bool ValidResult(ComfortResult result, IReadOnlySet<int> cityIds)
    {
        if (result.Profile is null || !result.Profile.IsValid() || result.Range.First < HistoryLoader.FirstSupportedYear ||
            result.Range.Last > HistoryLoader.LastCacheableYear || result.Range.Last < result.Range.First ||
            result.Cities is not { Length: >= 1 and <= 4 }) return false;
        var first = new DateOnly(result.Range.First, 1, 1);
        var count = new DateOnly(result.Range.Last + 1, 1, 1).DayNumber - first.DayNumber;
        return result.Cities.All(city => city is not null && cityIds.Contains(city.CityId) &&
            city.Dataset is not { IsSupported: false } &&
            city.Days is not null && city.Days.Length == count &&
            city.Days.Select((day, index) => day is not null && day.Date == first.AddDays(index) &&
                day.ValidHours >= 0 && day.ExpectedHours >= day.ValidHours &&
                (day.LevelNumber.HasValue ? day.ExpectedHours > 0 && day.ValidHours == day.ExpectedHours &&
                    day.LevelNumber.Value >= 0 && day.LevelNumber.Value <= result.Profile.Levels.Length :
                    day.ExpectedHours == 0 || day.ValidHours < day.ExpectedHours)).All(valid => valid)) &&
            result.Cities.Select(city => city.CityId).Distinct().Count() == result.Cities.Length;
    }
}

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WeatherAnalyser.Core;

public sealed class AnalyticalCache(string root)
{
    public const int RankingAlgorithmVersion = 1;
    private const int MaxEntriesPerCity = 16;

    private readonly string cacheRoot = Path.Combine(root, "analytics-v1");
    private readonly object writes = new();

    public bool TryRead(RankingAggregateKey key, out CityRankingAggregate? aggregate)
    {
        aggregate = null;
        var path = EntryPath(key.CityId, key.Range, key.Window);
        try
        {
            if (!File.Exists(path)) return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var candidate = JsonSerializer.Deserialize<CityRankingAggregate>(stream);
            if (candidate is null || !candidate.IsValidFor(key)) return false;
            aggregate = candidate;
            return true;
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public void Store(CityRankingAggregate aggregate)
    {
        if (!aggregate.IsValidFor(aggregate.Key))
            throw new InvalidDataException("Cannot store an invalid ranking aggregate.");
        lock (writes)
        {
            var directory = CityDirectory(aggregate.Key.CityId);
            Directory.CreateDirectory(directory);
            var path = EntryPath(aggregate.Key.CityId, aggregate.Key.Range, aggregate.Key.Window);
            WeatherCache.WriteAtomically(path, stream => JsonSerializer.Serialize(stream, aggregate));
            TrimCity(directory);
        }
    }

    public void Prune(IReadOnlySet<int> activeCityIds)
    {
        lock (writes)
        {
            if (!Directory.Exists(cacheRoot)) return;
            foreach (var dir in new DirectoryInfo(cacheRoot).EnumerateDirectories())
            {
                if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (!int.TryParse(dir.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ||
                    !activeCityIds.Contains(id))
                {
                    try { dir.Delete(recursive: true); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }

    public long DiskBytes()
    {
        if (!Directory.Exists(cacheRoot)) return 0;
        long total = 0;
        foreach (var file in new DirectoryInfo(cacheRoot).EnumerateFiles("*.json", SearchOption.AllDirectories))
            total += file.Length;
        return total;
    }

    private void TrimCity(string directory)
    {
        var files = new DirectoryInfo(directory).EnumerateFiles("ranking-*.json")
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ThenBy(file => file.Name, StringComparer.Ordinal)
            .Skip(MaxEntriesPerCity)
            .ToArray();
        foreach (var file in files)
        {
            try { file.Delete(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private string CityDirectory(int cityId) =>
        Path.Combine(cacheRoot, cityId.ToString(CultureInfo.InvariantCulture));

    private string EntryPath(int cityId, YearRange range, LocalWindow window)
    {
        var discriminator = FormattableString.Invariant(
            $"v{RankingAlgorithmVersion}|{range.First}-{range.Last}|{window.AllDay}|{window.Start.Ticks}|{window.End.Ticks}");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(discriminator)))[..16];
        return Path.Combine(CityDirectory(cityId), $"ranking-{hash}.json");
    }
}

using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace WeatherAnalyser.Core;

public sealed record CachedCity(City City, DateTime LastUsedUtc, DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc, long Bytes);

public sealed class WeatherCache(string root)
{
    private const int Format = 1;
    private readonly string cacheRoot = Path.Combine(root, "era5-v1");
    private readonly string settingsPath = Path.Combine(root, "settings.json");

    public int ReadLimit()
    {
        try { return Math.Clamp(JsonSerializer.Deserialize<int>(File.ReadAllText(settingsPath)), 1, 100); }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            return 100;
        }
    }

    public void SetLimit(int limit)
    {
        if (limit is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(limit));
        Directory.CreateDirectory(root);
        WriteAtomically(settingsPath, stream => JsonSerializer.Serialize(stream, limit));
        Trim(limit);
    }

    public IReadOnlyList<CachedCity> List()
    {
        if (!Directory.Exists(cacheRoot)) return [];
        return Directory.EnumerateDirectories(cacheRoot)
            .Select(ReadCity)
            .OfType<CachedCity>()
            .OrderByDescending(item => item.LastUsedUtc)
            .ThenBy(item => item.City.Id)
            .ToArray();
    }

    private static CachedCity? ReadCity(string path)
    {
        var metadata = Path.Combine(path, "city.json");
        try
        {
            var city = JsonSerializer.Deserialize<City>(File.ReadAllText(metadata));
            if (city is null || Path.GetFileName(path) != city.Id.ToString(CultureInfo.InvariantCulture)) return null;
            var files = new DirectoryInfo(path).EnumerateFiles("*.hours.gz").ToArray();
            if (files.Length == 0) return null;
            long? earliest = null, latest = null;
            foreach (var file in files)
            {
                try
                {
                    using var reader = OpenReader(file.FullName);
                    var (start, count) = ReadHeader(reader);
                    earliest = Math.Min(earliest ?? start, start);
                    var end = start + (count - 1) * 3600L;
                    latest = Math.Max(latest ?? end, end);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException)
                {
                    // A damaged chunk is replaced on the next successful download.
                }
            }
            return new CachedCity(city, File.GetLastWriteTimeUtc(metadata),
                earliest is long first ? DateTimeOffset.FromUnixTimeSeconds(first) : null,
                latest is long last ? DateTimeOffset.FromUnixTimeSeconds(last) : null,
                files.Sum(file => file.Length));
        }
        catch (Exception exception) when (exception is IOException or JsonException)
        {
            return null;
        }
    }

    public ArchiveChunk? Read(City city, int year)
    {
        try
        {
            using var reader = OpenReader(ChunkPath(city.Id, year));
            var (start, count) = ReadHeader(reader);
            if (start < CityHistory.UtcJanuary(year) || start % 86400 != 0 ||
                start + count * 3600L > CityHistory.UtcJanuary(year + 1) || count % 24 != 0)
                return null;
            var latitude = reader.ReadDouble();
            var longitude = reader.ReadDouble();
            var elevation = reader.ReadDouble();
            var hours = new Hour[count];
            for (var index = 0; index < hours.Length; index++)
                hours[index] = new Hour(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSingle(), reader.ReadInt16());
            if (reader.BaseStream.ReadByte() != -1) return null;
            return new ArchiveChunk(start, hours, latitude, longitude, elevation);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            return null;
        }
    }

    public void Touch(int cityId)
    {
        var metadata = Path.Combine(CityDirectory(cityId), "city.json");
        if (File.Exists(metadata)) File.SetLastWriteTimeUtc(metadata, DateTime.UtcNow);
    }

    public void Store(City city, int year, ArchiveChunk chunk, int limit)
    {
        var directory = CityDirectory(city.Id);
        var metadata = Path.Combine(directory, "city.json");
        Directory.CreateDirectory(directory);
        if (!File.Exists(metadata))
            WriteAtomically(metadata, stream => JsonSerializer.Serialize(stream, city));
        WriteAtomically(ChunkPath(city.Id, year), stream =>
        {
            using var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true);
            using var writer = new BinaryWriter(gzip);
            writer.Write(Format);
            writer.Write(chunk.StartUtc);
            writer.Write(chunk.Hours.Length);
            writer.Write(chunk.Latitude);
            writer.Write(chunk.Longitude);
            writer.Write(chunk.Elevation);
            foreach (var hour in chunk.Hours)
            {
                writer.Write(hour.Temperature);
                writer.Write(hour.Precipitation);
                writer.Write(hour.Rain);
                writer.Write(hour.Snow);
                writer.Write(hour.Code);
            }
        });
        Touch(city.Id);
        Trim(limit, city.Id);
    }

    private void Trim(int limit, int? keep = null)
    {
        if (!Directory.Exists(cacheRoot)) return;
        var directories = Directory.EnumerateDirectories(cacheRoot)
            .Where(path => int.TryParse(Path.GetFileName(path), out _))
            .Where(path => !File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            .Where(path => Directory.EnumerateFiles(path, "*.hours.gz").Any())
            .OrderByDescending(path => Path.GetFileName(path) == keep?.ToString(CultureInfo.InvariantCulture))
            .ThenByDescending(path => File.GetLastWriteTimeUtc(Path.Combine(path, "city.json")))
            .ThenBy(path => path, StringComparer.Ordinal).ToArray();
        foreach (var path in directories.Skip(limit))
        {
            foreach (var file in Directory.EnumerateFiles(path, "*.hours.gz"))
                File.Delete(file);
            File.Delete(Path.Combine(path, "city.json"));
            if (!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
        }
    }

    private string CityDirectory(int id) => Path.Combine(cacheRoot, id.ToString(CultureInfo.InvariantCulture));
    private string ChunkPath(int id, int year) => Path.Combine(CityDirectory(id), $"{year}.hours.gz");

    private static BinaryReader OpenReader(string path) =>
        new(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));

    private static (long Start, int Count) ReadHeader(BinaryReader reader)
    {
        if (reader.ReadInt32() != Format) throw new InvalidDataException("Unknown weather cache format.");
        var start = reader.ReadInt64();
        var count = reader.ReadInt32();
        if (count is <= 0 or > 8784 || start < CityHistory.UtcJanuary(1939) || start >= CityHistory.UtcJanuary(2200))
            throw new InvalidDataException("Invalid weather cache header.");
        return (start, count);
    }

    internal static void WriteAtomically(string path, Action<FileStream> write)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}

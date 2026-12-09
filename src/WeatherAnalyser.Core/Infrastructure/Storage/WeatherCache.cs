using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WeatherAnalyser.Core;

public sealed record CachedCity(City City, DateTime LastUsedUtc, DateTimeOffset? FromUtc,
    DateTimeOffset? ToUtc, long Bytes);

public sealed partial class WeatherCache(string root, Action<int, int, Exception>? reportCorruption = null,
    ArchiveProviderId provider = ArchiveProviderId.OpenMeteoEra5)
{
    private const int Format = 2;
    private readonly string cacheRoot = Path.Combine(root,
        provider == ArchiveProviderId.OpenMeteoEra5Land ? "era5-land-v1" : "era5-v2");
    private readonly string legacyRoot = provider == ArchiveProviderId.OpenMeteoEra5
        ? Path.Combine(root, "era5-v1") : string.Empty;
    private readonly string expectedModel = provider == ArchiveProviderId.OpenMeteoEra5Land ? "ERA5-Land" : "ERA5";
    private readonly string settingsPath = Path.Combine(root, "settings.json");
    private readonly object writes = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(int, int, bool), byte> reported = new();

    public ArchiveProviderId Provider => provider;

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
        lock (writes)
        {
            Directory.CreateDirectory(root);
            Trim(limit);
            WriteAtomically(settingsPath, stream => JsonSerializer.Serialize(stream, limit));
        }
    }

    public IReadOnlyList<CachedCity> List()
    {
        lock (writes)
        {
            return Entries().Select(entry => entry.City).OrderByDescending(city => city.LastUsedUtc)
                .ThenBy(city => city.City.Id).ToArray();
        }
    }

    private IEnumerable<CacheEntry> Entries(bool inspectChunks = true)
    {
        var ids = CityIds(cacheRoot).Concat(CityIds(legacyRoot)).Distinct();
        foreach (var id in ids)
        {
            var current = CityDirectory(cacheRoot, id);
            var legacy = CityDirectory(legacyRoot, id);
            var includeLegacy = !File.Exists(RetiredPath(id));
            var currentCity = ReadCity(current, id);
            var city = currentCity ?? (includeLegacy ? ReadCity(legacy, id) : null);
            if (city is null) continue;
            var files = ChunkFiles(current).Concat(includeLegacy ? ChunkFiles(legacy) : []).ToArray();
            if (files.Length == 0) continue;
            long? earliest = null, latest = null;
            foreach (var file in inspectChunks ? files : [])
            {
                if (!int.TryParse(file.Name.Split('.')[0], out var year)) continue;
                var isLegacy = file.DirectoryName == legacy;
                try
                {
                    using var reader = OpenReader(file.FullName);
                    var header = ReadHeader(reader, year, isLegacy);
                    earliest = Math.Min(earliest ?? header.Start, header.Start);
                    var last = header.Start + (header.Count - 1) * 3600L;
                    latest = Math.Max(latest ?? last, last);
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException or FormatException)
                {
                    ReportCorruption(id, year, isLegacy, exception);
                }
            }

            var lastUsed = Path.Combine(current, "last-used");
            var timestamp = File.Exists(lastUsed) ? File.GetLastWriteTimeUtc(lastUsed) :
                File.GetLastWriteTimeUtc(Path.Combine(currentCity is null ? legacy : current, "city.json"));
            yield return new CacheEntry(new CachedCity(city, timestamp,
                earliest is long first ? DateTimeOffset.FromUnixTimeSeconds(first) : null,
                latest is long lastHour ? DateTimeOffset.FromUnixTimeSeconds(lastHour) : null,
                inspectChunks ? files.Concat(OptionalFiles(current)).Sum(file => file.Length) : 0), id);
        }
    }

    private static IEnumerable<int> CityIds(string directory)
    {
        if (!Directory.Exists(directory)) yield break;
        foreach (var path in new DirectoryInfo(directory).EnumerateDirectories())
            if (!path.Attributes.HasFlag(FileAttributes.ReparsePoint) &&
                int.TryParse(path.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                yield return id;
    }

    private static IEnumerable<FileInfo> ChunkFiles(string directory) =>
        Directory.Exists(directory) ? new DirectoryInfo(directory).EnumerateFiles("*.hours.gz") : [];

    private static City? ReadCity(string directory, int id)
    {
        try
        {
            var city = JsonSerializer.Deserialize<City>(File.ReadAllText(Path.Combine(directory, "city.json")));
            return city?.Id == id ? city : null;
        }
        catch (Exception exception) when (exception is IOException or JsonException) { return null; }
    }

    public string Root => root;

    public bool TryInspectCompleteRange(City city, YearRange range, out DatasetIdentity? dataset, out string? fingerprint)
    {
        dataset = null;
        fingerprint = null;
        var firstSupportedYear = ArchiveProviderSpec.For(provider).FirstSupportedAnalysisYear;
        if (range.First < firstSupportedYear || range.Last > HistoryLoader.LastCacheableYear || range.Last < range.First)
            return false;

        var builder = new StringBuilder(512);
        DatasetIdentity? common = null;
        for (var year = range.First - 1; year <= range.Last + 1; year++)
        {
            if (!TryReadChunkHeader(city.Id, year, out var start, out var count, out var identity,
                out var legacy, out var contentHash))
                return false;

            var end = start + count * 3600L;
            if (year == range.First - 1)
            {
                var janFirst = CityHistory.UtcJanuary(range.First);
                if (start > janFirst - 2 * 86400 || end != janFirst) return false;
            }
            else if (year == range.Last + 1)
            {
                var janAfter = CityHistory.UtcJanuary(range.Last + 1);
                if (start != janAfter || end < janAfter + 2 * 86400) return false;
            }
            else
            {
                if (start != CityHistory.UtcJanuary(year) || end != CityHistory.UtcJanuary(year + 1)) return false;
            }

            if (!identity.IsSupported) return false;
            if (common is null) common = identity;
            else if (common != identity) return false;

            builder.Append(year).Append(':').Append(legacy ? '1' : '2').Append(':')
                .Append(start).Append(':').Append(count).Append(':')
                .Append(contentHash).Append(';');
        }

        if (common is null) return false;
        dataset = common;
        fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
        return true;
    }

    private bool TryReadChunkHeader(int id, int year, out long start, out int count, out DatasetIdentity dataset,
        out bool legacy, out string contentHash)
    {
        if (TryReadChunkHeaderFrom(id, year, legacy: false, out start, out count, out dataset, out contentHash))
        {
            legacy = false;
            return true;
        }
        if (!File.Exists(RetiredPath(id)) && ReadCity(CityDirectory(legacyRoot, id), id) is not null &&
            TryReadChunkHeaderFrom(id, year, legacy: true, out start, out count, out dataset, out contentHash))
        {
            legacy = true;
            return true;
        }
        legacy = false;
        return false;
    }

    private bool TryReadChunkHeaderFrom(int id, int year, bool legacy, out long start, out int count,
        out DatasetIdentity dataset, out string contentHash)
    {
        start = 0;
        count = 0;
        dataset = default!;
        contentHash = string.Empty;
        var path = ChunkPath(legacy ? legacyRoot : cacheRoot, id, year);
        try
        {
            if (!File.Exists(path)) return false;
            using var file = OpenFile(path);
            var digest = SHA256.HashData(file);
            contentHash = Convert.ToHexString(digest);
            file.Position = 0;
            using var reader = new BinaryReader(new GZipStream(file, CompressionMode.Decompress, leaveOpen: true));
            (start, count, dataset) = ReadHeader(reader, year, legacy);
            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return false; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or FormatException)
        {
            ReportCorruption(id, year, legacy, exception);
            return false;
        }
    }

    public ArchiveChunk? Read(City city, int year) =>
        ReadChunk(city.Id, year, legacy: false) ??
        ReadLegacy(city.Id, year);

    private ArchiveChunk? ReadLegacy(int id, int year)
    {
        if (File.Exists(RetiredPath(id)) || !File.Exists(ChunkPath(legacyRoot, id, year)) ||
            ReadCity(CityDirectory(legacyRoot, id), id) is null) return null;
        return ReadChunk(id, year, legacy: true);
    }

    private ArchiveChunk? ReadChunk(int id, int year, bool legacy)
    {
        try
        {
            using var file = OpenFile(ChunkPath(legacy ? legacyRoot : cacheRoot, id, year));
            using var reader = new BinaryReader(new GZipStream(file, CompressionMode.Decompress, leaveOpen: true));
            var (start, count, dataset) = ReadHeader(reader, year, legacy);
            var hours = new Hour[count];
            for (var index = 0; index < hours.Length; index++)
                hours[index] = new Hour(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSingle(), reader.ReadInt16());
            if (reader.BaseStream.ReadByte() != -1) throw new InvalidDataException("Unexpected cache payload length.");
            ValidateTrailer(file, count, legacy, dataset.Model);
            return new ArchiveChunk(start, hours, dataset.Latitude, dataset.Longitude, dataset.Elevation, dataset);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception exception) when (exception is IOException or InvalidDataException or FormatException)
        {
            ReportCorruption(id, year, legacy, exception);
            return null;
        }
    }

    private void ReportCorruption(int id, int year, bool legacy, Exception exception)
    {
        if (reportCorruption is not null && reported.TryAdd((id, year, legacy), 0))
            reportCorruption(id, year, exception);
    }

    public void Touch(int cityId)
    {
        lock (writes)
        {
            var directory = CityDirectory(cacheRoot, cityId);
            if (!Directory.Exists(directory) &&
                (File.Exists(RetiredPath(cityId)) || ReadCity(CityDirectory(legacyRoot, cityId), cityId) is null))
                return;
            Directory.CreateDirectory(directory);
            WriteAtomically(Path.Combine(directory, "last-used"), _ => { });
        }
    }

    public void Store(City city, int year, ArchiveChunk chunk, int limit)
    {
        var identity = chunk.Dataset;
        if (identity.ProviderId != provider)
            throw new InvalidDataException($"Cannot store {identity.Model} chunk in {expectedModel} cache.");
        ValidateHeader(year, chunk.StartUtc, chunk.Hours.Length, identity);
        if ((chunk.Latitude, chunk.Longitude, chunk.Elevation) != (identity.Latitude, identity.Longitude, identity.Elevation))
            throw new InvalidDataException("The chunk coordinates do not match its dataset identity.");

        lock (writes)
        {
            var directory = CityDirectory(cacheRoot, city.Id);
            var metadata = Path.Combine(directory, "city.json");
            Directory.CreateDirectory(directory);
            if (ReadCity(directory, city.Id) is null)
                WriteAtomically(metadata, stream => JsonSerializer.Serialize(stream, city));
            WriteAtomically(ChunkPath(cacheRoot, city.Id, year), stream =>
            {
                using var gzip = new GZipStream(stream, CompressionLevel.Fastest, leaveOpen: true);
                using var writer = new BinaryWriter(gzip);
                writer.Write(Format);
                writer.Write(chunk.StartUtc);
                writer.Write(chunk.Hours.Length);
                writer.Write(identity.Latitude);
                writer.Write(identity.Longitude);
                writer.Write(identity.Elevation);
                writer.Write(identity.Provider);
                writer.Write(identity.Model);
                writer.Write(identity.ResolutionDegrees);
                writer.Write(identity.VariablesAndUnits);
                writer.Write(identity.Schema);
                foreach (var hour in chunk.Hours)
                {
                    writer.Write(hour.Temperature);
                    writer.Write(hour.Precipitation);
                    writer.Write(hour.Rain);
                    writer.Write(hour.Snow);
                    writer.Write(hour.Code);
                }
            });
            reported.TryRemove((city.Id, year, false), out _);
            Touch(city.Id);
            Trim(limit, city.Id);
        }
    }

    private void Trim(int limit, int? keep = null)
    {
        foreach (var entry in Entries(inspectChunks: false).OrderByDescending(entry => entry.Id == keep)
            .ThenByDescending(entry => entry.City.LastUsedUtc).ThenBy(entry => entry.Id).Skip(limit).ToArray())
        {
            var path = CityDirectory(cacheRoot, entry.Id);
            if (Directory.Exists(CityDirectory(legacyRoot, entry.Id)))
            {
                Directory.CreateDirectory(cacheRoot);
                WriteAtomically(RetiredPath(entry.Id), _ => { });
            }
            if (!Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var file in ChunkFiles(path)) file.Delete();
            foreach (var file in OptionalFiles(path)) file.Delete();
            File.Delete(Path.Combine(path, "city.json"));
            File.Delete(Path.Combine(path, "last-used"));
            if (!Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path);
        }
    }

    private string RetiredPath(int id) => Path.Combine(cacheRoot, FormattableString.Invariant($"{id}.legacy-retired"));
    private static string CityDirectory(string directory, int id) => Path.Combine(directory, id.ToString(CultureInfo.InvariantCulture));
    private static string ChunkPath(string directory, int id, int year) =>
        Path.Combine(CityDirectory(directory, id), FormattableString.Invariant($"{year}.hours.gz"));

    private static BinaryReader OpenReader(string path) => new(new GZipStream(OpenFile(path), CompressionMode.Decompress));

    private static FileStream OpenFile(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private static void ValidateTrailer(Stream file, int count, bool legacy, string modelName)
    {
        if (file.Length < 18) throw new InvalidDataException("Incomplete compressed cache file.");
        file.Seek(-4, SeekOrigin.End);
        Span<byte> size = stackalloc byte[4];
        file.ReadExactly(size);
        var headerBytes = 40;
        if (!legacy)
            headerBytes += sizeof(double) + sizeof(int) + 3 + "Open-Meteo"u8.Length + Encoding.UTF8.GetByteCount(modelName) +
                System.Text.Encoding.UTF8.GetByteCount(DatasetIdentity.Era5Variables);
        if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(size) != headerBytes + count * 18)
            throw new InvalidDataException("Incomplete or unexpected compressed cache payload.");
    }

    private (long Start, int Count, DatasetIdentity Dataset) ReadHeader(BinaryReader reader, int year, bool legacy)
    {
        if (reader.ReadInt32() != (legacy ? 1 : Format)) throw new InvalidDataException("Unknown weather cache format.");
        var start = reader.ReadInt64();
        var count = reader.ReadInt32();
        var latitude = reader.ReadDouble();
        var longitude = reader.ReadDouble();
        var elevation = reader.ReadDouble();
        var dataset = legacy ? DatasetIdentity.OpenMeteoEra5(latitude, longitude, elevation) :
            new DatasetIdentity(ReadField(reader, "Open-Meteo"), ReadField(reader, expectedModel), latitude, longitude, elevation,
                reader.ReadDouble(), ReadField(reader, DatasetIdentity.Era5Variables), reader.ReadInt32());
        ValidateHeader(year, start, count, dataset);
        return (start, count, dataset);
    }

    private static string ReadField(BinaryReader reader, string expected)
    {
        var length = reader.Read7BitEncodedInt();
        var bytes = System.Text.Encoding.UTF8.GetBytes(expected);
        if (length != bytes.Length || !reader.ReadBytes(length).AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException("Unsupported archive identity.");
        return expected;
    }

    private static void ValidateHeader(int year, long start, int count, DatasetIdentity dataset)
    {
        if (year is < 1939 or > 2199 || count is <= 0 or > 8784 || count % 24 != 0 ||
            start < CityHistory.UtcJanuary(year) || start % 86400 != 0 ||
            start > CityHistory.UtcJanuary(year + 1) - count * 3600L || !dataset.IsSupported)
            throw new InvalidDataException("Invalid weather cache header or identity.");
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

    private sealed record CacheEntry(CachedCity City, int Id);
}

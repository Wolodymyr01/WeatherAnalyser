using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace WeatherAnalyser.Core;

public sealed record City(int Id, string Name, string? Region, string Country, string CountryCode,
    double Latitude, double Longitude, string TimeZone)
{
    public string Location => string.IsNullOrWhiteSpace(Region) || Region == Name
        ? $"{Name}, {Country}"
        : $"{Name}, {Region}, {Country}";

    public string Display => $"{Location}  ·  {TimeZone}";

    [JsonIgnore] public string LocalizedName => CityLocalizer.LocalizeName(this);
    [JsonIgnore] public string LocalizedCountry => CityLocalizer.LocalizeCountry(CountryCode, Country);
    [JsonIgnore] public string LocalizedLocation => CityLocalizer.LocalizeLocation(this);
    [JsonIgnore] public string LocalizedDisplay => CityLocalizer.LocalizeDisplay(this);
}

public readonly record struct Hour(float Temperature, float Precipitation, float Rain, float Snow, short Code);

public sealed record ArchiveChunk(long StartUtc, Hour[] Hours, double Latitude, double Longitude, double Elevation, DatasetIdentity? Identity = null)
{
    public DatasetIdentity Dataset => Identity ?? DatasetIdentity.OpenMeteoEra5(Latitude, Longitude, Elevation);
    public long EndUtc => StartUtc + Hours.Length * 3600L;
}

public readonly record struct YearRange(int First, int Last)
{
    public int Count => Last - First + 1;
    public override string ToString() => First == Last ? $"{First} (1 year)" : $"{First}–{Last} ({Count} years)";
}

public readonly record struct LocalWindow(TimeOnly Start, TimeOnly End, bool AllDay = false)
{
    public bool CrossesMidnight => !AllDay && End < Start;

    public DateOnly? AnalysisDate(DateTime local)
    {
        var date = DateOnly.FromDateTime(local);
        if (AllDay) return date;
        var time = TimeOnly.FromDateTime(local);
        if (CrossesMidnight)
        {
            if (time >= Start) return date;
            return time < End ? date.AddDays(-1) : null;
        }
        return time >= Start && time < End ? date : null;
    }

    public override string ToString() => AllDay ? "All local hours"
        : $"{Start:HH\\:mm}–{End:HH\\:mm} local" + (CrossesMidnight ? " (overnight)" : "");
}

public enum TemperatureMeasure { Minimum, Mean, Maximum }
public enum PrecipitationMeasure { Rain, Snowfall, Total }
public enum WeatherType { Clear, PartlyCloudy, Overcast, Fog, Rain, FreezingPrecipitation, Snow, Thunderstorm, Other }

public sealed record CityHistory(City City, IReadOnlyDictionary<int, ArchiveChunk> Chunks)
{
    public bool CoversYear(int year)
    {
        var start = UtcJanuary(year);
        var end = UtcJanuary(year + 1);
        if (!Chunks.TryGetValue(year - 1, out var previous) || previous.StartUtc > start - 2 * 86400 || previous.EndUtc != start)
            return false;
        if (!Chunks.TryGetValue(year, out var current) || current.StartUtc != start || current.EndUtc != end) return false;
        return Chunks.TryGetValue(year + 1, out var next) && next.StartUtc == end && next.EndUtc >= end + 2 * 86400 &&
            current.Dataset.IsSupported && previous.Dataset == current.Dataset && current.Dataset == next.Dataset;
    }

    public static long UtcJanuary(int year) => new DateTimeOffset(year, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
}

/// <summary>
/// Deterministic, filesystem-independent SHA-256 content fingerprints over canonical archive chunk payloads.
/// </summary>
public static class SourceFingerprint
{
    private const int CanonicalNaNBits = 0x7FC00000;

    public static string ForChunk(ArchiveChunk chunk)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendDataset(hash, chunk.Dataset);
        AppendInt64(hash, chunk.StartUtc);
        AppendInt32(hash, chunk.Hours.Length);

        Span<byte> row = stackalloc byte[18];
        foreach (var h in chunk.Hours)
        {
            BinaryPrimitives.WriteInt32LittleEndian(row[0..4], CanonicalFloatBits(h.Temperature));
            BinaryPrimitives.WriteInt32LittleEndian(row[4..8], CanonicalFloatBits(h.Precipitation));
            BinaryPrimitives.WriteInt32LittleEndian(row[8..12], CanonicalFloatBits(h.Rain));
            BinaryPrimitives.WriteInt32LittleEndian(row[12..16], CanonicalFloatBits(h.Snow));
            BinaryPrimitives.WriteInt16LittleEndian(row[16..18], h.Code);
            hash.AppendData(row);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static string ForOptionalChunk(OptionalChunk chunk, CancellationToken token = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendDataset(hash, chunk.Dataset);
        AppendInt32(hash, (int)chunk.Group);
        AppendInt64(hash, chunk.StartUtc);
        AppendInt32(hash, chunk.Columns.Length);
        Span<byte> buffer = stackalloc byte[4096];
        foreach (var column in chunk.Columns)
        {
            AppendInt32(hash, column.Length);
            for (var start = 0; start < column.Length; start += buffer.Length / sizeof(float))
            {
                token.ThrowIfCancellationRequested();
                var count = Math.Min(buffer.Length / sizeof(float), column.Length - start);
                for (var i = 0; i < count; i++)
                    BinaryPrimitives.WriteInt32LittleEndian(buffer[(i * sizeof(float))..], CanonicalFloatBits(column[start + i]));
                hash.AppendData(buffer[..(count * sizeof(float))]);
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendDataset(IncrementalHash hash, DatasetIdentity ds)
    {
        AppendString(hash, ds.Provider);
        AppendString(hash, ds.Model);
        AppendDouble(hash, ds.ResolutionDegrees);
        AppendDouble(hash, ds.Latitude);
        AppendDouble(hash, ds.Longitude);
        AppendDouble(hash, ds.Elevation);
        AppendString(hash, ds.VariablesAndUnits);
        AppendInt32(hash, ds.Schema);
    }

    public static string ForHistory(CityHistory history, YearRange range, bool includeBoundaryYears = false,
        CancellationToken token = default)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendInt32(hash, history.City.Id);
        AppendString(hash, history.City.TimeZone);
        var first = includeBoundaryYears ? range.First - 1 : range.First;
        var last = includeBoundaryYears ? range.Last + 1 : range.Last;
        for (var year = first; year <= last; year++)
        {
            token.ThrowIfCancellationRequested();
            if (!history.Chunks.TryGetValue(year, out var chunk)) continue;
            AppendInt32(hash, year);
            AppendString(hash, ForChunk(chunk));
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static int CanonicalFloatBits(float value) =>
        float.IsNaN(value) ? CanonicalNaNBits : BitConverter.SingleToInt32Bits(value);

    private static void AppendInt32(IncrementalHash hash, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, value);
        hash.AppendData(buf);
    }

    private static void AppendInt64(IncrementalHash hash, long value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buf, value);
        hash.AppendData(buf);
    }

    private static void AppendDouble(IncrementalHash hash, double value)
    {
        Span<byte> buf = stackalloc byte[8];
        var bits = double.IsNaN(value) ? 0x7FF8000000000000L : BitConverter.DoubleToInt64Bits(value);
        BinaryPrimitives.WriteInt64LittleEndian(buf, bits);
        hash.AppendData(buf);
    }

    private static void AppendString(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        AppendInt32(hash, bytes.Length);
        hash.AppendData(bytes);
    }
}

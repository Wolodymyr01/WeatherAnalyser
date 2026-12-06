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

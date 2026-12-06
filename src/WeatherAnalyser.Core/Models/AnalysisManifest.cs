using System.Text.Json;

namespace WeatherAnalyser.Core;

public sealed record AlgorithmVersions(
    int Climate = 1,
    int Trends = 1,
    int Probability = 1,
    int Optional = 1,
    int Comfort = 1,
    int Extremes = 1,
    int Ranking = AnalyticalCache.RankingAlgorithmVersion)
{
    public static AlgorithmVersions Current { get; } = new();

    public bool IsValid() =>
        Climate >= 1 && Trends >= 1 && Probability >= 1 && Optional >= 1 &&
        Comfort >= 1 && Extremes >= 1 && Ranking >= 1;
}

public sealed record CityManifestEntry(
    int CityId,
    string Location,
    string CountryCode,
    double Latitude,
    double Longitude,
    string TimeZone,
    DatasetIdentity? Dataset,
    int ValidTemperatureDays,
    int ExpectedTemperatureDays,
    int ValidRainMonths,
    int ValidSnowMonths,
    int ValidWeatherHours)
{
    public bool IsValid() =>
        CityId > 0 &&
        !string.IsNullOrWhiteSpace(Location) &&
        !string.IsNullOrWhiteSpace(TimeZone) &&
        double.IsFinite(Latitude) && Latitude is >= -90 and <= 90 &&
        double.IsFinite(Longitude) && Longitude is >= -180 and <= 180 &&
        (Dataset is null || Dataset.IsSupported) &&
        ValidTemperatureDays >= 0 && ExpectedTemperatureDays >= ValidTemperatureDays &&
        ValidRainMonths >= 0 && ValidSnowMonths >= 0 && ValidWeatherHours >= 0;
}

public sealed record AnalysisManifest(
    int SchemaVersion,
    string AppVersion,
    DateTimeOffset CreatedUtc,
    AlgorithmVersions Algorithms,
    YearRange RequestedRange,
    YearRange AvailableRange,
    LocalWindow Window,
    bool CustomPeriod,
    int Month,
    int? BaselineId,
    double Threshold,
    CityManifestEntry[] Cities,
    string[] OptionalGroups,
    bool IncludesComfort)
{
    public const int CurrentSchemaVersion = 1;
    public const long MaxManifestBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        MaxDepth = 64
    };

    public static AnalysisManifest From(SavedAnalysis analysis, string appVersion = "1.5.0", DateTimeOffset? createdUtc = null)
    {
        var entries = analysis.Cities.Select(city =>
        {
            var validTemp = city.Months.Sum(m => m.Days.Length);
            var expectedTemp = city.Months.Sum(m => m.TemperatureWindows);
            var validRain = city.Months.Sum(m => m.PrecipitationStats(PrecipitationMeasure.Rain).Count);
            var validSnow = city.Months.Sum(m => m.PrecipitationStats(PrecipitationMeasure.Snowfall).Count);
            var validWeather = city.Months.Sum(m => m.Weather.Sum(w => w.Valid));
            return new CityManifestEntry(
                city.City.Id,
                city.City.Location,
                city.City.CountryCode,
                city.City.Latitude,
                city.City.Longitude,
                city.City.TimeZone,
                city.Dataset,
                validTemp,
                Math.Max(validTemp, expectedTemp),
                validRain,
                validSnow,
                validWeather);
        }).ToArray();

        var groups = (analysis.Optional ?? []).Select(group => group.Group.ToString()).Distinct().Order().ToArray();
        return new AnalysisManifest(
            CurrentSchemaVersion,
            appVersion,
            createdUtc ?? DateTimeOffset.UtcNow,
            AlgorithmVersions.Current,
            analysis.Requested,
            analysis.Available,
            analysis.Window,
            analysis.CustomPeriod,
            analysis.Month,
            analysis.BaselineId,
            analysis.Threshold,
            entries,
            groups,
            analysis.Comfort is not null && analysis.ComfortSharesBaseSnapshot);
    }

    public bool IsValid() =>
        SchemaVersion == CurrentSchemaVersion &&
        !string.IsNullOrWhiteSpace(AppVersion) &&
        Algorithms is not null && Algorithms.IsValid() &&
        RequestedRange.First >= 1940 && RequestedRange.Last <= HistoryLoader.LastCacheableYear &&
        RequestedRange.Last >= RequestedRange.First &&
        AvailableRange.First >= RequestedRange.First && AvailableRange.Last <= RequestedRange.Last &&
        AvailableRange.Last >= AvailableRange.First &&
        Month is >= 0 and <= 11 &&
        double.IsFinite(Threshold) &&
        Cities is { Length: >= 1 } &&
        Cities.All(city => city is not null && city.IsValid()) &&
        Cities.Select(city => city.CityId).Distinct().Count() == Cities.Length &&
        OptionalGroups is not null;

    public bool Matches(SavedAnalysis analysis)
    {
        if (!IsValid()) return false;
        if (RequestedRange != analysis.Requested || AvailableRange != analysis.Available) return false;
        if (Window != analysis.Window || CustomPeriod != analysis.CustomPeriod) return false;
        if (Month != analysis.Month || BaselineId != analysis.BaselineId) return false;
        if (Math.Abs(Threshold - analysis.Threshold) > 1e-9) return false;
        if (Cities.Length != analysis.Cities.Length) return false;
        for (var i = 0; i < Cities.Length; i++)
        {
            var entry = Cities[i];
            var city = analysis.Cities[i];
            if (entry.CityId != city.City.Id ||
                !string.Equals(entry.CountryCode, city.City.CountryCode, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(entry.TimeZone, city.City.TimeZone, StringComparison.Ordinal) ||
                entry.Dataset != city.Dataset)
                return false;
        }
        var expectedGroups = (analysis.Optional ?? []).Select(g => g.Group.ToString()).Distinct().Order().ToArray();
        if (!OptionalGroups.Order().SequenceEqual(expectedGroups, StringComparer.Ordinal)) return false;
        var expectedComfort = analysis.Comfort is not null && analysis.ComfortSharesBaseSnapshot;
        return IncludesComfort == expectedComfort;
    }

    public void SaveJson(string path)
    {
        if (!IsValid()) throw new InvalidDataException("Cannot save an invalid analysis manifest.");
        WeatherCache.WriteAtomically(path, stream => JsonSerializer.Serialize(stream, this, Options));
    }

    public static AnalysisManifest ReadJson(string path)
    {
        using var file = File.OpenRead(path);
        using var bounded = new BoundedReadStream(file, MaxManifestBytes);
        try
        {
            var manifest = JsonSerializer.Deserialize<AnalysisManifest>(bounded, Options);
            if (manifest is null || !manifest.IsValid())
                throw new InvalidDataException("Unsupported or invalid analysis manifest.");
            return manifest;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Invalid analysis manifest JSON.", exception);
        }
    }
}

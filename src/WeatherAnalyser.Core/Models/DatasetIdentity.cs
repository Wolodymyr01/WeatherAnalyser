namespace WeatherAnalyser.Core;

public enum ArchiveProviderId
{
    OpenMeteoEra5,
    OpenMeteoEra5Land
}

/// <summary>
/// Authoritative capability and boundary contract for each supported historical archive provider (Issue #50).
/// </summary>
public sealed record ArchiveProviderSpec(
    ArchiveProviderId Id,
    string Provider,
    string Model,
    string ApiModel,
    double ResolutionDegrees,
    string CacheDirectoryName,
    int ArchiveStartYear,
    int FirstSupportedAnalysisYear,
    bool LandOnlyMask,
    IReadOnlyList<WeatherGroup> SupportedOptionalGroups)
{
    public static ArchiveProviderSpec Era5 { get; } = new(
        ArchiveProviderId.OpenMeteoEra5,
        "Open-Meteo",
        "ERA5",
        "era5",
        0.25,
        "era5-v2",
        ArchiveStartYear: 1940,
        FirstSupportedAnalysisYear: 1941,
        LandOnlyMask: false,
        SupportedOptionalGroups: Array.AsReadOnly([WeatherGroup.HumidityAndWind, WeatherGroup.SolarAndCloud]));

    // Open-Meteo ERA5-Land starts in 1950 (so 1951 is the first full local-time analysis year with 1950 boundary days),
    // uses a land-only mask, and does not natively supply cloud_cover or wind_gusts_10m required by current optional groups.
    public static ArchiveProviderSpec Era5Land { get; } = new(
        ArchiveProviderId.OpenMeteoEra5Land,
        "Open-Meteo",
        "ERA5-Land",
        "era5_land",
        0.1,
        "era5-land-v1",
        ArchiveStartYear: 1950,
        FirstSupportedAnalysisYear: 1951,
        LandOnlyMask: true,
        SupportedOptionalGroups: Array.Empty<WeatherGroup>());

    public static IReadOnlyList<ArchiveProviderSpec> All { get; } = Array.AsReadOnly([Era5, Era5Land]);

    public bool SupportsOptionalGroup(WeatherGroup group) => SupportedOptionalGroups.Contains(group);

    public static ArchiveProviderSpec For(ArchiveProviderId id) => id switch
    {
        ArchiveProviderId.OpenMeteoEra5 => Era5,
        ArchiveProviderId.OpenMeteoEra5Land => Era5Land,
        _ => throw new ArgumentOutOfRangeException(nameof(id), $"Unsupported archive provider '{id}'.")
    };

    public static string ToCliKey(ArchiveProviderId id) => id switch
    {
        ArchiveProviderId.OpenMeteoEra5Land => "era5-land",
        _ => "era5"
    };

    public static bool TryParse(string? value, out ArchiveProviderId id)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case null or "" or "era5" or "open-meteo-era5" or "openmeteoera5":
                id = ArchiveProviderId.OpenMeteoEra5;
                return true;
            case "era5-land" or "era5_land" or "era5land" or "open-meteo-era5-land" or "openmeteoera5land":
                id = ArchiveProviderId.OpenMeteoEra5Land;
                return true;
            default:
                id = ArchiveProviderId.OpenMeteoEra5;
                return false;
        }
    }
}

public sealed record DatasetIdentity(string Provider, string Model, double Latitude, double Longitude,
    double Elevation, double ResolutionDegrees, string VariablesAndUnits, int Schema)
{
    public const string Era5Variables = "temperature_2m:°C;precipitation:mm;rain:mm;snowfall:cm;weather_code:wmo code";

    public static DatasetIdentity OpenMeteoEra5(double latitude, double longitude, double elevation) =>
        new("Open-Meteo", "ERA5", latitude, longitude, elevation, .25, Era5Variables, 1);

    public static DatasetIdentity OpenMeteoEra5Land(double latitude, double longitude, double elevation) =>
        new("Open-Meteo", "ERA5-Land", latitude, longitude, elevation, .1, Era5Variables, 1);

    public static DatasetIdentity ForProvider(ArchiveProviderId provider, double latitude, double longitude, double elevation) =>
        provider switch
        {
            ArchiveProviderId.OpenMeteoEra5Land => OpenMeteoEra5Land(latitude, longitude, elevation),
            _ => OpenMeteoEra5(latitude, longitude, elevation)
        };

    public ArchiveProviderId ProviderId => Model == "ERA5-Land"
        ? ArchiveProviderId.OpenMeteoEra5Land
        : ArchiveProviderId.OpenMeteoEra5;

    internal bool IsSupported =>
        (this == OpenMeteoEra5(Latitude, Longitude, Elevation) ||
         this == OpenMeteoEra5Land(Latitude, Longitude, Elevation)) &&
        double.IsFinite(Latitude) && Latitude is >= -90 and <= 90 &&
        double.IsFinite(Longitude) && Longitude is >= -180 and <= 180 && double.IsFinite(Elevation);
}

/// <summary>
/// Separate provenance contract for scenario-based climate projections (e.g. CMIP6).
/// Intentionally distinct from <see cref="DatasetIdentity"/> so projections cannot be mixed into
/// historical reanalysis archives or empirical observations.
/// </summary>
public sealed record ClimateProjectionIdentity(
    string Provider,
    string Model,
    string ExperimentScenario,
    double Latitude,
    double Longitude,
    double ResolutionDegrees,
    string VariablesAndUnits);

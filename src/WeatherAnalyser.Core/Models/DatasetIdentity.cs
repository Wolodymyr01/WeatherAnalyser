namespace WeatherAnalyser.Core;

public enum ArchiveProviderId
{
    OpenMeteoEra5,
    OpenMeteoEra5Land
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

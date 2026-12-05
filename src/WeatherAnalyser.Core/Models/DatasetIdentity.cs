namespace WeatherAnalyser.Core;

public sealed record DatasetIdentity(string Provider, string Model, double Latitude, double Longitude,
    double Elevation, double ResolutionDegrees, string VariablesAndUnits, int Schema)
{
    public const string Era5Variables = "temperature_2m:°C;precipitation:mm;rain:mm;snowfall:cm;weather_code:wmo code";

    public static DatasetIdentity OpenMeteoEra5(double latitude, double longitude, double elevation) =>
        new("Open-Meteo", "ERA5", latitude, longitude, elevation, .25, Era5Variables, 1);

    internal bool IsSupported => this == OpenMeteoEra5(Latitude, Longitude, Elevation) &&
        double.IsFinite(Latitude) && Latitude is >= -90 and <= 90 &&
        double.IsFinite(Longitude) && Longitude is >= -180 and <= 180 && double.IsFinite(Elevation);
}

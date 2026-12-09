namespace WeatherAnalyser.Core;

public enum WeatherGroup { HumidityAndWind = 1, SolarAndCloud = 2 }

public enum WeatherMetric
{
    Humidity = 1, DewPoint = 2, WindSpeed = 3, WindGust = 4, ApparentTemperature = 5,
    CloudCover = 6, SolarEnergy = 7, Sunshine = 8
}

public enum HourlyMeaning { Instant, DailyPeak, PrecedingMeanPower, PrecedingDuration }

public sealed record WeatherField(WeatherMetric Metric, string ProviderField, string SourceUnit, string DisplayUnit,
    HourlyMeaning Meaning, double Minimum, double Maximum)
{
    public bool IsValid(float value) => float.IsFinite(value) && value >= Minimum && value <= Maximum;
}

public static class OptionalWeather
{
    private static readonly IReadOnlyList<WeatherField> HumidityAndWind = Array.AsReadOnly<WeatherField>(
    [
        new(WeatherMetric.Humidity, "relative_humidity_2m", "%", "%", HourlyMeaning.Instant, 0, 100),
        new(WeatherMetric.DewPoint, "dew_point_2m", "°C", "°C", HourlyMeaning.Instant, double.NegativeInfinity, double.PositiveInfinity),
        new(WeatherMetric.WindSpeed, "wind_speed_10m", "km/h", "km/h", HourlyMeaning.Instant, 0, double.PositiveInfinity),
        new(WeatherMetric.WindGust, "wind_gusts_10m", "km/h", "km/h", HourlyMeaning.DailyPeak, 0, double.PositiveInfinity),
        new(WeatherMetric.ApparentTemperature, "apparent_temperature", "°C", "°C", HourlyMeaning.Instant, double.NegativeInfinity, double.PositiveInfinity)
    ]);

    private static readonly IReadOnlyList<WeatherField> SolarAndCloud = Array.AsReadOnly<WeatherField>(
    [
        new(WeatherMetric.CloudCover, "cloud_cover", "%", "%", HourlyMeaning.Instant, 0, 100),
        new(WeatherMetric.SolarEnergy, "shortwave_radiation", "W/m²", "MJ/m²", HourlyMeaning.PrecedingMeanPower, 0, double.PositiveInfinity),
        new(WeatherMetric.Sunshine, "sunshine_duration", "s", "h", HourlyMeaning.PrecedingDuration, 0, 3600)
    ]);

    public static IReadOnlyList<WeatherField> Fields(WeatherGroup group) => group switch
    {
        WeatherGroup.HumidityAndWind => HumidityAndWind,
        WeatherGroup.SolarAndCloud => SolarAndCloud,
        _ => throw new ArgumentOutOfRangeException(nameof(group))
    };

    public static DatasetIdentity Identity(WeatherGroup group, double latitude, double longitude, double elevation,
        ArchiveProviderId provider = ArchiveProviderId.OpenMeteoEra5) =>
        DatasetIdentity.ForProvider(provider, latitude, longitude, elevation) with
        {
            VariablesAndUnits = string.Join(';', Fields(group).Select(field => $"{field.ProviderField}:{field.SourceUnit}"))
        };
}

public sealed record OptionalChunk(WeatherGroup Group, DatasetIdentity Dataset, long StartUtc, float[][] Columns)
{
    public long EndUtc => StartUtc + Columns[0].Length * 3600L;

    public bool MatchesBase(DatasetIdentity baseline) =>
        Dataset == OptionalWeather.Identity(Group, baseline.Latitude, baseline.Longitude, baseline.Elevation, baseline.ProviderId) &&
        baseline.IsSupported &&
        ArchiveProviderSpec.For(baseline.ProviderId).SupportsOptionalGroup(Group);
}

public sealed record OptionalYearMonth(int Year, int Month, double Value, int ComparableDays);

public sealed record OptionalMonth(int Month, double? Value, int ComparableDays, int EligibleDays,
    ObservationCount Observations, OptionalYearMonth[]? Years = null);

public sealed record OptionalMetricSeries(int CityId, WeatherMetric Metric, OptionalMonth[] Months);

public sealed record OptionalAnalysis(WeatherGroup Group, OptionalMetricSeries[] Series);

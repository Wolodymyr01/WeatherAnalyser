namespace WeatherAnalyser.Core;

/// <summary>Counts on the hourly archive grid after attribution to the local analysis period.</summary>
public readonly record struct ObservationCount(int Expected, int Present, int Valid);

public sealed record ObservationCoverage(ObservationCount Temperature, ObservationCount TotalPrecipitation,
    ObservationCount Rain, ObservationCount Snowfall, ObservationCount WeatherCode);

public sealed record MonthlyCoverage(int Year, ObservationCoverage Observations);

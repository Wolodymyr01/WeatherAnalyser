using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;

namespace WeatherAnalyser.Core.ClothingAdvisor.Weather;

public static class WeatherExposureVersions
{
    public const string ExposureVersion = "weather-exposure-v1";
    public const string ScenariosVersion = "weather-scenarios-v1";
    public const string SpecVersion = "sci-spec-v1";
}

/// <summary>
/// Distinguishes historical reanalysis, deterministic/ensemble forecasts, climatology summaries,
/// synthetic fixtures, and manual overrides so they can never be silently mixed (#128, #131, #132).
/// </summary>
public enum WeatherSourceKind
{
    HistoricalReanalysis = 0,
    ForecastDeterministic = 1,
    ForecastEnsemble = 2,
    ClimatologySummary = 3,
    SyntheticFixture = 4,
    ManualOverride = 5,
    HistoricalRepresentativeSubset = 6
}

public enum ExposureApplicabilityStatus
{
    ResearchOnly = 0,
    Unsupported = 1
}

public enum WeatherVariableKind
{
    AirTemperature = 0,
    RelativeHumidity = 1,
    DewPoint = 2,
    WindSpeed10m = 3,
    WindGust10m = 4,
    ShortwaveRadiation = 5,
    CloudCover = 6,
    SunshineDuration = 7,
    Precipitation = 8,
    Rain = 9,
    Snowfall = 10,
    WeatherCode = 11
}

public enum WeatherIntervalSemantics
{
    InstantaneousAtTimestamp = 0,
    PrecedingHourAccumulation = 1,
    PrecedingHourMean = 2,
    PrecedingHourDuration = 3,
    PrecedingHourPeak = 4
}

public enum RadiationFallbackPolicy
{
    /// <summary>
    /// Daytime outdoor points without valid shortwave radiation return Unsupported rather than inventing solar flux.
    /// </summary>
    FailUnsupported = 0,

    /// <summary>
    /// Falls back to T_r = T_a with an explicit MissingSolarRadiation warning and wide EngineeringSensitivityRange.
    /// </summary>
    AirTemperatureProxyWithWarning = 1
}

public enum TerrainRoughnessClass
{
    OpenFlat = 0,          // z0 = 0.03 m (open field / airport / waterfront)
    Suburban = 1,          // z0 = 0.30 m (low buildings, trees)
    UrbanStreet = 2,       // z0 = 0.80 m (dense mid-rise street canyon)
    ShelteredCourtyard = 3 // z0 = 0.80 m + explicit shelter factor
}

public enum MicroclimateKind
{
    Indoor = 0,
    UrbanOpen = 1,
    UrbanShaded = 2,
    Suburban = 3,
    ExposedOpen = 4,
    TransitMixed = 5
}

/// <summary>
/// Per-variable validity summary distinct from timestamp coverage (#128).
/// Missing/nonfinite readings are never coerced to zero.
/// </summary>
public sealed record WeatherVariableCoverage(
    WeatherVariableKind Variable,
    string SiUnit,
    WeatherIntervalSemantics Semantics,
    int ExpectedCount,
    int ValidCount)
{
    public int MissingCount => Math.Max(0, ExpectedCount - ValidCount);
    public double ValidFraction => ExpectedCount > 0 ? (double)ValidCount / ExpectedCount : 0.0;
    public bool IsComplete => ExpectedCount > 0 && ValidCount == ExpectedCount;
}

/// <summary>
/// Single SI-unit hourly weather exposure sample preserving UTC timestamp, explicit local calendar
/// attribution via CityClock, and nullable per-variable validity (#128).
/// </summary>
public sealed record WeatherExposurePoint
{
    public long UtcSeconds { get; }
    public DateTime LocalTime { get; }
    public DateOnly AnalysisDate { get; }
    public double? AirTemperatureC { get; }
    public double? RelativeHumidityPct { get; }
    public double? DewPointC { get; }
    public double? WindSpeed10mMs { get; }
    public double? WindGust10mMs { get; }
    public double? ShortwaveRadiationWPerM2 { get; }
    public double? CloudCoverPct { get; }
    public double? SunshineDurationSec { get; }
    public double? PrecipitationMmPerHr { get; }
    public double? RainMmPerHr { get; }
    public double? SnowfallCmPerHr { get; }
    public short? WeatherCode { get; }
    public double? LeadTimeHours { get; }

    public WeatherExposurePoint(
        long utcSeconds,
        DateTime localTime,
        DateOnly analysisDate,
        double? airTemperatureC,
        double? relativeHumidityPct = null,
        double? dewPointC = null,
        double? windSpeed10mMs = null,
        double? windGust10mMs = null,
        double? shortwaveRadiationWPerM2 = null,
        double? cloudCoverPct = null,
        double? sunshineDurationSec = null,
        double? precipitationMmPerHr = null,
        double? rainMmPerHr = null,
        double? snowfallCmPerHr = null,
        short? weatherCode = null,
        double? leadTimeHours = null)
    {
        UtcSeconds = utcSeconds;
        LocalTime = DateTime.SpecifyKind(localTime, DateTimeKind.Unspecified);
        AnalysisDate = analysisDate;
        AirTemperatureC = SanitizeFinite(airTemperatureC);
        RelativeHumidityPct = SanitizeRange(relativeHumidityPct, 0.0, 100.0);
        DewPointC = SanitizeFinite(dewPointC);
        WindSpeed10mMs = SanitizeRange(windSpeed10mMs, 0.0, double.PositiveInfinity);
        WindGust10mMs = SanitizeRange(windGust10mMs, 0.0, double.PositiveInfinity);
        ShortwaveRadiationWPerM2 = SanitizeRange(shortwaveRadiationWPerM2, 0.0, double.PositiveInfinity);
        CloudCoverPct = SanitizeRange(cloudCoverPct, 0.0, 100.0);
        SunshineDurationSec = SanitizeRange(sunshineDurationSec, 0.0, 3600.0);
        PrecipitationMmPerHr = SanitizeRange(precipitationMmPerHr, 0.0, double.PositiveInfinity);
        RainMmPerHr = SanitizeRange(rainMmPerHr, 0.0, double.PositiveInfinity);
        SnowfallCmPerHr = SanitizeRange(snowfallCmPerHr, 0.0, double.PositiveInfinity);
        WeatherCode = weatherCode is >= 0 ? weatherCode : null;
        if (leadTimeHours is double lh && (!double.IsFinite(lh) || lh < 0.0))
            throw new ArgumentOutOfRangeException(nameof(leadTimeHours), "LeadTimeHours must be finite and non-negative.");
        LeadTimeHours = leadTimeHours;
    }

    public bool HasCoreThermalInputs =>
        AirTemperatureC.HasValue && RelativeHumidityPct.HasValue && WindSpeed10mMs.HasValue;

    public bool HasFullOutdoorThermalInputs =>
        HasCoreThermalInputs && ShortwaveRadiationWPerM2.HasValue && PrecipitationMmPerHr.HasValue;

    private static double? SanitizeFinite(double? value) =>
        value is double v && double.IsFinite(v) ? v : null;

    private static double? SanitizeRange(double? value, double min, double max) =>
        value is double v && double.IsFinite(v) && v >= min && v <= max ? v : null;
}

/// <summary>
/// Versioned, provenance-stamped weather exposure slice produced by CA-07.01 (#128).
/// </summary>
public sealed record WeatherExposureSlice
{
    public string SliceId { get; }
    public string ExposureVersion { get; }
    public WeatherSourceKind SourceKind { get; }
    public City City { get; }
    public DatasetIdentity? Dataset { get; }
    public string SourceFingerprint { get; }
    public LocalWindow Window { get; }
    public long StartUtc { get; }
    public long EndUtc { get; }
    public IReadOnlyList<WeatherExposurePoint> Points { get; }
    public int ExpectedTimestampCount { get; }
    public bool HasCompleteTimestampCoverage => ExpectedTimestampCount > 0 && Points.Count == ExpectedTimestampCount;
    public IReadOnlyDictionary<WeatherVariableKind, WeatherVariableCoverage> VariableCoverage { get; }
    public IReadOnlyList<string> MissingVariables { get; }
    public IReadOnlyList<string> Limitations { get; }
    public string WeatherDatasetIdentitySummary { get; }

    public WeatherExposureSlice(
        string sliceId,
        WeatherSourceKind sourceKind,
        City city,
        DatasetIdentity? dataset,
        string sourceFingerprint,
        LocalWindow window,
        long startUtc,
        long endUtc,
        IReadOnlyList<WeatherExposurePoint> points,
        IReadOnlyDictionary<WeatherVariableKind, WeatherVariableCoverage> variableCoverage,
        IReadOnlyList<string> missingVariables,
        IReadOnlyList<string> limitations,
        string? exposureVersion = null,
        int? expectedTimestampCount = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sliceId);
        if (!Enum.IsDefined(sourceKind))
            throw new ArgumentOutOfRangeException(nameof(sourceKind));
        ArgumentNullException.ThrowIfNull(city);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFingerprint);
        if (endUtc < startUtc)
            throw new ArgumentException("EndUtc cannot precede StartUtc.", nameof(endUtc));
        ArgumentNullException.ThrowIfNull(points);
        ArgumentNullException.ThrowIfNull(variableCoverage);
        ArgumentNullException.ThrowIfNull(missingVariables);
        ArgumentNullException.ThrowIfNull(limitations);
        if (expectedTimestampCount < points.Count)
            throw new ArgumentOutOfRangeException(nameof(expectedTimestampCount));

        SliceId = sliceId;
        ExposureVersion = string.IsNullOrWhiteSpace(exposureVersion)
            ? WeatherExposureVersions.ExposureVersion
            : exposureVersion;
        SourceKind = sourceKind;
        City = city;
        Dataset = dataset;
        SourceFingerprint = sourceFingerprint;
        Window = window;
        StartUtc = startUtc;
        EndUtc = endUtc;
        Points = new ReadOnlyCollection<WeatherExposurePoint>(points.ToList());
        ExpectedTimestampCount = expectedTimestampCount ?? points.Count;
        VariableCoverage = new ReadOnlyDictionary<WeatherVariableKind, WeatherVariableCoverage>(
            new Dictionary<WeatherVariableKind, WeatherVariableCoverage>(variableCoverage));
        MissingVariables = new ReadOnlyCollection<string>(missingVariables.ToList());
        Limitations = new ReadOnlyCollection<string>(limitations.ToList());
        WeatherDatasetIdentitySummary = dataset is null
            ? $"{sourceKind}:{city.Id}:{sourceFingerprint[..Math.Min(12, sourceFingerprint.Length)]}"
            : $"{dataset.Provider}/{dataset.Model}@{dataset.Latitude:F2},{dataset.Longitude:F2}({dataset.ResolutionDegrees:F2}deg):{sourceFingerprint[..Math.Min(12, sourceFingerprint.Length)]}";
    }

    public ClothingAdvisorVersionStamp AttachToVersionStamp(ClothingAdvisorVersionStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        return new ClothingAdvisorVersionStamp(
            stamp.SpecVersion,
            stamp.AnatomyVersion,
            stamp.CatalogVersion,
            stamp.PhysicsVersion,
            stamp.PhysiologyModelVersion,
            stamp.GarmentSourceRegistryVersion,
            stamp.AnthropometryProfileId,
            WeatherDatasetIdentitySummary,
            stamp.AvailabilityProfileVersion);
    }
}

/// <summary>
/// Composed standalone boundary environment for a single hour/phase combining #128, #129, and #130.
/// </summary>
public sealed record BoundaryEnvironmentResult(
    ExposureApplicabilityStatus Applicability,
    ClothingPhysicsEnvironment? Environment,
    RadiantExposureResult? Radiation,
    RelativeWindAndMicroclimateResult? WindAndMicroclimate,
    ProvenanceTier WorstProvenanceTier,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> UnsupportedReasons);

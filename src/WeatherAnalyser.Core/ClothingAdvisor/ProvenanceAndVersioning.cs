namespace WeatherAnalyser.Core.ClothingAdvisor;

public enum SiUnit
{
    M2KPerW = 0,
    M2PaPerW = 1,
    Dimensionless = 2,
    Meters = 3,
    Kilograms = 4,
    KgPerM2 = 5,
    LitersPerM2Sec = 6,
    Watts = 7,
    WattsPerM2 = 8,
    Celsius = 9,
    Kelvin = 10,
    MetersPerSec = 11,
    Percent = 12,
    Seconds = 13
}

public enum ProvenanceTier
{
    A = 0, // Measured (manikin / hotplate / standard)
    B = 1, // Analogue source
    C = 2, // Calibrated physics/regression estimate
    D = 3  // Engineering estimate
}

public enum UncertaintyKind
{
    NotReported = 0,
    ReportedMeasurementUncertainty = 1,
    ReportedStatisticalInterval = 2,
    EngineeringSensitivityRange = 3
}

public enum MeasurementScope
{
    Material = 0,
    Garment = 1,
    Ensemble = 2,
    LocalRegion = 3
}

public sealed record SiQuantity
{
    public const double CloToM2KPerW = 0.155;
    public const double MetToWPerM2 = 58.15;
    public const double LewisRatioKPerPa = 0.0165;

    public double Value { get; }
    public SiUnit Unit { get; }

    public SiQuantity(double value, SiUnit unit)
    {
        if (!double.IsFinite(value))
            throw new ArgumentOutOfRangeException(nameof(value), $"SI quantity value must be finite, got {value}.");
        if (!Enum.IsDefined(unit))
            throw new ArgumentOutOfRangeException(nameof(unit));
        Value = value;
        Unit = unit;
    }

    public static SiQuantity FromClo(double clo)
    {
        if (!double.IsFinite(clo) || clo < 0.0)
            throw new ArgumentOutOfRangeException(nameof(clo), "clo value must be finite and non-negative.");
        return new SiQuantity(clo * CloToM2KPerW, SiUnit.M2KPerW);
    }

    public static SiQuantity FromMet(double met)
    {
        if (!double.IsFinite(met) || met <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(met), "MET value must be finite and positive.");
        return new SiQuantity(met * MetToWPerM2, SiUnit.WattsPerM2);
    }
}

public sealed record UncertaintyBound
{
    public double Min { get; }
    public double Max { get; }
    public UncertaintyKind Kind { get; }

    public UncertaintyBound(double min, double max, UncertaintyKind kind)
    {
        if (!Enum.IsDefined(kind) || kind == UncertaintyKind.NotReported)
            throw new ArgumentOutOfRangeException(nameof(kind), "A bound needs a reported or estimated uncertainty kind.");
        if (!double.IsFinite(min) || !double.IsFinite(max))
            throw new ArgumentOutOfRangeException(nameof(min), "Uncertainty bounds must be finite.");
        if (min > max)
            throw new ArgumentException($"Uncertainty Min ({min}) cannot exceed Max ({max}).", nameof(min));

        Min = min;
        Max = max;
        Kind = kind;
    }

    public bool Contains(double value) => value >= Min && value <= Max;
}

public sealed record ParameterProvenance
{
    public string SourceId { get; }
    public string Citation { get; }
    public string SourceLocator { get; }
    public string ReportedUnit { get; }
    public MeasurementScope MeasurementScope { get; }
    public ProvenanceTier Tier { get; }
    public UncertaintyBound? Uncertainty { get; }
    public UncertaintyKind UncertaintyKind => Uncertainty?.Kind ?? UncertaintyKind.NotReported;
    public string? Notes { get; }

    public ParameterProvenance(
        string sourceId,
        string citation,
        string sourceLocator,
        string reportedUnit,
        MeasurementScope measurementScope,
        ProvenanceTier tier,
        UncertaintyBound? uncertainty = null,
        string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(sourceId))
            throw new ArgumentException("SourceId is required.", nameof(sourceId));
        if (string.IsNullOrWhiteSpace(citation))
            throw new ArgumentException("Citation is required.", nameof(citation));
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceLocator);
        ArgumentException.ThrowIfNullOrWhiteSpace(reportedUnit);
        if (!Enum.IsDefined(measurementScope))
            throw new ArgumentOutOfRangeException(nameof(measurementScope));
        if (!Enum.IsDefined(tier))
            throw new ArgumentOutOfRangeException(nameof(tier));

        SourceId = sourceId;
        Citation = citation;
        SourceLocator = sourceLocator;
        ReportedUnit = reportedUnit;
        MeasurementScope = measurementScope;
        Tier = tier;
        Uncertainty = uncertainty;
        Notes = notes;
    }
}

public sealed record TrackedQuantity
{
    public string QuantityId { get; }
    public SiQuantity? Quantity { get; }
    public ParameterProvenance? Provenance { get; }

    public TrackedQuantity(string quantityId, SiQuantity? quantity, ParameterProvenance? provenance)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(quantityId);
        if (quantity is not null)
            ArgumentNullException.ThrowIfNull(provenance);
        if (provenance?.Uncertainty is { } bound && (quantity is null || !bound.Contains(quantity.Value)))
            throw new ArgumentOutOfRangeException(
                nameof(quantity),
                $"A quantity with an uncertainty bound must have a value within [{bound.Min}, {bound.Max}].");
        QuantityId = quantityId;
        Quantity = quantity;
        Provenance = provenance;
    }
}

/// <summary>
/// Immutable version stamp attached to Clothing Advisor analyses, schedules, and manifests (#94).
/// </summary>
public sealed record ClothingAdvisorVersionStamp
{
    public string SpecVersion { get; }
    public string AnatomyVersion { get; }
    public string CatalogVersion { get; }
    public string PhysicsVersion { get; }
    public string PhysiologyModelVersion { get; }
    public string GarmentSourceRegistryVersion { get; }
    public string AnthropometryProfileId { get; }
    public string? WeatherDatasetIdentity { get; }
    public string? AvailabilityProfileVersion { get; }

    public ClothingAdvisorVersionStamp(
        string specVersion,
        string anatomyVersion,
        string catalogVersion,
        string physicsVersion,
        string physiologyModelVersion,
        string garmentSourceRegistryVersion,
        string anthropometryProfileId,
        string? weatherDatasetIdentity = null,
        string? availabilityProfileVersion = null)
    {
        if (string.IsNullOrWhiteSpace(specVersion))
            throw new ArgumentException("SpecVersion is required.", nameof(specVersion));
        if (string.IsNullOrWhiteSpace(anatomyVersion))
            throw new ArgumentException("AnatomyVersion is required.", nameof(anatomyVersion));
        if (string.IsNullOrWhiteSpace(catalogVersion))
            throw new ArgumentException("CatalogVersion is required.", nameof(catalogVersion));
        if (string.IsNullOrWhiteSpace(physicsVersion))
            throw new ArgumentException("PhysicsVersion is required.", nameof(physicsVersion));
        if (string.IsNullOrWhiteSpace(physiologyModelVersion))
            throw new ArgumentException("PhysiologyModelVersion is required.", nameof(physiologyModelVersion));
        ArgumentException.ThrowIfNullOrWhiteSpace(garmentSourceRegistryVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(anthropometryProfileId);

        SpecVersion = specVersion;
        AnatomyVersion = anatomyVersion;
        CatalogVersion = catalogVersion;
        PhysicsVersion = physicsVersion;
        PhysiologyModelVersion = physiologyModelVersion;
        GarmentSourceRegistryVersion = garmentSourceRegistryVersion;
        AnthropometryProfileId = anthropometryProfileId;
        WeatherDatasetIdentity = weatherDatasetIdentity;
        AvailabilityProfileVersion = availabilityProfileVersion;
    }

    public static ClothingAdvisorVersionStamp DefaultV1(
        string catalogVersion,
        string physicsVersion,
        string physiologyModelVersion,
        string? weatherDatasetIdentity = null,
        string? availabilityProfileVersion = null) =>
        new(
            "sci-spec-v1",
            AnatomyCatalog.DefaultVersion,
            catalogVersion,
            physicsVersion,
            physiologyModelVersion,
            "garment-sources-v1",
            "ref-adult-v1",
            weatherDatasetIdentity,
            availabilityProfileVersion);
}

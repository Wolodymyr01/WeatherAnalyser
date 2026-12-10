using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physics;

public enum PhysicsApplicabilityStatus
{
    ResearchOnly = 0,
    Unsupported = 1
}

public enum GroundSurfaceType
{
    DryPavement = 0,
    WetPavement = 1,
    DrySoilOrGrass = 2,
    PackedSnow = 3,
    Ice = 4,
    IndoorFloor = 5
}

public enum FootActivityMode
{
    Standing = 0,
    Walking = 1,
    Seated = 2
}

/// <summary>
/// Ground-contact boundary condition for the footwear sole conduction path (#110).
/// </summary>
public sealed record GroundContactCondition(
    double GroundTemperatureC = 15.0,
    GroundSurfaceType SurfaceType = GroundSurfaceType.DryPavement,
    FootActivityMode ActivityMode = FootActivityMode.Walking,
    double StandingWaterDepthM = 0.0);

/// <summary>
/// SI-unit environmental inputs for clothing physics evaluation (#105).
/// Envelopes follow tests/fixtures/clothing-advisor/sci-spec-v1/applicability-gates.json.
/// </summary>
public sealed record ClothingPhysicsEnvironment(
    double AirTemperatureC,
    double MeanRadiantTemperatureC,
    double RelativeHumidityPct,
    double AirSpeedMs,
    double WalkingSpeedMs = 0.0,
    double PrecipitationRateMmPerHr = 0.0,
    GroundContactCondition? GroundContact = null,
    double ReferenceSkinTemperatureC = 33.0);

/// <summary>
/// Monotonic engineering sensitivity interval [Min, Max] around a nominal SI value.
/// Explicitly NOT a statistical confidence interval.
/// </summary>
public readonly record struct SensitivityInterval(double Min, double Nominal, double Max)
{
    public static SensitivityInterval Exact(double value) => new(value, value, value);

    public static SensitivityInterval CreateOrdered(double a, double nominal, double b)
    {
        var lo = Math.Min(Math.Min(a, b), nominal);
        var hi = Math.Max(Math.Max(a, b), nominal);
        return new SensitivityInterval(lo, nominal, hi);
    }

    public SensitivityInterval Scale(double factor)
    {
        if (factor >= 0.0)
            return new SensitivityInterval(Min * factor, Nominal * factor, Max * factor);
        return new SensitivityInterval(Max * factor, Nominal * factor, Min * factor);
    }

    public static SensitivityInterval Add(SensitivityInterval left, SensitivityInterval right) =>
        new(left.Min + right.Min, left.Nominal + right.Nominal, left.Max + right.Max);
}

public sealed record SurfaceAirLayerProperties(
    double DryResistanceM2KPerW,
    double EvaporativeResistanceM2PaPerW,
    double ConvectiveCoefficientWPerM2K,
    double RadiativeCoefficientWPerM2K);

public sealed record LayerLocalResistance(
    string InstanceId,
    string ArchetypeId,
    string AssemblyId,
    LayerSlot Slot,
    double CoverageFraction,
    SensitivityInterval DryResistanceM2KPerW,
    SensitivityInterval EvaporativeResistanceM2PaPerW,
    double AirPermeabilityLPerM2S,
    double ClothingAreaFactor,
    bool IsEvaporativeFallback,
    ProvenanceTier ProvenanceTier);

public sealed record SubzoneThermalProperties(
    string SubzoneId,
    PhysiologicalSegmentId ParentSegment,
    CoverageFractionBounds CoveredFraction,
    SensitivityInterval IntrinsicDryResistanceM2KPerW,
    SensitivityInterval TotalDryResistanceM2KPerW,
    SensitivityInterval IntrinsicEvaporativeResistanceM2PaPerW,
    SensitivityInterval TotalEvaporativeResistanceM2PaPerW,
    double ClothingAreaFactor,
    double PermeabilityIndexIm,
    double MaxEvaporativeCoolingWPerM2,
    double? GroundConductionFluxWPerM2,
    bool HasEvaporativeFallback,
    ProvenanceTier WorstProvenanceTier,
    double? AirDryConductanceWPerM2K = null,
    double GroundDryConductanceWPerM2K = 0.0);

public sealed record SegmentThermalProperties(
    PhysiologicalSegmentId SegmentId,
    double ReferenceBsaM2,
    CoverageFractionBounds CoveredAreaFraction,
    SensitivityInterval IntrinsicDryResistanceM2KPerW,
    SensitivityInterval TotalDryResistanceM2KPerW,
    SensitivityInterval IntrinsicEvaporativeResistanceM2PaPerW,
    SensitivityInterval TotalEvaporativeResistanceM2PaPerW,
    double ClothingAreaFactor,
    double PermeabilityIndexIm,
    double MaxEvaporativeCoolingWPerM2,
    double? GroundConductionFluxWPerM2,
    bool HasEvaporativeFallback,
    ProvenanceTier WorstProvenanceTier,
    double AirDryConductanceWPerM2K,
    double GroundDryConductanceWPerM2K);

public sealed record OutfitPhysicsEvaluation
{
    public const string PhysicsVersion = "physics-v1";

    public string Version => PhysicsVersion;
    public string AnatomyVersion { get; }
    public string CatalogVersion { get; }
    public PhysicsApplicabilityStatus Applicability { get; }
    public SurfaceAirLayerProperties? SurfaceAirLayer { get; }
    public IReadOnlyDictionary<string, SubzoneThermalProperties> Subzones { get; }
    public IReadOnlyDictionary<PhysiologicalSegmentId, SegmentThermalProperties> Segments { get; }
    public SensitivityInterval EnsembleIntrinsicDryResistanceM2KPerW { get; }
    public SensitivityInterval EnsembleTotalDryResistanceM2KPerW { get; }
    public SensitivityInterval EnsembleTotalEvaporativeResistanceM2PaPerW { get; }
    public double EnsemblePermeabilityIndexIm { get; }
    public ProvenanceTier WorstProvenanceTier { get; }
    public IReadOnlyList<string> Warnings { get; }
    public IReadOnlyList<string> UnsupportedReasons { get; }
    public IReadOnlyList<string> AppliedInteractions { get; }
    public ClothingPhysicsEnvironment? Environment { get; }
    public string? MaterialsVersion { get; }

    public OutfitPhysicsEvaluation(
        string anatomyVersion,
        string catalogVersion,
        PhysicsApplicabilityStatus applicability,
        SurfaceAirLayerProperties? surfaceAirLayer,
        IReadOnlyDictionary<string, SubzoneThermalProperties> subzones,
        IReadOnlyDictionary<PhysiologicalSegmentId, SegmentThermalProperties> segments,
        SensitivityInterval ensembleIntrinsicDryResistanceM2KPerW,
        SensitivityInterval ensembleTotalDryResistanceM2KPerW,
        SensitivityInterval ensembleTotalEvaporativeResistanceM2PaPerW,
        double ensemblePermeabilityIndexIm,
        ProvenanceTier worstProvenanceTier,
        IReadOnlyList<string> warnings,
        IReadOnlyList<string> unsupportedReasons,
        IReadOnlyList<string> appliedInteractions,
        ClothingPhysicsEnvironment? environment = null,
        string? materialsVersion = null)
    {
        AnatomyVersion = anatomyVersion;
        CatalogVersion = catalogVersion;
        Applicability = applicability;
        SurfaceAirLayer = surfaceAirLayer;
        Subzones = new ReadOnlyDictionary<string, SubzoneThermalProperties>(
            new Dictionary<string, SubzoneThermalProperties>(subzones, StringComparer.Ordinal));
        Segments = new ReadOnlyDictionary<PhysiologicalSegmentId, SegmentThermalProperties>(
            new Dictionary<PhysiologicalSegmentId, SegmentThermalProperties>(segments));
        EnsembleIntrinsicDryResistanceM2KPerW = ensembleIntrinsicDryResistanceM2KPerW;
        EnsembleTotalDryResistanceM2KPerW = ensembleTotalDryResistanceM2KPerW;
        EnsembleTotalEvaporativeResistanceM2PaPerW = ensembleTotalEvaporativeResistanceM2PaPerW;
        EnsemblePermeabilityIndexIm = ensemblePermeabilityIndexIm;
        WorstProvenanceTier = worstProvenanceTier;
        Warnings = new ReadOnlyCollection<string>(warnings.ToList());
        UnsupportedReasons = new ReadOnlyCollection<string>(unsupportedReasons.ToList());
        AppliedInteractions = new ReadOnlyCollection<string>(appliedInteractions.ToList());
        Environment = environment;
        MaterialsVersion = materialsVersion;
    }
}

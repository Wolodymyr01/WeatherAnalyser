using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physiology;

public enum BodyPosture
{
    Standing = 0,
    Sitting = 1,
    Lying = 2
}

public enum BiologicalSex
{
    Male = 0,
    Female = 1
}

public enum BsaEquation
{
    DuBois = 0,
    Fujimoto = 1,
    Takahira = 2
}

public enum BmrEquation
{
    HarrisBenedict = 0,
    HarrisBenedictOrigin = 1,
    Ganpule = 2
}

public enum EvaporativeCouplingMode
{
    /// <summary>
    /// Exact upstream JOS-3 evaporative resistance using uniform permeation efficiency i_m = 0.45.
    /// Used for oracle parity validation against pythermalcomfort==3.0.0 (#113, #120).
    /// </summary>
    Jos3DefaultIm = 0,

    /// <summary>
    /// Uses explicit per-segment intrinsic evaporative resistance R_e_cl (m2*Pa/W) from CA-04
    /// combined once with JOS-3 convective boundary R_e_a (no double counting, #117).
    /// </summary>
    ExplicitLocalEvaporativeResistance = 1
}

public sealed record CoupledPhysiologyProvenance(
    string AnatomyVersion,
    string CatalogVersion,
    string PhysicsVersion,
    string? MaterialsVersion,
    string ActivityId,
    string? ActivityCatalogVersion,
    ParameterProvenance ActivityParameterSource,
    string? WeatherDatasetIdentity)
{
    internal ClothingAdvisorVersionStamp ToVersionStamp(string modelVersion, string profileId) =>
        new("sci-spec-v1", AnatomyVersion, CatalogVersion, PhysicsVersion, modelVersion,
            CatalogSourceRegistry.RegistryVersion, profileId, WeatherDatasetIdentity);
}

public sealed record PhysiologyPhaseProvenance(
    string PhaseId,
    bool IsPreconditioning,
    ClothingAdvisorVersionStamp Versions,
    string? MaterialsVersion,
    string ActivityId,
    string? ActivityCatalogVersion,
    ParameterProvenance ActivityParameterSource);

public sealed record Jos3StepInput
{
    public const int SegmentCount = 17;

    public IReadOnlyList<double> AirTemperatureC { get; }
    public IReadOnlyList<double> MeanRadiantTemperatureC { get; }
    public IReadOnlyList<double> RelativeHumidityPct { get; }
    public IReadOnlyList<double> AirSpeedMs { get; }
    public IReadOnlyList<double> ClothingInsulationClo { get; }
    public IReadOnlyList<double>? ClothingAreaFactorOverride { get; }
    public IReadOnlyList<double>? ExplicitIntrinsicEvapResistanceM2PaPerW { get; }
    public IReadOnlyList<double>? ExtraSkinHeatLossWBySegment { get; }
    public IReadOnlyList<double>? AirDryConductanceWPerM2K { get; }
    public IReadOnlyList<double>? GroundDryConductanceWPerM2K { get; }
    public double? DryAirOperativeTemperatureC { get; }
    public double? GroundTemperatureC { get; }
    public double PhysicalActivityRatio { get; }
    public BodyPosture Posture { get; }
    public double TimeStepSec { get; }
    public EvaporativeCouplingMode EvaporativeMode { get; }
    public double ClothingVaporPermeationEfficiency { get; }
    public CoupledPhysiologyProvenance? CoupledProvenance { get; internal init; }

    public Jos3StepInput(
        IReadOnlyList<double> airTemperatureC,
        IReadOnlyList<double> meanRadiantTemperatureC,
        IReadOnlyList<double> relativeHumidityPct,
        IReadOnlyList<double> airSpeedMs,
        IReadOnlyList<double> clothingInsulationClo,
        double physicalActivityRatio = 1.25,
        BodyPosture posture = BodyPosture.Standing,
        double timeStepSec = 60.0,
        EvaporativeCouplingMode evaporativeMode = EvaporativeCouplingMode.Jos3DefaultIm,
        IReadOnlyList<double>? clothingAreaFactorOverride = null,
        IReadOnlyList<double>? explicitIntrinsicEvapResistanceM2PaPerW = null,
        IReadOnlyList<double>? extraSkinHeatLossWBySegment = null,
        double clothingVaporPermeationEfficiency = 0.45,
        IReadOnlyList<double>? airDryConductanceWPerM2K = null,
        double? dryAirOperativeTemperatureC = null,
        IReadOnlyList<double>? groundDryConductanceWPerM2K = null,
        double? groundTemperatureC = null)
    {
        // Outer research bounds from sci-spec-v1, with clo converted from 0.93 m2 K/W.
        AirTemperatureC = ValidateSegmentArray(airTemperatureC, nameof(airTemperatureC), -40.0, 55.0);
        MeanRadiantTemperatureC = ValidateSegmentArray(meanRadiantTemperatureC, nameof(meanRadiantTemperatureC), -45.0, 80.0);
        RelativeHumidityPct = ValidateSegmentArray(relativeHumidityPct, nameof(relativeHumidityPct), 0.0, 100.0);
        AirSpeedMs = ValidateSegmentArray(airSpeedMs, nameof(airSpeedMs), 0.0, 25.0);
        ClothingInsulationClo = ValidateSegmentArray(clothingInsulationClo, nameof(clothingInsulationClo), 0.0, 6.0);
        ClothingAreaFactorOverride = clothingAreaFactorOverride is null ? null : ValidateSegmentArray(clothingAreaFactorOverride, nameof(clothingAreaFactorOverride), 1.0);
        ExplicitIntrinsicEvapResistanceM2PaPerW = explicitIntrinsicEvapResistanceM2PaPerW is null ? null : ValidateSegmentArray(explicitIntrinsicEvapResistanceM2PaPerW, nameof(explicitIntrinsicEvapResistanceM2PaPerW), 0.0);
        ExtraSkinHeatLossWBySegment = extraSkinHeatLossWBySegment is null ? null : ValidateSegmentArray(extraSkinHeatLossWBySegment, nameof(extraSkinHeatLossWBySegment));
        if ((airDryConductanceWPerM2K is null) != (dryAirOperativeTemperatureC is null) ||
            (groundDryConductanceWPerM2K is null) != (groundTemperatureC is null))
            throw new ArgumentException("Dry boundary conductance and sink temperature must be supplied together.");
        if (dryAirOperativeTemperatureC is double airSink && (!double.IsFinite(airSink) || airSink is < -45 or > 80))
            throw new ArgumentOutOfRangeException(nameof(dryAirOperativeTemperatureC));
        if (groundTemperatureC is double groundSink && (!double.IsFinite(groundSink) || groundSink is < -50 or > 75))
            throw new ArgumentOutOfRangeException(nameof(groundTemperatureC));

        DryAirOperativeTemperatureC = dryAirOperativeTemperatureC;
        GroundTemperatureC = groundTemperatureC;
        AirDryConductanceWPerM2K = airDryConductanceWPerM2K is null ? null :
            ValidateSegmentArray(airDryConductanceWPerM2K, nameof(airDryConductanceWPerM2K), double.Epsilon);
        GroundDryConductanceWPerM2K = groundDryConductanceWPerM2K is null ? null :
            ValidateSegmentArray(groundDryConductanceWPerM2K, nameof(groundDryConductanceWPerM2K), 0.0);

        if (!double.IsFinite(physicalActivityRatio) || physicalActivityRatio is < 1.0 or > 8.0)
            throw new ArgumentOutOfRangeException(nameof(physicalActivityRatio), "Supported research PAR is [1, 8].");
        if (!double.IsFinite(timeStepSec) || timeStepSec <= 0.0 || timeStepSec > 600.0)
            throw new ArgumentOutOfRangeException(nameof(timeStepSec), "TimeStepSec must be finite in (0, 600].");
        if (!Enum.IsDefined(posture))
            throw new ArgumentOutOfRangeException(nameof(posture));
        if (!Enum.IsDefined(evaporativeMode))
            throw new ArgumentOutOfRangeException(nameof(evaporativeMode));
        if (evaporativeMode == EvaporativeCouplingMode.ExplicitLocalEvaporativeResistance &&
            ExplicitIntrinsicEvapResistanceM2PaPerW is null)
            throw new ArgumentException("Explicit evaporative mode requires all local resistances.", nameof(explicitIntrinsicEvapResistanceM2PaPerW));
        if (!double.IsFinite(clothingVaporPermeationEfficiency) || clothingVaporPermeationEfficiency <= 0.0 || clothingVaporPermeationEfficiency > 1.0)
            throw new ArgumentOutOfRangeException(nameof(clothingVaporPermeationEfficiency));

        PhysicalActivityRatio = physicalActivityRatio;
        Posture = posture;
        TimeStepSec = timeStepSec;
        EvaporativeMode = evaporativeMode;
        ClothingVaporPermeationEfficiency = clothingVaporPermeationEfficiency;
    }

    public static Jos3StepInput Uniform(
        double airTempC,
        double radiantTempC,
        double rhPct,
        double airSpeedMs,
        double cloUniform,
        double par = 1.25,
        BodyPosture posture = BodyPosture.Standing,
        double dtimeSec = 60.0) =>
        new(
            Fill(airTempC),
            Fill(radiantTempC),
            Fill(rhPct),
            Fill(airSpeedMs),
            Fill(cloUniform),
            par,
            posture,
            dtimeSec);

    public static double[] Fill(double value)
    {
        var arr = new double[SegmentCount];
        Array.Fill(arr, value);
        return arr;
    }

    internal Jos3StepInput WithTimeStep(double timeStepSec) =>
        new(AirTemperatureC, MeanRadiantTemperatureC, RelativeHumidityPct, AirSpeedMs, ClothingInsulationClo,
            PhysicalActivityRatio, Posture, timeStepSec, EvaporativeMode, ClothingAreaFactorOverride,
            ExplicitIntrinsicEvapResistanceM2PaPerW, ExtraSkinHeatLossWBySegment, ClothingVaporPermeationEfficiency,
            AirDryConductanceWPerM2K, DryAirOperativeTemperatureC, GroundDryConductanceWPerM2K, GroundTemperatureC)
        { CoupledProvenance = CoupledProvenance };

    internal PhysiologyPhaseProvenance? DescribePhase(string phaseId, bool isPreconditioning, string modelVersion, string profileId) =>
        CoupledProvenance is { } source
            ? new(phaseId, isPreconditioning, source.ToVersionStamp(modelVersion, profileId),
                source.MaterialsVersion, source.ActivityId, source.ActivityCatalogVersion, source.ActivityParameterSource)
            : null;

    private static IReadOnlyList<double> ValidateSegmentArray(
        IReadOnlyList<double> values, string name, double minimum = double.NegativeInfinity, double maximum = double.PositiveInfinity)
    {
        ArgumentNullException.ThrowIfNull(values, name);
        if (values.Count != SegmentCount)
            throw new ArgumentException($"{name} must have exactly {SegmentCount} segment values.", name);
        var copy = new double[SegmentCount];
        for (int i = 0; i < SegmentCount; i++)
        {
            if (!double.IsFinite(values[i]) || values[i] < minimum || values[i] > maximum)
                throw new ArgumentOutOfRangeException(name, $"{name}[{i}] must be finite within [{minimum}, {maximum}].");
            copy[i] = values[i];
        }
        return Array.AsReadOnly(copy);
    }
}

public sealed record Jos3StepOutput(
    double ElapsedTimeSec,
    double TimeStepSec,
    IReadOnlyDictionary<PhysiologicalSegmentId, double> TCoreBySegmentC,
    IReadOnlyDictionary<PhysiologicalSegmentId, double> TSkinBySegmentC,
    double TCentralBloodC,
    double TSkinMeanC,
    IReadOnlyDictionary<PhysiologicalSegmentId, double> WettednessBySegment,
    double WetMean,
    double CardiacOutputLPerH,
    IReadOnlyDictionary<PhysiologicalSegmentId, double> BfCoreLPerH,
    IReadOnlyDictionary<PhysiologicalSegmentId, double> BfSkinLPerH,
    double BfAvaHandLPerH,
    double BfAvaFootLPerH,
    double QThermogenesisTotalW,
    double QWorkW,
    double QShiveringW,
    double QNstW,
    double QRespirationW,
    double QSkinSensibleW,
    double QSkinLatentW,
    double ExtraSkinHeatLossTotalW,
    double NetHeatStorageW,
    double NodeEnergyChangeW,
    double? ImplicitEnergyBalanceResidualW = null,
    double GroundHeatLossW = 0.0);

public sealed record Jos3SimulationResult(
    string ModelVersion,
    string UpstreamAttribution,
    string AnthropometryProfileId,
    double TotalDurationSec,
    double TimeStepSec,
    Jos3StepOutput FinalStep,
    IReadOnlyList<Jos3StepOutput> Trajectory,
    bool HasCompleteTrajectory = false,
    IReadOnlyList<PhysiologyPhaseProvenance>? CoupledPhases = null);

public interface IPhysiologySolver
{
    string ModelVersion { get; }
    string UpstreamAttribution { get; }
    AnthropometryProfile Anthropometry { get; }
    double ElapsedTimeSec { get; }
    Jos3StepOutput Step(Jos3StepInput input);
    Jos3SimulationResult Simulate(Jos3StepInput input, int steps, bool recordTrajectory = true, CancellationToken cancellationToken = default);
}

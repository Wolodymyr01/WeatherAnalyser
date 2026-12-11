using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;

namespace WeatherAnalyser.Core.ClothingAdvisor.Comfort;

public enum ComfortPreset
{
    Neutral = 0,
    SlightlyCool = 1,
    Cool = 2,
    SlightlyWarm = 3,
    Warm = 4,
    ActiveCool = 5,
    Custom = 99
}

public enum PhysiologicalRiskOutcome
{
    Safe = 0,
    Warning = 1,
    Unsafe = 2,
    Unsupported = 3,
    ResearchOnly = 4
}

public sealed record LocalSensationStepResult(
    double ElapsedTimeSec,
    IReadOnlyDictionary<PhysiologicalSegmentId, double> LocalSensationBySegment,
    IReadOnlyDictionary<PhysiologicalSegmentId, double> StaticComponentBySegment,
    IReadOnlyDictionary<PhysiologicalSegmentId, double> DynamicComponentBySegment,
    IReadOnlyList<string> MissingSubRegions,
    ProvenanceTier ProvenanceTier);

public sealed record GlobalComfortStepResult(
    double ElapsedTimeSec,
    double OverallSensation,
    double OverallComfort,
    double NormalizedOverallDiscomfort,
    IReadOnlyDictionary<PhysiologicalSegmentId, double> LocalComfortBySegment,
    PhysiologicalSegmentId ColdestSegment,
    PhysiologicalSegmentId WarmestSegment,
    PhysiologicalSegmentId MostUncomfortableSegment,
    double WorstLocalComfort);

public sealed record CompensationViolation(
    string RuleId,
    PhysiologicalSegmentId? SegmentId,
    BodySide Side,
    double ObservedValue,
    double ThresholdValue,
    string Reason,
    double? FirstObservedAtSec = null);

public sealed record BoundedCompensationEvaluation(
    bool IsCompensationAllowed,
    bool IsBlockedBySafetyOrUnsupported,
    IReadOnlyList<CompensationViolation> Violations)
{
    public int LocalViolationCount => Violations.Count(violation => violation.SegmentId is not null);
}

public sealed record DurationDiscomfortSummary(
    double TotalDurationMinutes,
    double PeakOverallDiscomfort,
    double PeakOverallDiscomfortAtSec,
    double PeakLocalDiscomfort,
    PhysiologicalSegmentId PeakLocalDiscomfortSegment,
    double PeakLocalDiscomfortAtSec,
    double NormalizedDiscomfortIntensity,
    double UnnormalizedDiscomfortMinutes,
    double MaxContinuousLocalDiscomfortMinutes,
    PhysiologicalSegmentId? WorstPersistenceSegment);

/// <summary>
/// User sensation preference target supporting named presets and arbitrary asymmetric intervals (#125).
/// </summary>
public sealed record SensationPreferenceInterval
{
    public ComfortPreset Preset { get; }
    public string Label { get; }
    public double MinSensation { get; }
    public double MaxSensation { get; }
    public double ColdDeviationWeight { get; }
    public double WarmDeviationWeight { get; }
    public double MaxAllowedLocalDeviation { get; }

    public SensationPreferenceInterval(
        ComfortPreset preset,
        string label,
        double minSensation,
        double maxSensation,
        double coldDeviationWeight = 1.0,
        double warmDeviationWeight = 1.0,
        double maxAllowedLocalDeviation = 2.0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (!double.IsFinite(minSensation) || !double.IsFinite(maxSensation) ||
            minSensation < -4.0 || maxSensation > 4.0 || minSensation >= maxSensation)
            throw new ArgumentOutOfRangeException(nameof(minSensation),
                $"Sensation interval [{minSensation}, {maxSensation}] must satisfy -4 <= min < max <= 4.");
        if (!double.IsFinite(coldDeviationWeight) || coldDeviationWeight <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(coldDeviationWeight));
        if (!double.IsFinite(warmDeviationWeight) || warmDeviationWeight <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(warmDeviationWeight));
        if (!double.IsFinite(maxAllowedLocalDeviation) || maxAllowedLocalDeviation <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(maxAllowedLocalDeviation));

        Preset = preset;
        Label = label;
        MinSensation = minSensation;
        MaxSensation = maxSensation;
        ColdDeviationWeight = coldDeviationWeight;
        WarmDeviationWeight = warmDeviationWeight;
        MaxAllowedLocalDeviation = maxAllowedLocalDeviation;
    }

    public bool IsAsymmetric => Math.Abs((MinSensation + MaxSensation) * 0.5) > 1e-6 ||
                                Math.Abs(ColdDeviationWeight - WarmDeviationWeight) > 1e-6;
}

public sealed record PreferenceIntervalEvaluation(
    SensationPreferenceInterval Target,
    double ObservedOverallSensation,
    bool IsWithinTargetInterval,
    double SignedDeviation,
    double NormalizedIntervalPenalty,
    bool ExceedsLocalDeviationTolerance);

public sealed record PhysiologicalRiskFinding(
    string RuleId,
    PhysiologicalRiskOutcome Severity,
    PhysiologicalSegmentId? SegmentId,
    BodySide Side,
    string QuantityName,
    double ObservedValue,
    double ThresholdValue,
    double? ContinuousDurationMinutes,
    string Reason);

public sealed record PhysiologicalRiskEvaluation(
    string PolicyVersion,
    string PopulationScope,
    PhysiologicalRiskOutcome Outcome,
    IReadOnlyList<PhysiologicalRiskFinding> Findings,
    IReadOnlyList<string> UnsupportedReasons,
    IReadOnlyList<string> MandatoryDisclaimers,
    PhysiologicalRiskOutcome? ResearchCheckpointOutcome = null)
{
    public bool IsFeasible => Outcome is PhysiologicalRiskOutcome.Safe or PhysiologicalRiskOutcome.Warning;
}

public sealed record ComfortAssessmentReport
{
    public const string CurrentVersion = "comfort-v1";

    public string Version => CurrentVersion;
    public string PhysiologyModelVersion { get; }
    public string RiskPolicyVersion { get; }
    public PhysiologicalRiskEvaluation Risk { get; }
    public LocalSensationStepResult? FinalLocalSensation { get; }
    public GlobalComfortStepResult? FinalGlobalComfort { get; }
    public BoundedCompensationEvaluation Compensation { get; }
    public DurationDiscomfortSummary? Duration { get; }
    public PreferenceIntervalEvaluation? Preference { get; }
    public IReadOnlyList<GlobalComfortStepResult> ComfortTrajectory { get; }
    public ProvenanceTier WorstProvenanceTier { get; }
    public IReadOnlyList<string> Limitations { get; }

    public ComfortAssessmentReport(
        string physiologyModelVersion,
        string riskPolicyVersion,
        PhysiologicalRiskEvaluation risk,
        LocalSensationStepResult? finalLocalSensation,
        GlobalComfortStepResult? finalGlobalComfort,
        BoundedCompensationEvaluation compensation,
        DurationDiscomfortSummary? duration,
        PreferenceIntervalEvaluation? preference,
        IReadOnlyList<GlobalComfortStepResult> comfortTrajectory,
        ProvenanceTier worstProvenanceTier,
        IReadOnlyList<string> limitations)
    {
        PhysiologyModelVersion = physiologyModelVersion;
        RiskPolicyVersion = riskPolicyVersion;
        Risk = risk;
        FinalLocalSensation = finalLocalSensation;
        FinalGlobalComfort = finalGlobalComfort;
        Compensation = compensation;
        Duration = duration;
        Preference = preference;
        ComfortTrajectory = new ReadOnlyCollection<GlobalComfortStepResult>(comfortTrajectory.ToList());
        WorstProvenanceTier = worstProvenanceTier;
        Limitations = new ReadOnlyCollection<string>(limitations.ToList());
    }
}

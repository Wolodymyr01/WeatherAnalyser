using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.FastModel;

public static class FastModelVersions
{
    public const string EstimatorVersion = "fast-estimator-v1";
    public const string CalibrationVersion = "fast-calibration-v1";
    public const string ReferenceDatasetVersion = "fast-ref-dataset-v2";
    public const string CacheVersion = "fast-cache-v3";
}

public enum FastEstimatorApplicability
{
    ResearchOnly = 0,
    Unsupported = 1
}

public enum FastSegmentGroup
{
    HeadNeck = 0,
    Torso = 1,
    ProximalLimbs = 2,
    Hands = 3,
    Feet = 4
}

/// <summary>
/// Affine calibration correction (y_cal = Scale * y_raw + Bias) fitted strictly on training data (#137).
/// </summary>
public readonly record struct AffineCorrection(double Scale, double Bias)
{
    public static AffineCorrection Identity { get; } = new(1.0, 0.0);
    public double Apply(double raw) => Scale * raw + Bias;
}

/// <summary>
/// Versioned calibration parameter set for FastSegmentedEstimator (#135, #137).
/// </summary>
public sealed record FastCalibrationParameters
{
    public string CalibrationVersion { get; }
    public string ReferenceDatasetVersion { get; }
    public IReadOnlyDictionary<FastSegmentGroup, AffineCorrection> SkinCorrectionsByGroup { get; }
    public AffineCorrection CoreCorrection { get; }
    public AffineCorrection WettednessCorrection { get; }
    public double PruningSafetyMargin { get; }
    public double HoldoutMeanSkinMaeC { get; }
    public double HoldoutScreeningScoreMae { get; }

    public FastCalibrationParameters(
        string calibrationVersion,
        string referenceDatasetVersion,
        IReadOnlyDictionary<FastSegmentGroup, AffineCorrection> skinCorrectionsByGroup,
        AffineCorrection coreCorrection,
        AffineCorrection wettednessCorrection,
        double pruningSafetyMargin = 0.08,
        double holdoutMeanSkinMaeC = double.NaN,
        double holdoutScreeningScoreMae = double.NaN)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(calibrationVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(referenceDatasetVersion);
        ArgumentNullException.ThrowIfNull(skinCorrectionsByGroup);
        if (!double.IsFinite(pruningSafetyMargin) || pruningSafetyMargin < 0.0)
            throw new ArgumentOutOfRangeException(nameof(pruningSafetyMargin));

        foreach (var group in Enum.GetValues<FastSegmentGroup>())
        {
            if (!skinCorrectionsByGroup.TryGetValue(group, out var c) ||
                !double.IsFinite(c.Scale) || !double.IsFinite(c.Bias))
                throw new ArgumentException($"Missing or nonfinite skin calibration for group '{group}'.", nameof(skinCorrectionsByGroup));
        }
        if (!double.IsFinite(coreCorrection.Scale) || !double.IsFinite(coreCorrection.Bias) ||
            !double.IsFinite(wettednessCorrection.Scale) || !double.IsFinite(wettednessCorrection.Bias))
            throw new ArgumentException("Core and wettedness calibration terms must be finite.");

        CalibrationVersion = calibrationVersion;
        ReferenceDatasetVersion = referenceDatasetVersion;
        SkinCorrectionsByGroup = new ReadOnlyDictionary<FastSegmentGroup, AffineCorrection>(
            new Dictionary<FastSegmentGroup, AffineCorrection>(skinCorrectionsByGroup));
        CoreCorrection = coreCorrection;
        WettednessCorrection = wettednessCorrection;
        PruningSafetyMargin = pruningSafetyMargin;
        HoldoutMeanSkinMaeC = holdoutMeanSkinMaeC;
        HoldoutScreeningScoreMae = holdoutScreeningScoreMae;
    }

    public static FastCalibrationParameters UncalibratedIdentity { get; } = new(
        "uncalibrated-identity-v1",
        "none",
        new Dictionary<FastSegmentGroup, AffineCorrection>
        {
            [FastSegmentGroup.HeadNeck] = AffineCorrection.Identity,
            [FastSegmentGroup.Torso] = AffineCorrection.Identity,
            [FastSegmentGroup.ProximalLimbs] = AffineCorrection.Identity,
            [FastSegmentGroup.Hands] = AffineCorrection.Identity,
            [FastSegmentGroup.Feet] = AffineCorrection.Identity
        },
        AffineCorrection.Identity,
        AffineCorrection.Identity,
        pruningSafetyMargin: 0.12);
}

public sealed record FastThermalPhaseInput(
    string PhaseId,
    double DurationSec,
    OutfitPhysicsEvaluation Physics,
    ClothingPhysicsEnvironment Environment,
    ActivityDefinition Activity);

/// <summary>
/// Compatible fast estimate contract produced by CA-08.01 (#135).
/// Explicitly marks IsFullPhysiologySimulation = false and IsProductionRiskEligible = false.
/// </summary>
public sealed record FastThermalEstimate(
    string EstimatorVersion,
    string CalibrationVersion,
    ClothingAdvisorVersionStamp VersionStamp,
    FastEstimatorApplicability Applicability,
    double TotalDurationSec,
    IReadOnlyDictionary<PhysiologicalSegmentId, double> PredictedTSkinBySegmentC,
    double PredictedTCoreC,
    double PredictedTSkinMeanC,
    double PredictedWetMean,
    LocalSensationStepResult? LocalSensation,
    GlobalComfortStepResult? GlobalComfort,
    PreferenceIntervalEvaluation? PreferenceEvaluation,
    double ScreeningDiscomfortScore,
    double PruningSafetyMargin,
    bool EstimatedRiskScreeningFlag,
    IReadOnlyList<string> RiskScreeningReasons,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> UnsupportedReasons)
{
    public bool IsFullPhysiologySimulation => false;
    public bool IsProductionRiskEligible => false;
}

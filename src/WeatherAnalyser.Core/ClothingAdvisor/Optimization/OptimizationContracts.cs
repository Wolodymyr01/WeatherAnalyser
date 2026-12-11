using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Availability;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.FastModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

/// <summary>
/// Canonical version stamps for CA-09 outfit optimization components (#76, #145–#153).
/// </summary>
public static class OptimizationVersions
{
    public const string EngineVersion = "opt-engine-v1";
    public const string ConstraintPolicyVersion = "opt-constraints-v1";
    public const string ContextRulesVersion = "opt-context-v1";
    public const string RankingVersion = "opt-ranking-v1";
    public const string TransitionPlannerVersion = "opt-transitions-v1";
    public const string NearNeighborVersion = "opt-near-neighbor-v1";
    public const string ParetoVersion = "opt-pareto-v1";
}

/// <summary>
/// Controls how physiological risk outcomes (#126) gate outfit feasibility (#145, #197).
/// ProductionFailClosed is the strict default: Unsafe, Unsupported, and ResearchOnly all fail closed.
/// ResearchCheckpointFixtureOnly is an explicit opt-in mode for deterministic research tests and
/// benchmarks; it never marks outputs as production-eligible.
/// </summary>
public enum EligibilityGateMode
{
    ProductionFailClosed = 0,
    ResearchCheckpointFixtureOnly = 1
}

public enum InfeasibilityStage
{
    PreflightAvailability = 0,
    NoValidLocalCombination = 1,
    NoFeasibleSearchCandidate = 2,
    NoFeasibleTransitionSchedule = 3,
    PhysiologicalRiskGate = 4,
    FullSimulationUnsupported = 5
}

public sealed record RelaxationOption(
    string RuleId,
    string Scope,
    string Description,
    bool RequiresExplicitUserOptIn = true);

public sealed record InfeasibilityReport(
    InfeasibilityStage Stage,
    string Summary,
    IReadOnlyList<string> BlockingReasons,
    IReadOnlyList<AvailabilityDiagnostic> AvailabilityDiagnostics,
    IReadOnlyList<string> DominantViolatedRuleIds,
    IReadOnlyList<RelaxationOption> ExplicitRelaxationOptions);

public sealed record PhysiologicalEligibilityDecision(
    bool IsEligible,
    bool IsProductionEligible,
    EligibilityGateMode GateMode,
    PhysiologicalRiskOutcome ObservedOutcome,
    PhysiologicalRiskOutcome? ResearchCheckpointOutcome,
    IReadOnlyList<string> RejectionReasons);

public sealed record OutfitConstraintEvaluation(
    bool IsPhysicallyValid,
    bool SatisfiesAvailabilityAndHardRules,
    bool IsPhysiologicallyEligible,
    bool IsProductionEligible,
    bool IsFeasible,
    CompatibilityEvaluationResult Compatibility,
    PhysiologicalEligibilityDecision? PhysiologicalEligibility,
    double TotalSoftPenalty,
    IReadOnlyList<string> InfeasibilityReasons,
    IReadOnlyList<RelaxationOption> ExplicitRelaxationOptions);

/// <summary>
/// Contextual appropriateness specification consumed by CA-09.03 (#147).
/// AllowedDressCodes accepts any single DressCode flag or bitwise union (e.g. DressCode.Business | DressCode.BusinessCasual).
/// </summary>
public sealed record ContextualAppropriatenessSpec
{
    public DressCode AllowedDressCodes { get; }
    public CompatibilityRuleCategory DressCodeEnforcement { get; }
    public ActivityDefinition? Activity { get; }
    public bool RequirePrecipitationProtection { get; }
    public bool RequireHighWindProtection { get; }
    public double SoftPenaltyScale { get; }

    public ContextualAppropriatenessSpec(
        DressCode allowedDressCodes = DressCode.None,
        CompatibilityRuleCategory dressCodeEnforcement = CompatibilityRuleCategory.HardConstraint,
        ActivityDefinition? activity = null,
        bool requirePrecipitationProtection = false,
        bool requireHighWindProtection = false,
        double softPenaltyScale = 1.0)
    {
        allowedDressCodes.ValidateDefinedFlags();
        if (dressCodeEnforcement == CompatibilityRuleCategory.Physical || !Enum.IsDefined(dressCodeEnforcement))
            throw new ArgumentOutOfRangeException(nameof(dressCodeEnforcement), "Dress code enforcement must be HardConstraint or SoftPreference.");
        if (!double.IsFinite(softPenaltyScale) || softPenaltyScale < 0.0)
            throw new ArgumentOutOfRangeException(nameof(softPenaltyScale), "SoftPenaltyScale must be finite and non-negative.");

        AllowedDressCodes = allowedDressCodes;
        DressCodeEnforcement = dressCodeEnforcement;
        Activity = activity;
        RequirePrecipitationProtection = requirePrecipitationProtection;
        RequireHighWindProtection = requireHighWindProtection;
        SoftPenaltyScale = softPenaltyScale;
    }

    public static ContextualAppropriatenessSpec None { get; } = new();
}

/// <summary>
/// Unified constraint specification for CA-09.01 (#145).
/// Hard constraints are NEVER silently relaxed.
/// </summary>
public sealed record OptimizationConstraintSpec
{
    public ResolvedAvailabilityScenario Availability { get; }
    public CatalogConstraintProfile? CatalogConstraints { get; }
    public ContextualAppropriatenessSpec Context { get; }
    public PhysiologicalRiskPolicy RiskPolicy { get; }
    public EligibilityGateMode EligibilityGate { get; }
    public IReadOnlyList<CompatibilityRule> AdditionalRules { get; }
    public ClothingAvailabilityProfile? SavedProfile { get; }
    public TemporaryAvailability? TemporaryAvailability { get; }

    public OptimizationConstraintSpec(
        ResolvedAvailabilityScenario availability,
        CatalogConstraintProfile? catalogConstraints = null,
        ContextualAppropriatenessSpec? context = null,
        PhysiologicalRiskPolicy? riskPolicy = null,
        EligibilityGateMode eligibilityGate = EligibilityGateMode.ProductionFailClosed,
        IReadOnlyList<CompatibilityRule>? additionalRules = null,
        ClothingAvailabilityProfile? savedProfile = null,
        TemporaryAvailability? temporaryAvailability = null)
    {
        Availability = availability ?? throw new ArgumentNullException(nameof(availability));
        if (!Enum.IsDefined(eligibilityGate))
            throw new ArgumentOutOfRangeException(nameof(eligibilityGate));

        CatalogConstraints = catalogConstraints;
        Context = context ?? ContextualAppropriatenessSpec.None;
        RiskPolicy = riskPolicy ?? PhysiologicalRiskPolicy.DefaultV1;
        EligibilityGate = eligibilityGate;
        AdditionalRules = additionalRules is null
            ? Array.Empty<CompatibilityRule>()
            : new ReadOnlyCollection<CompatibilityRule>(additionalRules.ToList());
        if (temporaryAvailability is not null && savedProfile is null)
            throw new ArgumentException("Temporary availability requires the saved profile used for phase resolution.", nameof(temporaryAvailability));
        SavedProfile = savedProfile;
        TemporaryAvailability = temporaryAvailability;
    }
}

/// <summary>
/// Canonical composition key for deterministic deduplication across optimization stages (#146, #151, #152).
/// Based solely on sorted GarmentVariant canonical keys, independent of instance IDs.
/// </summary>
public static class OutfitCompositionKey
{
    public static string Compute(IReadOnlyList<GarmentInstance> garments)
    {
        ArgumentNullException.ThrowIfNull(garments);
        if (garments.Count == 0)
            return "(empty)";
        return string.Join("+", garments
            .Select(g => g.Variant.CanonicalKey)
            .OrderBy(k => k, StringComparer.Ordinal));
    }

    public static string Compute(IReadOnlyList<GarmentVariant> variants)
    {
        ArgumentNullException.ThrowIfNull(variants);
        if (variants.Count == 0)
            return "(empty)";
        return string.Join("+", variants
            .Select(v => v.CanonicalKey)
            .OrderBy(k => k, StringComparer.Ordinal));
    }

    /// <summary>
    /// Computes Jaccard distance in [0, 1] between two outfits' canonical variant sets.
    /// 0.0 means identical variant sets; 1.0 means completely disjoint.
    /// </summary>
    public static double ComputeJaccardDistance(
        IReadOnlyList<GarmentInstance> left,
        IReadOnlyList<GarmentInstance> right)
    {
        var setA = left.Select(g => g.Variant.CanonicalKey).ToHashSet(StringComparer.Ordinal);
        var setB = right.Select(g => g.Variant.CanonicalKey).ToHashSet(StringComparer.Ordinal);
        if (setA.Count == 0 && setB.Count == 0)
            return 0.0;
        var intersection = setA.Count(k => setB.Contains(k));
        var union = setA.Count + setB.Count - intersection;
        return union == 0 ? 0.0 : 1.0 - (double)intersection / union;
    }
}

/// <summary>
/// Single phase of an optimization scenario (supports single-phase and multi-phase transitions #150).
/// </summary>
public sealed record OptimizationPhaseSpec
{
    public string PhaseId { get; }
    public double DurationSec { get; }
    public ClothingPhysicsEnvironment Environment { get; }
    public ActivityDefinition Activity { get; }
    public DateTimeOffset? PhaseInstantUtc { get; }
    public string? ContextPresetId { get; }

    public OptimizationPhaseSpec(
        string phaseId,
        double durationSec,
        ClothingPhysicsEnvironment environment,
        ActivityDefinition activity,
        DateTimeOffset? phaseInstantUtc = null,
        string? contextPresetId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phaseId);
        if (!double.IsFinite(durationSec) || durationSec <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(durationSec), "Phase duration must be finite and positive.");

        PhaseId = phaseId.Trim();
        DurationSec = durationSec;
        Environment = environment ?? throw new ArgumentNullException(nameof(environment));
        Activity = activity ?? throw new ArgumentNullException(nameof(activity));
        PhaseInstantUtc = phaseInstantUtc?.ToUniversalTime();
        ContextPresetId = string.IsNullOrWhiteSpace(contextPresetId) ? null : contextPresetId.Trim();
    }
}

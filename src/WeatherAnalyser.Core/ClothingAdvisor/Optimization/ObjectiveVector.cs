using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.FastModel;
using WeatherAnalyser.Core.ClothingAdvisor.Weather;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

public enum ObjectiveAxis
{
    GlobalDiscomfort = 0,
    LocalDiscomfort = 1,
    DurationDiscomfort = 2,
    Bulk = 3,
    Mass = 4,
    TransitionComplexity = 5,
    Uncertainty = 6
}

/// <summary>
/// Versioned fixed normalization reference scales (#149).
/// Fixed scales guarantee that adding or removing candidates never shifts scores of existing candidates.
/// </summary>
public sealed record RankingScaleSpec
{
    public string Version { get; }
    public double GlobalDiscomfortScale { get; }
    public double LocalDiscomfortScale { get; }
    public double DurationDiscomfortScale { get; }
    public double BulkUnitsScale { get; }
    public double MassKgScale { get; }
    public double TransitionActionsScale { get; }
    public double UncertaintyScale { get; }
    public double SoftPenaltyScale { get; }

    public RankingScaleSpec(
        string version,
        double globalDiscomfortScale = 1.0,
        double localDiscomfortScale = 1.0,
        double durationDiscomfortScale = 1.0,
        double bulkUnitsScale = 8.0,
        double massKgScale = 3.5,
        double transitionActionsScale = 6.0,
        double uncertaintyScale = 1.0,
        double softPenaltyScale = 2.0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ValidatePositive(globalDiscomfortScale, nameof(globalDiscomfortScale));
        ValidatePositive(localDiscomfortScale, nameof(localDiscomfortScale));
        ValidatePositive(durationDiscomfortScale, nameof(durationDiscomfortScale));
        ValidatePositive(bulkUnitsScale, nameof(bulkUnitsScale));
        ValidatePositive(massKgScale, nameof(massKgScale));
        ValidatePositive(transitionActionsScale, nameof(transitionActionsScale));
        ValidatePositive(uncertaintyScale, nameof(uncertaintyScale));
        ValidatePositive(softPenaltyScale, nameof(softPenaltyScale));

        Version = version;
        GlobalDiscomfortScale = globalDiscomfortScale;
        LocalDiscomfortScale = localDiscomfortScale;
        DurationDiscomfortScale = durationDiscomfortScale;
        BulkUnitsScale = bulkUnitsScale;
        MassKgScale = massKgScale;
        TransitionActionsScale = transitionActionsScale;
        UncertaintyScale = uncertaintyScale;
        SoftPenaltyScale = softPenaltyScale;
    }

    public static RankingScaleSpec DefaultV1 { get; } = new(OptimizationVersions.RankingVersion);

    private static void ValidatePositive(double value, string name)
    {
        if (!double.IsFinite(value) || value <= 0.0)
            throw new ArgumentOutOfRangeException(name, $"{name} must be finite and positive.");
    }
}

/// <summary>
/// Versioned multiobjective weights over the 7 normalized design v0.3 axes plus soft preference penalty (#149).
/// </summary>
public sealed record ObjectiveWeights
{
    public string Version { get; }
    public double GlobalDiscomfort { get; }
    public double LocalDiscomfort { get; }
    public double DurationDiscomfort { get; }
    public double Bulk { get; }
    public double Mass { get; }
    public double TransitionComplexity { get; }
    public double Uncertainty { get; }
    public double SoftPreference { get; }

    public ObjectiveWeights(
        string version,
        double globalDiscomfort = 0.30,
        double localDiscomfort = 0.22,
        double durationDiscomfort = 0.16,
        double bulk = 0.08,
        double mass = 0.08,
        double transitionComplexity = 0.08,
        double uncertainty = 0.08,
        double softPreference = 0.12)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ValidateNonNegative(globalDiscomfort, nameof(globalDiscomfort));
        ValidateNonNegative(localDiscomfort, nameof(localDiscomfort));
        ValidateNonNegative(durationDiscomfort, nameof(durationDiscomfort));
        ValidateNonNegative(bulk, nameof(bulk));
        ValidateNonNegative(mass, nameof(mass));
        ValidateNonNegative(transitionComplexity, nameof(transitionComplexity));
        ValidateNonNegative(uncertainty, nameof(uncertainty));
        ValidateNonNegative(softPreference, nameof(softPreference));

        double axisSum = globalDiscomfort + localDiscomfort + durationDiscomfort + bulk + mass + transitionComplexity + uncertainty;
        if (Math.Abs(axisSum - 1.0) > 1e-6)
            throw new ArgumentException($"The 7 core objective weights must sum to 1.0, got {axisSum:F6}.");

        Version = version;
        GlobalDiscomfort = globalDiscomfort;
        LocalDiscomfort = localDiscomfort;
        DurationDiscomfort = durationDiscomfort;
        Bulk = bulk;
        Mass = mass;
        TransitionComplexity = transitionComplexity;
        Uncertainty = uncertainty;
        SoftPreference = softPreference;
    }

    public static ObjectiveWeights DefaultV1 { get; } = new(OptimizationVersions.RankingVersion);

    public double GetAxisWeight(ObjectiveAxis axis) => axis switch
    {
        ObjectiveAxis.GlobalDiscomfort => GlobalDiscomfort,
        ObjectiveAxis.LocalDiscomfort => LocalDiscomfort,
        ObjectiveAxis.DurationDiscomfort => DurationDiscomfort,
        ObjectiveAxis.Bulk => Bulk,
        ObjectiveAxis.Mass => Mass,
        ObjectiveAxis.TransitionComplexity => TransitionComplexity,
        ObjectiveAxis.Uncertainty => Uncertainty,
        _ => throw new ArgumentOutOfRangeException(nameof(axis))
    };

    private static void ValidateNonNegative(double value, string name)
    {
        if (!double.IsFinite(value) || value < 0.0)
            throw new ArgumentOutOfRangeException(name, $"{name} must be finite and non-negative.");
    }
}

/// <summary>
/// 7-axis objective vector (lower is better on all axes).
/// </summary>
public sealed record ObjectiveVector(
    double GlobalDiscomfort,
    double LocalDiscomfort,
    double DurationDiscomfort,
    double Bulk,
    double Mass,
    double TransitionComplexity,
    double Uncertainty)
{
    public static readonly ObjectiveAxis[] AllAxes = Enum.GetValues<ObjectiveAxis>();

    public double Get(ObjectiveAxis axis) => axis switch
    {
        ObjectiveAxis.GlobalDiscomfort => GlobalDiscomfort,
        ObjectiveAxis.LocalDiscomfort => LocalDiscomfort,
        ObjectiveAxis.DurationDiscomfort => DurationDiscomfort,
        ObjectiveAxis.Bulk => Bulk,
        ObjectiveAxis.Mass => Mass,
        ObjectiveAxis.TransitionComplexity => TransitionComplexity,
        ObjectiveAxis.Uncertainty => Uncertainty,
        _ => throw new ArgumentOutOfRangeException(nameof(axis))
    };

    public double[] ToArray() =>
    [
        GlobalDiscomfort,
        LocalDiscomfort,
        DurationDiscomfort,
        Bulk,
        Mass,
        TransitionComplexity,
        Uncertainty
    ];

    public bool IsAllFinite() =>
        double.IsFinite(GlobalDiscomfort) &&
        double.IsFinite(LocalDiscomfort) &&
        double.IsFinite(DurationDiscomfort) &&
        double.IsFinite(Bulk) &&
        double.IsFinite(Mass) &&
        double.IsFinite(TransitionComplexity) &&
        double.IsFinite(Uncertainty);

    public ObjectiveVector Normalize(RankingScaleSpec scales)
    {
        ArgumentNullException.ThrowIfNull(scales);
        return new ObjectiveVector(
            GlobalDiscomfort / scales.GlobalDiscomfortScale,
            LocalDiscomfort / scales.LocalDiscomfortScale,
            DurationDiscomfort / scales.DurationDiscomfortScale,
            Bulk / scales.BulkUnitsScale,
            Mass / scales.MassKgScale,
            TransitionComplexity / scales.TransitionActionsScale,
            Uncertainty / scales.UncertaintyScale);
    }

    public double WeightedScalar(ObjectiveWeights weights)
    {
        ArgumentNullException.ThrowIfNull(weights);
        return weights.GlobalDiscomfort * GlobalDiscomfort +
               weights.LocalDiscomfort * LocalDiscomfort +
               weights.DurationDiscomfort * DurationDiscomfort +
               weights.Bulk * Bulk +
               weights.Mass * Mass +
               weights.TransitionComplexity * TransitionComplexity +
               weights.Uncertainty * Uncertainty;
    }

    public static double WeightedL2Distance(ObjectiveVector a, ObjectiveVector b, ObjectiveWeights weights)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        ArgumentNullException.ThrowIfNull(weights);

        double sumSq = 0.0;
        foreach (var axis in AllAxes)
        {
            double diff = a.Get(axis) - b.Get(axis);
            sumSq += weights.GetAxisWeight(axis) * diff * diff;
        }
        return Math.Sqrt(sumSq);
    }

    /// <summary>
    /// Returns true if 'this' Pareto-dominates 'other' (all axes &lt;= other + eps, at least one &lt; other - eps).
    /// </summary>
    public bool Dominates(ObjectiveVector other, double epsilon = 1e-9)
    {
        ArgumentNullException.ThrowIfNull(other);
        bool strictlyBetterOnAtLeastOne = false;
        foreach (var axis in AllAxes)
        {
            double mine = Get(axis);
            double theirs = other.Get(axis);
            if (mine > theirs + epsilon)
                return false;
            if (mine < theirs - epsilon)
                strictlyBetterOnAtLeastOne = true;
        }
        return strictlyBetterOnAtLeastOne;
    }
}

public sealed record RankedOutfitCandidate(
    string CandidateId,
    string CompositionKey,
    IReadOnlyList<GarmentInstance> KitGarments,
    PlannedOutfitSchedule? Schedule,
    OutfitConstraintEvaluation ConstraintEvaluation,
    ObjectiveVector RawObjectives,
    ObjectiveVector NormalizedObjectives,
    double NormalizedSoftPreferencePenalty,
    double CompositeScore,
    bool IsFullSimulation,
    bool IsDurationEstimated,
    ComfortAssessmentReport? FullComfortReport = null,
    FastThermalEstimate? FastEstimate = null,
    GarmentUncertaintyReport? UncertaintyReport = null);

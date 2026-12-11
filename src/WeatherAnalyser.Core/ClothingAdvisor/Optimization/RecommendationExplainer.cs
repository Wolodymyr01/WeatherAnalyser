using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

public enum RecommendationRole
{
    Primary = 0,
    NearNeighbor = 1,
    ParetoTradeOff = 2
}

public sealed record AlternativeExplanation(
    string CandidateId,
    string CompositionKey,
    RecommendationRole Role,
    string Summary,
    ObjectiveAxis? DominantTradeOffAxis,
    IReadOnlyDictionary<ObjectiveAxis, double> NormalizedObjectiveDeltasVsPrimary,
    IReadOnlyList<string> AddedVariantKeys,
    IReadOnlyList<string> RemovedVariantKeys,
    IReadOnlyList<string> Caveats);

/// <summary>
/// CA-09.08 (#152): Builds deterministic, structured explanations for the primary recommendation,
/// near-neighbor alternatives, and Pareto trade-offs, exposing exact garment diffs, objective
/// deltas, trade-off axes, and safety/uncertainty caveats.
/// </summary>
public static class RecommendationExplainer
{
    public static AlternativeExplanation ExplainPrimary(RankedOutfitCandidate primary)
    {
        ArgumentNullException.ThrowIfNull(primary);

        var zeroDeltas = ObjectiveVector.AllAxes.ToDictionary(a => a, _ => 0.0);
        var caveats = BuildCaveats(primary);
        var summary = $"Primary recommendation (composite score {primary.CompositeScore:F3}; " +
                      $"global discomfort {primary.NormalizedObjectives.GlobalDiscomfort:F2}, " +
                      $"local discomfort {primary.NormalizedObjectives.LocalDiscomfort:F2}, " +
                      $"mass {primary.RawObjectives.Mass:F2} kg).";

        return new AlternativeExplanation(
            primary.CandidateId,
            primary.CompositionKey,
            RecommendationRole.Primary,
            summary,
            DominantTradeOffAxis: null,
            new ReadOnlyDictionary<ObjectiveAxis, double>(zeroDeltas),
            Array.Empty<string>(),
            Array.Empty<string>(),
            caveats);
    }

    public static AlternativeExplanation ExplainNearNeighbor(
        RankedOutfitCandidate primary,
        NearNeighborAlternative neighbor)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(neighbor);

        var cand = neighbor.Candidate;
        var deltas = ComputeDeltas(primary.NormalizedObjectives, cand.NormalizedObjectives);
        ComputeVariantDiff(primary.KitGarments, cand.KitGarments, out var added, out var removed);
        var caveats = BuildCaveats(cand);

        var summary = $"Near-optimal alternative (+{neighbor.CompositeScoreDelta:F3} score delta, " +
                      $"objective distance {neighbor.WeightedObjectiveDistance:F3}; " +
                      $"+{added.Count}/-{removed.Count} garment change(s)).";

        return new AlternativeExplanation(
            cand.CandidateId,
            cand.CompositionKey,
            RecommendationRole.NearNeighbor,
            summary,
            DominantTradeOffAxis: null,
            deltas,
            added,
            removed,
            caveats);
    }

    public static AlternativeExplanation ExplainParetoTradeOff(
        RankedOutfitCandidate primary,
        ParetoTradeOffAlternative pareto)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(pareto);

        var cand = pareto.Candidate;
        var deltas = ComputeDeltas(primary.NormalizedObjectives, cand.NormalizedObjectives);
        ComputeVariantDiff(primary.KitGarments, cand.KitGarments, out var added, out var removed);
        var caveats = BuildCaveats(cand);

        var summary = $"Pareto trade-off: improves {FormatAxis(pareto.PrimaryImprovementAxis)} " +
                      $"(-{pareto.ImprovementOnPrimaryAxis:F3} normalized) in exchange for higher " +
                      $"{FormatAxis(pareto.PrimaryCostAxis)} (+{pareto.CostOnPrimaryAxis:F3} normalized).";

        return new AlternativeExplanation(
            cand.CandidateId,
            cand.CompositionKey,
            RecommendationRole.ParetoTradeOff,
            summary,
            pareto.PrimaryImprovementAxis,
            deltas,
            added,
            removed,
            caveats);
    }

    private static IReadOnlyDictionary<ObjectiveAxis, double> ComputeDeltas(
        ObjectiveVector primary,
        ObjectiveVector candidate)
    {
        var dict = new Dictionary<ObjectiveAxis, double>(ObjectiveVector.AllAxes.Length);
        foreach (var axis in ObjectiveVector.AllAxes)
            dict[axis] = candidate.Get(axis) - primary.Get(axis);
        return new ReadOnlyDictionary<ObjectiveAxis, double>(dict);
    }

    private static void ComputeVariantDiff(
        IReadOnlyList<GarmentInstance> primary,
        IReadOnlyList<GarmentInstance> candidate,
        out IReadOnlyList<string> added,
        out IReadOnlyList<string> removed)
    {
        var primaryKeys = primary.Select(g => g.Variant.CanonicalKey).ToHashSet(StringComparer.Ordinal);
        var candKeys = candidate.Select(g => g.Variant.CanonicalKey).ToHashSet(StringComparer.Ordinal);

        added = new ReadOnlyCollection<string>(
            candKeys.Except(primaryKeys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList());
        removed = new ReadOnlyCollection<string>(
            primaryKeys.Except(candKeys, StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList());
    }

    private static IReadOnlyList<string> BuildCaveats(RankedOutfitCandidate candidate)
    {
        var caveats = new List<string>();
        if (!candidate.ConstraintEvaluation.IsProductionEligible)
            caveats.Add("Research-mode evaluation only; production physiological risk eligibility remains gated by #197.");
        if (!candidate.IsFullSimulation)
            caveats.Add("Provisional fast-estimator score; full JOS-3 physiological verification not yet applied.");
        if (candidate.FullComfortReport is { Risk.ResearchCheckpointOutcome: PhysiologicalRiskOutcome.Warning })
            caveats.Add("Physiological risk checkpoint reported a Warning condition; inspect local extremity and core temperatures.");
        if (candidate.FullComfortReport is { Compensation.LocalViolationCount: > 0 })
            caveats.Add("Bounded local/global compensation limit reached on at least one body segment.");
        if (candidate.ConstraintEvaluation.TotalSoftPenalty > 1e-6)
            caveats.Add($"Carries soft preference penalty ({candidate.ConstraintEvaluation.TotalSoftPenalty:F2}).");
        if (candidate.UncertaintyReport is { IsStatisticalConfidenceInterval: false })
            caveats.Add($"Garment parameter sensitivity is a non-probabilistic engineering range (worst provenance Tier {candidate.UncertaintyReport.WorstProvenanceTier}).");

        return new ReadOnlyCollection<string>(caveats);
    }

    private static string FormatAxis(ObjectiveAxis axis) => axis switch
    {
        ObjectiveAxis.GlobalDiscomfort => "global thermal discomfort",
        ObjectiveAxis.LocalDiscomfort => "local thermal discomfort",
        ObjectiveAxis.DurationDiscomfort => "duration-integrated discomfort",
        ObjectiveAxis.Bulk => "layering bulk",
        ObjectiveAxis.Mass => "outfit mass",
        ObjectiveAxis.TransitionComplexity => "transition complexity",
        ObjectiveAxis.Uncertainty => "parameter uncertainty",
        _ => axis.ToString()
    };
}

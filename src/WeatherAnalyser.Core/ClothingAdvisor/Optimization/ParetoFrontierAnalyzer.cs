using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

public sealed record ParetoSelectionPolicy
{
    public string Version { get; }
    public int MaxParetoAlternatives { get; }
    public double DominanceEpsilon { get; }
    public double MinCompositionJaccardDistance { get; }

    public ParetoSelectionPolicy(
        string version = OptimizationVersions.ParetoVersion,
        int maxParetoAlternatives = 3,
        double dominanceEpsilon = 1e-9,
        double minCompositionJaccardDistance = 0.10)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (maxParetoAlternatives is < 1 or > 5)
            throw new ArgumentOutOfRangeException(nameof(maxParetoAlternatives), "MaxParetoAlternatives must be between 1 and 5.");
        if (!double.IsFinite(dominanceEpsilon) || dominanceEpsilon < 0.0)
            throw new ArgumentOutOfRangeException(nameof(dominanceEpsilon));
        if (!double.IsFinite(minCompositionJaccardDistance) || minCompositionJaccardDistance < 0.0 || minCompositionJaccardDistance > 1.0)
            throw new ArgumentOutOfRangeException(nameof(minCompositionJaccardDistance));

        Version = version;
        MaxParetoAlternatives = maxParetoAlternatives;
        DominanceEpsilon = dominanceEpsilon;
        MinCompositionJaccardDistance = minCompositionJaccardDistance;
    }

    public static ParetoSelectionPolicy DefaultV1 { get; } = new();
}

public sealed record ParetoTradeOffAlternative(
    RankedOutfitCandidate Candidate,
    ObjectiveAxis PrimaryImprovementAxis,
    double ImprovementOnPrimaryAxis,
    ObjectiveAxis PrimaryCostAxis,
    double CostOnPrimaryAxis,
    double DiversityDistanceFromSelected);

/// <summary>
/// CA-09.08 (#152): Extracts the exact non-dominated Pareto frontier over the 7 normalized
/// objective axes and selects 2–3 diverse, composition-deduplicated trade-off alternatives.
/// </summary>
public static class ParetoFrontierAnalyzer
{
    /// <summary>
    /// Computes the non-dominated Pareto frontier over feasible candidates, deduplicated by CompositionKey.
    /// </summary>
    public static IReadOnlyList<RankedOutfitCandidate> ComputeFrontier(
        IReadOnlyList<RankedOutfitCandidate> feasibleCandidates,
        double dominanceEpsilon = 1e-9)
    {
        ArgumentNullException.ThrowIfNull(feasibleCandidates);

        // Deduplicate by composition key first (keep best-scoring representative per composition)
        var unique = feasibleCandidates
            .Where(c => c.ConstraintEvaluation.IsFeasible && c.NormalizedObjectives.IsAllFinite())
            .GroupBy(c => c.CompositionKey, StringComparer.Ordinal)
            .Select(g => g
                .OrderBy(c => c.CompositeScore)
                .ThenBy(c => c.CandidateId, StringComparer.Ordinal)
                .First())
            .OrderBy(c => c.CompositeScore)
            .ThenBy(c => c.CompositionKey, StringComparer.Ordinal)
            .ToArray();

        var frontier = new List<RankedOutfitCandidate>();
        for (int i = 0; i < unique.Length; i++)
        {
            bool dominated = false;
            for (int j = 0; j < unique.Length; j++)
            {
                if (i == j) continue;
                if (unique[j].NormalizedObjectives.Dominates(unique[i].NormalizedObjectives, dominanceEpsilon))
                {
                    dominated = true;
                    break;
                }
            }

            if (!dominated)
                frontier.Add(unique[i]);
        }

        return new ReadOnlyCollection<RankedOutfitCandidate>(frontier);
    }

    /// <summary>
    /// Selects up to MaxParetoAlternatives (default 3) maximally diverse non-dominated trade-offs
    /// distinct by composition from both the primary recommendation and near-neighbor alternatives.
    /// </summary>
    public static IReadOnlyList<ParetoTradeOffAlternative> SelectDiverseTradeOffs(
        RankedOutfitCandidate primary,
        IReadOnlyList<RankedOutfitCandidate> feasibleCandidates,
        IReadOnlyList<NearNeighborAlternative>? nearNeighbors = null,
        ObjectiveWeights? weights = null,
        ParetoSelectionPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(feasibleCandidates);

        var weightSpec = weights ?? ObjectiveWeights.DefaultV1;
        var pol = policy ?? ParetoSelectionPolicy.DefaultV1;

        var frontier = ComputeFrontier(feasibleCandidates, pol.DominanceEpsilon);
        var excludedCompositions = new HashSet<string>(StringComparer.Ordinal) { primary.CompositionKey };
        var excludedGarments = new List<IReadOnlyList<GarmentInstance>> { primary.KitGarments };

        if (nearNeighbors is not null)
        {
            foreach (var nn in nearNeighbors)
            {
                excludedCompositions.Add(nn.Candidate.CompositionKey);
                excludedGarments.Add(nn.Candidate.KitGarments);
            }
        }

        // Keep only non-dominated candidates strictly distinct by composition from primary & near-neighbors
        // that offer a strict improvement on at least one objective axis vs. primary.
        var pool = new List<RankedOutfitCandidate>();
        foreach (var cand in frontier)
        {
            if (excludedCompositions.Contains(cand.CompositionKey))
                continue;

            bool improvesAtLeastOneAxis = ObjectiveVector.AllAxes.Any(axis =>
                cand.NormalizedObjectives.Get(axis) < primary.NormalizedObjectives.Get(axis) - pol.DominanceEpsilon);
            if (!improvesAtLeastOneAxis)
                continue;

            double minJaccard = excludedGarments
                .Min(existing => OutfitCompositionKey.ComputeJaccardDistance(existing, cand.KitGarments));
            if (minJaccard < pol.MinCompositionJaccardDistance - 1e-12)
                continue;

            pool.Add(cand);
        }

        if (pool.Count == 0)
            return Array.Empty<ParetoTradeOffAlternative>();

        // Greedy farthest-point diversity selection in normalized objective space,
        // preferring distinct primary improvement axes when available.
        var selectedVectors = new List<ObjectiveVector> { primary.NormalizedObjectives };
        var selectedGarments = new List<IReadOnlyList<GarmentInstance>>(excludedGarments);
        var usedImprovementAxes = new HashSet<ObjectiveAxis>();
        var selected = new List<ParetoTradeOffAlternative>(pol.MaxParetoAlternatives);
        var remaining = new List<RankedOutfitCandidate>(pool);

        while (selected.Count < pol.MaxParetoAlternatives && remaining.Count > 0)
        {
            RankedOutfitCandidate? best = null;
            double bestDiversity = -1.0;
            bool bestHasNovelAxis = false;

            foreach (var cand in remaining)
            {
                double minJaccard = selectedGarments
                    .Min(g => OutfitCompositionKey.ComputeJaccardDistance(g, cand.KitGarments));
                if (minJaccard < pol.MinCompositionJaccardDistance - 1e-12)
                    continue;

                var (impAxis, _, _, _) = ComputeTradeOffAxes(primary.NormalizedObjectives, cand.NormalizedObjectives);
                bool novelAxis = !usedImprovementAxes.Contains(impAxis);

                double minObjDist = selectedVectors
                    .Min(v => ObjectiveVector.WeightedL2Distance(v, cand.NormalizedObjectives, weightSpec));

                bool isBetter = best is null ||
                                (novelAxis && !bestHasNovelAxis) ||
                                (novelAxis == bestHasNovelAxis && minObjDist > bestDiversity + 1e-12) ||
                                (novelAxis == bestHasNovelAxis && Math.Abs(minObjDist - bestDiversity) <= 1e-12 &&
                                 string.CompareOrdinal(cand.CompositionKey, best.CompositionKey) < 0);

                if (isBetter)
                {
                    best = cand;
                    bestDiversity = minObjDist;
                    bestHasNovelAxis = novelAxis;
                }
            }

            if (best is null)
                break;

            var (primaryImpAxis, impAmount, primaryCostAxis, costAmount) =
                ComputeTradeOffAxes(primary.NormalizedObjectives, best.NormalizedObjectives);

            selected.Add(new ParetoTradeOffAlternative(
                best,
                primaryImpAxis,
                impAmount,
                primaryCostAxis,
                costAmount,
                bestDiversity));

            selectedVectors.Add(best.NormalizedObjectives);
            selectedGarments.Add(best.KitGarments);
            usedImprovementAxes.Add(primaryImpAxis);
            remaining.Remove(best);
        }

        return new ReadOnlyCollection<ParetoTradeOffAlternative>(selected);
    }

    private static (ObjectiveAxis ImprovementAxis, double ImprovementAmount, ObjectiveAxis CostAxis, double CostAmount)
        ComputeTradeOffAxes(ObjectiveVector primary, ObjectiveVector candidate)
    {
        ObjectiveAxis bestImpAxis = ObjectiveAxis.Mass;
        double bestImp = double.NegativeInfinity;
        ObjectiveAxis worstCostAxis = ObjectiveAxis.GlobalDiscomfort;
        double worstCost = double.NegativeInfinity;

        foreach (var axis in ObjectiveVector.AllAxes)
        {
            // Positive improvement means candidate is lower (better) than primary
            double improvement = primary.Get(axis) - candidate.Get(axis);
            if (improvement > bestImp)
            {
                bestImp = improvement;
                bestImpAxis = axis;
            }

            // Positive cost means candidate is higher (worse) than primary
            double cost = candidate.Get(axis) - primary.Get(axis);
            if (cost > worstCost)
            {
                worstCost = cost;
                worstCostAxis = axis;
            }
        }

        return (bestImpAxis, Math.Max(0.0, bestImp), worstCostAxis, Math.Max(0.0, worstCost));
    }
}

using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

/// <summary>
/// Versioned tolerances for selecting near-optimal vector neighbors (#151).
/// </summary>
public sealed record NearNeighborPolicy
{
    public string Version { get; }
    public int MaxAlternatives { get; }
    public double MaxWeightedObjectiveDistance { get; }
    public double MaxCompositeScoreDelta { get; }
    public double MinCompositionJaccardDistance { get; }

    public NearNeighborPolicy(
        string version = OptimizationVersions.NearNeighborVersion,
        int maxAlternatives = 4,
        double maxWeightedObjectiveDistance = 0.22,
        double maxCompositeScoreDelta = 0.08,
        double minCompositionJaccardDistance = 0.10)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        if (maxAlternatives is < 1 or > 5)
            throw new ArgumentOutOfRangeException(nameof(maxAlternatives), "MaxAlternatives must be between 1 and 5.");
        if (!double.IsFinite(maxWeightedObjectiveDistance) || maxWeightedObjectiveDistance <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(maxWeightedObjectiveDistance));
        if (!double.IsFinite(maxCompositeScoreDelta) || maxCompositeScoreDelta < 0.0)
            throw new ArgumentOutOfRangeException(nameof(maxCompositeScoreDelta));
        if (!double.IsFinite(minCompositionJaccardDistance) || minCompositionJaccardDistance < 0.0 || minCompositionJaccardDistance > 1.0)
            throw new ArgumentOutOfRangeException(nameof(minCompositionJaccardDistance));

        Version = version;
        MaxAlternatives = maxAlternatives;
        MaxWeightedObjectiveDistance = maxWeightedObjectiveDistance;
        MaxCompositeScoreDelta = maxCompositeScoreDelta;
        MinCompositionJaccardDistance = minCompositionJaccardDistance;
    }

    public static NearNeighborPolicy DefaultV1 { get; } = new();
}

public sealed record NearNeighborAlternative(
    RankedOutfitCandidate Candidate,
    double WeightedObjectiveDistance,
    double CompositeScoreDelta,
    double MinJaccardDistanceToAccepted);

/// <summary>
/// CA-09.07 (#151): Selects up to 3–5 near-optimal alternatives within calibrated
/// weighted objective-vector and scalar quality tolerances, deduplicated strictly by
/// garment composition.
/// </summary>
public static class AlternativeSelector
{
    public static IReadOnlyList<NearNeighborAlternative> SelectNearNeighbors(
        RankedOutfitCandidate primary,
        IReadOnlyList<RankedOutfitCandidate> rankedFeasibleCandidates,
        ObjectiveWeights? weights = null,
        NearNeighborPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(rankedFeasibleCandidates);

        var weightSpec = weights ?? ObjectiveWeights.DefaultV1;
        var pol = policy ?? NearNeighborPolicy.DefaultV1;

        var acceptedCompositions = new HashSet<string>(StringComparer.Ordinal) { primary.CompositionKey };
        var acceptedGarmentSets = new List<IReadOnlyList<GarmentInstance>> { primary.KitGarments };

        // Evaluate all eligible candidates within both tolerances
        var eligible = new List<(RankedOutfitCandidate Candidate, double Distance, double ScoreDelta)>();
        foreach (var cand in rankedFeasibleCandidates)
        {
            if (!cand.ConstraintEvaluation.IsFeasible)
                continue;
            if (string.Equals(cand.CompositionKey, primary.CompositionKey, StringComparison.Ordinal))
                continue;

            double scoreDelta = cand.CompositeScore - primary.CompositeScore;
            if (scoreDelta < -1e-9 || scoreDelta > pol.MaxCompositeScoreDelta + 1e-12)
                continue;

            double dist = ObjectiveVector.WeightedL2Distance(
                cand.NormalizedObjectives, primary.NormalizedObjectives, weightSpec);
            if (dist > pol.MaxWeightedObjectiveDistance + 1e-12)
                continue;

            eligible.Add((cand, dist, Math.Max(0.0, scoreDelta)));
        }

        // Deterministic ordering: best composite score -> smallest vector distance -> canonical key
        var ordered = eligible
            .OrderBy(e => e.Candidate.CompositeScore)
            .ThenBy(e => e.Distance)
            .ThenBy(e => e.Candidate.CompositionKey, StringComparer.Ordinal)
            .ToList();

        var selected = new List<NearNeighborAlternative>(pol.MaxAlternatives);
        foreach (var (cand, dist, scoreDelta) in ordered)
        {
            if (selected.Count >= pol.MaxAlternatives)
                break;

            if (!acceptedCompositions.Add(cand.CompositionKey))
                continue;

            double minJaccard = acceptedGarmentSets
                .Min(existing => OutfitCompositionKey.ComputeJaccardDistance(existing, cand.KitGarments));

            if (minJaccard < pol.MinCompositionJaccardDistance - 1e-12)
                continue;

            acceptedGarmentSets.Add(cand.KitGarments);
            selected.Add(new NearNeighborAlternative(cand, dist, scoreDelta, minJaccard));
        }

        return new ReadOnlyCollection<NearNeighborAlternative>(selected);
    }
}

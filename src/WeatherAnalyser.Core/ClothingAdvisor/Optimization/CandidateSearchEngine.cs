using System.Collections.ObjectModel;
using System.Diagnostics;
using WeatherAnalyser.Core.ClothingAdvisor.Availability;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.FastModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

public sealed record CandidateSearchOptions(
    int MaxGeneratedCandidates = 256,
    int ShortlistTopK = 10,
    int SecondaryObjectiveRetentionCount = 4,
    int? MaxDegreeOfParallelism = null,
    LocalCombinationOptions? LocalOptions = null,
    TransitionPlanningOptions? TransitionOptions = null);

public sealed record AssembledCandidate(
    string CandidateId,
    string CompositionKey,
    IReadOnlyList<GarmentInstance> KitGarments,
    PlannedOutfitSchedule Schedule,
    OutfitConstraintEvaluation StructuralEvaluation);

public sealed record CandidateSearchResult(
    IReadOnlyList<AssembledCandidate> FeasibleCandidates,
    IReadOnlyList<RankedOutfitCandidate> FastRankedCandidates,
    IReadOnlyList<AssembledCandidate> ShortlistedForFullSimulation,
    IReadOnlyList<OutfitConstraintEvaluation> RejectedEvaluations,
    int TotalAssembledCount,
    int CacheHits,
    int CacheMisses,
    double SearchElapsedMs,
    double FastScreenElapsedMs,
    IReadOnlyList<string>? ScheduleFailures = null,
    IReadOnlyList<string>? GeneratedCompositionKeys = null);

/// <summary>
/// CA-09.04 (#148): Bounded deterministic candidate assembly, structural/availability/context
/// filtering, fast batch screening (#138), and calibrated margin-based pruning (#139) with
/// secondary objective retention for Pareto diversity (#152).
/// </summary>
public static class CandidateSearchEngine
{
    public static CandidateSearchResult SearchAndPrune(
        ModularGarmentCatalog catalog,
        OptimizationConstraintSpec constraints,
        IReadOnlyList<OptimizationPhaseSpec> phases,
        ClothingAdvisorVersionStamp versionStamp,
        AnthropometryProfile? anthropometry = null,
        SensationPreferenceInterval? preferenceTarget = null,
        FastCalibrationParameters? calibration = null,
        FastEvaluationCache? cache = null,
        RankingScaleSpec? rankingScales = null,
        ObjectiveWeights? objectiveWeights = null,
        CandidateSearchOptions? options = null,
        CancellationToken cancellationToken = default) =>
        SearchCore(catalog, constraints, phases, versionStamp, anthropometry, preferenceTarget, calibration,
            cache, rankingScales, objectiveWeights, options, cancellationToken, null);

    internal static CandidateSearchResult SearchCore(
        ModularGarmentCatalog catalog, OptimizationConstraintSpec constraints,
        IReadOnlyList<OptimizationPhaseSpec> phases, ClothingAdvisorVersionStamp versionStamp,
        AnthropometryProfile? anthropometry, SensationPreferenceInterval? preferenceTarget,
        FastCalibrationParameters? calibration, FastEvaluationCache? cache,
        RankingScaleSpec? rankingScales, ObjectiveWeights? objectiveWeights,
        CandidateSearchOptions? options, CancellationToken cancellationToken,
        IReadOnlyList<OptimizationConstraintSpec>? phaseConstraints)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(constraints);
        ArgumentNullException.ThrowIfNull(phases);
        ArgumentNullException.ThrowIfNull(versionStamp);
        if (phases.Count == 0)
            throw new ArgumentException("At least one scenario phase is required.", nameof(phases));

        var opts = options ?? new CandidateSearchOptions();
        if (opts.MaxGeneratedCandidates < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxGeneratedCandidates must be at least 1.");
        if (opts.ShortlistTopK < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "ShortlistTopK must be at least 1.");

        var cal = calibration ?? FastCalibrationParameters.UncalibratedIdentity;
        phaseConstraints ??= OutfitConstraintEngine.ResolvePhases(catalog, constraints, phases, opts.LocalOptions?.RequireFootwear == true);
        var requirements = phaseConstraints.SelectMany(spec => spec.Availability.Availability.RequiredSelectors)
            .Concat((constraints.CatalogConstraints?.RequiredArchetypeIds ?? []).Select(id => new AvailabilitySelector(id))).ToArray();
        var available = phaseConstraints.SelectMany(spec => spec.Availability.Availability.Variants)
            .Where(item => item.IsAvailable).DistinctBy(item => item.Variant.CanonicalKey, StringComparer.Ordinal).ToArray();
        var swSearch = Stopwatch.StartNew();

        // 1. Generate local regional combinations (#146)
        var pool = LocalCombinationGenerator.Generate(catalog, constraints, opts.LocalOptions, cancellationToken, available, requirements);

        // 2. Estimate coarse target insulation from mean air temperature & MET to order large spaces
        double targetClo = EstimateCoarseTargetClo(phases);

        // 3. Assemble full-outfit candidates deterministically within budget
        var rawVariantSets = AssembleOutfitVariantSets(pool, targetClo, opts.MaxGeneratedCandidates, requirements, cancellationToken);

        var feasible = new List<AssembledCandidate>();
        var rejected = new List<OutfitConstraintEvaluation>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var scheduleFailures = new HashSet<string>(StringComparer.Ordinal);
        if (pool.FootwearAndSocks.Count == 0 && opts.LocalOptions?.RequireFootwear == true)
            scheduleFailures.Add("Required footwear is unavailable or incompatible in the candidate pool.");
        if (rawVariantSets.Count == 0 && requirements.Length > 0)
            scheduleFailures.Add($"No combination within the current search limits includes all required garment selectors: {string.Join(", ", requirements.Select(requirement => requirement.ToString()).Distinct(StringComparer.Ordinal))}.");
        int candidateIdx = 0;

        foreach (var variantSet in rawVariantSets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var compKey = OutfitCompositionKey.Compute(variantSet);
            if (!seenKeys.Add(compKey))
                continue;

            var garments = LocalCombinationGenerator.InstantiateCanonical(catalog, variantSet);
            var schedule = DynamicTransitionPlanner.Plan(catalog, garments, phases, opts.TransitionOptions, phaseConstraints, cancellationToken);
            if (!schedule.IsValid)
            {
                foreach (var error in schedule.Errors)
                    scheduleFailures.Add(error);
                continue;
            }

            var evaluation = OutfitConstraintEngine.EvaluateSchedule(catalog, schedule, phases, phaseConstraints,
                cancellationToken: cancellationToken);
            if (!evaluation.IsFeasible)
            {
                rejected.Add(evaluation);
                continue;
            }

            feasible.Add(new AssembledCandidate(
                $"opt-{candidateIdx:D4}",
                compKey,
                garments,
                schedule,
                evaluation));
            candidateIdx++;
        }

        swSearch.Stop();

        if (feasible.Count == 0)
        {
            return new CandidateSearchResult(
                Array.Empty<AssembledCandidate>(),
                Array.Empty<RankedOutfitCandidate>(),
                Array.Empty<AssembledCandidate>(),
                new ReadOnlyCollection<OutfitConstraintEvaluation>(rejected),
                rawVariantSets.Count,
                CacheHits: 0,
                CacheMisses: 0,
                swSearch.Elapsed.TotalMilliseconds,
                FastScreenElapsedMs: 0.0,
                Array.AsReadOnly(scheduleFailures.Order(StringComparer.Ordinal).ToArray()),
                Array.AsReadOnly(seenKeys.Order(StringComparer.Ordinal).ToArray()));
        }

        // 4. Fast batch screening (#138)
        var swFast = Stopwatch.StartNew();
        var phaseTuples = phases
            .Select(p => (p.PhaseId, p.DurationSec, p.Environment, p.Activity))
            .ToArray();

        var batchCandidates = feasible
            .Select(c => new FastBatchCandidate(
                c.CandidateId,
                c.KitGarments,
                null,
                phaseTuples,
                c.Schedule.PhaseStates))
            .ToList();

        var fastBatch = FastBatchEvaluator.EvaluateBatch(
            catalog,
            batchCandidates,
            versionStamp,
            anthropometry,
            preferenceTarget,
            cal,
            cache,
            opts.MaxDegreeOfParallelism,
            cancellationToken);

        var candidateById = feasible.ToDictionary(c => c.CandidateId, StringComparer.Ordinal);
        var fastRankedUnsorted = new List<RankedOutfitCandidate>(fastBatch.Results.Count);

        foreach (var res in fastBatch.Results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (res.Estimate.Applicability != FastEstimatorApplicability.ResearchOnly)
                continue; // Unscored candidates still proceed through the full-solver fallback.
            var cand = candidateById[res.CandidateId];
            var rawObj = MultiObjectiveRanker.ComputeRawObjectivesFromFast(
                catalog, cand.KitGarments, res.Estimate, cand.Schedule.Summary);
            fastRankedUnsorted.Add(MultiObjectiveRanker.ScoreCandidate(
                cand.CandidateId,
                cand.KitGarments,
                cand.Schedule,
                cand.StructuralEvaluation,
                rawObj,
                isFullSimulation: false,
                isDurationEstimated: true,
                rankingScales,
                objectiveWeights,
                fastEstimate: res.Estimate));
        }

        var fastRanked = MultiObjectiveRanker.RankFeasible(fastRankedUnsorted);

        // 5. Calibrated margin-aware shortlist selection (#139) + secondary objective retention (#152)
        var survivorIds = PruningBenchmarkRunner
            .SelectSurvivors(fastBatch.Results, Math.Min(opts.ShortlistTopK, feasible.Count), cal.PruningSafetyMargin)
            .ToHashSet(StringComparer.Ordinal);

        // Also retain top multiobjective composite candidates within the calibrated pruning safety margin
        // so secondary axes (mass, bulk, uncertainty, soft preferences) do not lose recall vs. thermal-only screening.
        if (fastRanked.Count > 0)
        {
            int kIndex = Math.Min(opts.ShortlistTopK, fastRanked.Count) - 1;
            double compositeCutoff = fastRanked[kIndex].CompositeScore + cal.PruningSafetyMargin;
            foreach (var r in fastRanked.TakeWhile(r => r.CompositeScore <= compositeCutoff + 1e-12))
                survivorIds.Add(r.CandidateId);
        }

        if (opts.SecondaryObjectiveRetentionCount > 0 && fastRanked.Count > 0)
        {
            double thermalCeiling = fastRanked[0].NormalizedObjectives.GlobalDiscomfort + Math.Max(0.25, cal.PruningSafetyMargin * 2.0);
            var thermallyPlausible = fastRanked
                .Where(r => r.NormalizedObjectives.GlobalDiscomfort <= thermalCeiling)
                .ToList();

            foreach (var light in thermallyPlausible
                .OrderBy(r => r.NormalizedObjectives.Mass + r.NormalizedObjectives.Bulk)
                .ThenBy(r => r.CompositionKey, StringComparer.Ordinal)
                .Take(opts.SecondaryObjectiveRetentionCount))
            {
                survivorIds.Add(light.CandidateId);
            }

            foreach (var lowUnc in thermallyPlausible
                .OrderBy(r => r.NormalizedObjectives.Uncertainty)
                .ThenBy(r => r.CompositionKey, StringComparer.Ordinal)
                .Take(Math.Max(1, opts.SecondaryObjectiveRetentionCount / 2)))
            {
                survivorIds.Add(lowUnc.CandidateId);
            }
        }

        // Preserve deterministic ordering of survivors by fast rank then composition key
        var rankIndex = fastRanked
            .Select((r, idx) => (r.CandidateId, idx))
            .ToDictionary(x => x.CandidateId, x => x.idx, StringComparer.Ordinal);

        var shortlisted = survivorIds
            .Select(id => candidateById[id])
            .OrderBy(c => rankIndex.TryGetValue(c.CandidateId, out var idx) ? idx : int.MaxValue)
            .ThenBy(c => c.CompositionKey, StringComparer.Ordinal)
            .ToList();

        swFast.Stop();

        return new CandidateSearchResult(
            new ReadOnlyCollection<AssembledCandidate>(feasible),
            fastRanked,
            new ReadOnlyCollection<AssembledCandidate>(shortlisted),
            new ReadOnlyCollection<OutfitConstraintEvaluation>(rejected),
            rawVariantSets.Count,
            fastBatch.CacheHits,
            fastBatch.CacheMisses,
            swSearch.Elapsed.TotalMilliseconds,
            swFast.Elapsed.TotalMilliseconds,
            Array.AsReadOnly(scheduleFailures.Order(StringComparer.Ordinal).ToArray()),
            Array.AsReadOnly(seenKeys.Order(StringComparer.Ordinal).ToArray()));
    }

    private static IReadOnlyList<IReadOnlyList<GarmentVariant>> AssembleOutfitVariantSets(
        LocalCombinationPool pool,
        double targetClo,
        int maxCandidates,
        IReadOnlyList<AvailabilitySelector> requirements,
        CancellationToken cancellationToken)
    {
        var footwearList = pool.FootwearAndSocks;
        var headList = pool.HeadAndNeck.Count > 0
            ? pool.HeadAndNeck
            : [EmptyCombo(OutfitRegionKind.HeadAndNeck)];
        var handList = pool.Hands.Count > 0
            ? pool.Hands
            : [EmptyCombo(OutfitRegionKind.Hands)];

        // Prioritize regional combinations close to the coarse thermal target while keeping
        // extremes (lightest / heaviest) for Pareto diversity.
        var orderedUpper = Prioritize(pool.UpperBody, targetClo * 0.55);
        var orderedLower = Prioritize(pool.LowerBody, targetClo * 0.30);
        var orderedFull = Prioritize(pool.FullBody, targetClo * 0.85);
        var orderedFoot = Prioritize(footwearList, targetClo * 0.10);
        var orderedHead = Prioritize(headList, targetClo > 1.2 ? 0.12 : 0.0);
        var orderedHand = Prioritize(handList, targetClo > 1.2 ? 0.10 : 0.0);

        var scoredSets = new List<(double HeuristicDist, string Key, IReadOnlyList<GarmentVariant> Variants)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // Two-piece outfits: Upper x Lower x Footwear x Head x Hand
        int upperCap = Math.Min(orderedUpper.Count, 24);
        int lowerCap = Math.Min(orderedLower.Count, 12);
        int footCap = Math.Min(orderedFoot.Count, 8);
        int headCap = Math.Min(orderedHead.Count, 4);
        int handCap = Math.Min(orderedHand.Count, 3);

        for (int u = 0; u < upperCap; u++)
        {
            for (int l = 0; l < lowerCap; l++)
            {
                for (int f = 0; f < footCap; f++)
                {
                    for (int hd = 0; hd < headCap; hd++)
                    {
                        for (int hn = 0; hn < handCap; hn++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var combined = new List<GarmentVariant>(10);
                            combined.AddRange(orderedUpper[u].Variants);
                            combined.AddRange(orderedLower[l].Variants);
                            combined.AddRange(orderedFoot[f].Variants);
                            combined.AddRange(orderedHead[hd].Variants);
                            combined.AddRange(orderedHand[hn].Variants);
                            if (combined.Count == 0 || !MatchesRequirements(combined))
                                continue;

                            var key = OutfitCompositionKey.Compute(combined);
                            if (!seen.Add(key))
                                continue;

                            double estClo = orderedUpper[u].EstimatedDryClo + orderedLower[l].EstimatedDryClo +
                                            orderedFoot[f].EstimatedDryClo + orderedHead[hd].EstimatedDryClo +
                                            orderedHand[hn].EstimatedDryClo;
                            scoredSets.Add((Math.Abs(estClo - targetClo), key, combined));
                        }
                    }
                }
            }
        }

        // Full-body outfits (dress / suit): FullBody x Footwear x Head x Hand
        int fullCap = Math.Min(orderedFull.Count, 16);
        for (int fb = 0; fb < fullCap; fb++)
        {
            for (int f = 0; f < footCap; f++)
            {
                for (int hd = 0; hd < Math.Min(orderedHead.Count, 2); hd++)
                {
                    for (int hn = 0; hn < Math.Min(orderedHand.Count, 2); hn++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var combined = new List<GarmentVariant>(8);
                        combined.AddRange(orderedFull[fb].Variants);
                        combined.AddRange(orderedFoot[f].Variants);
                        combined.AddRange(orderedHead[hd].Variants);
                        combined.AddRange(orderedHand[hn].Variants);
                        if (combined.Count == 0 || !MatchesRequirements(combined))
                            continue;

                        var key = OutfitCompositionKey.Compute(combined);
                        if (!seen.Add(key))
                            continue;

                        double estClo = orderedFull[fb].EstimatedDryClo + orderedFoot[f].EstimatedDryClo +
                                        orderedHead[hd].EstimatedDryClo + orderedHand[hn].EstimatedDryClo;
                        scoredSets.Add((Math.Abs(estClo - targetClo), key, combined));
                    }
                }
            }
        }

        if (scoredSets.Count <= maxCandidates)
        {
            return scoredSets
                .OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(x => x.Variants)
                .ToList();
        }

        return scoredSets
            .OrderBy(x => x.HeuristicDist)
            .ThenBy(x => x.Key, StringComparer.Ordinal)
            .Take(maxCandidates)
            .Select(x => x.Variants)
            .ToList();

        bool MatchesRequirements(IReadOnlyList<GarmentVariant> combined) =>
            requirements.All(requirement => combined.Any(requirement.Matches));

        IReadOnlyList<LocalRegionalCombination> Prioritize(IReadOnlyList<LocalRegionalCombination> combos, double target) =>
            OrderRegionalCombos(combos, target).OrderByDescending(combo =>
                requirements.Count(requirement => combo.Variants.Any(requirement.Matches))).ToArray();
    }

    private static IReadOnlyList<LocalRegionalCombination> OrderRegionalCombos(
        IReadOnlyList<LocalRegionalCombination> combos,
        double targetClo)
    {
        if (combos.Count <= 1)
            return combos;

        return combos
            .OrderBy(c => Math.Abs(c.EstimatedDryClo - targetClo))
            .ThenBy(c => c.CompositionKey, StringComparer.Ordinal)
            .ToList();
    }

    private static LocalRegionalCombination EmptyCombo(OutfitRegionKind region) =>
        new(region, "(empty)", Array.Empty<GarmentVariant>(), 0.0, 0.0, 0.0);

    private static double EstimateCoarseTargetClo(IReadOnlyList<OptimizationPhaseSpec> phases)
    {
        double totalDur = phases.Sum(p => p.DurationSec);
        double meanTa = phases.Sum(p => p.Environment.AirTemperatureC * p.DurationSec) / Math.Max(1.0, totalDur);
        double meanMet = phases.Sum(p => p.Activity.MetabolicRateMet * p.DurationSec) / Math.Max(1.0, totalDur);

        // Coarse ISO-inspired target insulation heuristic purely for search ordering (never replaces physics)
        double raw = (24.0 - meanTa) / 14.0 - 0.18 * (meanMet - 1.2);
        return Math.Clamp(raw, 0.25, 2.8);
    }

}

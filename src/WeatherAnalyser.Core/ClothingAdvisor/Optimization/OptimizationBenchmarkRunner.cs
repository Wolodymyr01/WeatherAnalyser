using System.Collections.ObjectModel;
using System.Diagnostics;
using WeatherAnalyser.Core.ClothingAdvisor.Availability;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.FastModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

public sealed record OptimizationScenarioBenchmark(
    string ScenarioId,
    int ExhaustiveFeasibleCount,
    int ShortlistedCount,
    bool TrueTop1Recalled,
    double TrueTop3RecallRate,
    double PrimaryCompositeScoreRegret,
    double ExhaustiveElapsedMs,
    double PrunedPipelineElapsedMs,
    double NetSpeedupFactor,
    string TrueBestCompositionKey,
    string PipelineBestCompositionKey,
    int ExhaustiveGeneratedCount,
    int ReferenceFeasibleLostAtGeneration,
    int ReferenceFeasibleLostAtConstraintFiltering,
    int ReferenceFeasibleLostAtShortlist,
    int ReferenceFeasibleLostAtVerification);

public sealed record OptimizationBenchmarkReport(
    string EngineVersion,
    string CalibrationVersion,
    string RankingVersion,
    double MeanTop1RecallRate,
    double MeanTop3RecallRate,
    double MaxCompositeScoreRegret,
    double OverallNetSpeedupFactor,
    IReadOnlyList<OptimizationScenarioBenchmark> Scenarios,
    IReadOnlyList<string> Limitations);

/// <summary>
/// CA-09.04 (#148) &amp; CA-09.09 (#153): Benchmarks the candidate search, pruning, and full
/// re-ranking pipeline against exhaustive full JOS-3 + CA-06 multiobjective evaluation on
/// complete deterministic small candidate spaces.
/// </summary>
public static class OptimizationBenchmarkRunner
{
    public static OptimizationBenchmarkReport RunSmallSpaceBenchmark(
        FastCalibrationParameters calibration,
        ModularGarmentCatalog? catalog = null,
        AnthropometryProfile? anthropometry = null,
        SensationPreferenceInterval? preferenceTarget = null,
        int shortlistTopK = 8,
        double durationSec = 1800.0,
        double fullSimulationDtSec = 60.0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        if (shortlistTopK < 3)
            throw new ArgumentOutOfRangeException(nameof(shortlistTopK), "ShortlistTopK must be at least 3.");

        var cat = catalog ?? DefaultModularCatalog.V1;
        var profile = anthropometry ?? AnthropometryProfile.ReferenceAdultV1;
        var target = preferenceTarget ?? PreferenceIntervalEvaluator.FromPreset(ComfortPreset.Neutral);
        var activity = ActivityCatalog.DefaultV1.Get("act.brisk_walk");

        var stamp = new ClothingAdvisorVersionStamp("sci-spec-v1", cat.Anatomy.Version, cat.Version,
            Physics.OutfitPhysicsEvaluation.PhysicsVersion, Jos3Solver.CurrentModelVersion, CatalogSourceRegistry.RegistryVersion,
            profile.ProfileId);

        // Build a compact deterministic variant pool spanning warm to cold windy regimes
        // (including insulated handwear so -6 C windy scenarios have physiologically feasible outfits).
        var archetypePool = new[]
        {
            "top.tshirt_crew",
            "base.thermal_top_mid",
            "mid.sweater_crew_mid",
            "mid.fleece_fullzip_200",
            "outer.rain_shell_3l",
            "outer.winter_parka_mid",
            "trousers.shorts_casual",
            "trousers.jeans_mid",
            "socks.crew_cotton",
            "footwear.canvas_sneakers",
            "acc.gloves_fleece"
        };

        var variants = archetypePool
            .Select(id => VariantGeometryResolver.TryResolve(cat, id).Variant!)
            .ToArray();
        var byId = variants.ToDictionary(variant => variant.ArchetypeId, StringComparer.Ordinal);
        var oneGlove = VariantGeometryResolver.TryResolve(cat, "acc.gloves_fleece", asymmetricSideOverride: BodySide.Right).Variant!;

        var availProfile = new ClothingAvailabilityProfile(
            "Benchmark Profile",
            cat.Version,
            new AvailabilityRuleSet("bench-profile", "1.0", Array.Empty<AvailabilityRule>()));
        var cases = new[]
        {
            (Regime: ReferenceSimulationDataset.DefaultWeatherRegimes[0], Phased: false),
            (Regime: ReferenceSimulationDataset.DefaultWeatherRegimes[2], Phased: false),
            (Regime: ReferenceSimulationDataset.DefaultWeatherRegimes[4], Phased: false),
            (Regime: ReferenceSimulationDataset.DefaultWeatherRegimes[2], Phased: true)
        };

        var scenarios = new List<OptimizationScenarioBenchmark>(cases.Length);
        var cache = new FastEvaluationCache(maxEntries: 2048);

        foreach (var (regime, phased) in cases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var env = regime.Environment with { WalkingSpeedMs = activity.NominalWalkingSpeedMs };
            IReadOnlyList<OptimizationPhaseSpec> phases = phased
                ? [new("indoor", durationSec / 3, new Physics.ClothingPhysicsEnvironment(22, 22, 50, 0.1),
                    ActivityCatalog.DefaultV1.Get("act.office_sedentary")), new("outdoor", durationSec, env, activity)]
                : [new("exposure", durationSec, env, activity)];
            var scenarioProfile = phased
                ? new ClothingAvailabilityProfile("Asymmetric commute", cat.Version, new AvailabilityRuleSet("bench-phased", "1",
                    [new("right-glove", AvailabilityRuleKind.Require, new(oneGlove.ArchetypeId, exactVariantKey: oneGlove.CanonicalKey))]))
                : availProfile;
            var resolved = AvailabilityScenario.Resolve(cat, phased ? [.. variants, oneGlove] : variants,
                scenarioProfile, DateTimeOffset.UnixEpoch);
            var constraints = new OptimizationConstraintSpec(resolved, eligibilityGate: EligibilityGateMode.ResearchCheckpointFixtureOnly);
            var options = new CandidateSearchOptions(MaxGeneratedCandidates: 512, ShortlistTopK: shortlistTopK,
                LocalOptions: new LocalCombinationOptions(RequireFootwear: true));
            var request = new OutfitOptimizationRequest(cat, constraints, phases, stamp, profile, target, calibration,
                SearchOptions: options, FullSimulationDtSec: fullSimulationDtSec);
            var phaseConstraints = OutfitConstraintEngine.ResolvePhases(cat, constraints, phases, requireFootwear: true);
            var effectiveStamp = OutfitOptimizationPipeline.StampAvailability(request, phaseConstraints);

            // Independent fixture geometry: enumerate the Cartesian product before compatibility or search limits.
            var exhaustiveSw = Stopwatch.StartNew();
            var referenceSlots = new List<RankedOutfitCandidate>();
            int enumerated = 0;
            var combinations =
                from topl in new[] { byId["top.tshirt_crew"], byId["base.thermal_top_mid"] }
                from mid in new GarmentVariant?[] { null, byId["mid.sweater_crew_mid"], byId["mid.fleece_fullzip_200"] }
                from shell in new GarmentVariant?[] { null, byId["outer.rain_shell_3l"] }
                from coat in new GarmentVariant?[] { null, byId["outer.winter_parka_mid"] }
                from leg in new[] { byId["trousers.shorts_casual"], byId["trousers.jeans_mid"] }
                from socks in new GarmentVariant?[] { null, byId["socks.crew_cotton"] }
                from glove in new GarmentVariant?[] { null, phased ? oneGlove : byId["acc.gloves_fleece"] }
                select new GarmentVariant?[] { topl, mid, shell, coat, leg, socks, byId["footwear.canvas_sneakers"], glove };
            foreach (var combination in combinations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                enumerated++;
                var kit = LocalCombinationGenerator.InstantiateCanonical(cat, combination.OfType<GarmentVariant>().ToArray());
                var schedule = DynamicTransitionPlanner.Plan(cat, kit, phases, options.TransitionOptions, phaseConstraints, cancellationToken);
                if (!schedule.IsValid)
                    continue;
                var evaluation = OutfitConstraintEngine.EvaluateSchedule(cat, schedule, phases, phaseConstraints, cancellationToken: cancellationToken);
                if (!evaluation.IsFeasible)
                    continue;
                var candidate = new AssembledCandidate($"ref-{enumerated:D4}", OutfitCompositionKey.Compute(kit), kit, schedule, evaluation);
                if (OutfitOptimizationPipeline.VerifyCandidate(request, candidate, phaseConstraints, effectiveStamp, cancellationToken).Candidate is { } verified)
                    referenceSlots.Add(verified);
            }
            exhaustiveSw.Stop();
            var trueRanked = MultiObjectiveRanker.RankFeasible(referenceSlots);

            // Use the same search and verifier as the pipeline and retain each stage's denominator.
            var prunedSw = Stopwatch.StartNew();
            var search = CandidateSearchEngine.SearchCore(cat, constraints, phases, effectiveStamp, profile, target, calibration,
                cache, null, null, options, cancellationToken, phaseConstraints);
            var pruned = MultiObjectiveRanker.RankFeasible(search.ShortlistedForFullSimulation.Select(candidate =>
                OutfitOptimizationPipeline.VerifyCandidate(request, candidate, phaseConstraints, effectiveStamp, cancellationToken).Candidate)
                .OfType<RankedOutfitCandidate>());
            prunedSw.Stop();

            var generated = search.GeneratedCompositionKeys!.ToHashSet(StringComparer.Ordinal);
            var structural = search.FeasibleCandidates.Select(c => c.CompositionKey).ToHashSet(StringComparer.Ordinal);
            var shortlist = search.ShortlistedForFullSimulation.Select(c => c.CompositionKey).ToHashSet(StringComparer.Ordinal);
            var prunedSet = pruned.Select(c => c.CompositionKey).ToHashSet(StringComparer.Ordinal);

            bool top1Hit = trueRanked.Count > 0 && prunedSet.Contains(trueRanked[0].CompositionKey);
            var trueTop3 = trueRanked.Take(Math.Min(3, trueRanked.Count)).ToArray();
            double top3Recall = trueTop3.Length == 0
                ? double.NaN
                : trueTop3.Count(c => prunedSet.Contains(c.CompositionKey)) / (double)trueTop3.Length;

            double regret = trueRanked.Count > 0 && pruned.Count > 0
                ? Math.Max(0.0, pruned[0].CompositeScore - trueRanked[0].CompositeScore)
                : double.NaN;

            double speedup = exhaustiveSw.Elapsed.TotalMilliseconds / Math.Max(0.001, prunedSw.Elapsed.TotalMilliseconds);

            scenarios.Add(new OptimizationScenarioBenchmark(
                phased ? "wx.phased_asymmetric" : regime.RegimeId,
                trueRanked.Count,
                shortlist.Count,
                top1Hit,
                top3Recall,
                regret,
                exhaustiveSw.Elapsed.TotalMilliseconds,
                prunedSw.Elapsed.TotalMilliseconds,
                speedup,
                trueRanked.FirstOrDefault()?.CompositionKey ?? string.Empty,
                pruned.FirstOrDefault()?.CompositionKey ?? string.Empty,
                enumerated,
                trueRanked.Count(c => !generated.Contains(c.CompositionKey)),
                trueRanked.Count(c => generated.Contains(c.CompositionKey) && !structural.Contains(c.CompositionKey)),
                trueRanked.Count(c => structural.Contains(c.CompositionKey) && !shortlist.Contains(c.CompositionKey)),
                trueRanked.Count(c => shortlist.Contains(c.CompositionKey) && !prunedSet.Contains(c.CompositionKey))));
        }

        double totalExhaustive = scenarios.Sum(s => s.ExhaustiveElapsedMs);
        double totalPruned = Math.Max(0.001, scenarios.Sum(s => s.PrunedPipelineElapsedMs));

        return new OptimizationBenchmarkReport(
            OptimizationVersions.EngineVersion,
            calibration.CalibrationVersion,
            RankingScaleSpec.DefaultV1.Version,
            scenarios.Average(s => s.TrueTop1Recalled ? 1.0 : 0.0),
            scenarios.Average(s => s.TrueTop3RecallRate),
            scenarios.Max(s => double.IsFinite(s.PrimaryCompositeScoreRegret) ? s.PrimaryCompositeScoreRegret : 0.0),
            totalExhaustive / totalPruned,
            new ReadOnlyCollection<OptimizationScenarioBenchmark>(scenarios),
            Array.AsReadOnly(
            [
                "Benchmark uses deterministic research-mode checkpoint eligibility (EligibilityGateMode.ResearchCheckpointFixtureOnly); production eligibility remains governed by #197.",
                "Wall-clock timing is diagnostic on current hardware; recall and regret are the deterministic quality gates."
            ]));
    }
}

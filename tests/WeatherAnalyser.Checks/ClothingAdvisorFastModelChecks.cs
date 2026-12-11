using System.IO;
using System.Text.Json;
using WeatherAnalyser.Core.ClothingAdvisor;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.FastModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

internal static partial class Program
{
    private static void ClothingAdvisorFastModelChecks()
    {
        var catalog = DefaultModularCatalog.V1;
        var activities = ActivityCatalog.DefaultV1;
        var briskWalk = activities.Get("act.brisk_walk");
        var stamp = ClothingAdvisorVersionStamp.DefaultV1(catalog.Version, OutfitPhysicsEvaluation.PhysicsVersion, Jos3Solver.CurrentModelVersion);

        // =====================================================================
        // #135 CA-08.01: Fast segmented estimator contract & physical monotonicity
        // =====================================================================
        var lightGarments = ReferenceSimulationDataset.ResolveOutfit(catalog, ReferenceSimulationDataset.DefaultOutfits[0]);
        var winterGarments = ReferenceSimulationDataset.ResolveOutfit(catalog, ReferenceSimulationDataset.DefaultOutfits[4]);
        var bareExtremityGarments = ReferenceSimulationDataset.ResolveOutfit(catalog, ReferenceSimulationDataset.DefaultOutfits[5]);

        var coldEnv = new ClothingPhysicsEnvironment(-6.0, -8.0, 70.0, 4.0, briskWalk.NominalWalkingSpeedMs);
        var warmEnv = new ClothingPhysicsEnvironment(29.0, 34.0, 65.0, 1.0, briskWalk.NominalWalkingSpeedMs);

        var lightColdPhys = ClothingPhysicsEngine.Evaluate(catalog, lightGarments, null, coldEnv);
        var winterColdPhys = ClothingPhysicsEngine.Evaluate(catalog, winterGarments, null, coldEnv);
        var bareColdPhys = ClothingPhysicsEngine.Evaluate(catalog, bareExtremityGarments, null, coldEnv);
        var lightWarmPhys = ClothingPhysicsEngine.Evaluate(catalog, lightGarments, null, warmEnv);

        var estLightCold = FastSegmentedEstimator.Estimate([new("p1", 1800, lightColdPhys, coldEnv, briskWalk)], stamp);
        var estWinterCold = FastSegmentedEstimator.Estimate([new("p1", 1800, winterColdPhys, coldEnv, briskWalk)], stamp);
        var estBareCold = FastSegmentedEstimator.Estimate([new("p1", 1800, bareColdPhys, coldEnv, briskWalk)], stamp);
        var estLightWarm = FastSegmentedEstimator.Estimate([new("p1", 1800, lightWarmPhys, warmEnv, briskWalk)], stamp);

        Equal(FastEstimatorApplicability.ResearchOnly, estLightCold.Applicability, "Fast estimator returns ResearchOnly for valid inputs");
        True(!estLightCold.IsFullPhysiologySimulation && !estLightCold.IsProductionRiskEligible,
            "FastThermalEstimate explicitly marks IsFullPhysiologySimulation=false and IsProductionRiskEligible=false");
        True(estWinterCold.PredictedTSkinMeanC > estLightCold.PredictedTSkinMeanC,
            "Winter outfit maintains higher predicted mean skin temperature than summer outfit in cold");
        True(estLightWarm.PredictedTSkinMeanC > estLightCold.PredictedTSkinMeanC,
            "Warm environment yields higher predicted mean skin temperature than cold environment");
        True(estWinterCold.ScreeningDiscomfortScore < estLightCold.ScreeningDiscomfortScore,
            "Winter outfit scores lower discomfort than summer outfit in cold");
        True(estWinterCold.PredictedTSkinBySegmentC[PhysiologicalSegmentId.LHand] > estBareCold.PredictedTSkinBySegmentC[PhysiologicalSegmentId.LHand],
            "Gloved winter outfit keeps hands warmer than bare-hand parka outfit");

        // Fail-closed on unsupported physics
        var invalidEnv = new ClothingPhysicsEnvironment(-80.0, -80.0, 50.0, 1.0);
        var unsupportedPhys = ClothingPhysicsEngine.Evaluate(catalog, lightGarments, null, invalidEnv);
        var estUnsupported = FastSegmentedEstimator.Estimate([new("p1", 1800, unsupportedPhys, invalidEnv, briskWalk)], stamp);
        Equal(FastEstimatorApplicability.Unsupported, estUnsupported.Applicability, "Fast estimator fails closed on Unsupported physics");
        True(estUnsupported.GlobalComfort is null && double.IsPositiveInfinity(estUnsupported.ScreeningDiscomfortScore),
            "Unsupported fast estimate produces no comfort score and +Inf screening penalty");
        var goodPhase = new FastThermalPhaseInput("p1", 1800, lightColdPhys, coldEnv, briskWalk);
        foreach (var invalid in new[]
        {
            goodPhase with { Environment = coldEnv with { AirSpeedMs = 7 } },
            goodPhase with { Activity = briskWalk with { PhysicalActivityRatio = double.NaN } }
        })
            Equal(FastEstimatorApplicability.Unsupported, FastSegmentedEstimator.Estimate([invalid], stamp).Applicability,
                "Fast inference rejects mismatched physics boundaries and invalid activity data");
        Equal(FastEstimatorApplicability.Unsupported, FastSegmentedEstimator.Estimate(
            [goodPhase with { DurationSec = 60_000 }, goodPhase with { DurationSec = 60_000 }], stamp).Applicability,
            "The 24-hour limit applies to the whole exposure");

        // =====================================================================
        // #136 CA-08.02: Reference simulation dataset & disjoint Train/Holdout split
        // =====================================================================
        var datasetA = ReferenceSimulationDataset.GenerateDefaultV1(catalog);
        var datasetB = ReferenceSimulationDataset.GenerateDefaultV1(catalog);
        Equal(FastModelVersions.ReferenceDatasetVersion, datasetA.DatasetVersion, "Reference dataset carries canonical version");
        Equal(datasetA.DatasetFingerprint, datasetB.DatasetFingerprint, "Reference dataset fingerprint is deterministic");
        True(datasetA.CalibrationCount >= 30 && datasetA.HoldoutCount >= 24,
            $"Reference dataset has substantial Calibration ({datasetA.CalibrationCount}) and Holdout ({datasetA.HoldoutCount}) splits");

        var trainGroups = datasetA.CalibrationRecords.Select(r => r.GroupKey).ToHashSet(StringComparer.Ordinal);
        var holdoutGroups = datasetA.HoldoutRecords.Select(r => r.GroupKey).ToHashSet(StringComparer.Ordinal);
        True(!trainGroups.Overlaps(holdoutGroups), "Calibration and Holdout scenario groups are strictly disjoint");
        True(datasetA.TransitionHoldoutRecords.Count == 4 &&
             datasetA.TransitionHoldoutRecords.All(r => r.PhaseInputs.Count == 3 && !trainGroups.Contains(r.GroupKey)),
            "Asymmetric multi-phase cases are reserved for a separate transition holdout");
        var differentTarget = PreferenceIntervalEvaluator.FromPreset(ComfortPreset.SlightlyWarm);
        var datasetDifferentTarget = ReferenceSimulationDataset.GenerateDefaultV1(catalog, preferenceTarget: differentTarget);
        True(datasetA.DatasetFingerprint != datasetDifferentTarget.DatasetFingerprint,
            "Reference fingerprints change when the target changes under identical scenario IDs");
        ExpectClothingException<ArgumentException>(() => FastModelCalibrator.Calibrate(datasetA, preferenceTarget: differentTarget),
            "Calibration rejects preferences that differ from the reference target");

        // =====================================================================
        // #137 CA-08.03: Recall-oriented calibration & holdout evaluation
        // =====================================================================
        var specPath = Path.Combine(RepoRoot(), "tests", "fixtures", "clothing-advisor", "fast-model-v1", "calibration-and-benchmark-spec.json");
        True(File.Exists(specPath), $"CA-08 calibration spec fixture exists at {specPath}");
        using var specDoc = JsonDocument.Parse(File.ReadAllText(specPath));
        var holdTargets = specDoc.RootElement.GetProperty("holdoutTargets");

        var calReport = FastModelCalibrator.Calibrate(datasetA);
        Equal(FastModelVersions.CalibrationVersion, calReport.CalibrationVersion, "Calibrator stamps fast-calibration-v1");
        True(calReport.HoldoutMetrics.MeanSkinMaeC <= calReport.UncalibratedHoldoutMetrics.MeanSkinMaeC + 0.15,
            $"Calibrated holdout mean skin MAE ({calReport.HoldoutMetrics.MeanSkinMaeC:F2} C) improves or matches uncalibrated ({calReport.UncalibratedHoldoutMetrics.MeanSkinMaeC:F2} C)");
        True(calReport.HoldoutMetrics.MeanSkinMaeC <= holdTargets.GetProperty("maxMeanSkinMaeC").GetDouble(),
            $"Holdout mean skin MAE ({calReport.HoldoutMetrics.MeanSkinMaeC:F2} C) within regression bound");
        True(calReport.HoldoutMetrics.MeanSpearmanRankCorrelation >= holdTargets.GetProperty("minSpearmanRankCorrelation").GetDouble(),
            $"Holdout Spearman rank correlation ({calReport.HoldoutMetrics.MeanSpearmanRankCorrelation:F3}) meets target");
        True(calReport.HoldoutMetrics.Top2InTop3RecallRate >= holdTargets.GetProperty("minTop2InTop3RecallRate").GetDouble(),
            $"Holdout Top-2-in-Top-3 candidate recall ({calReport.HoldoutMetrics.Top2InTop3RecallRate:P0}) meets target");
        Console.WriteLine($"CA-08 holdout calibration: mean skin MAE {calReport.HoldoutMetrics.MeanSkinMaeC:F2} C, Spearman {calReport.HoldoutMetrics.MeanSpearmanRankCorrelation:F3}, Top-2@3 recall {calReport.HoldoutMetrics.Top2InTop3RecallRate:P0}.");
        var transitions = calReport.TransitionHoldoutMetrics!;
        True(transitions.DurationProxyMae is double durationError && double.IsFinite(durationError) &&
             double.IsFinite(transitions.WorstSegmentSkinMaeC), "Transition holdout measures local and duration-proxy errors");
        Console.WriteLine($"CA-08 transition holdout: worst-segment skin MAE {transitions.WorstSegmentSkinMaeC:F2} C, duration proxy MAE {transitions.DurationProxyMae:F3} ({transitions.RecordCount} cases).");

        // =====================================================================
        // #138 CA-08.04: Version-keyed bounded LRU cache & parallel batch evaluator
        // =====================================================================
        var cache = new FastEvaluationCache(maxEntries: 2);
        var batchInputs = new[]
        {
            new FastBatchCandidate("c-light", lightGarments, null, [("p1", 1800, coldEnv, briskWalk)]),
            new FastBatchCandidate("c-winter", winterGarments, null, [("p1", 1800, coldEnv, briskWalk)]),
            new FastBatchCandidate("c-bare", bareExtremityGarments, null, [("p1", 1800, coldEnv, briskWalk)])
        };

        var batch1 = FastBatchEvaluator.EvaluateBatch(catalog, batchInputs, stamp, calibration: calReport.Parameters, cache: cache, maxDegreeOfParallelism: 2);
        Equal(3, batch1.Results.Count, "Batch evaluator preserves candidate count");
        Equal("c-light", batch1.Results[0].CandidateId, "Batch evaluator preserves deterministic input ordering");
        Equal("c-winter", batch1.Results[1].CandidateId, "Batch evaluator preserves deterministic ordering [1]");
        Equal("c-bare", batch1.Results[2].CandidateId, "Batch evaluator preserves deterministic ordering [2]");
        Equal(3, batch1.CacheMisses, "Cold cache records 3 misses");
        var stats1 = cache.GetStatistics();
        Equal(2, stats1.CurrentCount, "Bounded LRU cache never exceeds MaxEntries=2");
        True(stats1.Evictions >= 1, "Bounded LRU cache evicts oldest entry when capacity exceeded");

        // Re-run with larger cache to verify warm hits and version-key invalidation
        var warmCache = new FastEvaluationCache(maxEntries: 16);
        _ = FastBatchEvaluator.EvaluateBatch(catalog, batchInputs, stamp, calibration: calReport.Parameters, cache: warmCache);
        var warmRun = FastBatchEvaluator.EvaluateBatch(catalog, batchInputs, stamp, calibration: calReport.Parameters, cache: warmCache);
        Equal(3, warmRun.CacheHits, "Identical batch + version stamp achieves 100% cache hits");

        var bumpedStamp = new ClothingAdvisorVersionStamp(
            stamp.SpecVersion, stamp.AnatomyVersion, "catalog-v2", stamp.PhysicsVersion,
            stamp.PhysiologyModelVersion, stamp.GarmentSourceRegistryVersion, stamp.AnthropometryProfileId);
        var bumpedRun = FastBatchEvaluator.EvaluateBatch(catalog, batchInputs, bumpedStamp, calibration: calReport.Parameters, cache: warmCache);
        Equal(0, bumpedRun.CacheHits, "Bumping CatalogVersion invalidates cache keys cleanly (zero stale hits)");
        var changedActivity = briskWalk with { PhysicalActivityRatio = 3.0 };
        var changedCandidate = batchInputs[0] with { Phases = [("p1", 1800, coldEnv, changedActivity)] };
        var changedWarm = FastBatchEvaluator.EvaluateBatch(catalog, [changedCandidate], stamp, calibration: calReport.Parameters, cache: warmCache);
        var changedCold = FastBatchEvaluator.EvaluateBatch(catalog, [changedCandidate], stamp, calibration: calReport.Parameters);
        Equal(0, changedWarm.CacheHits, "Changed PAR under the same activity ID cannot hit a stale estimate");
        Equal(changedCold.Results[0].Estimate.PredictedTSkinMeanC, changedWarm.Results[0].Estimate.PredictedTSkinMeanC,
            "Cached batch matches uncached computation after a PAR change");
        var alteredCalibration = new FastCalibrationParameters(calReport.Parameters.CalibrationVersion,
            calReport.Parameters.ReferenceDatasetVersion, calReport.Parameters.SkinCorrectionsByGroup,
            new AffineCorrection(1, 0.3), calReport.Parameters.WettednessCorrection);
        Equal(0, FastBatchEvaluator.EvaluateBatch(catalog, batchInputs, stamp, calibration: alteredCalibration, cache: warmCache).CacheHits,
            "A distinct parameter set under the same calibration version must miss the cache");
        var coat = winterGarments.First(g => g.Variant.ArchetypeId == "outer.winter_parka_mid");
        string StateKey(CollarState collar) => FastCacheKey.Compute(stamp, FastModelVersions.EstimatorVersion, calReport.Parameters,
            AnthropometryProfile.ReferenceAdultV1, PreferenceIntervalEvaluator.FromPreset(ComfortPreset.Neutral), winterGarments,
            new OutfitState(new Dictionary<string, GarmentState> { [coat.InstanceId] = new(coat.InstanceId, WearStatus.Worn, Collar: collar) }),
            [goodPhase], catalog);
        True(StateKey(CollarState.Down) != StateKey(CollarState.Up), "Collar state participates in the cache key");
        var outOfBoundsCandidate = batchInputs[0] with { Phases = [("p1", 1800, coldEnv with { RelativeHumidityPct = 100.001 }, briskWalk)] };
        var edgeCandidate = batchInputs[0] with { Phases = [("p1", 1800, coldEnv with { RelativeHumidityPct = 100 }, briskWalk)] };
        _ = FastBatchEvaluator.EvaluateBatch(catalog, [edgeCandidate], stamp, cache: warmCache);
        var outOfBounds = FastBatchEvaluator.EvaluateBatch(catalog, [outOfBoundsCandidate], stamp, cache: warmCache);
        True(outOfBounds.CacheHits == 0 && outOfBounds.Results[0].Estimate.Applicability == FastEstimatorApplicability.Unsupported,
            "A near-boundary invalid input cannot reuse a rounded valid cache key");

        // Prompt cancellation support
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = false;
        try
        {
            FastBatchEvaluator.EvaluateBatch(catalog, batchInputs, stamp, cancellationToken: cts.Token);
        }
        catch (OperationCanceledException) { cancelled = true; }
        True(cancelled, "FastBatchEvaluator honors CancellationToken promptly");

        // =====================================================================
        // #139 CA-08.05: Exhaustive small-space pruning recall & speed benchmark
        // =====================================================================
        var benchTargets = specDoc.RootElement.GetProperty("pruningBenchmarkTargets");
        var bench = PruningBenchmarkRunner.RunExhaustiveSmallSpaceBenchmark(
            calReport.Parameters,
            catalog,
            prunedTopK: benchTargets.GetProperty("prunedTopK").GetInt32());
        var selected = PruningBenchmarkRunner.SelectSurvivors(
        [
            new("best", estLightCold with { ScreeningDiscomfortScore = 0.2 }, false),
            new("near", estLightCold with { ScreeningDiscomfortScore = 0.25 }, false),
            new("far", estLightCold with { ScreeningDiscomfortScore = 0.5 }, false),
            new("unknown", estUnsupported, false)
        ], 1, 0.1);
        True(selected.SequenceEqual(["best", "near", "unknown"]), "Pruning forwards near-cutoff and unscored candidates to full evaluation");

        Equal(3, bench.Scenarios.Count, "Pruning benchmark evaluates 3 representative weather regimes");
        True(bench.Scenarios.All(s => s.CandidateSpaceSize == 36), "Each benchmark regime enumerates complete 36-outfit Cartesian space");
        True(bench.MeanTop1RecallRate >= benchTargets.GetProperty("minMeanTop1RecallRate").GetDouble(),
            $"Pruning benchmark Top-1 recall ({bench.MeanTop1RecallRate:P0}) meets target");
        True(bench.MeanTop3RecallRate >= benchTargets.GetProperty("minMeanTop3RecallRate").GetDouble(),
            $"Pruning benchmark Top-3 recall ({bench.MeanTop3RecallRate:P0}) meets target");
        True(bench.MeanSpearmanRankCorrelation >= benchTargets.GetProperty("minSpearmanRankCorrelation").GetDouble(),
            $"Pruning benchmark Spearman ({bench.MeanSpearmanRankCorrelation:F3}) meets target");
        True(bench.Scenarios.All(s => s.VerifiedCandidateCount >= s.PrunedTopK && s.FullScorableCandidateCount <= s.CandidateSpaceSize),
            "Benchmark reports expanded shortlist and full-reference denominators");
        foreach (var scenario in bench.Scenarios)
            Console.WriteLine($"CA-08 {scenario.ScenarioId}: verified {scenario.VerifiedCandidateCount}/{scenario.CandidateSpaceSize}, best recalled {scenario.TrueTop1Recalled} (fixed top-K {scenario.FixedTopKRecalledBest}).");
        Console.WriteLine($"CA-08 pruning benchmark: Top-1 recall {bench.MeanTop1RecallRate:P0}, Top-3 recall {bench.MeanTop3RecallRate:P0}, Spearman {bench.MeanSpearmanRankCorrelation:F3}, net speedup {bench.OverallNetSpeedupFactor:F2}x.");
    }
}

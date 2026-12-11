using System.Collections.ObjectModel;
using System.Diagnostics;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.FastModel;

public sealed record PruningScenarioBenchmark(
    string ScenarioId,
    int CandidateSpaceSize,
    int PrunedTopK,
    bool TrueTop1Recalled,
    double TrueTop3RecallRate,
    double SpearmanRankCorrelation,
    double ExhaustiveElapsedMs,
    double FastScreenElapsedMs,
    double VerifySurvivorsElapsedMs,
    double NetSpeedupFactor,
    string TrueBestCandidateId,
    string FastBestCandidateId,
    int VerifiedCandidateCount,
    int FullScorableCandidateCount,
    int FastFallbackCount,
    bool FixedTopKRecalledBest);

public sealed record PruningBenchmarkReport(
    string EstimatorVersion,
    string CalibrationVersion,
    int PrunedTopK,
    double MeanTop1RecallRate,
    double MeanTop3RecallRate,
    double MeanSpearmanRankCorrelation,
    double TotalExhaustiveElapsedMs,
    double TotalPrunedPipelineElapsedMs,
    double OverallNetSpeedupFactor,
    IReadOnlyList<PruningScenarioBenchmark> Scenarios,
    IReadOnlyList<string> Limitations);

/// <summary>
/// CA-08.05 (#139): Benchmarks fast-model screening and pruning against exhaustive full JOS-3 + CA-06
/// evaluation on complete small candidate spaces to measure candidate recall and net wall-clock speedup.
/// </summary>
public static class PruningBenchmarkRunner
{
    /// <summary>Shortlists finite estimates near the cutoff and forwards unscored candidates to full evaluation.</summary>
    public static IReadOnlyList<string> SelectSurvivors(IReadOnlyList<FastBatchCandidateResult> results, int topK, double margin)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topK);
        if (!double.IsFinite(margin) || margin < 0.0)
            throw new ArgumentOutOfRangeException(nameof(margin));

        var ranked = results.Where(IsScorable).OrderBy(r => r.Estimate.ScreeningDiscomfortScore)
            .ThenBy(r => r.CandidateId, StringComparer.Ordinal).ToArray();
        double cutoff = ranked.Length >= topK ? ranked[topK - 1].Estimate.ScreeningDiscomfortScore + margin : double.PositiveInfinity;
        return ranked.TakeWhile(r => r.Estimate.ScreeningDiscomfortScore <= cutoff).Select(r => r.CandidateId)
            .Concat(results.Where(r => !IsScorable(r)).Select(r => r.CandidateId).Order(StringComparer.Ordinal)).ToArray();
    }

    private static bool IsScorable(FastBatchCandidateResult result) =>
        result.Estimate.Applicability == FastEstimatorApplicability.ResearchOnly && double.IsFinite(result.Estimate.ScreeningDiscomfortScore);

    public static PruningBenchmarkReport RunExhaustiveSmallSpaceBenchmark(
        FastCalibrationParameters calibration,
        ModularGarmentCatalog? catalog = null,
        AnthropometryProfile? anthropometry = null,
        SensationPreferenceInterval? preferenceTarget = null,
        int prunedTopK = 6,
        double durationSec = 1800.0,
        double fullSimulationDtSec = 60.0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(calibration);
        if (prunedTopK < 3)
            throw new ArgumentOutOfRangeException(nameof(prunedTopK), "PrunedTopK must be at least 3 to measure Top-3 recall.");

        var cat = catalog ?? DefaultModularCatalog.V1;
        var profile = anthropometry ?? AnthropometryProfile.ReferenceAdultV1;
        var target = preferenceTarget ?? PreferenceIntervalEvaluator.FromPreset(ComfortPreset.Neutral);
        var activity = ActivityCatalog.DefaultV1.Get("act.brisk_walk");

        var stamp = new ClothingAdvisorVersionStamp(
            "sci-spec-v1",
            cat.Anatomy.Version,
            cat.Version,
            OutfitPhysicsEvaluation.PhysicsVersion,
            Jos3Solver.CurrentModelVersion,
            CatalogSourceRegistry.RegistryVersion,
            profile.ProfileId,
            "pruning-benchmark-v1");

        // Build a complete Cartesian small candidate space (2 base x 3 mid x 3 outer x 2 lower = 36 outfits)
        var baseTops = new[] { "top.tshirt_crew", "base.thermal_top_mid" };
        var midLayers = new string?[] { null, "mid.sweater_crew_mid", "mid.fleece_fullzip_200" };
        var outerLayers = new string?[] { null, "outer.rain_shell_3l", "outer.winter_parka_mid" };
        var lowerPairs = new[]
        {
            new[] { "trousers.shorts_casual", "socks.ankle_athletic", "footwear.canvas_sneakers" },
            new[] { "trousers.jeans_mid", "socks.crew_cotton", "footwear.chelsea_boots" }
        };

        var outfits = new List<(string Id, IReadOnlyList<GarmentInstance> Garments)>();
        var idx = 0;
        foreach (var b in baseTops)
        {
            foreach (var m in midLayers)
            {
                foreach (var o in outerLayers)
                {
                    foreach (var lower in lowerPairs)
                    {
                        var archIds = new List<string> { b };
                        if (m is not null) archIds.Add(m);
                        if (o is not null) archIds.Add(o);
                        archIds.AddRange(lower);

                        var id = $"cand-{idx:D2}";
                        var garments = ReferenceSimulationDataset.ResolveOutfit(cat, new ReferenceOutfitTemplate(id, id, archIds));
                        outfits.Add((id, garments));
                        idx++;
                    }
                }
            }
        }

        var benchmarkRegimes = new[]
        {
            ReferenceSimulationDataset.DefaultWeatherRegimes[0], // Cold Windy (-6 C)
            ReferenceSimulationDataset.DefaultWeatherRegimes[2], // Cool Overcast (10 C)
            ReferenceSimulationDataset.DefaultWeatherRegimes[4]  // Warm Humid (27 C)
        };

        var scenarioReports = new List<PruningScenarioBenchmark>(benchmarkRegimes.Length);
        var cache = new FastEvaluationCache(maxEntries: 2048);

        foreach (var regime in benchmarkRegimes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var env = regime.Environment with { WalkingSpeedMs = activity.NominalWalkingSpeedMs };
            var phaseSpec = new[] { ("exposure", durationSec, env, activity) };

            // 1. Exhaustive full JOS-3 + CA-06 evaluation
            var exhaustiveSw = Stopwatch.StartNew();
            var fullScores = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var (candId, garments) in outfits)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (EvaluateFull(garments) is double score)
                    fullScores[candId] = score;
            }
            exhaustiveSw.Stop();

            // 2. Fast batch screening
            var batchCandidates = outfits
                .Select(o => new FastBatchCandidate(o.Id, o.Garments, null, phaseSpec))
                .ToList();

            var fastBatch = FastBatchEvaluator.EvaluateBatch(
                cat, batchCandidates, stamp, profile, target, calibration, cache, cancellationToken: cancellationToken);

            var selectionSw = Stopwatch.StartNew();
            var survivors = SelectSurvivors(fastBatch.Results, prunedTopK, calibration.PruningSafetyMargin).ToHashSet(StringComparer.Ordinal);
            selectionSw.Stop();
            var fastRanked = fastBatch.Results
                .Where(IsScorable)
                .OrderBy(r => r.Estimate.ScreeningDiscomfortScore)
                .ThenBy(r => r.CandidateId, StringComparer.Ordinal)
                .ToList();
            double screeningMs = fastBatch.ElapsedMs + selectionSw.Elapsed.TotalMilliseconds;

            // 3. Measure full verification on top-K survivors only
            var verifySw = Stopwatch.StartNew();
            foreach (var (candId, garments) in outfits)
            {
                if (!survivors.Contains(candId))
                    continue;
                cancellationToken.ThrowIfCancellationRequested();
                _ = EvaluateFull(garments);
            }
            verifySw.Stop();

            // 4. Compute recall & rank correlation
            var trueRanked = fullScores
                .OrderBy(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => kv.Key)
                .ToList();

            var top1Hit = trueRanked.Count > 0 && survivors.Contains(trueRanked[0]);
            var top3True = trueRanked.Take(Math.Min(3, trueRanked.Count)).ToList();
            var top3Recall = top3True.Count == 0 ? double.NaN : top3True.Count(id => survivors.Contains(id)) / (double)top3True.Count;

            var aligned = fastRanked.Where(r => fullScores.ContainsKey(r.CandidateId)).ToArray();
            var alignedFast = aligned.Select(r => r.Estimate.ScreeningDiscomfortScore).ToArray();
            var alignedFull = aligned.Select(r => fullScores[r.CandidateId]).ToArray();
            var spearman = FastModelCalibrator.ComputeSpearmanRankCorrelation(alignedFast, alignedFull);

            var prunedTotalMs = Math.Max(0.001, screeningMs + verifySw.Elapsed.TotalMilliseconds);
            var speedup = exhaustiveSw.Elapsed.TotalMilliseconds / prunedTotalMs;

            scenarioReports.Add(new PruningScenarioBenchmark(
                regime.RegimeId,
                batchCandidates.Count,
                prunedTopK,
                top1Hit,
                top3Recall,
                spearman,
                exhaustiveSw.Elapsed.TotalMilliseconds,
                screeningMs,
                verifySw.Elapsed.TotalMilliseconds,
                speedup,
                trueRanked.FirstOrDefault() ?? string.Empty,
                fastRanked.FirstOrDefault()?.CandidateId ?? string.Empty,
                survivors.Count,
                fullScores.Count,
                fastBatch.Results.Count - fastRanked.Count,
                trueRanked.Count > 0 && fastRanked.Take(prunedTopK).Any(r => r.CandidateId == trueRanked[0])));

            double? EvaluateFull(IReadOnlyList<GarmentInstance> garments)
            {
                var physics = ClothingPhysicsEngine.Evaluate(cat, garments, null, env);
                if (physics.Applicability != PhysicsApplicabilityStatus.ResearchOnly)
                    return null;
                var step = ClothingPhysiologyCoupler.BuildCoupledStepInput(physics, env, activity, timeStepSec: fullSimulationDtSec);
                var sim = TransientSimulationRunner.Run([new TransientSimulationPhase("exposure", durationSec, step)], profile,
                    recordTrajectory: true, cancellationToken: cancellationToken);
                var comfort = ComfortAssessmentEngine.Evaluate(sim, target);
                double score = FastSegmentedEstimator.ComputeScreeningDiscomfortScore(comfort);
                return double.IsFinite(score) ? score : null;
            }
        }

        var totalExhaustive = scenarioReports.Sum(s => s.ExhaustiveElapsedMs);
        var totalPruned = Math.Max(0.001, scenarioReports.Sum(s => s.FastScreenElapsedMs + s.VerifySurvivorsElapsedMs));

        var limitations = new List<string>
        {
            "Small-space exhaustive benchmark (36 outfits x 3 regimes) verifies screening recall and relative speedup on current hardware; full-scale p95 latency targets are validated in CA-09 (#76).",
            "The verified shortlist expands by the calibrated research margin and includes candidates without a usable fast score. The margin is an empirical heuristic.",
            "Screening never establishes physiological eligibility. Per-scenario survivor counts expose cases where screening saves little or no full work."
        };

        return new PruningBenchmarkReport(
            FastModelVersions.EstimatorVersion,
            calibration.CalibrationVersion,
            prunedTopK,
            scenarioReports.Average(s => s.TrueTop1Recalled ? 1.0 : 0.0),
            scenarioReports.Average(s => s.TrueTop3RecallRate),
            scenarioReports.Average(s => s.SpearmanRankCorrelation),
            totalExhaustive,
            totalPruned,
            totalExhaustive / totalPruned,
            new ReadOnlyCollection<PruningScenarioBenchmark>(scenarioReports),
            new ReadOnlyCollection<string>(limitations));
    }
}

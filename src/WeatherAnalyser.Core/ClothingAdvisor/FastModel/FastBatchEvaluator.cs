using System.Collections.ObjectModel;
using System.Diagnostics;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.FastModel;

public sealed record FastBatchCandidate(
    string CandidateId,
    IReadOnlyList<GarmentInstance> Garments,
    OutfitState? OutfitState,
    IReadOnlyList<(string PhaseId, double DurationSec, ClothingPhysicsEnvironment Environment, ActivityDefinition Activity)> Phases,
    IReadOnlyList<OutfitState>? PhaseStates = null);

public sealed record FastBatchCandidateResult(
    string CandidateId,
    FastThermalEstimate Estimate,
    bool FromCache);

public sealed record FastBatchEvaluationResult(
    IReadOnlyList<FastBatchCandidateResult> Results,
    int CacheHits,
    int CacheMisses,
    double ElapsedMs);

/// <summary>
/// CA-08.04 (#138): Cancellation-aware, bounded-parallel batch evaluator for FastSegmentedEstimator
/// with version-keyed caching and deterministic output ordering.
/// </summary>
public static class FastBatchEvaluator
{
    public static FastBatchEvaluationResult EvaluateBatch(
        ModularGarmentCatalog catalog,
        IReadOnlyList<FastBatchCandidate> candidates,
        ClothingAdvisorVersionStamp versionStamp,
        AnthropometryProfile? anthropometry = null,
        SensationPreferenceInterval? preferenceTarget = null,
        FastCalibrationParameters? calibration = null,
        FastEvaluationCache? cache = null,
        int? maxDegreeOfParallelism = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(versionStamp);
        if (candidates.Any(candidate => candidate.PhaseStates is { } states && states.Count != candidate.Phases.Count))
            throw new ArgumentException("Candidate phase states must align with its exposure phases.", nameof(candidates));

        var sw = Stopwatch.StartNew();
        var profile = anthropometry ?? AnthropometryProfile.ReferenceAdultV1;
        var target = preferenceTarget ?? PreferenceIntervalEvaluator.FromPreset(ComfortPreset.Neutral);
        var cal = calibration ?? FastCalibrationParameters.UncalibratedIdentity;
        var dop = maxDegreeOfParallelism ?? Math.Clamp(Environment.ProcessorCount, 1, 8);
        if (dop < 1)
            throw new ArgumentOutOfRangeException(nameof(maxDegreeOfParallelism));

        var results = new FastBatchCandidateResult[candidates.Count];
        int hits = 0;
        int misses = 0;

        var options = new ParallelOptions
        {
            MaxDegreeOfParallelism = dop,
            CancellationToken = cancellationToken
        };

        Parallel.For(0, candidates.Count, options, i =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cand = candidates[i];

            bool canCache = cache is not null && cand.Phases.All(p => p.Activity is not null && p.Environment is not null);
            // Build phase inputs (evaluate clothing physics per phase only on cache miss if we check key first,
            // or compute lightweight key from raw phase environments + garment instances before physics!)
            var placeholderPhases = new FastThermalPhaseInput[cand.Phases.Count];
            for (var p = 0; p < cand.Phases.Count; p++)
            {
                var ph = cand.Phases[p];
                placeholderPhases[p] = new FastThermalPhaseInput(ph.PhaseId, ph.DurationSec, null!, ph.Environment, ph.Activity);
            }

            string? cacheKey = canCache
                ? FastCacheKey.Compute(versionStamp, FastModelVersions.EstimatorVersion, cal,
                    profile, target, cand.Garments, cand.OutfitState, placeholderPhases, catalog, cand.PhaseStates)
                : null;

            if (cache is not null && cacheKey is not null && cache.TryGet(cacheKey, out var cached) && cached is not null)
            {
                Interlocked.Increment(ref hits);
                results[i] = new FastBatchCandidateResult(cand.CandidateId, cached, FromCache: true);
                return;
            }

            Interlocked.Increment(ref misses);
            var fullPhases = new FastThermalPhaseInput[cand.Phases.Count];
            for (var p = 0; p < cand.Phases.Count; p++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ph = cand.Phases[p];
                var state = cand.PhaseStates is { } phaseStates ? phaseStates[p] : cand.OutfitState;
                var physics = ph.Environment is null ? null : ClothingPhysicsEngine.Evaluate(catalog, cand.Garments, state, ph.Environment);
                fullPhases[p] = new FastThermalPhaseInput(ph.PhaseId, ph.DurationSec, physics!, ph.Environment!, ph.Activity);
            }

            var est = FastSegmentedEstimator.Estimate(fullPhases, versionStamp, profile, target, cal, cancellationToken);
            if (cache is not null && cacheKey is not null)
                cache.Set(cacheKey, est);

            results[i] = new FastBatchCandidateResult(cand.CandidateId, est, FromCache: false);
        });

        sw.Stop();
        return new FastBatchEvaluationResult(
            Array.AsReadOnly(results),
            hits,
            misses,
            sw.Elapsed.TotalMilliseconds);
    }
}

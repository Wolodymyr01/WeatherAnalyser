using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.FastModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;
using WeatherAnalyser.Core.ClothingAdvisor.Weather;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

public enum OptimizationStatus
{
    Feasible = 0,
    Infeasible = 1
}

public enum OptimizationStage
{
    PreflightComplete = 0,
    FastScreeningComplete = 1,
    FullSimulationComplete = 2
}

public sealed record OptimizationProgressSnapshot(
    OptimizationStage Stage,
    int EvaluatedCandidateCount,
    int ShortlistCount,
    RankedOutfitCandidate? ProvisionalPrimary,
    double ElapsedMs);

public sealed record OutfitOptimizationRequest(
    ModularGarmentCatalog Catalog,
    OptimizationConstraintSpec Constraints,
    IReadOnlyList<OptimizationPhaseSpec> Phases,
    ClothingAdvisorVersionStamp VersionStamp,
    AnthropometryProfile? Anthropometry = null,
    SensationPreferenceInterval? PreferenceTarget = null,
    FastCalibrationParameters? FastCalibration = null,
    FastEvaluationCache? FastCache = null,
    RankingScaleSpec? RankingScales = null,
    ObjectiveWeights? ObjectiveWeights = null,
    CandidateSearchOptions? SearchOptions = null,
    NearNeighborPolicy? NearNeighborPolicy = null,
    ParetoSelectionPolicy? ParetoPolicy = null,
    double FullSimulationDtSec = TransientSimulationRunner.OracleParityStepSec,
    TransientSimulationPhase? PreConditioningPhase = null,
    int? MaxDegreeOfParallelism = null);

public sealed record OutfitOptimizationResult(
    OptimizationStatus Status,
    string EngineVersion,
    string RankingVersion,
    string FastCalibrationVersion,
    ClothingAdvisorVersionStamp VersionStamp,
    bool IsProductionEligible,
    RankedOutfitCandidate? Primary,
    IReadOnlyList<NearNeighborAlternative> NearNeighbors,
    IReadOnlyList<ParetoTradeOffAlternative> ParetoAlternatives,
    IReadOnlyList<AlternativeExplanation> Explanations,
    IReadOnlyList<RankedOutfitCandidate> AllVerifiedFeasibleCandidates,
    InfeasibilityReport? Infeasibility,
    int TotalAssembledCount,
    int FastFeasibleCount,
    int ShortlistedCount,
    int FullVerifiedCount,
    int FullRejectedBySafetyCount,
    double SearchElapsedMs,
    double FastScreenElapsedMs,
    double FullSimulationElapsedMs,
    double TotalElapsedMs,
    IReadOnlyList<string> Limitations,
    ObjectiveWeights? AppliedWeights = null,
    RankingScaleSpec? AppliedScales = null,
    IReadOnlyList<string>? CandidateFailures = null,
    NearNeighborPolicy? AppliedNearNeighborPolicy = null,
    ParetoSelectionPolicy? AppliedParetoPolicy = null);

/// <summary>
/// CA-09.09 (#153): End-to-end progressive outfit optimization pipeline:
/// Preflight (#145) -> Local combinations (#146) &amp; context (#147) &amp; transitions (#150) ->
/// Fast screening &amp; pruning (#148, #138, #139) -> Full JOS-3 transient simulation (#119, #120) &amp;
/// CA-06 comfort/risk gate (#126, #127) -> Multiobjective ranking (#149), near-neighbors (#151),
/// and diverse Pareto trade-offs + explanations (#152), with cancellation throughout.
/// </summary>
public static class OutfitOptimizationPipeline
{
    private static readonly IReadOnlyList<string> StandardLimitations = Array.AsReadOnly(
    [
        "Outfit optimization uses synthetic research physiology (JOS-3) and Tier D comfort models; no guarantee of safety or comfort.",
        "Production physiological risk eligibility remains disabled by default until #197 approves a validated scenario.",
        "Garment uncertainty is propagated as a non-probabilistic engineering sensitivity range, not a statistical confidence interval.",
        "Hard availability, physical, contextual, and safety constraints are never silently relaxed."
    ]);

    public static OutfitOptimizationResult Optimize(
        OutfitOptimizationRequest request,
        IProgress<OptimizationProgressSnapshot>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Catalog);
        ArgumentNullException.ThrowIfNull(request.Constraints);
        ArgumentNullException.ThrowIfNull(request.Phases);
        ArgumentNullException.ThrowIfNull(request.VersionStamp);
        if (request.Phases.Count == 0)
            throw new ArgumentException("At least one scenario phase is required.", nameof(request));
        if (!double.IsFinite(request.FullSimulationDtSec) || request.FullSimulationDtSec is <= 0.0 or > 600)
            throw new ArgumentOutOfRangeException(nameof(request), "FullSimulationDtSec must be finite in (0, 600].");
        if (request.Phases.Select(phase => phase.PhaseId).Distinct(StringComparer.Ordinal).Count() != request.Phases.Count)
            throw new ArgumentException("Optimization phase IDs must be unique.", nameof(request));

        var swTotal = Stopwatch.StartNew();
        cancellationToken.ThrowIfCancellationRequested();

        var cal = request.FastCalibration ?? FastCalibrationParameters.UncalibratedIdentity;
        var scales = request.RankingScales ?? RankingScaleSpec.DefaultV1;
        var weights = request.ObjectiveWeights ?? ObjectiveWeights.DefaultV1;
        var profile = request.Anthropometry ?? AnthropometryProfile.ReferenceAdultV1;
        var target = request.PreferenceTarget ?? PreferenceIntervalEvaluator.FromPreset(ComfortPreset.Neutral);
        var nearPolicy = request.NearNeighborPolicy ?? NearNeighborPolicy.DefaultV1;
        var paretoPolicy = request.ParetoPolicy ?? ParetoSelectionPolicy.DefaultV1;
        if (request.VersionStamp.AnthropometryProfileId != profile.ProfileId)
            throw new ArgumentException("The optimizer profile and the analysis version stamp must match.", nameof(request));
        var phaseConstraints = OutfitConstraintEngine.ResolvePhases(request.Catalog, request.Constraints, request.Phases,
            request.SearchOptions?.LocalOptions?.RequireFootwear == true);
        var stampedVersion = StampAvailability(request, phaseConstraints);

        // 1. Fail-fast preflight (#145)
        for (int i = 0; i < phaseConstraints.Count; i++)
        {
            var preflightFailure = OutfitConstraintEngine.RunPreflight(request.Catalog, phaseConstraints[i]);
            if (preflightFailure is null)
                continue;
            preflightFailure = preflightFailure with
            {
                BlockingReasons = Array.AsReadOnly(preflightFailure.BlockingReasons
                    .Select(reason => $"Phase '{request.Phases[i].PhaseId}': {reason}").ToArray())
            };
            swTotal.Stop();
            return WithPolicies(BuildInfeasibleResult(
                stampedVersion, scales.Version, cal.CalibrationVersion, preflightFailure,
                0, 0, 0, 0, 0, 0, 0, 0, swTotal.Elapsed.TotalMilliseconds));
        }

        progress?.Report(new OptimizationProgressSnapshot(
            OptimizationStage.PreflightComplete, 0, 0, null, swTotal.Elapsed.TotalMilliseconds));

        // 2. Candidate search, transition planning, and fast screening (#146, #147, #148, #150)
        var search = CandidateSearchEngine.SearchCore(
            request.Catalog,
            request.Constraints,
            request.Phases,
            stampedVersion,
            profile,
            target,
            cal,
            request.FastCache,
            scales,
            weights,
            request.SearchOptions,
            cancellationToken,
            phaseConstraints);

        if (search.ShortlistedForFullSimulation.Count == 0)
        {
            swTotal.Stop();
            var infeas = OutfitConstraintEngine.BuildPostSearchInfeasibilityReport(
                search.TotalAssembledCount == 0 ? InfeasibilityStage.NoValidLocalCombination :
                    search.RejectedEvaluations.Count == 0 && search.ScheduleFailures is { Count: > 0 }
                        ? InfeasibilityStage.NoFeasibleTransitionSchedule : InfeasibilityStage.NoFeasibleSearchCandidate,
                search.RejectedEvaluations,
                request.Constraints.Availability);
            if (search.ScheduleFailures is { Count: > 0 } scheduleFailures)
                infeas = infeas with { BlockingReasons = Array.AsReadOnly(scheduleFailures.Concat(infeas.BlockingReasons).Take(12).ToArray()) };
            return WithPolicies(BuildInfeasibleResult(
                stampedVersion, scales.Version, cal.CalibrationVersion, infeas,
                search.TotalAssembledCount, 0, 0, 0, 0,
                search.SearchElapsedMs, search.FastScreenElapsedMs, 0.0, swTotal.Elapsed.TotalMilliseconds));
        }

        progress?.Report(new OptimizationProgressSnapshot(
            OptimizationStage.FastScreeningComplete,
            search.FeasibleCandidates.Count,
            search.ShortlistedForFullSimulation.Count,
            request.Constraints.EligibilityGate == EligibilityGateMode.ResearchCheckpointFixtureOnly
                ? search.FastRankedCandidates.FirstOrDefault() : null,
            swTotal.Elapsed.TotalMilliseconds));

        // 3. Full JOS-3 transient simulation & CA-06 comfort/risk re-verification (#119, #120, #126, #127)
        var swFull = Stopwatch.StartNew();
        var shortlist = search.ShortlistedForFullSimulation;
        var dop = request.MaxDegreeOfParallelism ?? Math.Clamp(Environment.ProcessorCount, 1, 8);
        if (dop < 1)
            throw new ArgumentOutOfRangeException(nameof(request), "MaxDegreeOfParallelism must be at least 1.");

        var verifiedSlots = new RankedOutfitCandidate?[shortlist.Count];
        var fullFailedEvals = new OutfitConstraintEvaluation?[shortlist.Count];
        var solverFailures = new string?[shortlist.Count];

        var parallelOpts = new ParallelOptions
        {
            MaxDegreeOfParallelism = dop,
            CancellationToken = cancellationToken
        };

        Parallel.For(0, shortlist.Count, parallelOpts, i =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            (verifiedSlots[i], fullFailedEvals[i], solverFailures[i]) =
                VerifyCandidate(request, shortlist[i], phaseConstraints, stampedVersion, cancellationToken);
        });

        swFull.Stop();

        var verifiedFeasible = MultiObjectiveRanker.RankFeasible(verifiedSlots.OfType<RankedOutfitCandidate>());
        var failed = fullFailedEvals.OfType<OutfitConstraintEvaluation>().ToArray();
        int rejectedBySafety = failed.Count(evaluation => evaluation.PhysiologicalEligibility is { IsEligible: false });
        var solverReasons = solverFailures.OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (verifiedFeasible.Count == 0)
        {
            swTotal.Stop();
            var infeas = OutfitConstraintEngine.BuildPostSearchInfeasibilityReport(
                failed.Length > 0 ? InfeasibilityStage.PhysiologicalRiskGate : InfeasibilityStage.FullSimulationUnsupported,
                failed,
                request.Constraints.Availability);
            if (solverReasons.Length > 0)
                infeas = infeas with { BlockingReasons = Array.AsReadOnly(solverReasons.Concat(infeas.BlockingReasons).Take(12).ToArray()) };
            return WithPolicies(BuildInfeasibleResult(
                stampedVersion, scales.Version, cal.CalibrationVersion, infeas,
                search.TotalAssembledCount, search.FeasibleCandidates.Count, shortlist.Count,
                0, rejectedBySafety,
                search.SearchElapsedMs, search.FastScreenElapsedMs, swFull.Elapsed.TotalMilliseconds,
                swTotal.Elapsed.TotalMilliseconds) with { CandidateFailures = Array.AsReadOnly(solverReasons) });
        }

        // 4. Primary, near-neighbor alternatives (#151), Pareto trade-offs & explanations (#152)
        cancellationToken.ThrowIfCancellationRequested();
        var primary = verifiedFeasible[0];
        var nearNeighbors = AlternativeSelector.SelectNearNeighbors(
            primary, verifiedFeasible, weights, nearPolicy);
        var paretoAlternatives = ParetoFrontierAnalyzer.SelectDiverseTradeOffs(
            primary, verifiedFeasible, nearNeighbors, weights, paretoPolicy);

        var explanations = new List<AlternativeExplanation>(1 + nearNeighbors.Count + paretoAlternatives.Count)
        {
            RecommendationExplainer.ExplainPrimary(primary)
        };
        foreach (var nn in nearNeighbors)
            explanations.Add(RecommendationExplainer.ExplainNearNeighbor(primary, nn));
        foreach (var pa in paretoAlternatives)
            explanations.Add(RecommendationExplainer.ExplainParetoTradeOff(primary, pa));

        swTotal.Stop();
        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(new OptimizationProgressSnapshot(
            OptimizationStage.FullSimulationComplete,
            search.FeasibleCandidates.Count,
            shortlist.Count,
            primary,
            swTotal.Elapsed.TotalMilliseconds));

        return WithPolicies(new OutfitOptimizationResult(
            OptimizationStatus.Feasible,
            OptimizationVersions.EngineVersion,
            scales.Version,
            cal.CalibrationVersion,
            stampedVersion,
            primary.ConstraintEvaluation.IsProductionEligible,
            primary,
            nearNeighbors,
            paretoAlternatives,
            new ReadOnlyCollection<AlternativeExplanation>(explanations),
            verifiedFeasible,
            Infeasibility: null,
            search.TotalAssembledCount,
            search.FeasibleCandidates.Count,
            shortlist.Count,
            verifiedFeasible.Count,
            rejectedBySafety,
            search.SearchElapsedMs,
            search.FastScreenElapsedMs,
            swFull.Elapsed.TotalMilliseconds,
            swTotal.Elapsed.TotalMilliseconds,
            StandardLimitations,
            CandidateFailures: Array.AsReadOnly(solverReasons)));

        OutfitOptimizationResult WithPolicies(OutfitOptimizationResult result) => result with
        {
            AppliedWeights = weights,
            AppliedScales = scales,
            AppliedNearNeighborPolicy = nearPolicy,
            AppliedParetoPolicy = paretoPolicy
        };
    }

    internal static ClothingAdvisorVersionStamp StampAvailability(OutfitOptimizationRequest request,
        IReadOnlyList<OptimizationConstraintSpec> phaseConstraints)
    {
        var first = phaseConstraints[0].Availability;
        if (phaseConstraints.Any(spec => spec.Availability.AvailabilityVersion != first.AvailabilityVersion))
        {
            var identity = JsonSerializer.SerializeToUtf8Bytes(phaseConstraints.Select((spec, i) =>
                new { request.Phases[i].PhaseId, spec.Availability.AvailabilityVersion }));
            first = first with { AvailabilityVersion = $"availability-phases-v1:{Convert.ToHexString(SHA256.HashData(identity))}" };
        }
        return first.AttachToVersionStamp(request.VersionStamp);
    }

    internal static (RankedOutfitCandidate? Candidate, OutfitConstraintEvaluation? Rejection, string? SolverFailure) VerifyCandidate(
        OutfitOptimizationRequest request, AssembledCandidate candidate,
        IReadOnlyList<OptimizationConstraintSpec> phaseConstraints, ClothingAdvisorVersionStamp stamp, CancellationToken cancellationToken)
    {
        var schedule = candidate.Schedule;
        Jos3SimulationResult sim;
        PhysicsApplicabilityStatus applicability;
        IReadOnlyList<string> unsupported;
        try
        {
            var simPhases = DynamicTransitionPlanner.BuildTransientSimulationPhases(request.Catalog, schedule, request.Phases,
                request.FullSimulationDtSec, out applicability, out unsupported, stamp.WeatherDatasetIdentity, cancellationToken);
            if (applicability != PhysicsApplicabilityStatus.ResearchOnly || simPhases.Count != request.Phases.Count)
                return (null, null, $"Candidate '{candidate.CandidateId}': {string.Join(" ", unsupported)}");
            // A caller-supplied conditioning boundary without a state uses the candidate's initial state.
            var conditioning = request.PreConditioningPhase;
            if (conditioning is { OutfitState: null })
                conditioning = conditioning with { OutfitState = schedule.PhaseStates[0] };
            sim = TransientSimulationRunner.Run(simPhases, request.Anthropometry, conditioning, schedule.CapabilitiesByInstance,
                recordTrajectory: true, cancellationToken: cancellationToken);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return (null, null, $"Candidate '{candidate.CandidateId}': {exception.Message}");
        }

        var comfort = ComfortAssessmentEngine.Evaluate(sim, request.PreferenceTarget, request.Constraints.RiskPolicy,
            applicability, unsupported, request.Catalog.Anatomy);
        var evaluation = OutfitConstraintEngine.EvaluateSchedule(request.Catalog, schedule, request.Phases,
            phaseConstraints, comfort.Risk, cancellationToken);
        if (!evaluation.IsFeasible)
            return (null, evaluation, null);

        int representative = SelectRepresentativePhaseIndex(request.Phases);
        var uncertainty = GarmentUncertaintyPropagator.Propagate(request.Catalog, candidate.KitGarments,
            schedule.PhaseStates[representative], request.Phases[representative].Environment, stamp);
        var objectives = MultiObjectiveRanker.ComputeRawObjectivesFromFull(request.Catalog, candidate.KitGarments,
            comfort, schedule.Summary, uncertainty);
        return (MultiObjectiveRanker.ScoreCandidate(candidate.CandidateId, candidate.KitGarments, schedule, evaluation,
            objectives, true, comfort.Duration is null, request.RankingScales, request.ObjectiveWeights,
            fullComfortReport: comfort, uncertaintyReport: uncertainty), null, null);
    }

    private static int SelectRepresentativePhaseIndex(IReadOnlyList<OptimizationPhaseSpec> phases)
    {
        int bestIdx = 0;
        double maxDur = -1.0;
        for (int i = 0; i < phases.Count; i++)
        {
            if (phases[i].DurationSec > maxDur)
            {
                maxDur = phases[i].DurationSec;
                bestIdx = i;
            }
        }
        return bestIdx;
    }

    private static OutfitOptimizationResult BuildInfeasibleResult(
        ClothingAdvisorVersionStamp stamp,
        string rankingVersion,
        string calibrationVersion,
        InfeasibilityReport infeasibility,
        int assembled,
        int fastFeasible,
        int shortlisted,
        int fullVerified,
        int fullRejected,
        double searchMs,
        double fastMs,
        double fullMs,
        double totalMs) =>
        new(
            OptimizationStatus.Infeasible,
            OptimizationVersions.EngineVersion,
            rankingVersion,
            calibrationVersion,
            stamp,
            IsProductionEligible: false,
            Primary: null,
            Array.Empty<NearNeighborAlternative>(),
            Array.Empty<ParetoTradeOffAlternative>(),
            Array.Empty<AlternativeExplanation>(),
            Array.Empty<RankedOutfitCandidate>(),
            infeasibility,
            assembled,
            fastFeasible,
            shortlisted,
            fullVerified,
            fullRejected,
            searchMs,
            fastMs,
            fullMs,
            totalMs,
            StandardLimitations);
}

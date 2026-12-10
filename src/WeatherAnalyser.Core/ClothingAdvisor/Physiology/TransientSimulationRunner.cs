using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physiology;

public sealed record TransientSimulationPhase(
    string PhaseId,
    double DurationSec,
    Jos3StepInput StepInput,
    OutfitState? OutfitState = null);

public sealed record TimeStepConvergenceReport(
    double CoarseDtSec,
    double FineDtSec,
    double MaxCoreDiffC,
    double MaxMeanSkinDiffC,
    double MaxSegmentSkinDiffC,
    double FinalMeanSkinDiffC,
    bool MeetsSciSpecTargets);

/// <summary>
/// CA-05.07 (#119): Multi-phase transient simulation runner with explicit pre-conditioning,
/// StateTransitionValidator checks across phases, configurable dt (10 s default transient, 60 s parity),
/// and time-step convergence diagnostics.
/// </summary>
public static class TransientSimulationRunner
{
    public const double DefaultTransientStepSec = 10.0;
    public const double OracleParityStepSec = 60.0;
    internal const double MaxDurationSec = 24 * 60 * 60;
    internal const int MaxSteps = 86_400;
    internal const int MaxRecordedSteps = 20_000;

    public static Jos3SimulationResult Run(
        IReadOnlyList<TransientSimulationPhase> phases,
        AnthropometryProfile? anthropometry = null,
        TransientSimulationPhase? preConditioningPhase = null,
        IReadOnlyDictionary<string, ClothingStateCapabilities>? capabilitiesByInstance = null,
        bool recordTrajectory = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(phases);
        if (phases.Count == 0)
            throw new ArgumentException("At least one simulation phase is required.", nameof(phases));
        cancellationToken.ThrowIfCancellationRequested();

        var allPhases = preConditioningPhase is null ? phases : new[] { preConditioningPhase }.Concat(phases).ToArray();
        double executionDuration = 0.0, estimatedSteps = 0.0;
        foreach (var phase in allPhases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(phase);
            ArgumentNullException.ThrowIfNull(phase.StepInput);
            if (!double.IsFinite(phase.DurationSec) || phase.DurationSec <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(phases), $"Phase '{phase.PhaseId}' needs a finite positive duration.");
            executionDuration += phase.DurationSec;
            estimatedSteps += Math.Max(1.0, Math.Ceiling(phase.DurationSec / phase.StepInput.TimeStepSec - 1e-10));
        }
        if (executionDuration > MaxDurationSec || estimatedSteps > (recordTrajectory ? MaxRecordedSteps : MaxSteps))
            throw new ArgumentOutOfRangeException(nameof(phases), "Simulation exceeds the research duration or step budget.");

        bool hasOutfitStates = allPhases.Any(phase => phase.OutfitState is not null);
        OutfitState? previousState = null;
        foreach (var phase in allPhases)
        {
            if (phase.OutfitState is { } next)
            {
                if (capabilitiesByInstance is null)
                    throw new ArgumentException($"Missing garment capabilities for phase '{phase.PhaseId}'.", nameof(capabilitiesByInstance));
                var check = StateTransitionValidator.ValidateTransition(previousState ?? next, next, capabilitiesByInstance);
                if (!check.IsValid)
                    throw new InvalidOperationException($"Invalid outfit at phase '{phase.PhaseId}': {string.Join("; ", check.Errors)}");
            }
            else if (hasOutfitStates)
                throw new ArgumentException($"Phase '{phase.PhaseId}' lacks an outfit state in a stateful schedule.", nameof(phases));
            previousState = phase.OutfitState;
        }

        var solver = new Jos3Solver(anthropometry);
        double conditioningOffset = 0.0;
        Jos3StepOutput? last = null;
        var allSteps = new List<Jos3StepOutput>();
        if (preConditioningPhase is not null)
        {
            RunPhase(preConditioningPhase, capture: false);
            conditioningOffset = solver.ElapsedTimeSec;
        }

        foreach (var phase in phases)
            RunPhase(phase, recordTrajectory);

        if (!recordTrajectory && last is not null)
            allSteps.Add(last);

        var coupledPhases = allPhases.Select((phase, index) => phase.StepInput.DescribePhase(
            phase.PhaseId, preConditioningPhase is not null && index == 0, solver.ModelVersion, solver.Anthropometry.ProfileId))
            .OfType<PhysiologyPhaseProvenance>().ToArray();
        return new Jos3SimulationResult(
            solver.ModelVersion,
            solver.UpstreamAttribution,
            solver.Anthropometry.ProfileId,
            phases.Sum(phase => phase.DurationSec),
            phases[0].StepInput.TimeStepSec,
            last!,
            new ReadOnlyCollection<Jos3StepOutput>(allSteps),
            recordTrajectory,
            Array.AsReadOnly(coupledPhases));

        void RunPhase(TransientSimulationPhase phase, bool capture)
        {
            var input = phase.StepInput;
            var fullSteps = (int)Math.Floor(phase.DurationSec / input.TimeStepSec + 1e-10);
            for (var step = 0; step < fullSteps; step++)
                RunStep(input);
            var remainder = phase.DurationSec - fullSteps * input.TimeStepSec;
            if (remainder > 1e-9 || fullSteps == 0)
                RunStep(input.WithTimeStep(remainder));

            void RunStep(Jos3StepInput stepInput)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var output = solver.Step(stepInput);
                last = output with { ElapsedTimeSec = output.ElapsedTimeSec - conditioningOffset };
                if (capture)
                    allSteps.Add(last);
            }
        }
    }

    /// <summary>
    /// Evaluates time-step convergence between a coarse dt and fine dt at shared elapsed timestamps
    /// against sci-spec-v1 trajectory targets (core <= 0.05 C, mean skin <= 0.10 C, segment skin <= 0.30 C).
    /// </summary>
    public static TimeStepConvergenceReport EvaluateConvergence(
        IReadOnlyList<TransientSimulationPhase> basePhases,
        double coarseDtSec,
        double fineDtSec,
        AnthropometryProfile? anthropometry = null,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, ClothingStateCapabilities>? capabilitiesByInstance = null)
    {
        ArgumentNullException.ThrowIfNull(basePhases);
        if (!double.IsFinite(coarseDtSec) || !double.IsFinite(fineDtSec) ||
            coarseDtSec <= fineDtSec || fineDtSec <= 0.0 ||
            Math.Abs(coarseDtSec / fineDtSec - Math.Round(coarseDtSec / fineDtSec)) > 1e-9)
            throw new ArgumentException("Convergence requires a positive fine step that evenly divides the coarse step.");

        static IReadOnlyList<TransientSimulationPhase> WithDt(IReadOnlyList<TransientSimulationPhase> src, double dt) =>
            src.Select(p => p with
            {
                StepInput = p.StepInput.WithTimeStep(dt)
            }).ToList();

        var coarse = Run(WithDt(basePhases, coarseDtSec), anthropometry,
            capabilitiesByInstance: capabilitiesByInstance, cancellationToken: cancellationToken);
        var fine = Run(WithDt(basePhases, fineDtSec), anthropometry,
            capabilitiesByInstance: capabilitiesByInstance, cancellationToken: cancellationToken);

        int fineIndex = 0;
        double maxCore = 0.0, maxMeanSkin = 0.0, maxSegSkin = 0.0;

        foreach (var cs in coarse.Trajectory)
        {
            while (fineIndex < fine.Trajectory.Count && fine.Trajectory[fineIndex].ElapsedTimeSec < cs.ElapsedTimeSec - 1e-7)
                fineIndex++;
            if (fineIndex == fine.Trajectory.Count || Math.Abs(fine.Trajectory[fineIndex].ElapsedTimeSec - cs.ElapsedTimeSec) > 1e-7)
                throw new InvalidOperationException("The fine trajectory is missing a coarse observation time.");
            var fs = fine.Trajectory[fineIndex++];

            maxMeanSkin = Math.Max(maxMeanSkin, Math.Abs(cs.TSkinMeanC - fs.TSkinMeanC));
            maxCore = Math.Max(maxCore, Math.Abs(cs.TCentralBloodC - fs.TCentralBloodC));
            foreach (var segId in new[] { PhysiologicalSegmentId.Head, PhysiologicalSegmentId.Chest, PhysiologicalSegmentId.Pelvis })
                maxCore = Math.Max(maxCore, Math.Abs(cs.TCoreBySegmentC[segId] - fs.TCoreBySegmentC[segId]));
            foreach (var segId in Enum.GetValues<PhysiologicalSegmentId>())
                maxSegSkin = Math.Max(maxSegSkin, Math.Abs(cs.TSkinBySegmentC[segId] - fs.TSkinBySegmentC[segId]));
        }

        double finalMeanDiff = Math.Abs(coarse.FinalStep.TSkinMeanC - fine.FinalStep.TSkinMeanC);
        bool meets = maxCore <= 0.05 && maxMeanSkin <= 0.10 && maxSegSkin <= 0.30;
        return new TimeStepConvergenceReport(coarseDtSec, fineDtSec, maxCore, maxMeanSkin, maxSegSkin, finalMeanDiff, meets);
    }
}

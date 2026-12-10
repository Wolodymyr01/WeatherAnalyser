using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.Comfort;

/// <summary>
/// Unified CA-06 comfort, bounded compensation, duration discomfort, preference interval,
/// and independent physiological risk assessment engine (#121–#127).
/// </summary>
public static class ComfortAssessmentEngine
{
    private static readonly IReadOnlyList<string> StandardLimitations = Array.AsReadOnly(
    [
        "Local and global comfort use Zhang-inspired Tier D engineering approximations without independent calibration.",
        "Face (separate from Head) and Breath sub-regions are outside the 17-segment JOS-3 input contract and are explicitly reported as missing.",
        "Physiological risk gates are engineering screening bounds, not medical advice or a guarantee of comfort or safety."
    ]);

    public static ComfortAssessmentReport Evaluate(
        Jos3SimulationResult simulation,
        SensationPreferenceInterval? preferenceTarget = null,
        PhysiologicalRiskPolicy? riskPolicy = null,
        PhysicsApplicabilityStatus upstreamPhysicsApplicability = PhysicsApplicabilityStatus.ResearchOnly,
        IReadOnlyList<string>? upstreamUnsupportedReasons = null,
        AnatomyCatalog? anatomy = null)
    {
        ArgumentNullException.ThrowIfNull(simulation);

        var target = preferenceTarget ?? PreferenceIntervalEvaluator.FromPreset(ComfortPreset.Neutral);
        var pol = riskPolicy ?? PhysiologicalRiskPolicy.DefaultV1;
        var trajectory = simulation.Trajectory.Count > 0 ? simulation.Trajectory : [simulation.FinalStep];
        if (simulation.HasCompleteTrajectory &&
            (simulation.Trajectory.Count == 0 ||
             !double.IsFinite(simulation.TotalDurationSec) ||
             Math.Abs(trajectory[0].ElapsedTimeSec - trajectory[0].TimeStepSec) > 1e-6 ||
             Math.Abs(trajectory[^1].ElapsedTimeSec - simulation.TotalDurationSec) > 1e-6))
        {
            upstreamPhysicsApplicability = PhysicsApplicabilityStatus.Unsupported;
            upstreamUnsupportedReasons = [.. upstreamUnsupportedReasons ?? [], "The recorded trajectory does not cover the claimed exposure window."];
        }

        // 1. Evaluate independent physiological risk gate FIRST (#126)
        var risk = IndependentRiskEvaluator.Evaluate(
            trajectory, pol, upstreamPhysicsApplicability, upstreamUnsupportedReasons, anatomy,
            hasCompleteTrajectory: simulation.HasCompleteTrajectory);
        if (risk.Outcome == PhysiologicalRiskOutcome.Unsupported)
        {
            return new ComfortAssessmentReport(simulation.ModelVersion, pol.PolicyVersion, risk, null, null,
                new BoundedCompensationEvaluation(false, true, []), null, null, [], ProvenanceTier.D, StandardLimitations);
        }

        // 2. Evaluate local sensation (#121) & global sensation/comfort (#122) across the full trajectory
        LocalSensationStepResult? finalLocal = null;
        var globalComfortTrajectory = new List<GlobalComfortStepResult>(trajectory.Count);
        var violations = new Dictionary<(string, PhysiologicalSegmentId?, BodySide), CompensationViolation>();
        for (int i = 0; i < trajectory.Count; i++)
        {
            var prev = i > 0 ? trajectory[i - 1] : null;
            var ls = LocalSensationModel.EvaluateStep(trajectory[i], prev);
            var gc = GlobalComfortModel.EvaluateStep(ls);
            finalLocal = ls;
            globalComfortTrajectory.Add(gc);
            foreach (var violation in BoundedCompensationEvaluator.Evaluate(ls, gc, risk, anatomy).Violations)
                violations.TryAdd((violation.RuleId, violation.SegmentId, violation.Side),
                    violation with { FirstObservedAtSec = trajectory[i].ElapsedTimeSec });
        }

        var finalGlobal = globalComfortTrajectory[^1];

        // 3. Evaluate bounded compensation (#123) gated by independent safety (#126)
        var compensation = new BoundedCompensationEvaluation(
            violations.Count == 0, !risk.IsFeasible, Array.AsReadOnly(violations.Values.ToArray()));

        // 4. Integrate duration & peak discomfort (#124)
        var duration = simulation.HasCompleteTrajectory
            ? DurationDiscomfortIntegrator.Integrate(trajectory, globalComfortTrajectory)
            : null;

        // 5. Evaluate user preset or asymmetric custom sensation interval (#125)
        var preference = PreferenceIntervalEvaluator.Evaluate(target, finalLocal!, finalGlobal);

        return new ComfortAssessmentReport(
            simulation.ModelVersion,
            pol.PolicyVersion,
            risk,
            finalLocal,
            finalGlobal,
            compensation,
            duration,
            preference,
            globalComfortTrajectory,
            ProvenanceTier.D,
            simulation.HasCompleteTrajectory
                ? StandardLimitations
                : [.. StandardLimitations, "The recorded samples do not cover the full exposure. Duration and exposure-wide eligibility are unavailable."]);
    }
}

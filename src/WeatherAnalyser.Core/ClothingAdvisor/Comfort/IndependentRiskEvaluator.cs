using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.Comfort;

/// <summary>
/// Versioned independent physiological risk screening policy (#126).
/// Uses strict inequality (&lt; / &gt;) so equality leaves the higher severity inactive.
/// </summary>
public sealed record PhysiologicalRiskPolicy(
    string PolicyVersion,
    string PopulationScope,
    double CoreHypothermiaWarnC = 36.0,
    double CoreHypothermiaFailC = 35.5,
    double CoreHyperthermiaWarnC = 37.8,
    double CoreHyperthermiaFailC = 38.0,
    double ExtremityColdPainWarnC = 15.0,
    double ExtremityNumbnessFailC = 10.0,
    double ExtremityFreezingFailC = 0.0,
    double MeanWettednessWarn = 0.50,
    double MeanWettednessFail = 0.85)
{
    public static PhysiologicalRiskPolicy DefaultV1 { get; } = new(
        "risk-policy-v1",
        "HealthyAdult (18-90y); engineering screening bounds, not medical advice");
}

/// <summary>
/// CA-06.06 (#126): Evaluates physiological risk constraints independently BEFORE comfort or
/// compensation. Valid results are ResearchOnly. Diagnostic threshold severities remain
/// independent of local and whole-body comfort.
/// </summary>
public static class IndependentRiskEvaluator
{
    private static readonly PhysiologicalSegmentId[] CoreMonitoredSegments =
    [
        PhysiologicalSegmentId.Head,
        PhysiologicalSegmentId.Chest,
        PhysiologicalSegmentId.Pelvis
    ];

    private static readonly PhysiologicalSegmentId[] ExtremitySegments =
    [
        PhysiologicalSegmentId.LHand,
        PhysiologicalSegmentId.RHand,
        PhysiologicalSegmentId.LFoot,
        PhysiologicalSegmentId.RFoot
    ];

    private static readonly IReadOnlyList<string> StandardDisclaimers = Array.AsReadOnly(
    [
        "Engineering physiological screening model for healthy adults; not medical advice or a guarantee of safety.",
        "Modelled whole-segment skin temperature alone cannot confirm local tissue freezing.",
        "Pelvis core temperature is a model proxy and is not a direct clinical rectal measurement."
    ]);

    public static PhysiologicalRiskEvaluation Evaluate(
        IReadOnlyList<Jos3StepOutput> trajectory,
        PhysiologicalRiskPolicy? policy = null,
        PhysicsApplicabilityStatus upstreamApplicability = PhysicsApplicabilityStatus.ResearchOnly,
        IReadOnlyList<string>? upstreamUnsupportedReasons = null,
        AnatomyCatalog? anatomy = null,
        bool hasCompleteTrajectory = true)
    {
        ArgumentNullException.ThrowIfNull(trajectory);
        var pol = policy ?? PhysiologicalRiskPolicy.DefaultV1;
        var cat = anatomy ?? AnatomyCatalog.DefaultV1;

        var unsupported = new List<string>();
        if (upstreamApplicability != PhysicsApplicabilityStatus.ResearchOnly)
        {
            unsupported.AddRange(upstreamUnsupportedReasons is { Count: > 0 }
                ? upstreamUnsupportedReasons
                : ["Upstream clothing physics evaluation was Unsupported."]);
        }

        if (trajectory.Count == 0)
            unsupported.Add("Physiological trajectory is empty.");

        if (string.IsNullOrWhiteSpace(pol.PolicyVersion) || string.IsNullOrWhiteSpace(pol.PopulationScope) ||
            !double.IsFinite(pol.CoreHypothermiaFailC) || !double.IsFinite(pol.CoreHyperthermiaFailC) ||
            !(pol.CoreHypothermiaFailC < pol.CoreHypothermiaWarnC &&
              pol.CoreHypothermiaWarnC < pol.CoreHyperthermiaWarnC &&
              pol.CoreHyperthermiaWarnC < pol.CoreHyperthermiaFailC) ||
            !double.IsFinite(pol.ExtremityFreezingFailC) || !double.IsFinite(pol.ExtremityColdPainWarnC) ||
            !(pol.ExtremityFreezingFailC < pol.ExtremityNumbnessFailC &&
              pol.ExtremityNumbnessFailC < pol.ExtremityColdPainWarnC) ||
            !(0.0 <= pol.MeanWettednessWarn && pol.MeanWettednessWarn < pol.MeanWettednessFail && pol.MeanWettednessFail <= 1.0))
            unsupported.Add("The physiological risk policy has invalid thresholds or missing provenance.");

        Jos3StepOutput? previous = null;
        foreach (var step in trajectory)
        {
            if (!double.IsFinite(step.ElapsedTimeSec) || step.ElapsedTimeSec < 0.0 ||
                !double.IsFinite(step.TimeStepSec) || step.TimeStepSec <= 0.0 ||
                (hasCompleteTrajectory && previous is null && Math.Abs(step.ElapsedTimeSec - step.TimeStepSec) > 1e-6) ||
                (previous is not null && (step.ElapsedTimeSec <= previous.ElapsedTimeSec ||
                Math.Abs(step.ElapsedTimeSec - previous.ElapsedTimeSec - step.TimeStepSec) > 1e-6)))
            {
                unsupported.Add("The physiological trajectory contains an invalid or discontinuous time grid.");
                break;
            }

            if (!double.IsFinite(step.TCentralBloodC) || !double.IsFinite(step.TSkinMeanC) ||
                !double.IsFinite(step.WetMean) || step.WetMean is < 0.0 or > 1.0)
            {
                unsupported.Add($"Invalid central blood, mean skin, or wettedness at t={step.ElapsedTimeSec:0.#}s.");
                break;
            }
            if (cat.Segments.Any(segment =>
                    !step.TCoreBySegmentC.TryGetValue(segment.Id, out var core) || !double.IsFinite(core) ||
                    !step.TSkinBySegmentC.TryGetValue(segment.Id, out var skin) || !double.IsFinite(skin)))
            {
                unsupported.Add($"Missing or non-finite local segment core/skin temperature at t={step.ElapsedTimeSec:0.#}s.");
                break;
            }
            previous = step;
        }

        if (unsupported.Count > 0)
        {
            return new PhysiologicalRiskEvaluation(
                pol.PolicyVersion,
                pol.PopulationScope,
                PhysiologicalRiskOutcome.Unsupported,
                Array.Empty<PhysiologicalRiskFinding>(),
                new ReadOnlyCollection<string>(unsupported),
                StandardDisclaimers);
        }

        var findings = new List<PhysiologicalRiskFinding>();

        // Helper to evaluate a continuous scalar series against strict < or > thresholds
        void CheckLowSeries(
            string warnRuleId,
            string failRuleId,
            PhysiologicalSegmentId? segId,
            BodySide side,
            string qtyName,
            double warnThresh,
            double failThresh,
            Func<Jos3StepOutput, double> selector)
        {
            double minVal = double.PositiveInfinity;
            double failDurSec = 0.0, maxFailDurSec = 0.0;
            double warnDurSec = 0.0, maxWarnDurSec = 0.0;

            foreach (var step in trajectory)
            {
                double v = selector(step);
                if (v < minVal) minVal = v;

                if (v < failThresh)
                {
                    failDurSec += step.TimeStepSec;
                    if (failDurSec > maxFailDurSec) maxFailDurSec = failDurSec;
                }
                else failDurSec = 0.0;

                if (v < warnThresh)
                {
                    warnDurSec += step.TimeStepSec;
                    if (warnDurSec > maxWarnDurSec) maxWarnDurSec = warnDurSec;
                }
                else warnDurSec = 0.0;
            }

            if (minVal < failThresh)
            {
                findings.Add(new PhysiologicalRiskFinding(
                    failRuleId, PhysiologicalRiskOutcome.Unsafe, segId, side, qtyName, minVal, failThresh,
                    DurationMinutes(maxFailDurSec),
                    $"{qtyName} ({minVal:0.00}) fell strictly below unsafe threshold ({failThresh:0.00})."));
            }
            else if (minVal < warnThresh)
            {
                findings.Add(new PhysiologicalRiskFinding(
                    warnRuleId, PhysiologicalRiskOutcome.Warning, segId, side, qtyName, minVal, warnThresh,
                    DurationMinutes(maxWarnDurSec),
                    $"{qtyName} ({minVal:0.00}) fell strictly below warning threshold ({warnThresh:0.00})."));
            }
        }

        void CheckHighSeries(
            string warnRuleId,
            string failRuleId,
            PhysiologicalSegmentId? segId,
            BodySide side,
            string qtyName,
            double warnThresh,
            double failThresh,
            Func<Jos3StepOutput, double> selector)
        {
            double maxVal = double.NegativeInfinity;
            double failDurSec = 0.0, maxFailDurSec = 0.0;
            double warnDurSec = 0.0, maxWarnDurSec = 0.0;

            foreach (var step in trajectory)
            {
                double v = selector(step);
                if (v > maxVal) maxVal = v;

                if (v > failThresh)
                {
                    failDurSec += step.TimeStepSec;
                    if (failDurSec > maxFailDurSec) maxFailDurSec = failDurSec;
                }
                else failDurSec = 0.0;

                if (v > warnThresh)
                {
                    warnDurSec += step.TimeStepSec;
                    if (warnDurSec > maxWarnDurSec) maxWarnDurSec = warnDurSec;
                }
                else warnDurSec = 0.0;
            }

            if (maxVal > failThresh)
            {
                findings.Add(new PhysiologicalRiskFinding(
                    failRuleId, PhysiologicalRiskOutcome.Unsafe, segId, side, qtyName, maxVal, failThresh,
                    DurationMinutes(maxFailDurSec),
                    $"{qtyName} ({maxVal:0.00}) exceeded unsafe threshold ({failThresh:0.00})."));
            }
            else if (maxVal > warnThresh)
            {
                findings.Add(new PhysiologicalRiskFinding(
                    warnRuleId, PhysiologicalRiskOutcome.Warning, segId, side, qtyName, maxVal, warnThresh,
                    DurationMinutes(maxWarnDurSec),
                    $"{qtyName} ({maxVal:0.00}) exceeded warning threshold ({warnThresh:0.00})."));
            }
        }

        // 1. Central blood & core segments (hypothermia + hyperthermia)
        CheckLowSeries("risk.core_hypothermia_warn", "risk.core_hypothermia_unsafe", null, BodySide.Midline,
            "CentralBloodC", pol.CoreHypothermiaWarnC, pol.CoreHypothermiaFailC, s => s.TCentralBloodC);
        CheckHighSeries("risk.core_hyperthermia_warn", "risk.core_hyperthermia_unsafe", null, BodySide.Midline,
            "CentralBloodC", pol.CoreHyperthermiaWarnC, pol.CoreHyperthermiaFailC, s => s.TCentralBloodC);

        foreach (var coreSeg in CoreMonitoredSegments)
        {
            CheckLowSeries("risk.core_hypothermia_warn", "risk.core_hypothermia_unsafe", coreSeg, BodySide.Midline,
                $"TCore[{coreSeg}]C", pol.CoreHypothermiaWarnC, pol.CoreHypothermiaFailC, s => s.TCoreBySegmentC[coreSeg]);
            CheckHighSeries("risk.core_hyperthermia_warn", "risk.core_hyperthermia_unsafe", coreSeg, BodySide.Midline,
                $"TCore[{coreSeg}]C", pol.CoreHyperthermiaWarnC, pol.CoreHyperthermiaFailC, s => s.TCoreBySegmentC[coreSeg]);
        }

        // 2. Extremity cold (hands & feet, strictly preserving Left vs Right asymmetry)
        foreach (var ext in ExtremitySegments)
        {
            var side = cat.GetSegment(ext).Side;
            double minExt = trajectory.Min(s => s.TSkinBySegmentC[ext]);
            if (minExt < pol.ExtremityFreezingFailC)
            {
                double current = 0.0, longest = 0.0;
                foreach (var step in trajectory)
                {
                    current = step.TSkinBySegmentC[ext] < pol.ExtremityFreezingFailC ? current + step.TimeStepSec : 0.0;
                    longest = Math.Max(longest, current);
                }
                findings.Add(new PhysiologicalRiskFinding(
                    "risk.extremity_freezing_checkpoint", PhysiologicalRiskOutcome.Unsafe, ext, side,
                    $"TSkin[{ext}]C", minExt, pol.ExtremityFreezingFailC, DurationMinutes(longest),
                    $"Extremity '{ext}' ({side}) skin temperature ({minExt:0.00} C) fell below the {pol.ExtremityFreezingFailC:0.00} C checkpoint."));
            }
            else
            {
                CheckLowSeries("risk.extremity_cold_pain_warn", "risk.extremity_numbness_unsafe", ext, side,
                    $"TSkin[{ext}]C", pol.ExtremityColdPainWarnC, pol.ExtremityNumbnessFailC, s => s.TSkinBySegmentC[ext]);
            }
        }

        // 3. Whole-body skin wettedness (heat/sweat strain)
        CheckHighSeries("risk.mean_wettedness_warn", "risk.mean_wettedness_unsafe", null, BodySide.Midline,
            "WetMean", pol.MeanWettednessWarn, pol.MeanWettednessFail, s => s.WetMean);

        var outcome = findings.Any(f => f.Severity == PhysiologicalRiskOutcome.Unsafe)
            ? PhysiologicalRiskOutcome.Unsafe
            : findings.Any(f => f.Severity == PhysiologicalRiskOutcome.Warning)
                ? PhysiologicalRiskOutcome.Warning
                : PhysiologicalRiskOutcome.Safe;

        return new PhysiologicalRiskEvaluation(
            pol.PolicyVersion,
            pol.PopulationScope,
            PhysiologicalRiskOutcome.ResearchOnly,
            new ReadOnlyCollection<PhysiologicalRiskFinding>(findings),
            Array.Empty<string>(),
            StandardDisclaimers,
            outcome);

        double? DurationMinutes(double seconds) => hasCompleteTrajectory ? seconds / 60.0 : null;
    }
}

using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Comfort;

/// <summary>
/// CA-06.03 (#123): Bounded local/global compensation evaluator enforcing strict caps from
/// sci-spec-v1/applicability-gates.json. Extreme local cold or head overheating during limb cold
/// cannot be erased by torso warmth. Safety/Unsupported always blocks compensation.
/// Strict inequality (&lt; / &gt;): equality leaves the higher severity inactive.
/// </summary>
public static class BoundedCompensationEvaluator
{
    public const double MinLocalComfortAllowed = -1.5;
    public const double MaxAbsLocalSensationAllowed = 2.5;
    public const double MaxHeadOverheatSensationDuringLimbCold = 1.5;
    public const double LimbColdTriggerSensation = -1.0;

    private static readonly PhysiologicalSegmentId[] LimbSegments =
    [
        PhysiologicalSegmentId.LArm, PhysiologicalSegmentId.LHand,
        PhysiologicalSegmentId.RArm, PhysiologicalSegmentId.RHand,
        PhysiologicalSegmentId.LLeg, PhysiologicalSegmentId.LFoot,
        PhysiologicalSegmentId.RLeg, PhysiologicalSegmentId.RFoot
    ];

    public static BoundedCompensationEvaluation Evaluate(
        LocalSensationStepResult localSensation,
        GlobalComfortStepResult globalComfort,
        PhysiologicalRiskEvaluation riskEvaluation,
        AnatomyCatalog? anatomy = null)
    {
        ArgumentNullException.ThrowIfNull(localSensation);
        ArgumentNullException.ThrowIfNull(globalComfort);
        ArgumentNullException.ThrowIfNull(riskEvaluation);

        var cat = anatomy ?? AnatomyCatalog.DefaultV1;
        var violations = new List<CompensationViolation>();

        bool blockedBySafety = !riskEvaluation.IsFeasible;
        if (blockedBySafety)
        {
            violations.Add(new CompensationViolation(
                "comp.blocked_by_safety_gate",
                null,
                BodySide.Midline,
                (int)riskEvaluation.Outcome,
                (int)PhysiologicalRiskOutcome.Warning,
                $"Compensation disallowed because physiological risk gate returned '{riskEvaluation.Outcome}'."));
        }

        // 1. Local comfort floor (strict inequality: C_local < -1.5)
        foreach (var (segId, cLocal) in globalComfort.LocalComfortBySegment)
        {
            if (cLocal < MinLocalComfortAllowed)
            {
                var side = cat.GetSegment(segId).Side;
                violations.Add(new CompensationViolation(
                    "comp.min_local_comfort_exceeded",
                    segId,
                    side,
                    cLocal,
                    MinLocalComfortAllowed,
                    $"Segment '{segId}' ({side}) local comfort ({cLocal:0.00}) is strictly below allowed compensation floor ({MinLocalComfortAllowed:0.00})."));
            }
        }

        // 2. Local sensation absolute cap (strict inequality: |S_local| > 2.5)
        foreach (var (segId, sLocal) in localSensation.LocalSensationBySegment)
        {
            double absS = Math.Abs(sLocal);
            if (absS > MaxAbsLocalSensationAllowed)
            {
                var side = cat.GetSegment(segId).Side;
                violations.Add(new CompensationViolation(
                    "comp.max_abs_local_sensation_exceeded",
                    segId,
                    side,
                    absS,
                    MaxAbsLocalSensationAllowed,
                    $"Segment '{segId}' ({side}) |local sensation| ({absS:0.00}) exceeds allowed compensation cap ({MaxAbsLocalSensationAllowed:0.00})."));
            }
        }

        // 3. Head overheat while any limb is cold (strict inequality: S_head > 1.5 && limb S < -1.0)
        double sHead = localSensation.LocalSensationBySegment[PhysiologicalSegmentId.Head];
        if (sHead > MaxHeadOverheatSensationDuringLimbCold)
        {
            foreach (var limb in LimbSegments)
            {
                double sLimb = localSensation.LocalSensationBySegment[limb];
                if (sLimb < LimbColdTriggerSensation)
                {
                    var side = cat.GetSegment(limb).Side;
                    violations.Add(new CompensationViolation(
                        "comp.head_overheat_during_limb_cold",
                        PhysiologicalSegmentId.Head,
                        side,
                        sHead,
                        MaxHeadOverheatSensationDuringLimbCold,
                        $"Head sensation ({sHead:+0.00}) exceeds +{MaxHeadOverheatSensationDuringLimbCold:0.00} while '{limb}' ({side}) is cold ({sLimb:0.00})."));
                    break;
                }
            }
        }

        return new BoundedCompensationEvaluation(
            violations.Count == 0,
            blockedBySafety,
            new ReadOnlyCollection<CompensationViolation>(violations));
    }
}

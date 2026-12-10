using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.Comfort;

/// <summary>
/// CA-06.01 (#121): Zhang-inspired local thermal sensation approximation on the 9-point
/// scale [-4, +4] across all 17 JOS-3 segments. It preserves independent left/right inputs
/// and discloses missing face and breath inputs. Coefficients are Tier D engineering estimates.
/// </summary>
public static class LocalSensationModel
{
    public static readonly IReadOnlyList<string> UnsupportedSubRegions = Array.AsReadOnly(["Face", "Breath"]);

    private const double NeutralMeanSkinC = 34.50;
    private const double DynamicSkinCoeffPerCMin = 0.35;
    private const double DynamicCoreCoeffPerCMin = 1.00;
    private const double MaxDynamicOvershoot = 1.50;

    // Neutral skin reference temperatures [C] aligned with JOS-3 neutral sedentary equilibrium
    private static readonly double[] NeutralSkinBySegment =
    [
        34.95, // Head
        35.00, // Neck
        34.35, // Chest
        34.20, // Back
        35.30, // Pelvis
        34.35, // LShoulder
        34.70, // LArm
        35.00, // LHand
        34.35, // RShoulder
        34.70, // RArm
        35.00, // RHand
        34.00, // LThigh
        34.00, // LLeg
        34.50, // LFoot
        34.00, // RThigh
        34.00, // RLeg
        34.50  // RFoot
    ];

    // Asymmetric cold vs warm static logistic slopes [1/C] by region family (extremities tolerate larger cold drops)
    private static readonly double[] ColdSlopeBySegment =
    [
        0.30, 0.28, 0.30, 0.28, 0.26,
        0.24, 0.22, 0.14,
        0.24, 0.22, 0.14,
        0.22, 0.20, 0.15,
        0.22, 0.20, 0.15
    ];

    private static readonly double[] WarmSlopeBySegment =
    [
        0.65, 0.60, 0.65, 0.60, 0.55,
        0.55, 0.52, 0.45,
        0.55, 0.52, 0.45,
        0.52, 0.50, 0.45,
        0.52, 0.50, 0.45
    ];

    // Relative-to-mean contrast weight k1
    private static readonly double[] ContrastWeightBySegment =
    [
        0.08, 0.08, 0.10, 0.10, 0.08,
        0.06, 0.06, 0.05,
        0.06, 0.06, 0.05,
        0.06, 0.06, 0.05,
        0.06, 0.06, 0.05
    ];

    public static LocalSensationStepResult EvaluateStep(Jos3StepOutput current, Jos3StepOutput? previous = null)
    {
        ArgumentNullException.ThrowIfNull(current);

        var localSensation = new Dictionary<PhysiologicalSegmentId, double>(17);
        var staticComp = new Dictionary<PhysiologicalSegmentId, double>(17);
        var dynamicComp = new Dictionary<PhysiologicalSegmentId, double>(17);

        double dMeanSkin = current.TSkinMeanC - NeutralMeanSkinC;
        double dtMin = previous is not null && current.ElapsedTimeSec > previous.ElapsedTimeSec
            ? (current.ElapsedTimeSec - previous.ElapsedTimeSec) / 60.0
            : 0.0;
        double dCoreRatePerMin = dtMin > 1e-6
            ? (current.TCoreBySegmentC[PhysiologicalSegmentId.Head] - previous!.TCoreBySegmentC[PhysiologicalSegmentId.Head]) / dtMin
            : 0.0;

        for (int i = 0; i < 17; i++)
        {
            var segId = (PhysiologicalSegmentId)i;
            double dTsk = current.TSkinBySegmentC[segId] - NeutralSkinBySegment[i];
            double slope = dTsk < 0.0 ? ColdSlopeBySegment[i] : WarmSlopeBySegment[i];
            double arg = slope * dTsk + ContrastWeightBySegment[i] * (dTsk - dMeanSkin);

            // Mild warm-wettedness perception boost during humid exertion
            if (dTsk > 0.0 && current.WettednessBySegment[segId] > 0.35)
                arg += 0.45 * (current.WettednessBySegment[segId] - 0.35);

            double sStatic = 4.0 * (2.0 / (1.0 + Math.Exp(-arg)) - 1.0);

            double sDynamic = 0.0;
            if (dtMin > 1e-6)
            {
                double dTskRate = (current.TSkinBySegmentC[segId] - previous!.TSkinBySegmentC[segId]) / dtMin;
                sDynamic = Math.Clamp(
                    DynamicSkinCoeffPerCMin * dTskRate + DynamicCoreCoeffPerCMin * dCoreRatePerMin,
                    -MaxDynamicOvershoot,
                    MaxDynamicOvershoot);
            }

            double total = Math.Clamp(sStatic + sDynamic, -4.0, 4.0);
            staticComp[segId] = sStatic;
            dynamicComp[segId] = sDynamic;
            localSensation[segId] = total;
        }

        return new LocalSensationStepResult(
            current.ElapsedTimeSec,
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(localSensation),
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(staticComp),
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(dynamicComp),
            UnsupportedSubRegions,
            ProvenanceTier.D);
    }
}

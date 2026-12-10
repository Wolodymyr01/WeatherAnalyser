using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physics;

/// <summary>
/// CA-04.04 (#108): ISO 9920-based dynamic wind/walking pumping reduction weighted by
/// outer air permeability, plus ClothingState ventilation (closures, vents, collars, rolled sleeves).
/// </summary>
public static class WindAndVentilationModel
{
    public static (double DryMultiplier, double EvapMultiplier) ComputeDynamicWindAndWalkingFactors(
        double airSpeedMs,
        double walkingSpeedMs,
        double effectiveOuterAirPermeabilityLPerM2S,
        OpeningVentilationClass openingClass,
        double cuffOrChimneySealFactor = 1.0)
    {
        var vAirExcess = Math.Max(0.0, airSpeedMs - 0.15);
        var vWalk = Math.Max(0.0, walkingSpeedMs);
        var perm = Math.Max(0.0, effectiveOuterAirPermeabilityLPerM2S);

        // Log-scaled permeability sensitivity: windproof (~1 L/m2/s) resists wind; open knit (~300) loses rapidly
        var logPermNorm = Math.Clamp(Math.Log10(1.0 + perm) / Math.Log10(501.0), 0.0, 1.0);
        var kWind = 0.035 + 0.195 * logPermNorm;

        var openingPumpBoost = openingClass switch
        {
            OpeningVentilationClass.Sealed => 0.70,
            OpeningVentilationClass.Restricted => 0.85,
            OpeningVentilationClass.Standard => 1.00,
            OpeningVentilationClass.OpenBottom => 1.25,
            OpeningVentilationClass.OpenSides => 1.35,
            OpeningVentilationClass.FullyOpen => 1.50,
            _ => 1.00
        };

        var seal = Math.Clamp(cuffOrChimneySealFactor, 0.55, 1.0);
        var kWalk = (0.08 + 0.08 * logPermNorm) * openingPumpBoost * seal;

        var exponent = -(kWind * Math.Pow(vAirExcess, 0.6) * seal + kWalk * Math.Pow(vWalk, 0.7));
        var minFloor = 0.55 - 0.30 * logPermNorm; // 0.55 for windproof shell down to 0.25 for open knit

        var dryFactor = Math.Clamp(Math.Exp(exponent), minFloor, 1.0);
        // ISO 9920: dynamic pumping reduces evaporative resistance slightly more strongly than dry resistance
        var evapFactor = Math.Clamp(Math.Pow(dryFactor, 1.15), Math.Max(0.18, minFloor - 0.07), 1.0);

        return (dryFactor, evapFactor);
    }

    public static (double DryMultiplier, double EvapMultiplier) ComputeStateVentilationFactors(
        GarmentState? state,
        PhysiologicalSegmentId parentSegment)
    {
        if (state is null || state.Status != WearStatus.Worn)
            return (1.0, 1.0);

        double dry = 1.0;
        double evap = 1.0;

        if (parentSegment is PhysiologicalSegmentId.Chest or PhysiologicalSegmentId.Neck)
        {
            switch (state.Closure)
            {
                case ClosureState.Open:
                    dry *= 0.55;
                    evap *= 0.50;
                    break;
                case ClosureState.PartiallyOpen:
                    dry *= 0.80;
                    evap *= 0.75;
                    break;
            }
        }
        else if (parentSegment == PhysiologicalSegmentId.Back && state.Closure == ClosureState.Open)
        {
            dry *= 0.85;
            evap *= 0.80;
        }

        if (state.Vents == VentState.Open &&
            parentSegment is PhysiologicalSegmentId.Chest or PhysiologicalSegmentId.Back
                or PhysiologicalSegmentId.LThigh or PhysiologicalSegmentId.RThigh)
        {
            dry *= 0.88;
            evap *= 0.78;
        }

        return (dry, evap);
    }

    /// <summary>
    /// Adjusts subzone coverage when a garment with rollable sleeves has SleeveState.Rolled.
    /// </summary>
    public static double AdjustCoverageForRolledSleeves(
        string subzoneId,
        double baseCoverage,
        GarmentState? state,
        ClothingStateCapabilities capabilities)
    {
        if (baseCoverage <= 0.0 || state?.Sleeves != SleeveState.Rolled || !capabilities.HasRollableSleeves)
            return baseCoverage;

        if (subzoneId is "arm.left.wrist" or "arm.right.wrist")
            return 0.0;
        if (subzoneId is "arm.left.forearm" or "arm.right.forearm")
            return Math.Min(baseCoverage, 0.35);

        return baseCoverage;
    }
}

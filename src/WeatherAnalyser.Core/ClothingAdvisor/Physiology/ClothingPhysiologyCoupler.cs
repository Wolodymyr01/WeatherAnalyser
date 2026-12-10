using WeatherAnalyser.Core.ClothingAdvisor.Physics;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physiology;

/// <summary>
/// CA-05.05 (#117): Uses the CA-04 dry conductance paths directly and adds the JOS-3
/// convective evaporative film to intrinsic clothing resistance in explicit evaporative mode.
/// </summary>
public static class ClothingPhysiologyCoupler
{
    public static Jos3StepInput BuildCoupledStepInput(
        OutfitPhysicsEvaluation physics,
        ClothingPhysicsEnvironment environment,
        ActivityDefinition activity,
        double timeStepSec = 10.0,
        EvaporativeCouplingMode evaporativeMode = EvaporativeCouplingMode.ExplicitLocalEvaporativeResistance,
        bool includeFootwearGroundConduction = true,
        string? weatherDatasetIdentity = null)
    {
        ArgumentNullException.ThrowIfNull(physics);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(activity);

        if (physics.Applicability != PhysicsApplicabilityStatus.ResearchOnly)
            throw new InvalidOperationException(
                $"Cannot couple Unsupported clothing physics evaluation: {string.Join("; ", physics.UnsupportedReasons)}");
        if (physics.Environment != environment || physics.SurfaceAirLayer is not { } air)
            throw new ArgumentException("The physiology boundary must match the environment used to evaluate clothing physics.", nameof(environment));

        const int nSeg = Jos3Parameters.NumSegments;
        var ta = new double[nSeg];
        var tr = new double[nSeg];
        var rh = new double[nSeg];
        var va = new double[nSeg];
        var clo = new double[nSeg];
        var fcl = new double[nSeg];
        var recl = new double[nSeg];
        var airConductance = new double[nSeg];
        var ground = includeFootwearGroundConduction ? environment.GroundContact : null;
        var groundConductance = ground is null ? null : new double[nSeg];
        double operativeTemperature =
            (air.ConvectiveCoefficientWPerM2K * environment.AirTemperatureC +
             air.RadiativeCoefficientWPerM2K * environment.MeanRadiantTemperatureC) /
            (air.ConvectiveCoefficientWPerM2K + air.RadiativeCoefficientWPerM2K);

        for (int i = 0; i < nSeg; i++)
        {
            var segId = (PhysiologicalSegmentId)i;
            if (!physics.Segments.TryGetValue(segId, out var seg))
                throw new ArgumentException($"Missing clothing physics for segment '{segId}'.", nameof(physics));

            ta[i] = environment.AirTemperatureC;
            tr[i] = environment.MeanRadiantTemperatureC;
            rh[i] = environment.RelativeHumidityPct;
            va[i] = environment.AirSpeedMs;

            // The dry boundary uses the projected conductance, including its surface film.
            clo[i] = seg.IntrinsicDryResistanceM2KPerW.Nominal / SiQuantity.CloToM2KPerW;
            fcl[i] = seg.ClothingAreaFactor;

            // Pass INTRINSIC evaporative clothing resistance (m2*Pa/W) so JOS-3 adds boundary R_e_a ONCE
            recl[i] = seg.IntrinsicEvaporativeResistanceM2PaPerW.Nominal;

            airConductance[i] = seg.AirDryConductanceWPerM2K;
            if (groundConductance is not null)
                groundConductance[i] = seg.GroundDryConductanceWPerM2K;
        }

        return new Jos3StepInput(
            ta,
            tr,
            rh,
            va,
            clo,
            activity.PhysicalActivityRatio,
            activity.DefaultPosture,
            timeStepSec,
            evaporativeMode,
            clothingAreaFactorOverride: fcl,
            explicitIntrinsicEvapResistanceM2PaPerW: evaporativeMode == EvaporativeCouplingMode.ExplicitLocalEvaporativeResistance ? recl : null,
            airDryConductanceWPerM2K: airConductance,
            dryAirOperativeTemperatureC: operativeTemperature,
            groundDryConductanceWPerM2K: groundConductance,
            groundTemperatureC: ground?.GroundTemperatureC)
        {
            CoupledProvenance = new CoupledPhysiologyProvenance(physics.AnatomyVersion, physics.CatalogVersion,
                physics.Version, physics.MaterialsVersion, activity.Id, activity.CatalogVersion,
                activity.Provenance, weatherDatasetIdentity)
        };
    }
}

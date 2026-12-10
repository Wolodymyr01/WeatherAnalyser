using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physics;

public sealed record FootwearSubzoneEvaluation(
    SensitivityInterval TotalDryResistanceM2KPerW,
    SensitivityInterval TotalEvaporativeResistanceM2PaPerW,
    double? GroundConductionFluxWPerM2,
    double AirDryConductanceWPerM2K,
    double GroundDryConductanceWPerM2K,
    bool HasWaterIngressWarning);

/// <summary>
/// CA-04.06 (#110): Dedicated footwear thermal model separating upper (convective/ventilation),
/// sole conduction (thickness + sole assembly), and ground-contact heat transfer.
/// Ground-contact coefficients are documented Tier D engineering estimates pending dedicated measurements.
/// </summary>
public static class FootwearThermalModel
{
    public static double GetGroundContactResistanceM2KPerW(GroundSurfaceType surfaceType) => surfaceType switch
    {
        GroundSurfaceType.Ice => 0.006,
        GroundSurfaceType.WetPavement => 0.008,
        GroundSurfaceType.DryPavement => 0.020,
        GroundSurfaceType.PackedSnow => 0.035,
        GroundSurfaceType.DrySoilOrGrass => 0.040,
        GroundSurfaceType.IndoorFloor => 0.050,
        _ => 0.020
    };

    public static double GetContactDutyFactor(FootActivityMode mode) => mode switch
    {
        FootActivityMode.Standing => 1.00,
        FootActivityMode.Walking => 0.55,
        FootActivityMode.Seated => 0.40,
        _ => 0.70
    };

    public static double ResolveSoleThicknessMultiplier(GarmentVariant? footwearVariant)
    {
        if (footwearVariant is null ||
            !footwearVariant.Modifiers.TryGetValue(GarmentModifierKind.SoleThickness, out var preset))
            return 1.0;

        return preset switch
        {
            "thin" => 0.65,
            "standard" => 1.00,
            "thick" => 1.45,
            "platform" => 1.90,
            _ => 1.00
        };
    }

    /// <summary>
    /// Evaluates the sole + ground-contact path on foot.{side}.sole.
    /// </summary>
    public static FootwearSubzoneEvaluation EvaluateSolePath(
        ModularGarmentCatalog catalog,
        CatalogGarmentEntry? footwearEntry,
        SensitivityInterval sockStackDryM2KPerW,
        SensitivityInterval sockStackEvapM2PaPerW,
        ClothingPhysicsEnvironment env,
        SurfaceAirLayerProperties surfaceAir,
        GarmentVariant? footwearVariant = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(env);

        var ground = env.GroundContact;
        var rGround = ground is null ? 0.0 : GetGroundContactResistanceM2KPerW(ground.SurfaceType);
        var duty = ground is null ? 0.0 : GetContactDutyFactor(ground.ActivityMode);

        SensitivityInterval soleDry;
        bool waterIngress = false;

        if (footwearEntry?.Construction.FootwearFit is { } fw)
        {
            var soleAsm = catalog.Materials.GetAssembly(fw.SoleMaterialAssemblyId);
            var soleFabric = catalog.Materials.GetFabric(soleAsm.Layers[0].FabricId);
            var refThickM = soleFabric.Properties.Thickness.Quantity?.Value ?? 0.015;
            var baseThickM = fw.SoleThicknessM.Quantity?.Value ?? refThickM;
            var actualThickM = Math.Clamp(baseThickM * ResolveSoleThicknessMultiplier(footwearVariant), 0.004, 0.065);
            var thickRatio = Math.Clamp(actualThickM / Math.Max(0.002, refThickM), 0.25, 4.5);

            var baseRct = soleFabric.Properties.DryThermalResistance;
            var nominalBase = baseRct.Quantity?.Value ?? 0.065;
            var nom = nominalBase * thickRatio;
            var min = (baseRct.Provenance?.Uncertainty?.Min ?? nominalBase * 0.65) * thickRatio;
            var max = (baseRct.Provenance?.Uncertainty?.Max ?? nominalBase * 1.40) * thickRatio;
            soleDry = SensitivityInterval.CreateOrdered(min, nom, max);

            if (ground is not null && fw.WaterproofHeightM.Quantity is { } wpH && ground.StandingWaterDepthM > wpH.Value + 1e-6)
                waterIngress = true;
        }
        else
        {
            soleDry = SensitivityInterval.Exact(0.0);
            if (ground is { StandingWaterDepthM: > 0.002 })
                waterIngress = true;
        }

        // Wet-sock degradation if standing water overtops footwear waterproof height
        var sockDry = waterIngress ? sockStackDryM2KPerW.Scale(0.55) : sockStackDryM2KPerW;

        var contactDry = SensitivityInterval.CreateOrdered(
            sockDry.Min + soleDry.Min + rGround * 0.70,
            sockDry.Nominal + soleDry.Nominal + rGround,
            sockDry.Max + soleDry.Max + rGround * 1.35);

        // Blend ground-contact path (duty) with air-exposed sole path (1 - duty) in parallel
        var airSoleDry = SensitivityInterval.Add(SensitivityInterval.Add(sockDry, soleDry),
            SensitivityInterval.Exact(surfaceAir.DryResistanceM2KPerW));

        var effMin = SeriesParallelHeatPaths.ParallelTwoPath(duty, contactDry.Min, airSoleDry.Min);
        var effNom = SeriesParallelHeatPaths.ParallelTwoPath(duty, contactDry.Nominal, airSoleDry.Nominal);
        var effMax = SeriesParallelHeatPaths.ParallelTwoPath(duty, contactDry.Max, airSoleDry.Max);

        // Impermeable outsole blocks vapour through the sole; bare/sock-only uses surface air
        var totalEvap = footwearEntry is not null
            ? SensitivityInterval.CreateOrdered(
                sockStackEvapM2PaPerW.Min + 120.0,
                sockStackEvapM2PaPerW.Nominal + 180.0,
                sockStackEvapM2PaPerW.Max + 260.0)
            : SensitivityInterval.Add(sockStackEvapM2PaPerW, SensitivityInterval.Exact(surfaceAir.EvaporativeResistanceM2PaPerW));

        var groundConductance = ground is null ? 0.0 : duty / contactDry.Nominal;
        var airConductance = (1.0 - duty) / airSoleDry.Nominal;
        double? groundFlux = ground is null ? null : groundConductance * (env.ReferenceSkinTemperatureC - ground.GroundTemperatureC);

        return new FootwearSubzoneEvaluation(
            SensitivityInterval.CreateOrdered(effMin, effNom, effMax),
            totalEvap,
            groundFlux,
            airConductance,
            groundConductance,
            waterIngress);
    }

    /// <summary>
    /// Returns effective air permeability (L/(m2*s)) for the footwear upper path based on
    /// FootwearVentilationClass and optional FootwearExposure variant modifier.
    /// </summary>
    public static double GetUpperEffectiveAirPermeability(FootwearFitProfile fwFit, GarmentVariant? footwearVariant = null)
    {
        if (footwearVariant is not null &&
            footwearVariant.Modifiers.TryGetValue(GarmentModifierKind.FootwearExposure, out var exposure))
        {
            return exposure switch
            {
                "minimal" => 480.0,
                "open_strapped" => 400.0,
                "semi_closed" => 280.0,
                "closed_toe_vented" => 180.0,
                _ => 320.0
            };
        }

        return fwFit.Ventilation switch
        {
            FootwearVentilationClass.Open => 450.0,
            FootwearVentilationClass.Mesh => 220.0,
            FootwearVentilationClass.Closed => 12.0,
            FootwearVentilationClass.Sealed => 0.5,
            _ => 25.0
        };
    }
}

using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physics;

/// <summary>
/// CA-04.01 (#105): Applicability gate, surface boundary air-layer resistance (I_a, R_e,a),
/// and single-garment local dry/evaporative resistance in canonical SI units.
/// </summary>
public static class LocalThermalResistanceModel
{
    public const double StefanBoltzmann = 5.670374419e-8;
    public const double SkinEmissivity = 0.95;
    public const double StillAirConvectiveMinWPerM2K = 3.5;
    public const double DefaultFallbackPermeabilityIndexIm = 0.38;
    public const double ImpermeablePermeabilityIndexIm = 0.05;

    // Candidate and outer bounds mirrored from sci-spec-v1/applicability-gates.json
    public static (PhysicsApplicabilityStatus Status, List<string> UnsupportedReasons, List<string> Warnings)
        ValidateEnvironment(ClothingPhysicsEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);
        var unsupported = new List<string>();
        var warnings = new List<string>();

        CheckBound("AirTemperatureC", env.AirTemperatureC, -40.0, 55.0, -20.0, 45.0, "degC", unsupported, warnings);
        CheckBound("MeanRadiantTemperatureC", env.MeanRadiantTemperatureC, -45.0, 80.0, -25.0, 65.0, "degC", unsupported, warnings);
        CheckBound("RelativeHumidityPct", env.RelativeHumidityPct, 0.0, 100.0, 5.0, 100.0, "%", unsupported, warnings);
        CheckBound("AirSpeedMs", env.AirSpeedMs, 0.0, 25.0, 0.05, 15.0, "m/s", unsupported, warnings);

        if (!double.IsFinite(env.WalkingSpeedMs) || env.WalkingSpeedMs < 0.0 || env.WalkingSpeedMs > 4.0)
            unsupported.Add($"WalkingSpeedMs ({env.WalkingSpeedMs}) is outside supported outer range [0, 4] m/s.");
        if (!double.IsFinite(env.PrecipitationRateMmPerHr) || env.PrecipitationRateMmPerHr < 0.0 || env.PrecipitationRateMmPerHr > 200.0)
            unsupported.Add($"PrecipitationRateMmPerHr ({env.PrecipitationRateMmPerHr}) is outside supported outer range [0, 200] mm/h.");
        if (!double.IsFinite(env.ReferenceSkinTemperatureC) || env.ReferenceSkinTemperatureC < 10.0 || env.ReferenceSkinTemperatureC > 42.0)
            unsupported.Add($"ReferenceSkinTemperatureC ({env.ReferenceSkinTemperatureC}) is outside supported range [10, 42] degC.");

        if (env.GroundContact is { } gc)
        {
            if (!Enum.IsDefined(gc.SurfaceType) || !Enum.IsDefined(gc.ActivityMode))
                unsupported.Add("Ground contact surface and activity must be defined.");
            if (!double.IsFinite(gc.GroundTemperatureC) || gc.GroundTemperatureC < -50.0 || gc.GroundTemperatureC > 75.0)
                unsupported.Add($"GroundTemperatureC ({gc.GroundTemperatureC}) is outside supported range [-50, 75] degC.");
            if (!double.IsFinite(gc.StandingWaterDepthM) || gc.StandingWaterDepthM < 0.0 || gc.StandingWaterDepthM > 1.0)
                unsupported.Add($"StandingWaterDepthM ({gc.StandingWaterDepthM}) is outside supported range [0, 1] m.");
        }

        var status = unsupported.Count > 0 ? PhysicsApplicabilityStatus.Unsupported : PhysicsApplicabilityStatus.ResearchOnly;
        return (status, unsupported, warnings);
    }

    public static SurfaceAirLayerProperties ComputeSurfaceAirLayer(ClothingPhysicsEnvironment env)
    {
        ArgumentNullException.ThrowIfNull(env);

        var tMeanK = 273.15 + 0.5 * (env.ReferenceSkinTemperatureC + env.MeanRadiantTemperatureC);
        tMeanK = Math.Clamp(tMeanK, 220.0, 340.0);
        var hr = 4.0 * SkinEmissivity * StefanBoltzmann * tMeanK * tMeanK * tMeanK;

        var vRel = Math.Max(0.0, env.AirSpeedMs + 0.5 * env.WalkingSpeedMs);
        var hc = vRel <= 0.15
            ? StillAirConvectiveMinWPerM2K
            : Math.Max(StillAirConvectiveMinWPerM2K, 8.3 * Math.Pow(vRel, 0.6));

        var ia = 1.0 / (hc + hr);
        // Surface vapour transfer is governed by convective mass transfer h_e = L * h_c (radiation carries no vapour).
        var rea = 1.0 / (SiQuantity.LewisRatioKPerPa * hc);

        return new SurfaceAirLayerProperties(ia, rea, hc, hr);
    }

    /// <summary>
    /// Computes single-garment local dry and evaporative resistance for one covered subzone
    /// directly from its MaterialAssembly fabric layers, preserving SI units, sensitivity bounds,
    /// and explicit Tier D fallback disclosure when evaporative resistance is missing.
    /// </summary>
    public static LayerLocalResistance EvaluateGarmentLayer(
        ModularGarmentCatalog catalog,
        GarmentInstance instance,
        double coverageFraction)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(instance);

        var entry = catalog.GetEntry(instance.Variant.ArchetypeId);
        if (instance.Variant.CatalogVersion != catalog.Version || instance.Variant.AssemblyId is not { } assemblyId
            || !entry.AllowedAssemblyIds.Contains(assemblyId, StringComparer.Ordinal))
            throw new ArgumentException("Physics requires a variant resolved against the supplied catalog.", nameof(instance));
        var assembly = catalog.Materials.GetAssembly(assemblyId);

        double rctMin = 0.0, rctNom = 0.0, rctMax = 0.0;
        double retMin = 0.0, retNom = 0.0, retMax = 0.0;
        bool hasAllFabricRet = true;
        double minAirPerm = double.PositiveInfinity;
        var worstTier = ProvenanceTier.A;

        foreach (var layer in assembly.Layers)
        {
            // The sole is evaluated by the dedicated foot-to-ground path.
            if (entry.Archetype.Family == GarmentFamily.Footwear &&
                layer.Role is MaterialLayerRole.Insole or MaterialLayerRole.Midsole or MaterialLayerRole.Outsole)
                continue;
            var fabric = catalog.Materials.GetFabric(layer.FabricId);
            var rct = fabric.Properties.DryThermalResistance;
            if (rct.Quantity is { } qDry)
            {
                var b = rct.Provenance?.Uncertainty;
                rctMin += b?.Min ?? qDry.Value;
                rctNom += qDry.Value;
                rctMax += b?.Max ?? qDry.Value;
                worstTier = Worst(worstTier, rct.Provenance?.Tier ?? ProvenanceTier.D);
            }
            else
            {
                throw new InvalidOperationException($"Dry fabric resistance is missing for '{fabric.Id}'.");
            }

            var ret = fabric.Properties.EvaporativeResistance;
            if (ret.Quantity is { } qEvap)
            {
                var b = ret.Provenance?.Uncertainty;
                retMin += b?.Min ?? qEvap.Value;
                retNom += qEvap.Value;
                retMax += b?.Max ?? qEvap.Value;
                worstTier = Worst(worstTier, ret.Provenance?.Tier ?? ProvenanceTier.D);
            }
            else
            {
                hasAllFabricRet = false;
            }

            if (fabric.Properties.AirPermeability.Quantity is { } qAir)
            {
                if (qAir.Value < minAirPerm)
                    minAirPerm = qAir.Value;
            }
        }

        // Apply modifier scaling for InsulationWeight if explicitly specified
        var weightScale = 1.0;
        if (instance.Variant.Modifiers.TryGetValue(GarmentModifierKind.InsulationWeight, out var insWeight))
        {
            weightScale = insWeight switch
            {
                "light" => 0.85,
                "heavy" => 1.25,
                _ => 1.0
            };
        }

        var dry = SensitivityInterval.CreateOrdered(rctMin * weightScale, rctNom * weightScale, rctMax * weightScale);

        SensitivityInterval evap;
        bool isEvapFallback = false;
        if (hasAllFabricRet && retNom > 0.0)
        {
            evap = SensitivityInterval.CreateOrdered(retMin * weightScale, retNom * weightScale, retMax * weightScale);
        }
        else
        {
            // Explicit Tier D Lewis-relation fallback: R_e = I_cl / (L * i_m)
            isEvapFallback = true;
            worstTier = ProvenanceTier.D;
            var im = assembly.WaterResistance == WaterResistanceClass.WaterproofImpermeable
                ? ImpermeablePermeabilityIndexIm
                : DefaultFallbackPermeabilityIndexIm;
            var nomFallback = Math.Max(2.0, dry.Nominal / (SiQuantity.LewisRatioKPerPa * im));
            evap = SensitivityInterval.CreateOrdered(nomFallback * 0.65, nomFallback, nomFallback * 1.60);
        }

        if (!double.IsFinite(minAirPerm))
        {
            minAirPerm = assembly.WindBarrier switch
            {
                WindBarrierClass.Windproof => 1.0,
                WindBarrierClass.WindResistant => 15.0,
                WindBarrierClass.Moderate => 60.0,
                WindBarrierClass.Low => 180.0,
                _ => 320.0
            };
        }

        var fcl = entry.ThermalParameters.ClothingAreaFactor.Quantity?.Value ?? 1.05;

        return new LayerLocalResistance(
            instance.InstanceId,
            entry.Id,
            assembly.Id,
            instance.Slot,
            coverageFraction,
            dry,
            evap,
            minAirPerm,
            fcl,
            isEvapFallback,
            worstTier);
    }

    /// <summary>
    /// Computes saturated water vapour pressure (Pa) using the Magnus-Tetens formula over liquid water / ice.
    /// </summary>
    public static double SaturatedVapourPressurePa(double temperatureC)
    {
        if (temperatureC >= 0.0)
            return 610.94 * Math.Exp((17.625 * temperatureC) / (temperatureC + 243.04));
        return 611.21 * Math.Exp((22.587 * temperatureC) / (temperatureC + 273.86));
    }

    public static double ComputePermeabilityIndexIm(double totalDryM2KPerW, double totalEvapM2PaPerW)
    {
        if (totalDryM2KPerW <= 0.0 || totalEvapM2PaPerW <= 0.0)
            return 0.0;
        return Math.Clamp(totalDryM2KPerW / (SiQuantity.LewisRatioKPerPa * totalEvapM2PaPerW), 0.0, 1.0);
    }

    public static ProvenanceTier Worst(ProvenanceTier a, ProvenanceTier b) =>
        (ProvenanceTier)Math.Max((int)a, (int)b);

    private static void CheckBound(
        string name,
        double value,
        double outerMin,
        double outerMax,
        double candidateMin,
        double candidateMax,
        string unit,
        List<string> unsupported,
        List<string> warnings)
    {
        if (!double.IsFinite(value))
        {
            unsupported.Add($"{name} must be finite.");
            return;
        }
        if (value < outerMin || value > outerMax)
        {
            unsupported.Add($"{name} ({value:0.##} {unit}) is outside outer research bounds [{outerMin}, {outerMax}] {unit}.");
            return;
        }
        if (value < candidateMin || value > candidateMax)
        {
            warnings.Add($"{name} ({value:0.##} {unit}) exceeds candidate interval [{candidateMin}, {candidateMax}] {unit}; elevated research uncertainty.");
        }
    }
}

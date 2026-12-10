using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physics;

/// <summary>
/// CA-04.07 (#111): Unified clothing physics engine integrating local resistance (#105),
/// series/parallel heat paths (#106), fit/compression (#107), wind/ventilation (#108),
/// moisture/evaporation (#109), footwear ground-contact (#110), and cross-garment interactions
/// (outer shell shielding, wrist/ankle cuff seals, hood-up shielding, neck/collar sealing).
/// </summary>
public static class ClothingPhysicsEngine
{
    public static OutfitPhysicsEvaluation Evaluate(
        ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentInstance> wornGarments,
        OutfitState? outfitState,
        ClothingPhysicsEnvironment environment,
        IReadOnlyDictionary<string, double>? initialMoistureByInstance = null,
        double rainExposureHours = 1.0)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(wornGarments);
        ArgumentNullException.ThrowIfNull(environment);

        var anatomy = catalog.Anatomy;
        var (applicability, unsupportedReasons, warnings) = LocalThermalResistanceModel.ValidateEnvironment(environment);

        if (!double.IsFinite(rainExposureHours) || rainExposureHours < 0.0)
            unsupportedReasons.Add("Rain exposure duration must be finite and nonnegative.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var statesById = outfitState?.StatesByInstance ?? new Dictionary<string, GarmentState>(StringComparer.Ordinal);
        var localById = new Dictionary<string, LayerLocalResistance>(StringComparer.Ordinal);
        foreach (var garment in wornGarments)
        {
            if (!ids.Add(garment.InstanceId))
            {
                unsupportedReasons.Add($"Duplicate garment '{garment.InstanceId}'.");
                continue;
            }

            var variant = garment.Variant;
            if (variant.EffectiveCapabilities is not { } caps)
            {
                unsupportedReasons.Add($"Garment '{garment.InstanceId}' requires a catalog-resolved variant.");
                continue;
            }

            try
            {
                variant.EffectiveCoverage.ValidateAnatomy(anatomy);
                statesById.TryGetValue(garment.InstanceId, out var state);
                state?.ValidateAgainst(caps);
                if (state is null || state.Status == WearStatus.Worn)
                    localById.Add(garment.InstanceId, LocalThermalResistanceModel.EvaluateGarmentLayer(catalog, garment, 1.0));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
            {
                unsupportedReasons.Add($"Garment '{garment.InstanceId}': {ex.Message}");
            }
        }

        foreach (var id in statesById.Keys)
        {
            if (!ids.Contains(id))
                unsupportedReasons.Add($"State for unknown garment '{id}'.");
        }
        if (initialMoistureByInstance is not null)
        {
            foreach (var (id, saturation) in initialMoistureByInstance)
            {
                if (!ids.Contains(id) || !double.IsFinite(saturation) || saturation is < 0.0 or > 1.0)
                    unsupportedReasons.Add($"Moisture for garment '{id}' needs a known instance and finite saturation in [0, 1].");
            }
        }
        if (unsupportedReasons.Count > 0)
            return Unsupported(catalog, warnings, unsupportedReasons);

        var surfaceAir = LocalThermalResistanceModel.ComputeSurfaceAirLayer(environment);
        var interactions = new HashSet<string>(StringComparer.Ordinal);

        // Apply state-driven dynamic coverage (rolled sleeves, raised hoods)
        var effectiveGarments = new List<GarmentInstance>(wornGarments.Count);
        foreach (var g in wornGarments)
        {
            if (statesById.TryGetValue(g.InstanceId, out var st) && st.Status != WearStatus.Worn)
                continue;

            var adjustedCov = BuildStateAdjustedCoverage(anatomy, g.Variant.EffectiveCoverage, st, g.Variant.EffectiveCapabilities!, interactions);
            var adjustedVariant = g.Variant.WithCoverage(adjustedCov);
            effectiveGarments.Add(new GarmentInstance(g.InstanceId, adjustedVariant, g.Slot, g.LayerRank, g.Label));
        }

        var stack = RegionalStackBuilder.Build(anatomy, effectiveGarments);
        var instanceById = effectiveGarments.ToDictionary(g => g.InstanceId, StringComparer.Ordinal);

        var context = new CompatibilityEvaluationContext(effectiveGarments, stack,
            catalog.Entries.ToDictionary(entry => entry.Id, entry => entry.Archetype, StringComparer.Ordinal));
        var physical = CompatibilityEvaluator.Evaluate(context,
            CatalogCompatibilityRules.CreateDefaultRules(catalog, outfitState)
                .Where(rule => rule.Category == CompatibilityRuleCategory.Physical));
        unsupportedReasons.AddRange(physical.PhysicalViolations.Select(issue => issue.Reason));
        if (unsupportedReasons.Count > 0)
            return Unsupported(catalog, warnings, unsupportedReasons);
        warnings.AddRange(physical.UnresolvedPhysicalChecks.Select(issue => issue.Reason));

        const int maxPartialLayers = 6;
        foreach (var zone in stack.Subzones.Values)
        {
            if (zone.Layers.Count(layer => layer.CoverageFraction < 1.0) > maxPartialLayers)
                unsupportedReasons.Add($"Subzone '{zone.SubzoneId}' exceeds the research limit of {maxPartialLayers} partial layers.");
        }
        if (unsupportedReasons.Count > 0)
            return Unsupported(catalog, warnings, unsupportedReasons);

        var subzoneResults = new Dictionary<string, SubzoneThermalProperties>(anatomy.Subzones.Count, StringComparer.Ordinal);
        var worstOverallTier = ProvenanceTier.A;

        foreach (var subzone in anatomy.Subzones)
        {
            var zone = stack.Subzones[subzone.Id];
            var paths = SeriesParallelHeatPaths.EvaluateLayerPaths(zone, layers => EvaluatePath(subzone, layers));
            if (paths.Any(path => path.Fraction.Max - path.Fraction.Min > CoverageMask.ZeroTolerance))
                warnings.Add($"Subzone '{subzone.Id}' uses an independent-placement research nominal and bounds for unknown layer overlap.");
            var result = SeriesParallelHeatPaths.CombineLayerPaths(zone, paths);
            subzoneResults.Add(subzone.Id, result);
            worstOverallTier = LocalThermalResistanceModel.Worst(worstOverallTier, result.WorstProvenanceTier);
        }

        // Project 48 subzones -> 17 JOS-3 physiological segments via exact parallel conductance
        var segmentResults = new Dictionary<PhysiologicalSegmentId, SegmentThermalProperties>(17);
        foreach (var seg in anatomy.Segments)
        {
            segmentResults[seg.Id] = SeriesParallelHeatPaths.ProjectToSegment(anatomy, seg.Id, subzoneResults, surfaceAir);
        }

        var (ensIntrinsicDry, ensTotalDry, ensTotalEvap, ensIm) =
            SeriesParallelHeatPaths.ComputeWholeBodyParallelSummary(anatomy, segmentResults, surfaceAir);

        if (ensIm < 0.10 && effectiveGarments.Count > 0)
            warnings.Add($"Low ensemble permeability index (i_m = {ensIm:0.00}); elevated moisture/condensation risk during exertion.");

        return new OutfitPhysicsEvaluation(
            anatomy.Version,
            catalog.Version,
            applicability,
            surfaceAir,
            subzoneResults,
            segmentResults,
            ensIntrinsicDry,
            ensTotalDry,
            ensTotalEvap,
            ensIm,
            worstOverallTier,
            warnings.Distinct(StringComparer.Ordinal).ToList(),
            unsupportedReasons,
            interactions.OrderBy(x => x, StringComparer.Ordinal).ToList(),
            environment,
            catalog.Materials.Version);

        SubzoneThermalProperties EvaluatePath(BodySubzone subzone, IReadOnlyList<SubzoneLayerEntry> layers)
        {
            var isFootSole = subzone.Id is "foot.left.sole" or "foot.right.sole";
            var isFootUpper = subzone.Id is "foot.left.instep" or "foot.right.instep" or "foot.left.toes" or "foot.right.toes";

            if (layers.Count == 0)
            {
                if (isFootSole)
                {
                    var bareSole = FootwearThermalModel.EvaluateSolePath(
                        catalog, null, SensitivityInterval.Exact(0.0), SensitivityInterval.Exact(0.0), environment, surfaceAir);
                    if (bareSole.HasWaterIngressWarning)
                        warnings.Add($"Standing water on bare foot subzone '{subzone.Id}'.");
                    var eLimSole = MoistureAndEvaporationModel.ComputeEvaporativeLimits(
                        environment.ReferenceSkinTemperatureC, environment.AirTemperatureC, environment.RelativeHumidityPct,
                        bareSole.TotalEvaporativeResistanceM2PaPerW.Nominal);
                    var imSole = LocalThermalResistanceModel.ComputePermeabilityIndexIm(
                        bareSole.TotalDryResistanceM2KPerW.Nominal, bareSole.TotalEvaporativeResistanceM2PaPerW.Nominal);
                    return new SubzoneThermalProperties(
                        subzone.Id, subzone.ParentSegment, new CoverageFractionBounds(0.0, 0.0),
                        SensitivityInterval.Exact(0.0), bareSole.TotalDryResistanceM2KPerW,
                        SensitivityInterval.Exact(0.0), bareSole.TotalEvaporativeResistanceM2PaPerW,
                        1.0, imSole, eLimSole.MaxEvaporativeCoolingWPerM2, bareSole.GroundConductionFluxWPerM2,
                        false, ProvenanceTier.D, bareSole.AirDryConductanceWPerM2K, bareSole.GroundDryConductanceWPerM2K);
                }

                var eLimBare = MoistureAndEvaporationModel.ComputeEvaporativeLimits(
                    environment.ReferenceSkinTemperatureC, environment.AirTemperatureC, environment.RelativeHumidityPct,
                    surfaceAir.EvaporativeResistanceM2PaPerW);
                var imBare = LocalThermalResistanceModel.ComputePermeabilityIndexIm(
                    surfaceAir.DryResistanceM2KPerW, surfaceAir.EvaporativeResistanceM2PaPerW);
                return new SubzoneThermalProperties(
                    subzone.Id, subzone.ParentSegment, new CoverageFractionBounds(0.0, 0.0),
                    SensitivityInterval.Exact(0.0), SensitivityInterval.Exact(surfaceAir.DryResistanceM2KPerW),
                    SensitivityInterval.Exact(0.0), SensitivityInterval.Exact(surfaceAir.EvaporativeResistanceM2PaPerW),
                    1.0, imBare, eLimBare.MaxEvaporativeCoolingWPerM2, null, false, ProvenanceTier.D);
            }

            // Evaluate ordered inner-to-outer layers on this subzone
            var layerInfos = new List<(SubzoneLayerEntry StackEntry, GarmentInstance Instance, CatalogGarmentEntry CatalogEntry, LayerLocalResistance Local, FitEaseClass Fit)>(layers.Count);
            foreach (var le in layers)
            {
                var inst = instanceById[le.InstanceId];
                var catEntry = catalog.GetEntry(le.ArchetypeId);
                var local = localById[le.InstanceId];
                var fit = FitAndCompressionModel.ResolveEffectiveFitEase(catEntry.Construction, inst.Variant);
                layerInfos.Add((le, inst, catEntry, local, fit));
            }

            // Outermost layer governs wind and rain shielding for underlying layers on this subzone
            var outerLayer = layerInfos[^1];
            var outerAssembly = catalog.Materials.GetAssembly(outerLayer.Local.AssemblyId);
            var effectiveOuterAirPerm = outerLayer.Local.AirPermeabilityLPerM2S;
            if (isFootUpper && outerLayer.CatalogEntry.Construction.FootwearFit is { } fwUpper)
                effectiveOuterAirPerm = FootwearThermalModel.GetUpperEffectiveAirPermeability(fwUpper, outerLayer.Instance.Variant);

            if (layerInfos.Count > 1 &&
                (outerAssembly.WindBarrier >= WindBarrierClass.WindResistant ||
                 outerAssembly.WaterResistance >= WaterResistanceClass.WaterResistant))
            {
                interactions.Add("interaction.outer_shell_shielding");
            }

            var sealFactor = 1.0;
            if (subzone.Id.EndsWith(".wrist", StringComparison.Ordinal)
                && layerInfos.Any(layer => layer.CatalogEntry.Archetype.Family == GarmentFamily.Accessory)
                && layerInfos.Any(layer => layer.CatalogEntry.Archetype.Family is GarmentFamily.Outerwear or GarmentFamily.MidLayer or GarmentFamily.Suit))
            {
                sealFactor *= 0.78;
                interactions.Add("interaction.wrist_cuff_seal");
            }
            if (subzone.Id.EndsWith(".ankle", StringComparison.Ordinal)
                && layerInfos.Any(layer => layer.CatalogEntry.Construction.FootwearFit is { ShaftHeight: >= FootwearShaftHeightClass.Ankle })
                && layerInfos.Any(layer => layer.CatalogEntry.Archetype.Family is GarmentFamily.Trousers or GarmentFamily.Suit))
            {
                sealFactor *= 0.78;
                interactions.Add("interaction.ankle_boot_seal");
            }
            if (subzone.ParentSegment == PhysiologicalSegmentId.Neck &&
                layerInfos.Any(layer => layer.CatalogEntry.Archetype.Family == GarmentFamily.Accessory
                    || (statesById.TryGetValue(layer.Instance.InstanceId, out var state) && state.Collar == CollarState.Up)))
            {
                sealFactor *= 0.82;
                interactions.Add("interaction.neck_collar_seal");
            }

            var (windDryMult, windEvapMult) = WindAndVentilationModel.ComputeDynamicWindAndWalkingFactors(
                environment.AirSpeedMs,
                environment.WalkingSpeedMs,
                effectiveOuterAirPerm,
                outerLayer.CatalogEntry.Construction.OpeningVentilation,
                sealFactor);

            // Accumulate series stack dry & evaporative resistance (separating footwear sole if applicable)
            var stackDry = SensitivityInterval.Exact(0.0);
            var stackEvap = SensitivityInterval.Exact(0.0);
            var sockDry = SensitivityInterval.Exact(0.0);
            var sockEvap = SensitivityInterval.Exact(0.0);
            CatalogGarmentEntry? footwearOnSole = null;
            GarmentVariant? footwearVariantOnSole = null;
            bool hasEvapFallback = false;
            var worstZoneTier = ProvenanceTier.A;
            double maxFcl = 1.0;

            for (int i = 0; i < layerInfos.Count; i++)
            {
                var (_, inst, catEntry, local, fit) = layerInfos[i];
                worstZoneTier = LocalThermalResistanceModel.Worst(worstZoneTier, local.ProvenanceTier);
                if (local.IsEvaporativeFallback)
                    hasEvapFallback = true;
                if (local.ClothingAreaFactor > maxFcl)
                    maxFcl = local.ClothingAreaFactor;

                // Compression from any tighter outer layer above index i
                double compRetention = 1.0;
                for (int j = i + 1; j < layerInfos.Count; j++)
                {
                    var ret = FitAndCompressionModel.ComputeCompressionRetention(catEntry.Construction, fit, layerInfos[j].Fit);
                    if (ret < compRetention)
                        compRetention = ret;
                }

                // Air gap under this layer (attenuated by outer compression)
                var gapMeters = FitAndCompressionModel.GetNominalAirGapMeters(fit) * compRetention;
                var (gapDry, gapEvap) = FitAndCompressionModel.ComputeAirGapResistance(gapMeters, surfaceAir.RadiativeCoefficientWPerM2K);

                // Moisture saturation & fiber-aware wet dry-insulation retention
                double saturation = 0.0;
                if (initialMoistureByInstance is not null && initialMoistureByInstance.TryGetValue(inst.InstanceId, out var explicitSat))
                {
                    saturation = explicitSat;
                }
                else if (environment.PrecipitationRateMmPerHr > 0.0)
                {
                    // Inner layers are shielded by outermost layer's water resistance
                    var effectiveBarrier = i == layerInfos.Count - 1
                        ? catalog.Materials.GetAssembly(local.AssemblyId).WaterResistance
                        : outerAssembly.WaterResistance;
                    saturation = MoistureAndEvaporationModel.EstimateRainSaturation(
                        environment.PrecipitationRateMmPerHr, effectiveBarrier, rainExposureHours);
                }

                var wetRetention = MoistureAndEvaporationModel.ComputeWetDryInsulationRetention(
                    catalog.Materials, local.AssemblyId, saturation);

                // State ventilation (open closure, open vents)
                statesById.TryGetValue(inst.InstanceId, out var gState);
                var (stateDry, stateEvap) = WindAndVentilationModel.ComputeStateVentilationFactors(gState, subzone.ParentSegment);

                var layerDryRaw = SensitivityInterval.Add(local.DryResistanceM2KPerW.Scale(compRetention), gapDry);
                var layerDryWet = SensitivityInterval.CreateOrdered(
                    layerDryRaw.Min * wetRetention.Min * stateDry,
                    layerDryRaw.Nominal * wetRetention.Nominal * stateDry,
                    layerDryRaw.Max * wetRetention.Max * stateDry);

                var layerEvapAdj = SensitivityInterval.Add(local.EvaporativeResistanceM2PaPerW, gapEvap).Scale(stateEvap);

                if (isFootSole)
                {
                    if (catEntry.Archetype.Family == GarmentFamily.Footwear)
                    {
                        footwearOnSole = catEntry;
                        footwearVariantOnSole = inst.Variant;
                    }
                    else
                    {
                        sockDry = SensitivityInterval.Add(sockDry, layerDryWet);
                        sockEvap = SensitivityInterval.Add(sockEvap, layerEvapAdj);
                    }
                }
                else
                {
                    stackDry = SensitivityInterval.Add(stackDry, layerDryWet);
                    stackEvap = SensitivityInterval.Add(stackEvap, layerEvapAdj);
                }
            }

            if (isFootSole)
            {
                var soleEval = FootwearThermalModel.EvaluateSolePath(
                    catalog, footwearOnSole, sockDry, sockEvap, environment, surfaceAir, footwearVariantOnSole);
                if (soleEval.HasWaterIngressWarning)
                    warnings.Add($"Standing water ({environment.GroundContact?.StandingWaterDepthM:0.###} m) exceeds footwear waterproof height on '{subzone.Id}'.");

                var eLimSole = MoistureAndEvaporationModel.ComputeEvaporativeLimits(
                    environment.ReferenceSkinTemperatureC, environment.AirTemperatureC, environment.RelativeHumidityPct,
                    soleEval.TotalEvaporativeResistanceM2PaPerW.Nominal);
                var imSole = LocalThermalResistanceModel.ComputePermeabilityIndexIm(
                    soleEval.TotalDryResistanceM2KPerW.Nominal, soleEval.TotalEvaporativeResistanceM2PaPerW.Nominal);

                var soleIntrinsicDry = SensitivityInterval.CreateOrdered(
                    Math.Max(0.0, soleEval.TotalDryResistanceM2KPerW.Min - surfaceAir.DryResistanceM2KPerW / maxFcl),
                    Math.Max(0.0, soleEval.TotalDryResistanceM2KPerW.Nominal - surfaceAir.DryResistanceM2KPerW / maxFcl),
                    Math.Max(0.0, soleEval.TotalDryResistanceM2KPerW.Max - surfaceAir.DryResistanceM2KPerW / maxFcl));
                var soleIntrinsicEvap = SensitivityInterval.CreateOrdered(
                    Math.Max(0.0, soleEval.TotalEvaporativeResistanceM2PaPerW.Min - surfaceAir.EvaporativeResistanceM2PaPerW / maxFcl),
                    Math.Max(0.0, soleEval.TotalEvaporativeResistanceM2PaPerW.Nominal - surfaceAir.EvaporativeResistanceM2PaPerW / maxFcl),
                    Math.Max(0.0, soleEval.TotalEvaporativeResistanceM2PaPerW.Max - surfaceAir.EvaporativeResistanceM2PaPerW / maxFcl));

                return new SubzoneThermalProperties(
                    subzone.Id, subzone.ParentSegment, new CoverageFractionBounds(1.0, 1.0),
                    soleIntrinsicDry, soleEval.TotalDryResistanceM2KPerW,
                    soleIntrinsicEvap, soleEval.TotalEvaporativeResistanceM2PaPerW,
                    maxFcl, imSole, eLimSole.MaxEvaporativeCoolingWPerM2, soleEval.GroundConductionFluxWPerM2,
                    hasEvapFallback || footwearOnSole is not null, LocalThermalResistanceModel.Worst(worstZoneTier, ProvenanceTier.D),
                    soleEval.AirDryConductanceWPerM2K, soleEval.GroundDryConductanceWPerM2K);
            }

            // Apply dynamic wind & walking pumping to covered stack + surface air layer
            var coveredTotalDry = SensitivityInterval.Add(
                stackDry,
                SensitivityInterval.Exact(surfaceAir.DryResistanceM2KPerW / maxFcl)).Scale(windDryMult);
            var coveredTotalEvap = SensitivityInterval.Add(
                stackEvap,
                SensitivityInterval.Exact(surfaceAir.EvaporativeResistanceM2PaPerW / maxFcl)).Scale(windEvapMult);

            var effTotalDry = coveredTotalDry;
            var effTotalEvap = coveredTotalEvap;

            var effIntrinsicDry = SensitivityInterval.CreateOrdered(
                Math.Max(0.0, effTotalDry.Min - surfaceAir.DryResistanceM2KPerW / maxFcl),
                Math.Max(0.0, effTotalDry.Nominal - surfaceAir.DryResistanceM2KPerW / maxFcl),
                Math.Max(0.0, effTotalDry.Max - surfaceAir.DryResistanceM2KPerW / maxFcl));
            var effIntrinsicEvap = SensitivityInterval.CreateOrdered(
                Math.Max(0.0, effTotalEvap.Min - surfaceAir.EvaporativeResistanceM2PaPerW / maxFcl),
                Math.Max(0.0, effTotalEvap.Nominal - surfaceAir.EvaporativeResistanceM2PaPerW / maxFcl),
                Math.Max(0.0, effTotalEvap.Max - surfaceAir.EvaporativeResistanceM2PaPerW / maxFcl));

            var eLim = MoistureAndEvaporationModel.ComputeEvaporativeLimits(
                environment.ReferenceSkinTemperatureC, environment.AirTemperatureC, environment.RelativeHumidityPct,
                effTotalEvap.Nominal);
            var im = LocalThermalResistanceModel.ComputePermeabilityIndexIm(effTotalDry.Nominal, effTotalEvap.Nominal);

            return new SubzoneThermalProperties(
                subzone.Id, subzone.ParentSegment, new CoverageFractionBounds(1.0, 1.0),
                effIntrinsicDry, effTotalDry,
                effIntrinsicEvap, effTotalEvap,
                maxFcl, im, eLim.MaxEvaporativeCoolingWPerM2, null, hasEvapFallback, worstZoneTier);
        }
    }

    private static OutfitPhysicsEvaluation Unsupported(ModularGarmentCatalog catalog, List<string> warnings, List<string> unsupportedReasons)
    {
        return new OutfitPhysicsEvaluation(
            catalog.Anatomy.Version,
            catalog.Version,
            PhysicsApplicabilityStatus.Unsupported,
            null,
            new Dictionary<string, SubzoneThermalProperties>(StringComparer.Ordinal),
            new Dictionary<PhysiologicalSegmentId, SegmentThermalProperties>(),
            SensitivityInterval.Exact(0.0),
            SensitivityInterval.Exact(0.0),
            SensitivityInterval.Exact(0.0),
            0.0,
            ProvenanceTier.D,
            warnings,
            unsupportedReasons,
            Array.Empty<string>());
    }

    private static CoverageMask BuildStateAdjustedCoverage(
        AnatomyCatalog anatomy,
        CoverageMask baseMask,
        GarmentState? state,
        ClothingStateCapabilities capabilities,
        HashSet<string> interactions)
    {
        if (state is null || state.Status != WearStatus.Worn)
            return baseMask;

        var values = new Dictionary<string, double>(baseMask.CoverageBySubzone, StringComparer.Ordinal);
        bool changed = false;

        if (state.Sleeves == SleeveState.Rolled && capabilities.HasRollableSleeves)
        {
            foreach (var key in values.Keys.ToList())
            {
                var adj = WindAndVentilationModel.AdjustCoverageForRolledSleeves(key, values[key], state, capabilities);
                if (Math.Abs(adj - values[key]) > CoverageMask.ZeroTolerance)
                {
                    changed = true;
                    if (adj <= CoverageMask.ZeroTolerance) values.Remove(key);
                    else values[key] = adj;
                }
            }
            if (changed)
                interactions.Add("interaction.rolled_sleeves");
        }

        if (state.Hood == HoodState.Up && capabilities.HasHood)
        {
            values["head.crown"] = Math.Max(values.GetValueOrDefault("head.crown"), 0.85);
            values["head.ear.left"] = Math.Max(values.GetValueOrDefault("head.ear.left"), 0.90);
            values["head.ear.right"] = Math.Max(values.GetValueOrDefault("head.ear.right"), 0.90);
            values["neck.posterior"] = Math.Max(values.GetValueOrDefault("neck.posterior"), 0.80);
            changed = true;
            interactions.Add("interaction.hood_up_shielding");
        }

        return changed ? CoverageMask.Create(anatomy, values) : baseMask;
    }

}

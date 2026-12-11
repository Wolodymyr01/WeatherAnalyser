using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

public sealed record VariantValidationFailure(
    string RuleId,
    string Reason);

public sealed record VariantResolutionResult(
    bool IsValid,
    GarmentVariant? Variant,
    ClothingStateCapabilities? EffectiveCapabilities,
    IReadOnlyList<VariantValidationFailure> Failures);

/// <summary>
/// CA-03.08 (#103): Resolves garment modifiers into effective subzone CoverageMasks and capabilities,
/// rejecting incompatible modifier combinations with structured diagnostics.
/// </summary>
public static class VariantGeometryResolver
{
    private static readonly HashSet<string> OpenNaturalFabrics = new(StringComparer.OrdinalIgnoreCase)
    {
        "cotton", "linen", "silk", "wool", "merino", "viscose"
    };

    private static readonly HashSet<string> OpenWindFabrics = new(StringComparer.OrdinalIgnoreCase)
    {
        "cotton", "linen"
    };

    public static VariantResolutionResult TryResolve(
        ModularGarmentCatalog catalog,
        string archetypeId,
        IReadOnlyDictionary<GarmentModifierKind, string>? modifiers = null,
        BodySide? asymmetricSideOverride = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var failures = new List<VariantValidationFailure>();

        if (string.IsNullOrWhiteSpace(archetypeId) || !catalog.TryGetEntry(archetypeId, out var entry))
        {
            failures.Add(new("var.unknown_archetype", $"Archetype '{archetypeId}' does not exist in catalog '{catalog.Version}'."));
            return new VariantResolutionResult(false, null, null, new ReadOnlyCollection<VariantValidationFailure>(failures));
        }

        var archetype = entry.Archetype;
        var validatedMods = new SortedDictionary<GarmentModifierKind, string>();

        if (modifiers is not null)
        {
            foreach (var (kind, rawValue) in modifiers)
            {
                if (!archetype.AllowedModifiers.TryGetValue(kind, out var allowed))
                {
                    failures.Add(new(
                        "var.disallowed_modifier_kind",
                        $"Modifier '{kind}' is not allowed on archetype '{archetype.Id}'."));
                    continue;
                }

                var trimmed = rawValue?.Trim() ?? string.Empty;
                if (!allowed.Contains(trimmed, StringComparer.Ordinal))
                {
                    failures.Add(new(
                        "var.disallowed_modifier_value",
                        $"Modifier value '{rawValue}' is not allowed for '{kind}' on '{archetype.Id}'. Allowed: [{string.Join(", ", allowed)}]."));
                    continue;
                }

                validatedMods[kind] = trimmed;
            }
        }

        if (asymmetricSideOverride is { } side)
        {
            if (side is not (BodySide.Left or BodySide.Right))
            {
                failures.Add(new(
                    "var.invalid_asymmetric_side",
                    $"Asymmetric side override on '{archetype.Id}' must be Left or Right, not Midline."));
            }
            else if (!entry.SupportsAsymmetricSingleSide)
            {
                failures.Add(new(
                    "var.incompatible_asymmetric_side",
                    $"Archetype '{archetype.Id}' does not support single-side ({side}) instantiation."));
            }
        }

        // Cross-modifier physical/material compatibility rules
        if (validatedMods.TryGetValue(GarmentModifierKind.FabricClass, out var fabricClass))
        {
            if (validatedMods.TryGetValue(GarmentModifierKind.WaterResistance, out var waterRes) &&
                waterRes is "waterproof_breathable" or "waterproof_impermeable" &&
                OpenNaturalFabrics.Contains(fabricClass))
            {
                failures.Add(new(
                    "var.incompatible_fabric_waterproof",
                    $"FabricClass '{fabricClass}' cannot be combined with WaterResistance '{waterRes}' on '{archetype.Id}'."));
            }

            if (validatedMods.TryGetValue(GarmentModifierKind.WindResistance, out var windRes) &&
                string.Equals(windRes, "windproof", StringComparison.Ordinal) &&
                OpenWindFabrics.Contains(fabricClass))
            {
                failures.Add(new(
                    "var.incompatible_fabric_windproof",
                    $"Open weave FabricClass '{fabricClass}' cannot be combined with WindResistance 'windproof' on '{archetype.Id}'."));
            }
        }

        if (validatedMods.TryGetValue(GarmentModifierKind.FitEase, out var fitEase) &&
            validatedMods.TryGetValue(GarmentModifierKind.InsulationWeight, out var insWeight) &&
            string.Equals(fitEase, "compression", StringComparison.Ordinal) &&
            string.Equals(insWeight, "heavy", StringComparison.Ordinal))
        {
            failures.Add(new(
                "var.incompatible_fit_heavy_insulation",
                $"FitEase 'compression' is physically incompatible with InsulationWeight 'heavy' on '{archetype.Id}' (loft collapse)."));
        }

        if (failures.Count > 0)
            return new VariantResolutionResult(false, null, null, new ReadOnlyCollection<VariantValidationFailure>(failures));

        var assembly = ResolveAssembly(catalog.Materials, entry, validatedMods);
        if (assembly is null)
        {
            failures.Add(new("var.no_compatible_assembly",
                $"No allowed assembly on '{entry.Id}' matches its requested material and barrier modifiers."));
            return new VariantResolutionResult(false, null, null, failures.AsReadOnly());
        }

        var effectiveCoverage = ResolveCoverage(catalog.Anatomy, archetype.BaseCoverage, validatedMods, asymmetricSideOverride);
        if (effectiveCoverage.IsEmpty)
        {
            failures.Add(new(
                "var.empty_effective_coverage",
                $"Resolved modifiers on '{archetype.Id}' produced an empty coverage mask."));
            return new VariantResolutionResult(false, null, null, new ReadOnlyCollection<VariantValidationFailure>(failures));
        }

        var effectiveCaps = ResolveCapabilities(archetype.Capabilities, validatedMods);
        var canonicalKey = BuildCanonicalVariantKey(archetype.Id, validatedMods, asymmetricSideOverride);
        var variant = new GarmentVariant(
            canonicalKey,
            archetype.Id,
            new ReadOnlyDictionary<GarmentModifierKind, string>(validatedMods),
            effectiveCoverage, catalog.Version, assembly.Id, effectiveCaps);

        return new VariantResolutionResult(true, variant, effectiveCaps, Array.Empty<VariantValidationFailure>());
    }

    private static MaterialAssembly? ResolveAssembly(
        MaterialRegistry materials, CatalogGarmentEntry entry, IReadOnlyDictionary<GarmentModifierKind, string> modifiers)
    {
        modifiers.TryGetValue(GarmentModifierKind.FabricClass, out var fabric);
        modifiers.TryGetValue(GarmentModifierKind.WaterResistance, out var water);
        modifiers.TryGetValue(GarmentModifierKind.WindResistance, out var wind);

        foreach (var id in entry.AllowedAssemblyIds.Prepend(entry.DefaultAssemblyId).Distinct(StringComparer.Ordinal))
        {
            var assembly = materials.GetAssembly(id);
            if (fabric is not null && !MatchesFabric(materials, assembly, fabric))
                continue;
            if (water is not null && assembly.WaterResistance != (water switch
                {
                    "none" => WaterResistanceClass.None,
                    "dwr" => WaterResistanceClass.WaterRepellent,
                    "water_resistant" => WaterResistanceClass.WaterResistant,
                    "waterproof_breathable" => WaterResistanceClass.WaterproofBreathable,
                    "waterproof_impermeable" => WaterResistanceClass.WaterproofImpermeable,
                    _ => (WaterResistanceClass)(-1)
                }))
                continue;
            if (wind is not null && assembly.WindBarrier != (wind switch
                {
                    "open" => WindBarrierClass.Open,
                    "low" => WindBarrierClass.Low,
                    "moderate" => WindBarrierClass.Moderate,
                    "wind_resistant" => WindBarrierClass.WindResistant,
                    "windproof" => WindBarrierClass.Windproof,
                    _ => (WindBarrierClass)(-1)
                }))
                continue;
            return assembly;
        }

        return null;
    }

    private static bool MatchesFabric(MaterialRegistry materials, MaterialAssembly assembly, string requested)
    {
        var outer = assembly.Layers.LastOrDefault(layer => layer.Role != MaterialLayerRole.Outsole) ?? assembly.Layers[^1];
        var fabric = materials.GetFabric(outer.FabricId);
        var dominantFiber = fabric.FiberBlend.MaxBy(component => component.MassFraction)!.FiberId;
        return requested switch
        {
            "merino" => dominantFiber == "fiber.merino_wool",
            "wool" => dominantFiber is "fiber.wool_coarse" or "fiber.merino_wool",
            "synthetic" => dominantFiber is "fiber.polyester" or "fiber.nylon" or "fiber.synthetic_loft" or "fiber.elastane",
            "denim" => fabric.Id == "fabric.denim_mid",
            "canvas" => fabric.Id == "fabric.cotton_canvas",
            "fleece" => fabric.Id is "fabric.microfleece_100" or "fabric.fleece_200" or "fabric.fleece_pile_300",
            "softshell" => fabric.Id == "fabric.softshell_stretch",
            _ => dominantFiber == $"fiber.{requested}"
        };
    }

    private static CoverageMask ResolveCoverage(
        AnatomyCatalog anatomy,
        CoverageMask baseCoverage,
        IDictionary<GarmentModifierKind, string> mods,
        BodySide? asymmetricSideOverride)
    {
        var values = new Dictionary<string, double>(baseCoverage.CoverageBySubzone, StringComparer.Ordinal);

        if (mods.TryGetValue(GarmentModifierKind.SleeveLength, out var sleeve))
        {
            switch (sleeve)
            {
                case "sleeveless":
                    RemoveBilateral(anatomy, values, "shoulder.{side}.deltoid");
                    RemoveBilateral(anatomy, values, "arm.{side}.upper");
                    RemoveBilateral(anatomy, values, "arm.{side}.forearm");
                    RemoveBilateral(anatomy, values, "arm.{side}.wrist");
                    break;
                case "short":
                    SetBilateral(anatomy, values, "shoulder.{side}.deltoid", 1.0);
                    SetBilateral(anatomy, values, "arm.{side}.upper", 0.55);
                    RemoveBilateral(anatomy, values, "arm.{side}.forearm");
                    RemoveBilateral(anatomy, values, "arm.{side}.wrist");
                    break;
                case "long":
                    SetBilateral(anatomy, values, "shoulder.{side}.deltoid", 1.0);
                    SetBilateral(anatomy, values, "arm.{side}.upper", 1.0);
                    SetBilateral(anatomy, values, "arm.{side}.forearm", 1.0);
                    SetBilateral(anatomy, values, "arm.{side}.wrist", 0.85);
                    break;
            }
        }

        if (mods.TryGetValue(GarmentModifierKind.HemLength, out var hem))
        {
            switch (hem)
            {
                case "hip":
                    values["pelvis.anterior"] = 1.0;
                    values["pelvis.posterior"] = 1.0;
                    SetBilateral(anatomy, values, "pelvis.hip.{side}", 1.0);
                    RemoveBilateral(anatomy, values, "thigh.{side}.upper");
                    RemoveBilateral(anatomy, values, "thigh.{side}.lower");
                    RemoveBilateral(anatomy, values, "thigh.{side}.knee");
                    RemoveBilateral(anatomy, values, "leg.{side}.shin");
                    RemoveBilateral(anatomy, values, "leg.{side}.calf");
                    RemoveBilateral(anatomy, values, "leg.{side}.ankle");
                    break;
                case "short":
                case "mini":
                    SetBilateral(anatomy, values, "thigh.{side}.upper", 1.0);
                    RemoveBilateral(anatomy, values, "thigh.{side}.lower");
                    RemoveBilateral(anatomy, values, "thigh.{side}.knee");
                    RemoveBilateral(anatomy, values, "leg.{side}.shin");
                    RemoveBilateral(anatomy, values, "leg.{side}.calf");
                    RemoveBilateral(anatomy, values, "leg.{side}.ankle");
                    break;
                case "mid_thigh":
                    SetBilateral(anatomy, values, "thigh.{side}.upper", 1.0);
                    SetBilateral(anatomy, values, "thigh.{side}.lower", 0.50);
                    RemoveBilateral(anatomy, values, "thigh.{side}.knee");
                    RemoveBilateral(anatomy, values, "leg.{side}.shin");
                    RemoveBilateral(anatomy, values, "leg.{side}.calf");
                    RemoveBilateral(anatomy, values, "leg.{side}.ankle");
                    break;
                case "knee":
                    SetBilateral(anatomy, values, "thigh.{side}.upper", 1.0);
                    SetBilateral(anatomy, values, "thigh.{side}.lower", 1.0);
                    SetBilateral(anatomy, values, "thigh.{side}.knee", 0.60);
                    RemoveBilateral(anatomy, values, "leg.{side}.shin");
                    RemoveBilateral(anatomy, values, "leg.{side}.calf");
                    RemoveBilateral(anatomy, values, "leg.{side}.ankle");
                    break;
                case "midi":
                    SetBilateral(anatomy, values, "thigh.{side}.upper", 1.0);
                    SetBilateral(anatomy, values, "thigh.{side}.lower", 1.0);
                    SetBilateral(anatomy, values, "thigh.{side}.knee", 1.0);
                    SetBilateral(anatomy, values, "leg.{side}.shin", 0.45);
                    SetBilateral(anatomy, values, "leg.{side}.calf", 0.45);
                    RemoveBilateral(anatomy, values, "leg.{side}.ankle");
                    break;
                case "maxi":
                    SetBilateral(anatomy, values, "thigh.{side}.upper", 1.0);
                    SetBilateral(anatomy, values, "thigh.{side}.lower", 1.0);
                    SetBilateral(anatomy, values, "thigh.{side}.knee", 1.0);
                    SetBilateral(anatomy, values, "leg.{side}.shin", 1.0);
                    SetBilateral(anatomy, values, "leg.{side}.calf", 1.0);
                    SetBilateral(anatomy, values, "leg.{side}.ankle", 0.70);
                    break;
            }
        }

        if (mods.TryGetValue(GarmentModifierKind.Neckline, out var neckline))
        {
            if (string.Equals(neckline, "turtleneck", StringComparison.Ordinal))
            {
                values["neck.anterior"] = 0.90;
                values["neck.posterior"] = 0.90;
            }
            else if (string.Equals(neckline, "crew", StringComparison.Ordinal))
            {
                values.Remove("neck.anterior");
                values.Remove("neck.posterior");
            }
        }

        if (mods.TryGetValue(GarmentModifierKind.FootwearExposure, out var exposure))
        {
            switch (exposure)
            {
                case "minimal":
                    SetBilateral(anatomy, values, "foot.{side}.instep", 0.20);
                    RemoveBilateral(anatomy, values, "foot.{side}.toes");
                    break;
                case "open_strapped":
                    SetBilateral(anatomy, values, "foot.{side}.instep", 0.45);
                    SetBilateral(anatomy, values, "foot.{side}.toes", 0.20);
                    break;
                case "semi_closed":
                    SetBilateral(anatomy, values, "foot.{side}.instep", 0.60);
                    SetBilateral(anatomy, values, "foot.{side}.toes", 0.70);
                    break;
                case "closed_toe_vented":
                    SetBilateral(anatomy, values, "foot.{side}.instep", 0.70);
                    SetBilateral(anatomy, values, "foot.{side}.toes", 1.00);
                    break;
            }
        }

        if (asymmetricSideOverride is { } keepSide)
        {
            var dropSide = keepSide == BodySide.Left ? BodySide.Right : BodySide.Left;
            foreach (var subzoneId in values.Keys.ToList())
            {
                if (anatomy.GetSubzone(subzoneId).Side == dropSide)
                    values.Remove(subzoneId);
            }
        }

        return CoverageMask.Create(anatomy, values);
    }

    private static ClothingStateCapabilities ResolveCapabilities(
        ClothingStateCapabilities baseCaps,
        IDictionary<GarmentModifierKind, string> mods)
    {
        var caps = baseCaps;
        if (mods.TryGetValue(GarmentModifierKind.SleeveLength, out var sleeve) &&
            sleeve is "sleeveless" or "short")
        {
            caps = caps with { HasRollableSleeves = false };
        }
        return caps;
    }

    private static void SetBilateral(AnatomyCatalog anatomy, Dictionary<string, double> values, string template, double fraction)
    {
        var (left, right) = anatomy.ResolveBilateral(template);
        values[left] = fraction;
        values[right] = fraction;
    }

    private static void RemoveBilateral(AnatomyCatalog anatomy, Dictionary<string, double> values, string template)
    {
        var (left, right) = anatomy.ResolveBilateral(template);
        values.Remove(left);
        values.Remove(right);
    }

    private static string BuildCanonicalVariantKey(
        string archetypeId,
        IDictionary<GarmentModifierKind, string> modifiers,
        BodySide? asymmetricSideOverride)
    {
        var parts = modifiers
            .OrderBy(kv => kv.Key)
            .Select(kv => $"{kv.Key.ToString().ToLowerInvariant()}={Uri.EscapeDataString(kv.Value)}")
            .ToList();
        if (asymmetricSideOverride is { } side)
            parts.Add($"side={side.ToString().ToLowerInvariant()}");

        return parts.Count == 0
            ? archetypeId
            : $"{archetypeId}[{string.Join(";", parts)}]";
    }
}

/// <summary>
/// Hard user/context constraints evaluated alongside physical and soft rules.
/// Hard constraints are NEVER silently relaxed.
/// </summary>
public sealed record CatalogConstraintProfile(
    IReadOnlyList<string>? ExcludedArchetypeIds = null,
    IReadOnlyList<string>? RequiredArchetypeIds = null,
    DressCode AllowedDressCodes = DressCode.None,
    bool RequireWaterproofOuterwear = false);

/// <summary>
/// CA-03.08 (#103): Physical, hard-constraint, and soft-preference compatibility rules
/// plugged into CA-02 CompatibilityEvaluator (#93).
/// </summary>
public static class CatalogCompatibilityRules
{
    public static IReadOnlyList<CompatibilityRule> CreateDefaultRules(
        ModularGarmentCatalog catalog,
        OutfitState? outfitState = null,
        CatalogConstraintProfile? constraints = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var rules = new List<CompatibilityRule>
        {
            CompatibilityEvaluator.NoSameSlotStackCollisionRule,
            CreateFootwearSockVolumeRule(catalog),
            CreateOuterLayerFitNestingRule(catalog),
            CreateDuplicateFootwearRule(catalog),
            CreateHoodHeadwearConflictRule(catalog, outfitState),
            CreateCottonUnderImpermeableShellSoftRule(catalog),
            CreateExcessiveTorsoBulkSoftRule(catalog)
        };

        if (constraints is not null)
        {
            if (constraints.ExcludedArchetypeIds is { Count: > 0 })
                rules.Add(CreateExcludedArchetypeHardRule(constraints.ExcludedArchetypeIds));
            if (constraints.RequiredArchetypeIds is { Count: > 0 })
                rules.Add(CreateRequiredArchetypeHardRule(constraints.RequiredArchetypeIds));
            if (constraints.AllowedDressCodes != DressCode.None)
                rules.Add(CreateDressCodeHardRule(catalog, constraints.AllowedDressCodes));
            if (constraints.RequireWaterproofOuterwear)
                rules.Add(CreateWaterproofOuterHardRule(catalog));
        }

        return new ReadOnlyCollection<CompatibilityRule>(rules);
    }

    private static CompatibilityRule CreateFootwearSockVolumeRule(ModularGarmentCatalog catalog) => new(
        "phys.footwear_sock_volume",
        CompatibilityRuleCategory.Physical,
        "Combined thickness of worn socks must fit within the footwear toe-box volume allowance.",
        ctx =>
        {
            foreach (var subzoneId in new[] { "foot.left.toes", "foot.right.toes", "foot.left.instep", "foot.right.instep" })
            {
                if (!ctx.Stack.Subzones.TryGetValue(subzoneId, out var stack))
                    continue;

                var footwearLayers = stack.Layers
                    .Where(l => catalog.TryGetEntry(l.ArchetypeId, out var e) && e.Archetype.Family == GarmentFamily.Footwear)
                    .ToList();
                var sockLayers = stack.Layers
                    .Where(l => catalog.TryGetEntry(l.ArchetypeId, out var e) && e.Archetype.Family == GarmentFamily.Socks)
                    .ToList();

                if (footwearLayers.Count == 0 || sockLayers.Count == 0)
                    continue;

                var totalSockMm = sockLayers.Sum(l => catalog.GetEntry(l.ArchetypeId).Construction.SockFit!.NominalThicknessMm);
                foreach (var fw in footwearLayers)
                {
                    var fwEntry = catalog.GetEntry(fw.ArchetypeId);
                    var maxMm = fwEntry.Construction.FootwearFit!.MaxCompatibleSockThicknessMm;
                    if (totalSockMm > maxMm + 1e-6)
                    {
                        var affected = sockLayers.Select(s => s.InstanceId).Append(fw.InstanceId).Distinct(StringComparer.Ordinal).ToList();
                        return new CompatibilityViolation(
                            "phys.footwear_sock_volume",
                            CompatibilityRuleCategory.Physical,
                            $"Combined sock thickness ({totalSockMm:0.0} mm) exceeds footwear '{fwEntry.Id}' maximum compatible sock thickness ({maxMm:0.0} mm) on '{subzoneId}'.",
                            affected);
                    }
                }
            }
            return null;
        });

    private static CompatibilityRule CreateOuterLayerFitNestingRule(ModularGarmentCatalog catalog) => new(
        "phys.outer_layer_fit_nesting",
        CompatibilityRuleCategory.Physical,
        "Close- or compression-fit outer layers cannot physically fit over bulky or very bulky midlayers on overlapping torso/arm subzones.",
        ctx =>
        {
            var instancesById = ctx.WornGarments.ToDictionary(g => g.InstanceId, StringComparer.Ordinal);
            foreach (var subzone in ctx.Stack.Subzones.Values)
            {
                if (subzone.ParentSegment is not (PhysiologicalSegmentId.Chest or PhysiologicalSegmentId.Back
                    or PhysiologicalSegmentId.LShoulder or PhysiologicalSegmentId.RShoulder))
                    continue;

                var bulkyMid = subzone.Layers.FirstOrDefault(l =>
                    l.Slot is LayerSlot.MidInner or LayerSlot.MidOuter &&
                    catalog.TryGetEntry(l.ArchetypeId, out var e) &&
                    (e.Construction.Bulk >= GarmentBulkClass.Bulky ||
                     (instancesById.TryGetValue(l.InstanceId, out var inst) &&
                      inst.Variant.Modifiers.TryGetValue(GarmentModifierKind.InsulationWeight, out var w) && w == "heavy")));

                if (bulkyMid is null)
                    continue;

                foreach (var outer in subzone.Layers.Where(l => l.Slot is LayerSlot.Outer or LayerSlot.Shell))
                {
                    if (!catalog.TryGetEntry(outer.ArchetypeId, out var outerEntry))
                        continue;

                    var effectiveFit = outerEntry.Construction.DefaultFitEase;
                    if (instancesById.TryGetValue(outer.InstanceId, out var outerInst) &&
                        outerInst.Variant.Modifiers.TryGetValue(GarmentModifierKind.FitEase, out var modFit))
                    {
                        effectiveFit = modFit switch
                        {
                            "compression" => FitEaseClass.Compression,
                            "close" => FitEaseClass.Close,
                            "regular" => FitEaseClass.Regular,
                            "relaxed" => FitEaseClass.Relaxed,
                            "oversized" => FitEaseClass.Oversized,
                            _ => effectiveFit
                        };
                    }

                    if (effectiveFit <= FitEaseClass.Close)
                    {
                        return new CompatibilityViolation(
                            "phys.outer_layer_fit_nesting",
                            CompatibilityRuleCategory.Physical,
                            $"Close-fitting outer garment '{outer.ArchetypeId}' ({effectiveFit}) cannot fit over bulky midlayer '{bulkyMid.ArchetypeId}' on '{subzone.SubzoneId}'.",
                            [bulkyMid.InstanceId, outer.InstanceId]);
                    }
                }
            }
            return null;
        });

    private static CompatibilityRule CreateDuplicateFootwearRule(ModularGarmentCatalog catalog) => new(
        "phys.duplicate_footwear",
        CompatibilityRuleCategory.Physical,
        "Cannot wear more than one footwear item on the same foot.",
        ctx =>
        {
            foreach (var subzoneId in new[] { "foot.left.sole", "foot.right.sole" })
            {
                if (!ctx.Stack.Subzones.TryGetValue(subzoneId, out var stack))
                    continue;

                var footwear = stack.Layers
                    .Where(l => catalog.TryGetEntry(l.ArchetypeId, out var e) && e.Archetype.Family == GarmentFamily.Footwear)
                    .ToList();
                if (footwear.Count > 1)
                {
                    return new CompatibilityViolation(
                        "phys.duplicate_footwear",
                        CompatibilityRuleCategory.Physical,
                        $"Multiple footwear items worn simultaneously on '{subzoneId}': {string.Join(", ", footwear.Select(f => f.InstanceId))}.",
                        footwear.Select(f => f.InstanceId).ToList());
                }
            }
            return null;
        });

    private static CompatibilityRule CreateHoodHeadwearConflictRule(ModularGarmentCatalog catalog, OutfitState? outfitState) => new(
        "phys.hood_headwear_conflict",
        CompatibilityRuleCategory.Physical,
        "A raised hood cannot be worn over rigid, wide-brim, or bulky headwear that blocks hood geometry.",
        ctx =>
        {
            if (outfitState is null)
                return null;

            var hoodUpInstances = ctx.WornGarments
                .Where(g => outfitState.StatesByInstance.TryGetValue(g.InstanceId, out var st) &&
                            st.Status == WearStatus.Worn && st.Hood == HoodState.Up)
                .ToList();
            if (hoodUpInstances.Count == 0)
                return null;

            foreach (var g in ctx.WornGarments)
            {
                if (catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                    entry.Construction.HeadwearGeometry is { BlocksHoodUp: true })
                {
                    return new CompatibilityViolation(
                        "phys.hood_headwear_conflict",
                        CompatibilityRuleCategory.Physical,
                        $"Headwear '{entry.Id}' blocks wearing hood up on '{hoodUpInstances[0].Variant.ArchetypeId}'.",
                        [g.InstanceId, hoodUpInstances[0].InstanceId]);
                }
            }
            return null;
        });

    private static CompatibilityRule CreateExcludedArchetypeHardRule(IReadOnlyList<string> excludedIds)
    {
        var excludedSet = new HashSet<string>(excludedIds, StringComparer.Ordinal);
        return new(
            "hard.excluded_archetype",
            CompatibilityRuleCategory.HardConstraint,
            "Worn outfit must not include any user-excluded archetype.",
            ctx =>
            {
                var offending = ctx.WornGarments.Where(g => excludedSet.Contains(g.Variant.ArchetypeId)).ToList();
                if (offending.Count == 0)
                    return null;

                return new CompatibilityViolation(
                    "hard.excluded_archetype",
                    CompatibilityRuleCategory.HardConstraint,
                    $"Outfit includes excluded archetype(s): {string.Join(", ", offending.Select(o => o.Variant.ArchetypeId))}.",
                    offending.Select(o => o.InstanceId).ToList(),
                    OptionalRelaxationHint: $"Remove excluded archetype(s) or explicitly allow [{string.Join(", ", offending.Select(o => o.Variant.ArchetypeId))}] in availability profile.");
            });
    }

    private static CompatibilityRule CreateRequiredArchetypeHardRule(IReadOnlyList<string> requiredIds) => new(
        "hard.required_archetype",
        CompatibilityRuleCategory.HardConstraint,
        "Worn outfit must include every user-required archetype.",
        ctx =>
        {
            var wornSet = ctx.WornGarments.Select(g => g.Variant.ArchetypeId).ToHashSet(StringComparer.Ordinal);
            var missing = requiredIds.Where(id => !wornSet.Contains(id)).ToList();
            if (missing.Count == 0)
                return null;

            return new CompatibilityViolation(
                "hard.required_archetype",
                CompatibilityRuleCategory.HardConstraint,
                $"Outfit is missing required archetype(s): {string.Join(", ", missing)}.",
                Array.Empty<string>(),
                OptionalRelaxationHint: $"Add required archetype(s) [{string.Join(", ", missing)}] or explicitly relax requirement.");
        });

    private static CompatibilityRule CreateDressCodeHardRule(ModularGarmentCatalog catalog, DressCode allowedCodes)
    {
        allowedCodes.ValidateDefinedFlags();
        var formatted = allowedCodes.ToString();
        return new(
            "hard.dress_code_context",
            CompatibilityRuleCategory.HardConstraint,
            $"Visible garments must satisfy the required '{formatted}' dress-code context.",
            ctx =>
            {
                var offending = new List<string>();
                foreach (var g in ctx.WornGarments)
                {
                    if (!catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry))
                        continue;
                    if (entry.Archetype.Family == GarmentFamily.Underwear || g.Slot == LayerSlot.SkinContact)
                        continue;
                    if (!entry.Construction.DressCodes.MatchesAny(allowedCodes))
                        offending.Add(g.InstanceId);
                }
                if (offending.Count == 0)
                    return null;

                return new CompatibilityViolation(
                    "hard.dress_code_context",
                    CompatibilityRuleCategory.HardConstraint,
                    $"Garment(s) [{string.Join(", ", offending)}] do not match required dress code '{formatted}'.",
                    offending,
                    OptionalRelaxationHint: $"Replace non-conforming garment(s) or explicitly relax dress code '{formatted}'.");
            });
    }

    private static CompatibilityRule CreateWaterproofOuterHardRule(ModularGarmentCatalog catalog) => new(
        "hard.waterproof_outer_required",
        CompatibilityRuleCategory.HardConstraint,
        "Outfit must include waterproof outerwear when rain protection is required.",
        ctx =>
        {
            var hasWaterproofOuter = ctx.WornGarments.Any(g =>
                catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                entry.Archetype.Family == GarmentFamily.Outerwear &&
                catalog.Materials.GetAssembly(g.Variant.AssemblyId ?? entry.DefaultAssemblyId).WaterResistance is
                    WaterResistanceClass.WaterproofBreathable or WaterResistanceClass.WaterproofImpermeable);

            if (hasWaterproofOuter)
                return null;

            return new CompatibilityViolation(
                "hard.waterproof_outer_required",
                CompatibilityRuleCategory.HardConstraint,
                "No waterproof outerwear layer is present in the worn outfit.",
                Array.Empty<string>(),
                OptionalRelaxationHint: "Add a waterproof shell/parka or explicitly relax waterproof requirement.");
        });

    private static CompatibilityRule CreateCottonUnderImpermeableShellSoftRule(ModularGarmentCatalog catalog) => new(
        "soft.cotton_under_impermeable_shell",
        CompatibilityRuleCategory.SoftPreference,
        "Hydrophilic cotton base layer under an impermeable shell increases damp-chill risk during exertion.",
        ctx =>
        {
            var cottonBases = ctx.WornGarments.Where(g =>
                catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                entry.Archetype.Family is GarmentFamily.BaseLayer or GarmentFamily.Top &&
                catalog.Materials.GetAssembly(g.Variant.AssemblyId ?? entry.DefaultAssemblyId).Layers.Any(l =>
                    catalog.Materials.GetFabric(l.FabricId).FiberBlend.Any(fb => fb.FiberId == "fiber.cotton")))
                .ToList();

            var impermeableShells = ctx.WornGarments.Where(g =>
                catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                catalog.Materials.GetAssembly(g.Variant.AssemblyId ?? entry.DefaultAssemblyId).WaterResistance == WaterResistanceClass.WaterproofImpermeable)
                .ToList();

            if (cottonBases.Count == 0 || impermeableShells.Count == 0)
                return null;

            return new CompatibilityViolation(
                "soft.cotton_under_impermeable_shell",
                CompatibilityRuleCategory.SoftPreference,
                "Cotton base layer paired with impermeable rain shell may trap sweat moisture.",
                cottonBases.Concat(impermeableShells).Select(g => g.InstanceId).Distinct(StringComparer.Ordinal).ToList(),
                SoftPenalty: 0.35);
        });

    private static CompatibilityRule CreateExcessiveTorsoBulkSoftRule(ModularGarmentCatalog catalog) => new(
        "soft.excessive_torso_bulk",
        CompatibilityRuleCategory.SoftPreference,
        "Stacking more than two bulky/very-bulky torso layers reduces mobility.",
        ctx =>
        {
            if (!ctx.Stack.Subzones.TryGetValue("torso.chest.upper", out var chest))
                return null;

            var bulky = chest.Layers
                .Where(l => catalog.TryGetEntry(l.ArchetypeId, out var e) && e.Construction.Bulk >= GarmentBulkClass.Bulky)
                .ToList();
            if (bulky.Count <= 2)
                return null;

            return new CompatibilityViolation(
                "soft.excessive_torso_bulk",
                CompatibilityRuleCategory.SoftPreference,
                $"Stacking {bulky.Count} bulky layers on the torso may restrict movement.",
                bulky.Select(b => b.InstanceId).ToList(),
                SoftPenalty: 0.25 * (bulky.Count - 2));
        });
}

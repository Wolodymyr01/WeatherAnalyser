using System.IO;
using System.Text.Json;
using WeatherAnalyser.Core.ClothingAdvisor;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

internal static partial class Program
{
    private static void ClothingAdvisorCatalogChecks()
    {
        var catalog = DefaultModularCatalog.V1;
        var anatomy = catalog.Anatomy;
        var materials = catalog.Materials;

        // ------------------------------------------------------------------
        // #96 CA-03.01: Materials & construction separation, blends, provenance
        // ------------------------------------------------------------------
        Equal("materials-v1", materials.Version, "Default material registry version");
        Equal("catalog-v1", catalog.Version, "Default modular catalog version");
        True(materials.Fibers.Count >= 12, "Material registry defines core natural, synthetic, fill, and sole fibers");
        True(materials.Fabrics.Count >= 30, "Material registry defines fabrics across weaves, knits, fills, and soles");
        True(materials.Assemblies.Count >= 35, "Material registry defines single- and multi-layer assemblies");

        // Verify CatalogSourceRegistry matches all source IDs in garment-sources-v1.json
        var fixtureRoot = Path.Combine(FindRepoRoot(), "tests", "fixtures", "clothing-advisor");
        using var srcJson = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtureRoot, "garment-sources-v1.json")));
        foreach (var src in srcJson.RootElement.GetProperty("sources").EnumerateArray())
        {
            var id = src.GetProperty("id").GetString()!;
            True(CatalogSourceRegistry.TryGet(id, out var rec), $"CatalogSourceRegistry includes {id}");
            True(rec.IsLiteratureMeasurementSource, $"{id} is marked as literature measurement source");
        }
        True(CatalogSourceRegistry.TryGet(CatalogSourceRegistry.EngineeringBasisSourceId, out var engRec),
            "CatalogSourceRegistry includes Tier D engineering basis source");
        True(!engRec.IsLiteratureMeasurementSource, "Engineering basis source is never a literature measurement source");

        // Reject invalid fiber blend sum (!= 1.0)
        var sampleProps = materials.GetFabric("fabric.cotton_jersey_light").Properties;
        ExpectClothingException<ArgumentException>(
            () => new FabricDefinition("fabric.bad_blend", "Bad Blend", FabricStructure.Knit,
                [new FiberBlendComponent("fiber.cotton", 0.6), new FiberBlendComponent("fiber.polyester", 0.3)],
                sampleProps),
            "FabricDefinition rejects fiber blends not summing to 1.0");

        // Reject garment-scoped quantity inside FabricPhysicalProperties (strict Material vs Garment separation)
        var garmentScopedQty = CatalogSourceRegistry.CreateEngineeringEstimate(
            "bad.scope", 0.2, 0.1, 0.3, SiUnit.KgPerM2, "kg/m2", MeasurementScope.Garment);
        ExpectClothingException<ArgumentException>(
            () => new FabricPhysicalProperties(
                garmentScopedQty,
                sampleProps.Thickness,
                sampleProps.DryThermalResistance,
                sampleProps.EvaporativeResistance,
                sampleProps.AirPermeability),
            "FabricPhysicalProperties rejects Garment-scoped quantity");

        // Missing unmeasured fabric properties remain explicitly null (e.g., rubber outsole RET)
        var rubberSole = materials.GetFabric("fabric.rubber_outsole");
        True(rubberSole.Properties.EvaporativeResistance.Quantity is null,
            "Impermeable rubber sole preserves missing RET as null");

        // ------------------------------------------------------------------
        // #97–#102 CA-03.02..07: All 6 garment family catalogs (~130 target)
        // ------------------------------------------------------------------
        Equal(135, catalog.Entries.Count, "Default catalog v1 contains 135 approved archetypes");
        Equal(10, catalog.GetByFamily(GarmentFamily.Underwear).Count, "Underwear archetype count");
        Equal(4, catalog.GetByFamily(GarmentFamily.BaseLayer).Count, "Thermal base-layer archetype count");
        Equal(10, catalog.GetByFamily(GarmentFamily.Top).Count, "Top archetype count");
        Equal(18, catalog.GetByFamily(GarmentFamily.MidLayer).Count, "Mid-layer archetype count");
        Equal(24, catalog.GetByFamily(GarmentFamily.Outerwear).Count, "Outerwear archetype count");
        Equal(11, catalog.GetByFamily(GarmentFamily.Trousers).Count, "Trousers archetype count");
        Equal(4, catalog.GetByFamily(GarmentFamily.Skirt).Count, "Skirt archetype count");
        Equal(5, catalog.GetByFamily(GarmentFamily.Dress).Count, "Dress archetype count");
        Equal(4, catalog.GetByFamily(GarmentFamily.Suit).Count, "Suit archetype count");
        Equal(18, catalog.GetByFamily(GarmentFamily.Footwear).Count, "Footwear archetype count");
        Equal(7, catalog.GetByFamily(GarmentFamily.Socks).Count, "Socks archetype count");
        Equal(20, catalog.GetByFamily(GarmentFamily.Accessory).Count, "Accessory archetype count");

        // Every catalog entry carries a non-empty ShortDescription for UI presentation
        True(catalog.Entries.All(e => !string.IsNullOrWhiteSpace(e.ShortDescription)),
            "Every catalog entry provides a non-empty ShortDescription");

        // Open vs closed-toe sandal & FootwearExposure / SoleThickness checks
        var openSandal = catalog.GetEntry("footwear.sandals_strapped");
        var closedSandal = catalog.GetEntry("footwear.sandals_closed_toe");
        True(closedSandal.Archetype.BaseCoverage.GetSubzoneCoverage("foot.left.toes") >
             openSandal.Archetype.BaseCoverage.GetSubzoneCoverage("foot.left.toes"),
            "Closed-toe sandals cover more toe area than open strapped sandals");

        var flipFlopClosedReject = VariantGeometryResolver.TryResolve(
            catalog, "footwear.flip_flops",
            new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.FootwearExposure] = "closed_toe_vented" });
        True(!flipFlopClosedReject.IsValid && flipFlopClosedReject.Failures.Any(f => f.RuleId == "var.disallowed_modifier_value"),
            "Flip-flops reject closed_toe_vented exposure modifier");

        var sandalSemiClosed = VariantGeometryResolver.TryResolve(
            catalog, "footwear.sandals_strapped",
            new Dictionary<GarmentModifierKind, string>
            {
                [GarmentModifierKind.FootwearExposure] = "semi_closed",
                [GarmentModifierKind.SoleThickness] = "thick"
            });
        True(sandalSemiClosed.IsValid && sandalSemiClosed.Variant!.EffectiveCoverage.GetSubzoneCoverage("foot.right.toes") >= 0.69,
            "Configurable sandal exposure and sole thickness resolve cleanly");

        // Footwear fit & sole metadata checks (#101)
        var dressOxfords = catalog.GetEntry("footwear.dress_oxfords");
        Equal(ToeBoxVolumeClass.Snug, dressOxfords.Construction.FootwearFit!.ToeBoxVolume, "Dress oxfords toe box is snug");
        True(dressOxfords.Construction.FootwearFit!.MaxCompatibleSockThicknessMm < 2.5, "Dress oxfords limit thick socks");
        var winterBoots = catalog.GetEntry("footwear.winter_boots_mid");
        Equal("assembly.sole_eva_winter", winterBoots.Construction.FootwearFit!.SoleMaterialAssemblyId, "Winter boots use insulated sole assembly");

        // Accessories partial coverage & asymmetric single-glove check (#102 + #103)
        var fingerless = catalog.GetEntry("acc.gloves_fingerless");
        Equal(1.0, fingerless.Archetype.BaseCoverage.GetSubzoneCoverage("hand.right.palm"), "Fingerless gloves cover right palm");
        Equal(0.0, fingerless.Archetype.BaseCoverage.GetSubzoneCoverage("hand.right.fingers"), "Fingerless gloves leave fingers uncovered");

        var rightGloveRes = VariantGeometryResolver.TryResolve(
            catalog, "acc.gloves_knit_wool", asymmetricSideOverride: BodySide.Right);
        True(rightGloveRes.IsValid && rightGloveRes.Variant is not null, "Single right knit glove resolves cleanly");
        var rightGloveProj = rightGloveRes.Variant!.EffectiveCoverage.ProjectToPhysiologicalSegments(anatomy);
        True(Math.Abs(rightGloveProj[PhysiologicalSegmentId.RHand].CoveredAreaFraction - 1.0) < 1e-9, "Single right glove covers 100% of RHand");
        True(Math.Abs(rightGloveProj[PhysiologicalSegmentId.LHand].CoveredAreaFraction - 0.0) < 1e-9, "Single right glove leaves LHand uncovered");

        // ------------------------------------------------------------------
        // #103 CA-03.08: Variant geometry, incompatible variant rejection, 3-tier rules
        // ------------------------------------------------------------------
        // Modifier-driven geometry: sleeveless blouse drops arms & disables HasRollableSleeves
        var sleevelessBlouse = VariantGeometryResolver.TryResolve(
            catalog,
            "top.blouse_woven",
            new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.SleeveLength] = "sleeveless" });
        True(sleevelessBlouse.IsValid, "Sleeveless blouse variant resolves");
        Equal(0.0, sleevelessBlouse.Variant!.EffectiveCoverage.GetSubzoneCoverage("arm.left.forearm"), "Sleeveless blouse uncovers forearm");
        True(!sleevelessBlouse.EffectiveCapabilities!.HasRollableSleeves, "Sleeveless blouse disables rollable sleeves");

        // Incompatible variant rejection: disallowed modifier, asymmetric torso garment, open fabric + waterproof
        var badAsym = VariantGeometryResolver.TryResolve(catalog, "top.tshirt_crew", asymmetricSideOverride: BodySide.Left);
        True(!badAsym.IsValid && badAsym.Failures.Any(f => f.RuleId == "var.incompatible_asymmetric_side"),
            "Torso tee rejects single-side asymmetric instantiation with explicit rule failure");

        var badModVal = VariantGeometryResolver.TryResolve(
            catalog,
            "top.tshirt_crew",
            new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.SleeveLength] = "three_quarter" });
        True(!badModVal.IsValid && badModVal.Failures.Any(f => f.RuleId == "var.disallowed_modifier_value"),
            "Disallowed modifier value rejected with reason");

        // Physical rule: heavy hiking socks (4.2mm) inside snug dress oxfords (max 1.8mm) -> rejected
        var heavySockInst = new GarmentInstance("sock-heavy", VariantGeometryResolver.TryResolve(catalog, "socks.merino_hiking_heavy").Variant!, LayerSlot.Base);
        var oxfordInst = new GarmentInstance("shoe-oxford", VariantGeometryResolver.TryResolve(catalog, "footwear.dress_oxfords").Variant!, LayerSlot.Outer);
        var badFootStack = RegionalStackBuilder.Build(anatomy, [heavySockInst, oxfordInst]);
        var badFootEval = CompatibilityEvaluator.Evaluate(
            new CompatibilityEvaluationContext([heavySockInst, oxfordInst], badFootStack, catalog.ArchetypesById),
            CatalogCompatibilityRules.CreateDefaultRules(catalog));
        True(!badFootEval.IsPhysicallyValid && badFootEval.PhysicalViolations.Any(v => v.RuleId == "phys.footwear_sock_volume"),
            "Heavy hiking socks in snug dress oxfords rejected by phys.footwear_sock_volume");

        // Physical rule: liner sock (0.8mm) + heavy hiking sock (4.2mm) = 5.0mm inside winter boots (max 5.5mm) -> valid
        var linerSockInst = new GarmentInstance("sock-liner", VariantGeometryResolver.TryResolve(catalog, "socks.liner_thin").Variant!, LayerSlot.SkinContact);
        var winterBootInst = new GarmentInstance("boot-winter", VariantGeometryResolver.TryResolve(catalog, "footwear.winter_boots_mid").Variant!, LayerSlot.Outer);
        var goodFootStack = RegionalStackBuilder.Build(anatomy, [linerSockInst, heavySockInst, winterBootInst]);
        var goodFootEval = CompatibilityEvaluator.Evaluate(
            new CompatibilityEvaluationContext([linerSockInst, heavySockInst, winterBootInst], goodFootStack, catalog.ArchetypesById),
            CatalogCompatibilityRules.CreateDefaultRules(catalog));
        True(goodFootEval.IsFeasible, "Liner + heavy merino sock inside winter boots is physically feasible");

        // Physical rule: close-fitting leather jacket over bulky cable sweater -> rejected
        var chunkySweater = new GarmentInstance("mid-chunky", VariantGeometryResolver.TryResolve(catalog, "mid.sweater_chunky_cable").Variant!, LayerSlot.MidOuter);
        var closeLeather = new GarmentInstance("out-leather", VariantGeometryResolver.TryResolve(catalog, "outer.leather_jacket").Variant!, LayerSlot.Outer);
        var tightOuterStack = RegionalStackBuilder.Build(anatomy, [chunkySweater, closeLeather]);
        var tightOuterEval = CompatibilityEvaluator.Evaluate(
            new CompatibilityEvaluationContext([chunkySweater, closeLeather], tightOuterStack, catalog.ArchetypesById),
            CatalogCompatibilityRules.CreateDefaultRules(catalog));
        True(!tightOuterEval.IsPhysicallyValid && tightOuterEval.PhysicalViolations.Any(v => v.RuleId == "phys.outer_layer_fit_nesting"),
            "Close-fitting outer jacket over bulky sweater rejected by phys.outer_layer_fit_nesting");

        // Physical rule: raised hood over wide-brim sun hat -> rejected
        var rainShellInst = new GarmentInstance("shell-rain", VariantGeometryResolver.TryResolve(catalog, "outer.rain_shell_3l").Variant!, LayerSlot.Shell);
        var sunHatInst = new GarmentInstance("hat-sun", VariantGeometryResolver.TryResolve(catalog, "acc.hat_sun_widebrim").Variant!, LayerSlot.AccessoryOverlay);
        var hoodUpState = new OutfitState(new Dictionary<string, GarmentState>
        {
            [rainShellInst.InstanceId] = new(rainShellInst.InstanceId, WearStatus.Worn, Closure: ClosureState.Closed, Hood: HoodState.Up),
            [sunHatInst.InstanceId] = new(sunHatInst.InstanceId, WearStatus.Worn)
        });
        var hoodHatStack = RegionalStackBuilder.Build(anatomy, [rainShellInst, sunHatInst]);
        var hoodHatEval = CompatibilityEvaluator.Evaluate(
            new CompatibilityEvaluationContext([rainShellInst, sunHatInst], hoodHatStack, catalog.ArchetypesById),
            CatalogCompatibilityRules.CreateDefaultRules(catalog, hoodUpState));
        True(!hoodHatEval.IsPhysicallyValid && hoodHatEval.PhysicalViolations.Any(v => v.RuleId == "phys.hood_headwear_conflict"),
            "Hood up over rigid wide-brim sun hat rejected by phys.hood_headwear_conflict");

        // Hard constraints are never silently relaxed & surface explicit relaxation hints; soft rules add penalty without blocking
        var teeInst = new GarmentInstance("top-tee", VariantGeometryResolver.TryResolve(catalog, "top.tshirt_crew").Variant!, LayerSlot.Base);
        var ponchoInst = new GarmentInstance("shell-poncho", VariantGeometryResolver.TryResolve(catalog, "outer.rain_poncho").Variant!, LayerSlot.Shell);
        var hardSoftStack = RegionalStackBuilder.Build(anatomy, [teeInst, ponchoInst]);
        var constraints = new CatalogConstraintProfile(
            ExcludedArchetypeIds: ["outer.rain_poncho"],
            AllowedDressCodes: DressCode.Business,
            RequireWaterproofOuterwear: true);
        var hardSoftEval = CompatibilityEvaluator.Evaluate(
            new CompatibilityEvaluationContext([teeInst, ponchoInst], hardSoftStack, catalog.ArchetypesById),
            CatalogCompatibilityRules.CreateDefaultRules(catalog, constraints: constraints));
        True(hardSoftEval.IsPhysicallyValid, "Cotton tee + rain poncho is physically valid");
        True(!hardSoftEval.SatisfiesHardConstraints && !hardSoftEval.IsFeasible, "Hard constraints are never silently relaxed");
        True(hardSoftEval.HardViolations.Any(v => v.RuleId == "hard.excluded_archetype"), "Excluded archetype violation reported");
        True(hardSoftEval.HardViolations.Any(v => v.RuleId == "hard.dress_code_context"), "Dress code violation reported");
        True(hardSoftEval.OptionalRelaxationSuggestions.Count >= 2, "Explicit relaxation suggestions provided for hard violations");
        True(hardSoftEval.SoftPenalties.Any(v => v.RuleId == "soft.cotton_under_impermeable_shell") && hardSoftEval.TotalSoftPenalty > 0.0,
            "Soft preference penalty recorded for cotton under impermeable shell");

        // ------------------------------------------------------------------
        // #104 CA-03.09: Catalog coverage audit, migration, negative audit tests
        // ------------------------------------------------------------------
        var audit = CatalogCoverageAuditor.Audit(catalog);
        var undefinedSide = VariantGeometryResolver.TryResolve(catalog, "acc.gloves_ski_insulated", asymmetricSideOverride: (BodySide)99);
        True(!undefinedSide.IsValid && undefinedSide.Failures.Any(failure => failure.RuleId == "var.invalid_asymmetric_side"),
            "Undefined side produces a structured failure");
        var breathable = VariantGeometryResolver.TryResolve(catalog, "outer.rain_coat_long",
            new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.WaterResistance] = "waterproof_breathable" });
        var impermeable = VariantGeometryResolver.TryResolve(catalog, "outer.rain_coat_long",
            new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.WaterResistance] = "waterproof_impermeable" });
        True(breathable.IsValid && impermeable.IsValid && breathable.Variant!.AssemblyId != impermeable.Variant!.AssemblyId,
            "Breathable and impermeable raincoat variants select different assemblies");
        True(audit.Findings.Any(finding => finding.Code == "audit.unresolved_modifier_option"),
            "Audit lists declared options without a matching catalog construction");
        True(audit.IsPassing, $"DefaultModularCatalog.V1 passes audit with 0 errors (errors: {string.Join("; ", audit.Errors.Select(e => e.Message))})");
        Equal(135, audit.ApprovedArchetypes, "Audit reports 135 approved archetypes");
        Equal(48, audit.CoveredSubzoneCount, "All 48 anatomy subzones are covered by approved archetypes");
        Equal(0, audit.UncoveredSubzoneIds.Count, "No uncovered anatomy subzones");
        True(audit.QuantityCountByProvenanceTier[ProvenanceTier.A] == 0, "No synthetic Tier A measurements in v1");
        True(audit.QuantityCountByProvenanceTier[ProvenanceTier.D] > 0, "Engineering estimates tracked under Tier D");
        True(audit.MissingQuantityCount > 0, "Unmeasured parameters explicitly tracked as missing (null)");

        var auditJson = audit.ToDeterministicJson();
        using var parsedAudit = JsonDocument.Parse(auditJson);
        True(parsedAudit.RootElement.GetProperty("isPassing").GetBoolean(), "Serialized audit report JSON is valid and passing");

        // Schema migration resolution check
        var migrated = catalog.ResolveWithMigration("outer.hardshell", "catalog-v0-draft");
        Equal("outer.rain_shell_3l", migrated.Id, "Legacy v0-draft archetype ID migrates to canonical v1 ID");
        ExpectClothingException<KeyNotFoundException>(
            () => catalog.ResolveWithMigration("nonexistent.garment", "catalog-v0-draft"),
            "Unknown unmapped ID throws KeyNotFoundException instead of silent fallback");

        // Negative audit test: dangling migration target + missing visual key + insufficient count
        var sampleTee = catalog.GetEntry("top.tshirt_crew");
        var brokenEntry = new CatalogGarmentEntry(
            new GarmentArchetype(
                "top.tshirt_crew", "Crew Tee", GarmentFamily.Top, LayerSlot.Base,
                sampleTee.Archetype.BaseCoverage,
                visualAssetKey: null),
            sampleTee.DefaultAssemblyId,
            sampleTee.AllowedAssemblyIds,
            sampleTee.Construction,
            sampleTee.ThermalParameters);
        var brokenCatalog = new ModularGarmentCatalog(
            "catalog-broken-test",
            anatomy,
            materials,
            [brokenEntry],
            [new CatalogMigrationMap("v0", "catalog-broken-test", new Dictionary<string, string> { ["old.id"] = "missing.target" })]);
        var brokenAudit = CatalogCoverageAuditor.Audit(brokenCatalog, minimumApprovedArchetypes: 10);
        True(!brokenAudit.IsPassing, "Broken catalog fails audit");
        True(brokenAudit.Errors.Any(e => e.Code == "audit.missing_visual_asset_key"), "Audit catches missing VisualAssetKey");
        True(brokenAudit.Errors.Any(e => e.Code == "audit.insufficient_approved_archetypes"), "Audit catches insufficient archetype count");
        True(brokenAudit.Errors.Any(e => e.Code == "audit.uncovered_anatomy_subzone"), "Audit catches uncovered anatomy subzones");
        True(brokenAudit.Errors.Any(e => e.Code == "audit.dangling_migration_target"), "Audit catches dangling migration target");
    }
}

namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

/// <summary>
/// CA-03.03 (#98): Mid layers — sweaters, cardigans, fleeces, hoodies, and insulating vests (18 archetypes).
/// </summary>
public static class MidLayerCatalog
{
    public static IReadOnlyList<CatalogGarmentEntry> CreateV1(AnatomyCatalog anatomy)
    {
        ArgumentNullException.ThrowIfNull(anatomy);

        static CatalogGarmentEntry Entry(
            string id,
            string name,
            LayerSlot slot,
            CoverageMask coverage,
            ClothingStateCapabilities caps,
            IReadOnlyDictionary<GarmentModifierKind, IReadOnlyList<string>> mods,
            string defaultAsm,
            string[] allowedAsms,
            FitEaseClass fit,
            GarmentBulkClass bulk,
            OpeningVentilationClass vent,
            CompressibilityClass comp,
            DressCode dressCodes,
            double clo, double cloMin, double cloMax,
            double? ret, double retMin, double retMax,
            double fcl, double fclMin, double fclMax,
            double mass, double massMin, double massMax,
            string note) =>
            new(
                new GarmentArchetype(id, name, GarmentFamily.MidLayer, slot, coverage, caps, mods, $"mesh.{id}"),
                defaultAsm,
                allowedAsms,
                new GarmentConstructionProfile(fit, bulk, vent, comp, dressCodes),
                CatalogBuilderHelpers.Thermal(id, clo, cloMin, cloMax, ret, retMin, retMax, fcl, fclMin, fclMax, mass, massMin, massMax, note),
                shortDescription: note);

        var fitMods = new[] { "close", "regular", "relaxed" };
        var fullUpper = CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.90).Build();
        var fullUpperNeck = CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.90).AddSegment(PhysiologicalSegmentId.Neck, 0.70).Build();
        var vestCore = CatalogBuilderHelpers.TorsoCore(anatomy).AddBilateral("shoulder.{side}.deltoid", 0.35).Build();
        var vestCollarCore = CatalogBuilderHelpers.TorsoCore(anatomy).AddBilateral("shoulder.{side}.deltoid", 0.45).AddSegment(PhysiologicalSegmentId.Neck, 0.60).Build();

        return
        [
            Entry("mid.sweater_crew_fine", "Fine-Gauge Crewneck Sweater", LayerSlot.MidInner, fullUpper,
                new ClothingStateCapabilities(HasRollableSleeves: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods), (GarmentModifierKind.FabricClass, ["merino", "cotton"])),
                "assembly.merino_base_mid", ["assembly.merino_base_mid", "assembly.cotton_jersey_mid"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.SmartCasual | DressCode.BusinessCasual,
                0.28, 0.20, 0.39, 13.5, 8.5, 21.5, 1.10, 1.05, 1.16, 0.32, 0.22, 0.45, "Fine merino/cotton pullover"),

            Entry("mid.sweater_crew_mid", "Midweight Wool Crewneck Sweater", LayerSlot.MidInner, fullUpper,
                new ClothingStateCapabilities(HasRollableSleeves: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods), (GarmentModifierKind.InsulationWeight, ["mid", "heavy"])),
                "assembly.wool_knit_mid", ["assembly.wool_knit_mid", "assembly.wool_knit_chunky"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Casual | DressCode.SmartCasual,
                0.38, 0.27, 0.52, 16.5, 10.5, 26.0, 1.14, 1.08, 1.21, 0.48, 0.34, 0.66, "Midweight wool sweater"),

            Entry("mid.sweater_vneck", "V-Neck Knit Sweater", LayerSlot.MidInner,
                new CoverageMaskBuilder(anatomy).AddSubzone("torso.chest.upper", 0.80).AddSubzone("torso.chest.lower", 1.0).AddSubzone("torso.abdomen", 1.0).AddSegment(PhysiologicalSegmentId.Back, 1.0).AddSegment(PhysiologicalSegmentId.LShoulder, 1.0).AddSegment(PhysiologicalSegmentId.RShoulder, 1.0).AddBilateral("arm.{side}.forearm", 1.0).AddBilateral("arm.{side}.wrist", 0.90).Build(),
                new ClothingStateCapabilities(HasRollableSleeves: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods), (GarmentModifierKind.FabricClass, ["merino", "wool", "cotton"])),
                "assembly.wool_knit_mid", ["assembly.merino_base_mid", "assembly.wool_knit_mid"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.BusinessCasual | DressCode.SmartCasual,
                0.34, 0.24, 0.47, 15.0, 9.5, 24.0, 1.12, 1.07, 1.19, 0.42, 0.30, 0.58, "Collared-shirt friendly v-neck"),

            Entry("mid.sweater_turtleneck", "Chunky Turtleneck Sweater", LayerSlot.MidOuter,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.95).AddSegment(PhysiologicalSegmentId.Neck, 0.95).Build(),
                new ClothingStateCapabilities(HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.InsulationWeight, ["mid", "heavy"])),
                "assembly.wool_knit_chunky", ["assembly.wool_knit_mid", "assembly.wool_knit_chunky"],
                FitEaseClass.Relaxed, GarmentBulkClass.Bulky, OpeningVentilationClass.Restricted, CompressibilityClass.Moderate, DressCode.Casual | DressCode.SmartCasual,
                0.52, 0.37, 0.72, 21.0, 13.5, 33.0, 1.18, 1.11, 1.27, 0.68, 0.48, 0.92, "Heavy high-neck wool knit"),

            Entry("mid.sweater_chunky_cable", "Heavyweight Cable-Knit Sweater", LayerSlot.MidOuter, fullUpper,
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed", "oversized"])),
                "assembly.wool_knit_chunky", ["assembly.wool_knit_chunky"],
                FitEaseClass.Relaxed, GarmentBulkClass.Bulky, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Casual,
                0.48, 0.34, 0.66, 19.5, 12.5, 31.0, 1.17, 1.10, 1.26, 0.65, 0.46, 0.88, "High-loft cable knit"),

            Entry("mid.cardigan_button", "Button-Front Knit Cardigan", LayerSlot.MidOuter, fullUpper,
                new ClothingStateCapabilities(HasClosure: true, HasRollableSleeves: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods), (GarmentModifierKind.InsulationWeight, ["light", "mid", "heavy"])),
                "assembly.wool_knit_mid", ["assembly.merino_base_mid", "assembly.wool_knit_mid", "assembly.wool_knit_chunky"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.SmartCasual | DressCode.BusinessCasual,
                0.36, 0.25, 0.50, 15.5, 10.0, 25.0, 1.13, 1.07, 1.21, 0.46, 0.32, 0.64, "Openable button cardigan"),

            Entry("mid.cardigan_zip", "Full-Zip Knit Cardigan", LayerSlot.MidOuter, fullUpperNeck,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods), (GarmentModifierKind.InsulationWeight, ["mid", "heavy"])),
                "assembly.wool_knit_mid", ["assembly.wool_knit_mid", "assembly.wool_knit_chunky"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Casual | DressCode.SmartCasual,
                0.40, 0.28, 0.55, 17.0, 11.0, 27.0, 1.14, 1.08, 1.22, 0.52, 0.36, 0.72, "Stand-collar zip knit"),

            Entry("mid.sweatshirt_crew", "Heavy Cotton Crewneck Sweatshirt", LayerSlot.MidInner, fullUpper,
                new ClothingStateCapabilities(HasRollableSleeves: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed", "oversized"])),
                "assembly.sweatshirt_fleece", ["assembly.sweatshirt_fleece"],
                FitEaseClass.Relaxed, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Casual | DressCode.Athletic,
                0.34, 0.24, 0.47, 16.0, 10.0, 26.0, 1.14, 1.08, 1.22, 0.48, 0.34, 0.66, "Brushed French terry sweatshirt"),

            Entry("mid.hoodie_pullover", "Pullover Cotton-Fleece Hoodie", LayerSlot.MidOuter, fullUpper,
                new ClothingStateCapabilities(HasHood: true, HasRollableSleeves: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed", "oversized"]), (GarmentModifierKind.InsulationWeight, ["mid", "heavy"])),
                "assembly.sweatshirt_fleece", ["assembly.sweatshirt_fleece", "assembly.fleece_200"],
                FitEaseClass.Relaxed, GarmentBulkClass.Bulky, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Casual | DressCode.Athletic,
                0.39, 0.28, 0.54, 18.0, 11.5, 29.0, 1.16, 1.09, 1.25, 0.58, 0.42, 0.78, "Hooded pullover sweatshirt"),

            Entry("mid.hoodie_fullzip", "Full-Zip Hoodie", LayerSlot.MidOuter, fullUpper,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasRollableSleeves: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.sweatshirt_fleece", ["assembly.sweatshirt_fleece", "assembly.fleece_200"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Casual | DressCode.Athletic,
                0.37, 0.26, 0.51, 17.0, 11.0, 27.5, 1.15, 1.09, 1.24, 0.55, 0.40, 0.75, "Ventable zip hoodie"),

            Entry("mid.fleece_micro_100", "Lightweight Microfleece Half-Zip (100 wt)", LayerSlot.MidInner, fullUpperNeck,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"])),
                "assembly.microfleece_100", ["assembly.microfleece_100"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.Outdoor | DressCode.Athletic,
                0.28, 0.20, 0.39, 11.5, 7.2, 18.5, 1.10, 1.05, 1.16, 0.26, 0.18, 0.36, "Active breathable 100-wt fleece"),

            Entry("mid.fleece_fullzip_200", "Midweight Full-Zip Technical Fleece (200 wt)", LayerSlot.MidOuter, fullUpperNeck,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular", "relaxed"])),
                "assembly.fleece_200", ["assembly.fleece_200"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                0.42, 0.30, 0.58, 15.0, 9.5, 24.0, 1.15, 1.09, 1.23, 0.42, 0.30, 0.58, "200-weight outdoor fleece"),

            Entry("mid.fleece_highpile_300", "Heavyweight High-Pile / Sherpa Fleece (300 wt)", LayerSlot.MidOuter, fullUpperNeck,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"])),
                "assembly.fleece_pile_300", ["assembly.fleece_pile_300"],
                FitEaseClass.Relaxed, GarmentBulkClass.Bulky, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Outdoor | DressCode.Casual,
                0.56, 0.40, 0.77, 19.0, 12.0, 30.0, 1.20, 1.12, 1.30, 0.62, 0.45, 0.84, "High-loft 300-wt fleece"),

            Entry("mid.vest_knit", "Sleeveless Knit Sweater Vest", LayerSlot.MidInner, vestCore,
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.FabricClass, ["wool", "cotton"])),
                "assembly.wool_knit_mid", ["assembly.wool_knit_mid", "assembly.merino_base_mid"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.OpenSides, CompressibilityClass.High, DressCode.SmartCasual | DressCode.BusinessCasual,
                0.18, 0.12, 0.25, 9.5, 6.0, 15.5, 1.06, 1.03, 1.11, 0.26, 0.18, 0.36, "Core-only knit vest"),

            Entry("mid.vest_fleece", "Fleece Zip Vest", LayerSlot.MidOuter, vestCollarCore,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"])),
                "assembly.fleece_200", ["assembly.microfleece_100", "assembly.fleece_200"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.OpenSides, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                0.24, 0.17, 0.34, 10.5, 6.5, 17.0, 1.09, 1.04, 1.15, 0.28, 0.20, 0.38, "Fleece core vest"),

            Entry("mid.vest_down_light", "Packable Lightweight Down Vest", LayerSlot.MidOuter, vestCollarCore,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.down_light_packable", ["assembly.down_light_packable"],
                FitEaseClass.Close, GarmentBulkClass.Medium, OpeningVentilationClass.OpenSides, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                0.34, 0.24, 0.48, 13.5, 8.5, 22.0, 1.12, 1.06, 1.20, 0.22, 0.15, 0.32, "High warmth-to-weight core vest"),

            Entry("mid.vest_synthetic_insulated", "Synthetic Insulated Vest", LayerSlot.MidOuter, vestCollarCore,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.WaterResistance, ["dwr"])),
                "assembly.synth_insulated_mid", ["assembly.synth_insulated_mid"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.OpenSides, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                0.30, 0.21, 0.42, 12.5, 8.0, 20.5, 1.11, 1.06, 1.18, 0.29, 0.20, 0.40, "Damp-resilient insulated vest"),

            Entry("mid.packable_down_midlayer", "Ultralight Packable Down Midlayer Jacket", LayerSlot.MidOuter, fullUpperNeck,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.WindResistance, ["wind_resistant"])),
                "assembly.down_light_packable", ["assembly.down_light_packable", "assembly.synth_insulated_mid"],
                FitEaseClass.Close, GarmentBulkClass.Medium, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                0.54, 0.38, 0.74, 19.0, 12.0, 31.0, 1.17, 1.10, 1.26, 0.31, 0.22, 0.44, "Slim down midlayer designed under shell")
        ];
    }
}

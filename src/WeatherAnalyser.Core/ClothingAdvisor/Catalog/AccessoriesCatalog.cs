namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

/// <summary>
/// CA-03.07 (#102): Head, neck, and hand protection with provenance and asymmetric support (20 archetypes).
/// </summary>
public static class AccessoriesCatalog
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
            HeadwearGeometryProfile? headwear,
            bool supportsAsymmetric,
            double clo, double cloMin, double cloMax,
            double? ret, double retMin, double retMax,
            double fcl, double fclMin, double fclMax,
            double mass, double massMin, double massMax,
            string note) =>
            new(
                new GarmentArchetype(id, name, GarmentFamily.Accessory, slot, coverage, caps, mods, $"mesh.{id}"),
                defaultAsm,
                allowedAsms,
                new GarmentConstructionProfile(fit, bulk, vent, comp, dressCodes, headwearGeometry: headwear),
                CatalogBuilderHelpers.Thermal(id, clo, cloMin, cloMax, ret, retMin, retMax, fcl, fclMin, fclMax, mass, massMin, massMax, note),
                supportsAsymmetricSingleSide: supportsAsymmetric,
                shortDescription: note);

        var bothHandsFull = new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.LHand, 1.0)
            .AddSegment(PhysiologicalSegmentId.RHand, 1.0)
            .AddBilateral("arm.{side}.wrist", 0.50)
            .Build();

        var bothHandsGauntlet = new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.LHand, 1.0)
            .AddSegment(PhysiologicalSegmentId.RHand, 1.0)
            .AddBilateral("arm.{side}.wrist", 1.0)
            .AddBilateral("arm.{side}.forearm", 0.25)
            .Build();

        return
        [
            // --- Head Protection (8) ---
            Entry("acc.cap_baseball", "Cotton / Synthetic Baseball Cap", LayerSlot.AccessoryOverlay,
                new CoverageMaskBuilder(anatomy).AddSubzone("head.crown", 0.90).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["cotton", "synthetic"])),
                "assembly.canvas_dwr", ["assembly.canvas_dwr", "assembly.poly_wicking"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.Low, DressCode.Casual | DressCode.Athletic,
                new HeadwearGeometryProfile(IsRigidOrWideBrim: false, BlocksHoodUp: false, CoversEars: false), false,
                0.020, 0.012, 0.032, null, 0, 0, 1.02, 1.00, 1.04, 0.09, 0.06, 0.14, "Crown-only baseball cap"),

            Entry("acc.hat_sun_widebrim", "Wide-Brim Sun Hat", LayerSlot.AccessoryOverlay,
                new CoverageMaskBuilder(anatomy).AddSubzone("head.crown", 1.0).AddSubzone("head.face", 0.15).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["none", "dwr"])),
                "assembly.canvas_dwr", ["assembly.canvas_dwr", "assembly.linen_summer"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Rigid, DressCode.Outdoor | DressCode.Casual,
                new HeadwearGeometryProfile(IsRigidOrWideBrim: true, BlocksHoodUp: true, CoversEars: false), false,
                0.025, 0.015, 0.040, null, 0, 0, 1.04, 1.01, 1.08, 0.13, 0.08, 0.20, "Rigid wide-brim hat; blocks hood-up state"),

            Entry("acc.beanie_light", "Lightweight Knit Beanie", LayerSlot.AccessoryOverlay,
                new CoverageMaskBuilder(anatomy).AddSubzone("head.crown", 1.0).AddBilateral("head.ear.{side}", 0.85).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["merino", "cotton", "synthetic"])),
                "assembly.merino_base_mid", ["assembly.merino_base_mid", "assembly.cotton_jersey_mid", "assembly.microfleece_100"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Casual | DressCode.Outdoor | DressCode.Athletic,
                new HeadwearGeometryProfile(IsRigidOrWideBrim: false, BlocksHoodUp: false, CoversEars: true), false,
                0.045, 0.030, 0.068, null, 0, 0, 1.02, 1.01, 1.05, 0.06, 0.04, 0.10, "Thin under-hood beanie"),

            Entry("acc.beanie_heavy_wool", "Heavy Fleece-Lined Wool Beanie", LayerSlot.AccessoryOverlay,
                new CoverageMaskBuilder(anatomy).AddSubzone("head.crown", 1.0).AddBilateral("head.ear.{side}", 1.0).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["mid", "heavy"])),
                "assembly.wool_fleece_lined_knit", ["assembly.wool_fleece_lined_knit", "assembly.wool_knit_chunky"],
                FitEaseClass.Close, GarmentBulkClass.Medium, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Casual | DressCode.Outdoor,
                new HeadwearGeometryProfile(IsRigidOrWideBrim: false, BlocksHoodUp: false, CoversEars: true), false,
                0.075, 0.052, 0.108, null, 0, 0, 1.04, 1.02, 1.07, 0.12, 0.08, 0.18, "Warm winter knit beanie"),

            Entry("acc.trapper_hat", "Insulated Windproof Ear-Flap Trapper Hat", LayerSlot.AccessoryOverlay,
                new CoverageMaskBuilder(anatomy).AddSubzone("head.crown", 1.0).AddBilateral("head.ear.{side}", 1.0).AddSubzone("head.face", 0.25).AddSubzone("neck.posterior", 0.40).Build(),
                new ClothingStateCapabilities(HasClosure: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WindResistance, ["windproof"])),
                "assembly.synth_insulated_waterproof", ["assembly.synth_insulated_waterproof", "assembly.down_heavy_parka"],
                FitEaseClass.Regular, GarmentBulkClass.Bulky, OpeningVentilationClass.Sealed, CompressibilityClass.Moderate, DressCode.Outdoor | DressCode.Casual,
                new HeadwearGeometryProfile(IsRigidOrWideBrim: false, BlocksHoodUp: true, CoversEars: true), false,
                0.110, 0.078, 0.155, null, 0, 0, 1.06, 1.03, 1.11, 0.20, 0.14, 0.28, "Bulky extreme-cold trapper hat"),

            Entry("acc.headband_fleece", "Fleece Ear-Warmer Headband", LayerSlot.AccessoryOverlay,
                new CoverageMaskBuilder(anatomy).AddSubzone("head.crown", 0.25).AddBilateral("head.ear.{side}", 1.0).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["fleece", "merino"])),
                "assembly.fleece_200", ["assembly.fleece_200", "assembly.merino_base_mid"],
                FitEaseClass.Close, GarmentBulkClass.Minimal, OpeningVentilationClass.OpenSides, CompressibilityClass.High, DressCode.Athletic | DressCode.Outdoor | DressCode.Casual,
                new HeadwearGeometryProfile(IsRigidOrWideBrim: false, BlocksHoodUp: false, CoversEars: true), false,
                0.025, 0.016, 0.038, null, 0, 0, 1.01, 1.00, 1.03, 0.04, 0.02, 0.06, "Ear-only warmth leaving crown vented"),

            Entry("acc.earmuffs", "Insulated Ear Muffs", LayerSlot.AccessoryOverlay,
                new CoverageMaskBuilder(anatomy).AddBilateral("head.ear.{side}", 1.0).AddSubzone("head.crown", 0.10).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["mid", "heavy"])),
                "assembly.fleece_pile_300", ["assembly.fleece_pile_300", "assembly.wool_fleece_lined_knit"],
                FitEaseClass.Close, GarmentBulkClass.Medium, OpeningVentilationClass.OpenSides, CompressibilityClass.Low, DressCode.Casual,
                new HeadwearGeometryProfile(IsRigidOrWideBrim: true, BlocksHoodUp: true, CoversEars: true), false,
                0.028, 0.018, 0.042, null, 0, 0, 1.02, 1.01, 1.04, 0.10, 0.07, 0.15, "Rigid-band earmuffs"),

            Entry("acc.balaclava_thermal", "Insulated Windproof Balaclava", LayerSlot.Base,
                new CoverageMaskBuilder(anatomy).AddSubzone("head.crown", 1.0).AddBilateral("head.ear.{side}", 1.0).AddSubzone("head.face", 0.70).AddSegment(PhysiologicalSegmentId.Neck, 1.0).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["merino", "fleece", "softshell"])),
                "assembly.softshell_stretch", ["assembly.merino_base_mid", "assembly.microfleece_100", "assembly.softshell_stretch"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Athletic,
                new HeadwearGeometryProfile(IsRigidOrWideBrim: false, BlocksHoodUp: false, CoversEars: true), false,
                0.095, 0.066, 0.135, null, 0, 0, 1.03, 1.01, 1.06, 0.09, 0.06, 0.14, "Full head-face-neck balaclava"),

            // --- Neck Protection (4) ---
            Entry("acc.scarf_light", "Lightweight Silk / Cotton Scarf", LayerSlot.AccessoryOverlay,
                new CoverageMaskBuilder(anatomy).AddSegment(PhysiologicalSegmentId.Neck, 0.90).AddSubzone("torso.chest.upper", 0.15).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["silk", "cotton", "linen"])),
                "assembly.silk_light", ["assembly.silk_light", "assembly.cotton_poplin", "assembly.linen_summer"],
                FitEaseClass.Relaxed, GarmentBulkClass.Minimal, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.SmartCasual | DressCode.Business | DressCode.Casual,
                null, false,
                0.020, 0.012, 0.032, null, 0, 0, 1.01, 1.00, 1.03, 0.08, 0.05, 0.13, "Transitional light scarf"),

            Entry("acc.scarf_wool_mid", "Knit Wool Scarf", LayerSlot.AccessoryOverlay,
                new CoverageMaskBuilder(anatomy).AddSegment(PhysiologicalSegmentId.Neck, 1.0).AddSubzone("torso.chest.upper", 0.25).AddSubzone("torso.back.upper", 0.15).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["mid", "heavy"])),
                "assembly.wool_knit_mid", ["assembly.wool_knit_mid", "assembly.wool_knit_chunky"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Casual | DressCode.SmartCasual | DressCode.Business,
                null, false,
                0.050, 0.034, 0.072, null, 0, 0, 1.03, 1.01, 1.06, 0.22, 0.15, 0.32, "Warm wool winter scarf"),

            Entry("acc.neck_gaiter_light", "Lightweight Merino / Synthetic Neck Gaiter", LayerSlot.Base,
                new CoverageMaskBuilder(anatomy).AddSegment(PhysiologicalSegmentId.Neck, 1.0).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["merino", "synthetic"])),
                "assembly.merino_base_light", ["assembly.merino_base_light", "assembly.poly_wicking"],
                FitEaseClass.Close, GarmentBulkClass.Minimal, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Athletic,
                null, false,
                0.025, 0.016, 0.038, null, 0, 0, 1.01, 1.00, 1.03, 0.05, 0.03, 0.08, "Seamless neck buff"),

            Entry("acc.neck_warmer_fleece", "Heavy Fleece Neck Warmer", LayerSlot.AccessoryOverlay,
                new CoverageMaskBuilder(anatomy).AddSegment(PhysiologicalSegmentId.Neck, 1.0).AddSubzone("head.face", 0.20).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WindResistance, ["low", "wind_resistant"])),
                "assembly.fleece_200", ["assembly.fleece_200", "assembly.fleece_pile_300"],
                FitEaseClass.Close, GarmentBulkClass.Medium, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                null, false,
                0.055, 0.038, 0.080, null, 0, 0, 1.02, 1.01, 1.05, 0.09, 0.06, 0.14, "High-loft fleece neck gaiter"),

            // --- Hand Protection (8, all supporting asymmetric single-side instantiation) ---
            Entry("acc.gloves_liner", "Thin Merino / Synthetic Liner Gloves", LayerSlot.Base, bothHandsFull,
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["merino", "synthetic"])),
                "assembly.merino_base_light", ["assembly.merino_base_light", "assembly.poly_wicking"],
                FitEaseClass.Close, GarmentBulkClass.Minimal, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Athletic,
                null, true,
                0.025, 0.016, 0.038, null, 0, 0, 1.01, 1.00, 1.03, 0.04, 0.03, 0.06, "Thin liner gloves layerable under outer gloves/mittens"),

            Entry("acc.gloves_fingerless", "Fingerless Knit Gloves / Wrist Warmers", LayerSlot.Outer,
                new CoverageMaskBuilder(anatomy).AddBilateral("hand.{side}.palm", 1.0).AddBilateral("hand.{side}.dorsum", 1.0).AddBilateral("arm.{side}.wrist", 0.80).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["wool", "fleece"])),
                "assembly.wool_knit_mid", ["assembly.wool_knit_mid", "assembly.microfleece_100"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.OpenSides, CompressibilityClass.High, DressCode.Casual,
                null, true,
                0.022, 0.014, 0.034, null, 0, 0, 1.01, 1.00, 1.03, 0.05, 0.03, 0.08, "Leaves fingers uncovered for dexterity"),

            Entry("acc.gloves_knit_wool", "Everyday Knit Wool Gloves", LayerSlot.Outer, bothHandsFull,
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.wool_knit_mid", ["assembly.wool_knit_mid", "assembly.wool_fleece_lined_knit"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.Casual | DressCode.SmartCasual,
                null, true,
                0.045, 0.030, 0.066, null, 0, 0, 1.02, 1.01, 1.04, 0.08, 0.05, 0.12, "Breathable everyday knit gloves"),

            Entry("acc.gloves_leather_dress", "Lined Leather Dress Gloves", LayerSlot.Outer, bothHandsFull,
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.leather_jacket_lined", ["assembly.leather_jacket_lined"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.Low, DressCode.Business | DressCode.Formal | DressCode.SmartCasual,
                null, true,
                0.055, 0.038, 0.080, null, 0, 0, 1.02, 1.01, 1.04, 0.11, 0.08, 0.16, "Wind-blocking leather dress gloves"),

            Entry("acc.gloves_fleece", "Midweight Fleece Gloves", LayerSlot.Outer, bothHandsFull,
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["mid", "heavy"])),
                "assembly.fleece_200", ["assembly.fleece_200"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                null, true,
                0.058, 0.040, 0.085, null, 0, 0, 1.02, 1.01, 1.05, 0.09, 0.06, 0.13, "Warm breathable fleece gloves"),

            Entry("acc.gloves_softshell", "Windproof Softshell Active Gloves", LayerSlot.Outer, bothHandsFull,
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WindResistance, ["wind_resistant", "windproof"])),
                "assembly.softshell_stretch", ["assembly.softshell_stretch"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.Moderate, DressCode.Outdoor | DressCode.Athletic,
                null, true,
                0.062, 0.042, 0.090, null, 0, 0, 1.02, 1.01, 1.05, 0.10, 0.07, 0.15, "Windproof active trail gloves"),

            Entry("acc.gloves_ski_insulated", "Waterproof Insulated Ski Gloves", LayerSlot.Outer, bothHandsGauntlet,
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["waterproof_breathable"])),
                "assembly.synth_insulated_waterproof", ["assembly.synth_insulated_waterproof"],
                FitEaseClass.Regular, GarmentBulkClass.Bulky, OpeningVentilationClass.Sealed, CompressibilityClass.Moderate, DressCode.Outdoor,
                null, true,
                0.105, 0.074, 0.148, null, 0, 0, 1.04, 1.02, 1.08, 0.22, 0.16, 0.30, "Waterproof insulated winter gloves"),

            Entry("acc.mittens_winter_insulated", "Heavy Insulated Waterproof Mittens", LayerSlot.AccessoryOverlay, bothHandsGauntlet,
                new ClothingStateCapabilities(IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["heavy"]), (GarmentModifierKind.WaterResistance, ["waterproof_breathable"])),
                "assembly.down_waterproof_parka", ["assembly.down_waterproof_parka", "assembly.synth_insulated_waterproof"],
                FitEaseClass.Relaxed, GarmentBulkClass.VeryBulky, OpeningVentilationClass.Sealed, CompressibilityClass.Moderate, DressCode.Outdoor | DressCode.Casual,
                null, true,
                0.140, 0.098, 0.196, null, 0, 0, 1.05, 1.02, 1.09, 0.24, 0.17, 0.34, "Extreme-cold mittens; shared finger chamber reduces local heat loss")
        ];
    }
}

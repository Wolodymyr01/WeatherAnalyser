namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

/// <summary>
/// CA-03.02 (#97): Validated underwear, thermal base layers, and everyday tops (24 archetypes).
/// </summary>
public static class BaseLayerCatalog
{
    public static IReadOnlyList<CatalogGarmentEntry> CreateV1(AnatomyCatalog anatomy)
    {
        ArgumentNullException.ThrowIfNull(anatomy);

        static CatalogGarmentEntry Entry(
            string id,
            string name,
            GarmentFamily family,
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
                new GarmentArchetype(id, name, family, slot, coverage, caps, mods, $"mesh.{id}"),
                defaultAsm,
                allowedAsms,
                new GarmentConstructionProfile(fit, bulk, vent, comp, dressCodes),
                CatalogBuilderHelpers.Thermal(id, clo, cloMin, cloMax, ret, retMin, retMax, fcl, fclMin, fclMax, mass, massMin, massMax, note),
                shortDescription: note);

        var stdFit = new[] { "close", "regular", "relaxed" };
        var baseFabric = new[] { "cotton", "merino", "synthetic" };
        var topSleeve = new[] { "short", "long" };

        return
        [
            // --- Underwear (10) ---
            Entry("underwear.briefs", "Briefs", GarmentFamily.Underwear, LayerSlot.SkinContact,
                new CoverageMaskBuilder(anatomy).AddSubzone("pelvis.anterior", 0.65).AddSubzone("pelvis.posterior", 0.70).AddBilateral("pelvis.hip.{side}", 0.35).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, baseFabric)),
                "assembly.cotton_jersey_light", ["assembly.cotton_jersey_light", "assembly.merino_base_light", "assembly.poly_wicking"],
                FitEaseClass.Close, GarmentBulkClass.Minimal, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.All,
                0.03, 0.02, 0.05, 4.5, 2.5, 8.0, 1.01, 1.00, 1.03, 0.06, 0.04, 0.09, "Briefs underwear"),

            Entry("underwear.boxer_briefs", "Boxer Briefs", GarmentFamily.Underwear, LayerSlot.SkinContact,
                CatalogBuilderHelpers.FullPelvis(anatomy).AddBilateral("thigh.{side}.upper", 0.45).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, baseFabric)),
                "assembly.cotton_jersey_light", ["assembly.cotton_jersey_light", "assembly.merino_base_light", "assembly.poly_wicking"],
                FitEaseClass.Close, GarmentBulkClass.Minimal, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.All,
                0.04, 0.03, 0.07, 5.5, 3.0, 9.5, 1.01, 1.00, 1.03, 0.08, 0.05, 0.12, "Boxer briefs"),

            Entry("underwear.boxers_woven", "Woven Boxers", GarmentFamily.Underwear, LayerSlot.SkinContact,
                CatalogBuilderHelpers.FullPelvis(anatomy).AddBilateral("thigh.{side}.upper", 0.55).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["cotton", "linen"])),
                "assembly.cotton_poplin", ["assembly.cotton_poplin", "assembly.linen_summer"],
                FitEaseClass.Relaxed, GarmentBulkClass.Minimal, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.All,
                0.04, 0.03, 0.07, 5.0, 2.8, 9.0, 1.02, 1.00, 1.04, 0.09, 0.06, 0.13, "Relaxed woven boxers"),

            Entry("underwear.bikini_slip", "Bikini / Hipster Slip", GarmentFamily.Underwear, LayerSlot.SkinContact,
                new CoverageMaskBuilder(anatomy).AddSubzone("pelvis.anterior", 0.55).AddSubzone("pelvis.posterior", 0.60).AddBilateral("pelvis.hip.{side}", 0.25).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, baseFabric)),
                "assembly.cotton_jersey_light", ["assembly.cotton_jersey_light", "assembly.poly_wicking", "assembly.merino_base_light"],
                FitEaseClass.Close, GarmentBulkClass.Minimal, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.All,
                0.02, 0.01, 0.04, 4.0, 2.0, 7.5, 1.01, 1.00, 1.02, 0.04, 0.02, 0.07, "Bikini slip"),

            Entry("underwear.bra_everyday", "Everyday Bra / Bralette", GarmentFamily.Underwear, LayerSlot.SkinContact,
                new CoverageMaskBuilder(anatomy).AddSubzone("torso.chest.lower", 0.70).AddSubzone("torso.chest.upper", 0.20).AddSubzone("torso.back.mid", 0.35).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, baseFabric)),
                "assembly.cotton_jersey_light", ["assembly.cotton_jersey_light", "assembly.poly_wicking", "assembly.merino_base_light"],
                FitEaseClass.Close, GarmentBulkClass.Minimal, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.All,
                0.02, 0.01, 0.04, 4.5, 2.5, 8.5, 1.01, 1.00, 1.02, 0.06, 0.03, 0.10, "Everyday bra/bralette"),

            Entry("underwear.sports_bra", "Compression Sports Bra", GarmentFamily.Underwear, LayerSlot.SkinContact,
                new CoverageMaskBuilder(anatomy).AddSubzone("torso.chest.lower", 0.85).AddSubzone("torso.chest.upper", 0.35).AddSubzone("torso.back.mid", 0.50).AddSubzone("torso.back.upper", 0.25).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["synthetic", "merino"])),
                "assembly.poly_wicking", ["assembly.poly_wicking", "assembly.merino_base_light"],
                FitEaseClass.Compression, GarmentBulkClass.Minimal, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Athletic,
                0.03, 0.02, 0.05, 5.5, 3.0, 10.0, 1.01, 1.00, 1.03, 0.09, 0.05, 0.14, "Athletic sports bra"),

            Entry("underwear.undershirt_sleeveless", "Sleeveless Undershirt / Camisole", GarmentFamily.Underwear, LayerSlot.SkinContact,
                CatalogBuilderHelpers.TorsoCore(anatomy).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, baseFabric), (GarmentModifierKind.FitEase, ["close", "regular"])),
                "assembly.cotton_jersey_light", ["assembly.cotton_jersey_light", "assembly.merino_base_light", "assembly.poly_wicking"],
                FitEaseClass.Close, GarmentBulkClass.Minimal, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.All,
                0.06, 0.04, 0.10, 6.0, 3.5, 10.5, 1.02, 1.00, 1.04, 0.11, 0.07, 0.16, "Sleeveless undershirt"),

            Entry("underwear.thermal_bottom_light", "Lightweight Thermal Base Bottoms", GarmentFamily.Underwear, LayerSlot.SkinContact,
                CatalogBuilderHelpers.FullLegs(anatomy, 0.90).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["merino", "synthetic"]), (GarmentModifierKind.FitEase, ["compression", "close"])),
                "assembly.merino_base_light", ["assembly.merino_base_light", "assembly.poly_wicking"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Athletic,
                0.15, 0.10, 0.22, 9.0, 5.5, 15.0, 1.04, 1.02, 1.08, 0.19, 0.13, 0.27, "150-weight thermal leggings"),

            Entry("underwear.thermal_bottom_mid", "Midweight Thermal Base Bottoms", GarmentFamily.Underwear, LayerSlot.SkinContact,
                CatalogBuilderHelpers.FullLegs(anatomy, 0.95).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["merino", "synthetic"]), (GarmentModifierKind.InsulationWeight, ["mid", "heavy"])),
                "assembly.merino_base_mid", ["assembly.merino_base_mid", "assembly.microfleece_100"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor,
                0.24, 0.17, 0.34, 12.5, 8.0, 20.0, 1.06, 1.03, 1.11, 0.27, 0.20, 0.38, "230+ weight thermal bottoms"),

            Entry("underwear.slip_dress_liner", "Full Slip Liner", GarmentFamily.Underwear, LayerSlot.SkinContact,
                CatalogBuilderHelpers.TorsoCore(anatomy).AddSegment(PhysiologicalSegmentId.Pelvis, 1.0).AddBilateral("thigh.{side}.upper", 1.0).AddBilateral("thigh.{side}.lower", 0.5).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["silk", "viscose", "synthetic"])),
                "assembly.silk_light", ["assembly.silk_light", "assembly.viscose_drape", "assembly.poly_wicking"],
                FitEaseClass.Close, GarmentBulkClass.Minimal, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.Formal | DressCode.Business,
                0.08, 0.05, 0.13, 6.5, 4.0, 11.0, 1.03, 1.01, 1.06, 0.12, 0.07, 0.18, "Under-dress slip liner"),

            // --- Thermal Base Layer Tops (4) ---
            Entry("base.thermal_top_light", "Lightweight Thermal Crew Base Top", GarmentFamily.BaseLayer, LayerSlot.Base,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.90).Build(),
                new ClothingStateCapabilities(HasRollableSleeves: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["merino", "synthetic"]), (GarmentModifierKind.FitEase, ["compression", "close"]), (GarmentModifierKind.Neckline, ["crew", "turtleneck"])),
                "assembly.merino_base_light", ["assembly.merino_base_light", "assembly.poly_wicking"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Athletic,
                0.18, 0.12, 0.26, 9.5, 6.0, 16.0, 1.05, 1.02, 1.09, 0.20, 0.14, 0.28, "Lightweight long-sleeve base top"),

            Entry("base.thermal_top_mid", "Midweight Thermal Base Top", GarmentFamily.BaseLayer, LayerSlot.Base,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.95).Build(),
                new ClothingStateCapabilities(HasRollableSleeves: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["merino", "synthetic"]), (GarmentModifierKind.InsulationWeight, ["mid", "heavy"]), (GarmentModifierKind.Neckline, ["crew", "turtleneck"])),
                "assembly.merino_base_mid", ["assembly.merino_base_mid", "assembly.microfleece_100"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor,
                0.28, 0.20, 0.39, 13.0, 8.5, 21.0, 1.07, 1.04, 1.12, 0.29, 0.21, 0.40, "Midweight thermal base top"),

            Entry("base.thermal_halfzip", "Half-Zip Thermal Base Top", GarmentFamily.BaseLayer, LayerSlot.Base,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.95).AddSegment(PhysiologicalSegmentId.Neck, 0.70).Build(),
                new ClothingStateCapabilities(HasClosure: true, HasRollableSleeves: true, HasCollar: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["merino", "synthetic"]), (GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.merino_base_mid", ["assembly.merino_base_light", "assembly.merino_base_mid", "assembly.poly_wicking"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Athletic,
                0.29, 0.21, 0.40, 13.5, 8.5, 22.0, 1.07, 1.04, 1.12, 0.31, 0.22, 0.43, "Half-zip neck-venting thermal"),

            Entry("base.compression_athletic_top", "Athletic Compression Long-Sleeve Top", GarmentFamily.BaseLayer, LayerSlot.Base,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.85).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.SleeveLength, topSleeve), (GarmentModifierKind.FabricClass, ["synthetic"])),
                "assembly.poly_wicking", ["assembly.poly_wicking"],
                FitEaseClass.Compression, GarmentBulkClass.Minimal, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Athletic,
                0.13, 0.08, 0.20, 8.0, 5.0, 13.5, 1.03, 1.01, 1.06, 0.17, 0.12, 0.24, "Snug wicking athletic base"),

            // --- Everyday Tops (10) ---
            Entry("top.tank_top", "Sleeveless Tank Top / Singlet", GarmentFamily.Top, LayerSlot.Base,
                CatalogBuilderHelpers.TorsoCore(anatomy).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, stdFit), (GarmentModifierKind.FabricClass, ["cotton", "synthetic", "linen"])),
                "assembly.cotton_jersey_light", ["assembly.cotton_jersey_light", "assembly.poly_wicking", "assembly.linen_summer"],
                FitEaseClass.Regular, GarmentBulkClass.Minimal, OpeningVentilationClass.OpenSides, CompressibilityClass.High, DressCode.Casual | DressCode.Athletic,
                0.06, 0.04, 0.10, 5.5, 3.0, 9.5, 1.03, 1.01, 1.06, 0.12, 0.08, 0.18, "Warm-weather sleeveless tank"),

            Entry("top.tshirt_crew", "Crew-Neck T-Shirt", GarmentFamily.Top, LayerSlot.Base,
                CatalogBuilderHelpers.ShortSleeveUpper(anatomy).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, stdFit), (GarmentModifierKind.FabricClass, baseFabric), (GarmentModifierKind.SleeveLength, ["short", "long"])),
                "assembly.cotton_jersey_mid", ["assembly.cotton_jersey_light", "assembly.cotton_jersey_mid", "assembly.merino_base_light", "assembly.poly_wicking"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.Casual,
                0.09, 0.06, 0.14, 7.5, 4.5, 12.5, 1.05, 1.02, 1.09, 0.18, 0.12, 0.26, "Standard crew-neck tee"),

            Entry("top.tshirt_vneck", "V-Neck T-Shirt", GarmentFamily.Top, LayerSlot.Base,
                new CoverageMaskBuilder(anatomy).AddSubzone("torso.chest.upper", 0.85).AddSubzone("torso.chest.lower", 1.0).AddSubzone("torso.abdomen", 1.0).AddSegment(PhysiologicalSegmentId.Back, 1.0).AddBilateral("shoulder.{side}.deltoid", 1.0).AddBilateral("arm.{side}.upper", 0.50).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, stdFit), (GarmentModifierKind.FabricClass, baseFabric)),
                "assembly.cotton_jersey_light", ["assembly.cotton_jersey_light", "assembly.cotton_jersey_mid", "assembly.merino_base_light"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.Casual,
                0.08, 0.05, 0.13, 7.0, 4.2, 12.0, 1.05, 1.02, 1.08, 0.16, 0.11, 0.24, "Open-neck v-neck tee"),

            Entry("top.athletic_wicking_tee", "Athletic Performance Tee", GarmentFamily.Top, LayerSlot.Base,
                CatalogBuilderHelpers.ShortSleeveUpper(anatomy).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.SleeveLength, topSleeve)),
                "assembly.poly_wicking", ["assembly.poly_wicking", "assembly.merino_base_light"],
                FitEaseClass.Regular, GarmentBulkClass.Minimal, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.Athletic | DressCode.Outdoor,
                0.08, 0.05, 0.12, 6.2, 3.8, 10.5, 1.04, 1.02, 1.08, 0.14, 0.09, 0.21, "High-breathability active tee"),

            Entry("top.long_sleeve_tee", "Long-Sleeve Cotton / Merino Tee", GarmentFamily.Top, LayerSlot.Base,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.85).Build(),
                new ClothingStateCapabilities(HasRollableSleeves: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, stdFit), (GarmentModifierKind.FabricClass, baseFabric)),
                "assembly.cotton_jersey_mid", ["assembly.cotton_jersey_mid", "assembly.merino_base_light", "assembly.poly_wicking"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.Casual,
                0.15, 0.10, 0.22, 9.5, 6.0, 15.5, 1.07, 1.03, 1.12, 0.24, 0.17, 0.34, "Long-sleeve jersey tee"),

            Entry("top.polo_shirt", "Short-Sleeve Polo Shirt", GarmentFamily.Top, LayerSlot.Base,
                CatalogBuilderHelpers.ShortSleeveUpper(anatomy).AddSegment(PhysiologicalSegmentId.Neck, 0.30).Build(),
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, stdFit), (GarmentModifierKind.FabricClass, ["cotton", "synthetic"]), (GarmentModifierKind.SleeveLength, topSleeve)),
                "assembly.cotton_jersey_mid", ["assembly.cotton_jersey_mid", "assembly.poly_wicking"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.SmartCasual | DressCode.BusinessCasual,
                0.12, 0.08, 0.18, 8.5, 5.2, 14.0, 1.06, 1.03, 1.10, 0.23, 0.16, 0.33, "Collared knit polo"),

            Entry("top.dress_shirt_buttondown", "Woven Dress Shirt (Button-Down)", GarmentFamily.Top, LayerSlot.Base,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.90).AddSegment(PhysiologicalSegmentId.Neck, 0.45).Build(),
                new ClothingStateCapabilities(HasClosure: true, HasRollableSleeves: true, HasCollar: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular", "relaxed"]), (GarmentModifierKind.SleeveLength, topSleeve), (GarmentModifierKind.FabricClass, ["cotton", "linen"])),
                "assembly.cotton_poplin", ["assembly.cotton_poplin", "assembly.linen_summer"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.Business | DressCode.Formal | DressCode.SmartCasual,
                0.19, 0.13, 0.27, 11.0, 7.0, 18.0, 1.08, 1.04, 1.14, 0.26, 0.18, 0.36, "Tailored woven dress shirt"),

            Entry("top.flannel_shirt", "Brushed Cotton Flannel Shirt", GarmentFamily.Top, LayerSlot.Base,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.90).AddSegment(PhysiologicalSegmentId.Neck, 0.40).Build(),
                new ClothingStateCapabilities(HasClosure: true, HasRollableSleeves: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.cotton_flannel", ["assembly.cotton_flannel", "assembly.wool_knit_mid"],
                FitEaseClass.Relaxed, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Casual | DressCode.Outdoor,
                0.28, 0.20, 0.39, 14.0, 9.0, 22.0, 1.11, 1.06, 1.17, 0.38, 0.27, 0.52, "Heavy brushed flannel overshirt"),

            Entry("top.blouse_woven", "Draped Woven Blouse", GarmentFamily.Top, LayerSlot.Base,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.80).Build(),
                new ClothingStateCapabilities(HasClosure: true, HasRollableSleeves: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.SleeveLength, ["sleeveless", "short", "long"]), (GarmentModifierKind.FabricClass, ["viscose", "silk", "cotton"])),
                "assembly.viscose_drape", ["assembly.viscose_drape", "assembly.silk_light", "assembly.cotton_poplin"],
                FitEaseClass.Relaxed, GarmentBulkClass.Minimal, OpeningVentilationClass.Standard, CompressibilityClass.High, DressCode.Business | DressCode.SmartCasual,
                0.15, 0.10, 0.22, 9.5, 6.0, 15.5, 1.07, 1.03, 1.12, 0.19, 0.12, 0.28, "Lightweight woven blouse"),

            Entry("top.turtleneck_fitted", "Fitted Turtleneck Top", GarmentFamily.Top, LayerSlot.Base,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.90).AddSegment(PhysiologicalSegmentId.Neck, 0.90).Build(),
                new ClothingStateCapabilities(HasRollableSleeves: true, HasCollar: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.FabricClass, ["merino", "cotton"])),
                "assembly.merino_base_mid", ["assembly.merino_base_mid", "assembly.cotton_jersey_mid"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.SmartCasual | DressCode.BusinessCasual,
                0.24, 0.17, 0.34, 12.0, 7.5, 19.5, 1.07, 1.03, 1.12, 0.28, 0.20, 0.39, "High-neck knit top")
        ];
    }
}

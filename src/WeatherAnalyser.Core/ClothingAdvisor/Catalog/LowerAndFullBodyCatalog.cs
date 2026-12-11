namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

/// <summary>
/// CA-03.05 (#100): Lower and full-body clothing — trousers, skirts, dresses, and suits (24 archetypes).
/// </summary>
public static class LowerAndFullBodyCatalog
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

        var fullTrousers = CatalogBuilderHelpers.FullLegs(anatomy, 0.85).Build();
        var shortsMid = CatalogBuilderHelpers.FullPelvis(anatomy).AddBilateral("thigh.{side}.upper", 1.0).AddBilateral("thigh.{side}.lower", 0.45).Build();
        var shortsKnee = CatalogBuilderHelpers.FullPelvis(anatomy).AddBilateral("thigh.{side}.upper", 1.0).AddBilateral("thigh.{side}.lower", 1.0).AddBilateral("thigh.{side}.knee", 0.50).Build();
        var miniSkirt = CatalogBuilderHelpers.FullPelvis(anatomy).AddBilateral("thigh.{side}.upper", 1.0).Build();
        var midiSkirt = CatalogBuilderHelpers.FullPelvis(anatomy).AddBilateral("thigh.{side}.upper", 1.0).AddBilateral("thigh.{side}.lower", 1.0).AddBilateral("thigh.{side}.knee", 1.0).AddBilateral("leg.{side}.shin", 0.45).AddBilateral("leg.{side}.calf", 0.45).Build();
        var maxiSkirt = CatalogBuilderHelpers.FullLegs(anatomy, 0.70).Build();
        var fitMods = new[] { "close", "regular", "relaxed" };

        return
        [
            // --- Trousers & Shorts (11) ---
            Entry("trousers.jeans_mid", "Midweight Denim Jeans", GarmentFamily.Trousers, LayerSlot.Base, fullTrousers,
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods)),
                "assembly.denim_mid", ["assembly.denim_mid"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Low, DressCode.Casual,
                0.24, 0.17, 0.34, 15.0, 9.5, 24.0, 1.11, 1.06, 1.18, 0.65, 0.48, 0.88, "12 oz everyday denim jeans"),

            Entry("trousers.chinos", "Cotton Chino Trousers", GarmentFamily.Trousers, LayerSlot.Base, fullTrousers,
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods)),
                "assembly.chino_twill", ["assembly.chino_twill", "assembly.linen_summer"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.SmartCasual | DressCode.BusinessCasual,
                0.20, 0.14, 0.28, 12.5, 8.0, 20.0, 1.09, 1.05, 1.15, 0.46, 0.34, 0.62, "Midweight twill chinos"),

            Entry("trousers.dress_wool", "Tailored Wool Dress Trousers", GarmentFamily.Trousers, LayerSlot.Base, fullTrousers,
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"])),
                "assembly.wool_suiting_unlined", ["assembly.wool_suiting_unlined", "assembly.wool_suiting_lined"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Business | DressCode.Formal,
                0.22, 0.15, 0.31, 13.0, 8.2, 21.0, 1.09, 1.05, 1.15, 0.48, 0.36, 0.65, "Worsted wool dress trousers"),

            Entry("trousers.linen_summer", "Relaxed Linen Summer Trousers", GarmentFamily.Trousers, LayerSlot.Base, fullTrousers,
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"])),
                "assembly.linen_summer", ["assembly.linen_summer"],
                FitEaseClass.Relaxed, GarmentBulkClass.Minimal, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.Casual | DressCode.SmartCasual,
                0.14, 0.09, 0.21, 9.0, 5.5, 15.0, 1.08, 1.04, 1.14, 0.32, 0.22, 0.45, "Airy summer linen pants"),

            Entry("trousers.joggers_sweatpants", "Cotton-Fleece Joggers / Sweatpants", GarmentFamily.Trousers, LayerSlot.Base,
                CatalogBuilderHelpers.FullLegs(anatomy, 0.95).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"])),
                "assembly.sweatshirt_fleece", ["assembly.sweatshirt_fleece", "assembly.fleece_200"],
                FitEaseClass.Relaxed, GarmentBulkClass.Medium, OpeningVentilationClass.Restricted, CompressibilityClass.Moderate, DressCode.Casual | DressCode.Athletic,
                0.28, 0.20, 0.39, 16.0, 10.0, 26.0, 1.13, 1.07, 1.21, 0.52, 0.38, 0.70, "Cuffed sweatpants"),

            Entry("trousers.leggings_athletic", "Athletic Stretch Leggings / Tights", GarmentFamily.Trousers, LayerSlot.Base,
                CatalogBuilderHelpers.FullLegs(anatomy, 0.90).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["compression", "close"]), (GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.poly_wicking", ["assembly.poly_wicking", "assembly.merino_base_mid"],
                FitEaseClass.Compression, GarmentBulkClass.Minimal, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Athletic | DressCode.Casual,
                0.14, 0.09, 0.21, 9.5, 6.0, 15.5, 1.04, 1.02, 1.08, 0.24, 0.16, 0.34, "Close-fitting stretch leggings"),

            Entry("trousers.hiking_softshell", "Stretch Softshell Hiking Pants", GarmentFamily.Trousers, LayerSlot.Base, fullTrousers,
                new ClothingStateCapabilities(HasVents: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WindResistance, ["wind_resistant"])),
                "assembly.softshell_stretch", ["assembly.softshell_stretch"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Outdoor,
                0.23, 0.16, 0.33, 13.5, 8.5, 22.0, 1.10, 1.05, 1.17, 0.42, 0.30, 0.58, "Wind-resistant trail trousers"),

            Entry("trousers.fleece_lined_winter", "Fleece-Lined Winter Softshell Pants", GarmentFamily.Trousers, LayerSlot.Outer,
                CatalogBuilderHelpers.FullLegs(anatomy, 0.95).Build(),
                new ClothingStateCapabilities(HasVents: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WaterResistance, ["dwr", "water_resistant"])),
                "assembly.fleece_lined_trouser", ["assembly.fleece_lined_trouser"],
                FitEaseClass.Regular, GarmentBulkClass.Bulky, OpeningVentilationClass.Restricted, CompressibilityClass.Moderate, DressCode.Outdoor | DressCode.Casual,
                0.44, 0.31, 0.61, 20.0, 12.5, 32.0, 1.16, 1.09, 1.25, 0.68, 0.48, 0.92, "Thermal winter trousers"),

            Entry("trousers.snow_insulated_pants", "Waterproof Insulated Snow / Ski Pants", GarmentFamily.Trousers, LayerSlot.Shell,
                CatalogBuilderHelpers.FullLegs(anatomy, 1.0).Build(),
                new ClothingStateCapabilities(HasVents: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WaterResistance, ["waterproof_breathable"])),
                "assembly.synth_insulated_waterproof", ["assembly.synth_insulated_waterproof"],
                FitEaseClass.Relaxed, GarmentBulkClass.VeryBulky, OpeningVentilationClass.Sealed, CompressibilityClass.Low, DressCode.Outdoor,
                0.62, 0.44, 0.86, 28.0, 17.0, 46.0, 1.22, 1.14, 1.33, 0.85, 0.62, 1.15, "Insulated waterproof ski pants"),

            Entry("trousers.rain_overtrousers", "Waterproof Rain Overtrousers", GarmentFamily.Trousers, LayerSlot.Shell,
                CatalogBuilderHelpers.FullLegs(anatomy, 0.95).Build(),
                new ClothingStateCapabilities(HasClosure: true, HasVents: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["relaxed", "oversized"]), (GarmentModifierKind.WaterResistance, ["waterproof_breathable", "waterproof_impermeable"])),
                "assembly.hardshell_3l", ["assembly.hardshell_3l", "assembly.rain_pu_impermeable"],
                FitEaseClass.Relaxed, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                0.18, 0.12, 0.27, 20.0, 12.0, 35.0, 1.14, 1.08, 1.23, 0.32, 0.22, 0.46, "Packable waterproof shell pants"),

            Entry("trousers.shorts_casual", "Casual Chino / Athletic Shorts", GarmentFamily.Trousers, LayerSlot.Base, shortsMid,
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.HemLength, ["short", "knee"]), (GarmentModifierKind.FabricClass, ["cotton", "synthetic", "linen"])),
                "assembly.chino_twill", ["assembly.chino_twill", "assembly.poly_wicking", "assembly.linen_summer"],
                FitEaseClass.Regular, GarmentBulkClass.Minimal, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.Casual | DressCode.Athletic,
                0.08, 0.05, 0.13, 7.0, 4.2, 12.0, 1.05, 1.02, 1.09, 0.24, 0.15, 0.35, "Warm-weather shorts"),

            // --- Skirts (4) ---
            Entry("skirt.mini", "Mini Skirt", GarmentFamily.Skirt, LayerSlot.Base, miniSkirt,
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["cotton", "denim", "wool"])),
                "assembly.chino_twill", ["assembly.chino_twill", "assembly.denim_mid", "assembly.wool_suiting_unlined"],
                FitEaseClass.Regular, GarmentBulkClass.Minimal, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.Casual | DressCode.SmartCasual,
                0.09, 0.06, 0.14, null, 0, 0, 1.06, 1.02, 1.11, 0.24, 0.16, 0.35, "Open-bottom mini skirt; walking ventilation unmeasured"),

            Entry("skirt.midi_knee", "Knee-Length / Midi Skirt", GarmentFamily.Skirt, LayerSlot.Base, midiSkirt,
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.HemLength, ["knee", "midi"]), (GarmentModifierKind.FabricClass, ["viscose", "cotton", "wool"])),
                "assembly.viscose_drape", ["assembly.viscose_drape", "assembly.chino_twill", "assembly.wool_suiting_lined"],
                FitEaseClass.Relaxed, GarmentBulkClass.Light, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.Business | DressCode.SmartCasual | DressCode.Casual,
                0.15, 0.10, 0.22, null, 0, 0, 1.10, 1.05, 1.17, 0.34, 0.22, 0.48, "Midi skirt; opening ventilation unmeasured"),

            Entry("skirt.maxi", "Full-Length Maxi Skirt", GarmentFamily.Skirt, LayerSlot.Base, maxiSkirt,
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["linen", "viscose", "wool"])),
                "assembly.linen_summer", ["assembly.linen_summer", "assembly.viscose_drape", "assembly.wool_suiting_lined"],
                FitEaseClass.Relaxed, GarmentBulkClass.Light, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.Casual | DressCode.Formal,
                0.20, 0.13, 0.29, null, 0, 0, 1.14, 1.08, 1.23, 0.45, 0.30, 0.65, "Full-length skirt"),

            Entry("skirt.insulated_overskirt", "Quilted Insulated Winter Over-Skirt", GarmentFamily.Skirt, LayerSlot.Outer,
                CatalogBuilderHelpers.FullPelvis(anatomy).AddBilateral("thigh.{side}.upper", 1.0).AddBilateral("thigh.{side}.lower", 0.70).Build(),
                new ClothingStateCapabilities(HasClosure: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["dwr", "water_resistant"])),
                "assembly.synth_insulated_mid", ["assembly.synth_insulated_mid", "assembly.down_light_packable"],
                FitEaseClass.Relaxed, GarmentBulkClass.Medium, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                0.34, 0.24, 0.48, 16.0, 10.0, 26.0, 1.15, 1.09, 1.24, 0.28, 0.19, 0.40, "Warm over-skirt worn over leggings/trousers"),

            // --- Dresses (5) ---
            Entry("dress.sundress_sleeveless", "Sleeveless Summer Sundress", GarmentFamily.Dress, LayerSlot.Base,
                CatalogBuilderHelpers.TorsoCore(anatomy).AddSegment(PhysiologicalSegmentId.Pelvis, 1.0).AddBilateral("thigh.{side}.upper", 1.0).AddBilateral("thigh.{side}.lower", 0.80).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.HemLength, ["mini", "knee", "maxi"]), (GarmentModifierKind.FabricClass, ["linen", "cotton", "viscose"])),
                "assembly.linen_summer", ["assembly.linen_summer", "assembly.cotton_poplin", "assembly.viscose_drape"],
                FitEaseClass.Relaxed, GarmentBulkClass.Minimal, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.Casual,
                0.15, 0.10, 0.23, null, 0, 0, 1.09, 1.04, 1.16, 0.28, 0.18, 0.42, "Warm-weather sleeveless dress"),

            Entry("dress.shirt_dress", "Button-Front Shirt Dress", GarmentFamily.Dress, LayerSlot.Base,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.85).AddSegment(PhysiologicalSegmentId.Pelvis, 1.0).AddBilateral("thigh.{side}.upper", 1.0).AddBilateral("thigh.{side}.lower", 1.0).AddBilateral("thigh.{side}.knee", 0.50).Build(),
                new ClothingStateCapabilities(HasClosure: true, HasRollableSleeves: true, HasCollar: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.SleeveLength, ["short", "long"]), (GarmentModifierKind.HemLength, ["knee", "midi"])),
                "assembly.cotton_poplin", ["assembly.cotton_poplin", "assembly.linen_summer", "assembly.viscose_drape"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.SmartCasual | DressCode.BusinessCasual,
                0.28, 0.19, 0.39, null, 0, 0, 1.13, 1.07, 1.21, 0.42, 0.30, 0.58, "Full-body collared shirt dress"),

            Entry("dress.midi_day", "Short-Sleeve Midi Day Dress", GarmentFamily.Dress, LayerSlot.Base,
                CatalogBuilderHelpers.ShortSleeveUpper(anatomy).AddSegment(PhysiologicalSegmentId.Pelvis, 1.0).AddBilateral("thigh.{side}.upper", 1.0).AddBilateral("thigh.{side}.lower", 1.0).AddBilateral("thigh.{side}.knee", 1.0).AddBilateral("leg.{side}.shin", 0.40).AddBilateral("leg.{side}.calf", 0.40).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.SleeveLength, ["sleeveless", "short", "long"]), (GarmentModifierKind.FabricClass, ["viscose", "cotton", "silk"])),
                "assembly.viscose_drape", ["assembly.viscose_drape", "assembly.cotton_jersey_light", "assembly.silk_light"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.SmartCasual | DressCode.Business,
                0.24, 0.16, 0.34, null, 0, 0, 1.12, 1.06, 1.20, 0.38, 0.26, 0.54, "Daytime midi dress"),

            Entry("dress.sweater_knit", "Long-Sleeve Wool Sweater Dress", GarmentFamily.Dress, LayerSlot.MidInner,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.90).AddSegment(PhysiologicalSegmentId.Neck, 0.60).AddSegment(PhysiologicalSegmentId.Pelvis, 1.0).AddBilateral("thigh.{side}.upper", 1.0).AddBilateral("thigh.{side}.lower", 1.0).AddBilateral("thigh.{side}.knee", 0.60).Build(),
                new ClothingStateCapabilities(HasCollar: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.HemLength, ["knee", "midi"])),
                "assembly.wool_knit_mid", ["assembly.wool_knit_mid", "assembly.merino_base_mid"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.OpenBottom, CompressibilityClass.Moderate, DressCode.SmartCasual | DressCode.Casual,
                0.48, 0.34, 0.66, 20.0, 12.5, 32.0, 1.17, 1.10, 1.26, 0.68, 0.48, 0.94, "Cool-weather knit sweater dress"),

            Entry("dress.formal_evening", "Full-Length Formal Dress", GarmentFamily.Dress, LayerSlot.Base,
                CatalogBuilderHelpers.TorsoCore(anatomy).AddSegment(PhysiologicalSegmentId.Pelvis, 1.0).AddSegment(PhysiologicalSegmentId.LThigh, 1.0).AddSegment(PhysiologicalSegmentId.RThigh, 1.0).AddBilateral("leg.{side}.shin", 1.0).AddBilateral("leg.{side}.calf", 1.0).AddBilateral("leg.{side}.ankle", 0.60).Build(),
                new ClothingStateCapabilities(IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.SleeveLength, ["sleeveless", "short", "long"]), (GarmentModifierKind.FabricClass, ["silk", "viscose"])),
                "assembly.silk_light", ["assembly.silk_light", "assembly.viscose_drape"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.OpenBottom, CompressibilityClass.High, DressCode.Formal,
                0.26, 0.18, 0.37, null, 0, 0, 1.15, 1.08, 1.24, 0.48, 0.32, 0.70, "Formal evening gown"),

            // --- Suits & Full-Body Garments (4) ---
            Entry("suit.blazer_jacket", "Structured Wool Blazer / Suit Jacket", GarmentFamily.Suit, LayerSlot.MidOuter,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.85).AddSegment(PhysiologicalSegmentId.Pelvis, 0.80).Build(),
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.FabricClass, ["wool", "linen", "cotton"])),
                "assembly.wool_suiting_lined", ["assembly.wool_suiting_lined", "assembly.wool_suiting_unlined", "assembly.linen_summer"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Low, DressCode.Business | DressCode.Formal | DressCode.SmartCasual,
                0.38, 0.27, 0.52, 18.0, 11.5, 29.0, 1.16, 1.09, 1.25, 0.72, 0.52, 0.98, "Tailored suit jacket / blazer"),

            Entry("suit.waistcoat", "Tailored Suit Waistcoat / Vest", GarmentFamily.Suit, LayerSlot.MidInner,
                CatalogBuilderHelpers.TorsoCore(anatomy).AddSubzone("pelvis.anterior", 0.20).Build(),
                new ClothingStateCapabilities(HasClosure: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"])),
                "assembly.wool_suiting_lined", ["assembly.wool_suiting_lined", "assembly.wool_suiting_unlined"],
                FitEaseClass.Close, GarmentBulkClass.Light, OpeningVentilationClass.OpenSides, CompressibilityClass.Low, DressCode.Formal | DressCode.Business,
                0.15, 0.10, 0.22, 9.5, 6.0, 15.5, 1.05, 1.02, 1.10, 0.24, 0.16, 0.34, "Three-piece suit waistcoat"),

            Entry("suit.jumpsuit_casual", "Full-Length Casual Jumpsuit", GarmentFamily.Suit, LayerSlot.Base,
                CatalogBuilderHelpers.ShortSleeveUpper(anatomy).AddSegment(PhysiologicalSegmentId.Pelvis, 1.0).AddSegment(PhysiologicalSegmentId.LThigh, 1.0).AddSegment(PhysiologicalSegmentId.RThigh, 1.0).AddBilateral("leg.{side}.shin", 1.0).AddBilateral("leg.{side}.calf", 1.0).AddBilateral("leg.{side}.ankle", 0.80).Build(),
                new ClothingStateCapabilities(HasClosure: true, IsRemovableInTransit: false),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.SleeveLength, ["sleeveless", "short", "long"]), (GarmentModifierKind.FabricClass, ["cotton", "linen", "viscose"])),
                "assembly.chino_twill", ["assembly.chino_twill", "assembly.linen_summer", "assembly.viscose_drape"],
                FitEaseClass.Relaxed, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Casual | DressCode.SmartCasual,
                0.32, 0.22, 0.45, 17.0, 11.0, 27.5, 1.14, 1.08, 1.23, 0.62, 0.44, 0.86, "One-piece jumpsuit"),

            Entry("suit.insulated_coveralls", "Insulated Cold-Weather Coveralls / Snowsuit", GarmentFamily.Suit, LayerSlot.Outer,
                CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.95).AddSegment(PhysiologicalSegmentId.Neck, 0.75).AddSegment(PhysiologicalSegmentId.Pelvis, 1.0).AddSegment(PhysiologicalSegmentId.LThigh, 1.0).AddSegment(PhysiologicalSegmentId.RThigh, 1.0).AddSegment(PhysiologicalSegmentId.LLeg, 1.0).AddSegment(PhysiologicalSegmentId.RLeg, 1.0).Build(),
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, HasVents: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WaterResistance, ["waterproof_breathable"])),
                "assembly.synth_insulated_waterproof", ["assembly.synth_insulated_waterproof"],
                FitEaseClass.Relaxed, GarmentBulkClass.VeryBulky, OpeningVentilationClass.Sealed, CompressibilityClass.Low, DressCode.Outdoor,
                1.35, 0.95, 1.85, 42.0, 26.0, 68.0, 1.35, 1.23, 1.50, 1.85, 1.35, 2.50, "One-piece extreme cold coveralls")
        ];
    }
}

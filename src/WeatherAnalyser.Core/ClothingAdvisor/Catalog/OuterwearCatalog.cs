namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

/// <summary>
/// CA-03.04 (#99): Outerwear — jackets, coats, parkas, and weatherproof shells (24 archetypes).
/// </summary>
public static class OuterwearCatalog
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
                new GarmentArchetype(id, name, GarmentFamily.Outerwear, slot, coverage, caps, mods, $"mesh.{id}"),
                defaultAsm,
                allowedAsms,
                new GarmentConstructionProfile(fit, bulk, vent, comp, dressCodes),
                CatalogBuilderHelpers.Thermal(id, clo, cloMin, cloMax, ret, retMin, retMax, fcl, fclMin, fclMax, mass, massMin, massMax, note),
                shortDescription: note);

        var waistJacket = CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.95)
            .AddSegment(PhysiologicalSegmentId.Neck, 0.55)
            .AddSubzone("pelvis.anterior", 0.35).AddSubzone("pelvis.posterior", 0.35).AddBilateral("pelvis.hip.{side}", 0.35)
            .Build();

        var hipJacket = CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.95)
            .AddSegment(PhysiologicalSegmentId.Neck, 0.70)
            .AddSegment(PhysiologicalSegmentId.Pelvis, 1.0)
            .Build();

        var thighCoat = CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.95)
            .AddSegment(PhysiologicalSegmentId.Neck, 0.75)
            .AddSegment(PhysiologicalSegmentId.Pelvis, 1.0)
            .AddBilateral("thigh.{side}.upper", 1.0)
            .Build();

        var kneeCoat = CatalogBuilderHelpers.FullUpperTorsoAndArms(anatomy, 0.95)
            .AddSegment(PhysiologicalSegmentId.Neck, 0.75)
            .AddSegment(PhysiologicalSegmentId.Pelvis, 1.0)
            .AddBilateral("thigh.{side}.upper", 1.0)
            .AddBilateral("thigh.{side}.lower", 1.0)
            .AddBilateral("thigh.{side}.knee", 0.60)
            .Build();

        var fitMods = new[] { "close", "regular", "relaxed" };
        var hemMods = new[] { "hip", "mid_thigh", "knee" };

        return
        [
            // --- Casual & Transitional Jackets (8) ---
            Entry("outer.denim_jacket", "Unlined Denim Jacket", LayerSlot.Outer, waistJacket,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, HasRollableSleeves: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods)),
                "assembly.denim_mid", ["assembly.denim_mid"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Low, DressCode.Casual,
                0.35, 0.25, 0.49, 17.0, 11.0, 27.0, 1.15, 1.09, 1.24, 0.78, 0.58, 1.05, "Classic cotton denim trucker"),

            Entry("outer.bomber_jacket", "Lightly Insulated Bomber Jacket", LayerSlot.Outer, waistJacket,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods), (GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.synth_insulated_mid", ["assembly.windbreaker_shell", "assembly.synth_insulated_mid"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Restricted, CompressibilityClass.Moderate, DressCode.Casual,
                0.48, 0.34, 0.66, 21.0, 13.5, 34.0, 1.18, 1.11, 1.27, 0.65, 0.45, 0.90, "Rib-cuff bomber jacket"),

            Entry("outer.leather_jacket", "Lined Full-Grain Leather Jacket", LayerSlot.Outer, waistJacket,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.WindResistance, ["windproof"])),
                "assembly.leather_jacket_lined", ["assembly.leather_jacket_lined"],
                FitEaseClass.Close, GarmentBulkClass.Medium, OpeningVentilationClass.Restricted, CompressibilityClass.Low, DressCode.Casual | DressCode.SmartCasual,
                0.44, 0.31, 0.61, 42.0, 26.0, 70.0, 1.16, 1.09, 1.25, 1.45, 1.05, 1.95, "Windproof low-breathability leather"),

            Entry("outer.chore_field_jacket", "Cotton Canvas Chore / Field Jacket", LayerSlot.Outer, hipJacket,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WaterResistance, ["none", "dwr"])),
                "assembly.canvas_dwr", ["assembly.canvas_dwr", "assembly.chino_twill"],
                FitEaseClass.Relaxed, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Low, DressCode.Casual | DressCode.Outdoor,
                0.42, 0.30, 0.58, 19.0, 12.0, 30.0, 1.17, 1.10, 1.26, 0.85, 0.62, 1.15, "Utility hip-length canvas jacket"),

            Entry("outer.harrington_light", "Lightweight Harrington Zip Jacket", LayerSlot.Outer, waistJacket,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods)),
                "assembly.canvas_dwr", ["assembly.canvas_dwr", "assembly.chino_twill"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Casual | DressCode.SmartCasual,
                0.32, 0.22, 0.45, 15.5, 10.0, 25.0, 1.13, 1.07, 1.21, 0.52, 0.38, 0.72, "Spring/autumn light zip jacket"),

            Entry("outer.quilted_transitional", "Quilted Synthetic Transitional Jacket", LayerSlot.Outer, hipJacket,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, fitMods), (GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.synth_insulated_mid", ["assembly.synth_insulated_mid"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.SmartCasual | DressCode.Casual,
                0.55, 0.39, 0.76, 21.0, 13.5, 34.0, 1.19, 1.11, 1.29, 0.54, 0.38, 0.74, "Diamond-quilted shoulder-season jacket"),

            Entry("outer.softshell_jacket", "Stretch Softshell Jacket", LayerSlot.Outer, hipJacket,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, HasVents: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.WindResistance, ["wind_resistant", "windproof"])),
                "assembly.softshell_stretch", ["assembly.softshell_stretch"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.Moderate, DressCode.Outdoor | DressCode.Athletic,
                0.36, 0.25, 0.50, 15.0, 9.5, 24.5, 1.14, 1.08, 1.22, 0.48, 0.34, 0.66, "Breathable wind-resistant active shell"),

            Entry("outer.shacket_wool", "Heavy Wool Overshirt / Shacket", LayerSlot.Outer, hipJacket,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"])),
                "assembly.wool_overcoat_lined", ["assembly.wool_overcoat_lined", "assembly.wool_knit_chunky"],
                FitEaseClass.Relaxed, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Low, DressCode.Casual | DressCode.SmartCasual,
                0.50, 0.35, 0.69, 20.5, 13.0, 32.5, 1.18, 1.11, 1.27, 0.88, 0.64, 1.18, "Structured heavy wool overshirt"),

            // --- Weatherproof Shells (5, LayerSlot.Shell for layering over Outer/Mid) ---
            Entry("outer.windbreaker", "Ultralight Packable Windbreaker", LayerSlot.Shell, hipJacket,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, HasVents: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WindResistance, ["wind_resistant", "windproof"])),
                "assembly.windbreaker_shell", ["assembly.windbreaker_shell"],
                FitEaseClass.Regular, GarmentBulkClass.Minimal, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Athletic,
                0.18, 0.12, 0.27, 13.0, 8.0, 22.0, 1.12, 1.06, 1.20, 0.15, 0.09, 0.24, "Ultralight wind shell"),

            Entry("outer.rain_shell_3l", "3-Layer Waterproof Breathable Hardshell", LayerSlot.Shell, hipJacket,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, HasVents: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WaterResistance, ["waterproof_breathable"])),
                "assembly.hardshell_3l", ["assembly.hardshell_3l"],
                FitEaseClass.Relaxed, GarmentBulkClass.Light, OpeningVentilationClass.Sealed, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                0.26, 0.18, 0.37, 22.0, 13.0, 38.0, 1.16, 1.09, 1.25, 0.42, 0.28, 0.58, "3L waterproof hardshell with pit zips"),

            Entry("outer.rain_coat_long", "Long Waterproof Rain Coat", LayerSlot.Shell, kneeCoat,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, HasVents: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.HemLength, ["mid_thigh", "knee"]), (GarmentModifierKind.WaterResistance, ["waterproof_breathable", "waterproof_impermeable"])),
                "assembly.hardshell_3l", ["assembly.hardshell_3l", "assembly.rain_pu_impermeable"],
                FitEaseClass.Relaxed, GarmentBulkClass.Light, OpeningVentilationClass.Restricted, CompressibilityClass.Moderate, DressCode.Casual | DressCode.SmartCasual | DressCode.Outdoor,
                0.34, 0.24, 0.48, 28.0, 16.0, 50.0, 1.21, 1.13, 1.32, 0.62, 0.42, 0.88, "Knee-length rain shell"),

            Entry("outer.rain_poncho", "Impermeable Rain Poncho / Cape", LayerSlot.Shell,
                CatalogBuilderHelpers.TorsoCore(anatomy).AddSegment(PhysiologicalSegmentId.Pelvis, 1.0).AddSegment(PhysiologicalSegmentId.LShoulder, 1.0).AddSegment(PhysiologicalSegmentId.RShoulder, 1.0).AddBilateral("arm.{side}.forearm", 0.70).AddBilateral("thigh.{side}.upper", 1.0).AddBilateral("thigh.{side}.lower", 0.75).Build(),
                new ClothingStateCapabilities(HasHood: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["waterproof_impermeable", "waterproof_breathable"])),
                "assembly.rain_pu_impermeable", ["assembly.rain_pu_impermeable", "assembly.hardshell_3l"],
                FitEaseClass.Oversized, GarmentBulkClass.Light, OpeningVentilationClass.OpenSides, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                0.24, 0.16, 0.36, 45.0, 25.0, 85.0, 1.28, 1.18, 1.42, 0.38, 0.24, 0.56, "Open-side rain poncho"),

            Entry("outer.alpine_shell_jacket", "Heavy-Duty Alpine / Ski Hardshell", LayerSlot.Shell, thighCoat,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, HasVents: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WaterResistance, ["waterproof_breathable"])),
                "assembly.hardshell_3l", ["assembly.hardshell_3l"],
                FitEaseClass.Relaxed, GarmentBulkClass.Medium, OpeningVentilationClass.Sealed, CompressibilityClass.Moderate, DressCode.Outdoor,
                0.32, 0.22, 0.45, 25.0, 15.0, 42.0, 1.19, 1.11, 1.29, 0.58, 0.42, 0.78, "Storm-grade uninsulated ski shell"),

            // --- Tailored Coats (4) ---
            Entry("outer.trench_coat", "Belted Trench Coat", LayerSlot.Outer, kneeCoat,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.HemLength, ["mid_thigh", "knee"]), (GarmentModifierKind.WaterResistance, ["dwr", "water_resistant"])),
                "assembly.canvas_dwr", ["assembly.canvas_dwr"],
                FitEaseClass.Relaxed, GarmentBulkClass.Medium, OpeningVentilationClass.Standard, CompressibilityClass.Low, DressCode.Business | DressCode.Formal | DressCode.SmartCasual,
                0.48, 0.34, 0.66, 22.0, 14.0, 35.0, 1.22, 1.14, 1.33, 1.05, 0.75, 1.40, "Tailored gabardine trench coat"),

            Entry("outer.mac_raincoat", "Minimalist Tailored Mac Overcoat", LayerSlot.Outer, thighCoat,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WaterResistance, ["dwr", "waterproof_breathable"])),
                "assembly.canvas_dwr", ["assembly.canvas_dwr", "assembly.hardshell_3l"],
                FitEaseClass.Regular, GarmentBulkClass.Light, OpeningVentilationClass.Standard, CompressibilityClass.Moderate, DressCode.Business | DressCode.SmartCasual,
                0.40, 0.28, 0.55, 20.0, 12.5, 32.0, 1.19, 1.11, 1.29, 0.82, 0.58, 1.10, "Commuter tailored rain mac"),

            Entry("outer.peacoat_wool", "Double-Breasted Wool Peacoat", LayerSlot.Outer, thighCoat,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"])),
                "assembly.wool_overcoat_lined", ["assembly.wool_overcoat_lined"],
                FitEaseClass.Regular, GarmentBulkClass.Bulky, OpeningVentilationClass.Restricted, CompressibilityClass.Low, DressCode.SmartCasual | DressCode.Business,
                0.76, 0.54, 1.04, 28.0, 18.0, 44.0, 1.24, 1.15, 1.36, 1.55, 1.15, 2.05, "Heavy double-breasted melton peacoat"),

            Entry("outer.wool_overcoat_long", "Long Tailored Wool Overcoat", LayerSlot.Outer, kneeCoat,
                new ClothingStateCapabilities(HasClosure: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.HemLength, ["mid_thigh", "knee"])),
                "assembly.wool_overcoat_lined", ["assembly.wool_overcoat_lined"],
                FitEaseClass.Relaxed, GarmentBulkClass.Bulky, OpeningVentilationClass.Standard, CompressibilityClass.Low, DressCode.Formal | DressCode.Business | DressCode.SmartCasual,
                0.88, 0.62, 1.20, 31.0, 20.0, 49.0, 1.27, 1.17, 1.40, 1.75, 1.30, 2.30, "Knee-length formal wool overcoat"),

            // --- Insulated Winter Jackets & Parkas (7) ---
            Entry("outer.duffle_coat", "Hooded Wool Duffle Coat", LayerSlot.Outer, kneeCoat,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"])),
                "assembly.wool_overcoat_lined", ["assembly.wool_overcoat_lined"],
                FitEaseClass.Relaxed, GarmentBulkClass.Bulky, OpeningVentilationClass.Restricted, CompressibilityClass.Low, DressCode.Casual | DressCode.SmartCasual,
                0.86, 0.61, 1.18, 30.0, 19.0, 47.0, 1.27, 1.17, 1.40, 1.70, 1.25, 2.25, "Hooded heavy wool winter coat"),

            Entry("outer.down_jacket_light", "Lightweight Hooded Down Jacket", LayerSlot.Outer, hipJacket,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["close", "regular"]), (GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.down_light_packable", ["assembly.down_light_packable"],
                FitEaseClass.Regular, GarmentBulkClass.Medium, OpeningVentilationClass.Restricted, CompressibilityClass.High, DressCode.Outdoor | DressCode.Casual,
                0.68, 0.48, 0.94, 24.0, 15.0, 38.0, 1.21, 1.13, 1.32, 0.42, 0.30, 0.58, "Packable hooded down jacket"),

            Entry("outer.down_puffer_heavy", "Heavyweight Down Puffer Jacket", LayerSlot.Outer, hipJacket,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed", "oversized"]), (GarmentModifierKind.InsulationWeight, ["heavy"])),
                "assembly.down_heavy_parka", ["assembly.down_heavy_parka"],
                FitEaseClass.Relaxed, GarmentBulkClass.VeryBulky, OpeningVentilationClass.Sealed, CompressibilityClass.Moderate, DressCode.Casual | DressCode.Outdoor,
                1.08, 0.76, 1.48, 36.0, 23.0, 58.0, 1.30, 1.19, 1.44, 0.95, 0.68, 1.30, "High-loft winter down puffer"),

            Entry("outer.synth_belay_jacket", "Heavy Synthetic Insulated Belay Jacket", LayerSlot.Outer, thighCoat,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WaterResistance, ["dwr", "water_resistant"])),
                "assembly.synth_insulated_waterproof", ["assembly.synth_insulated_mid", "assembly.synth_insulated_waterproof"],
                FitEaseClass.Relaxed, GarmentBulkClass.VeryBulky, OpeningVentilationClass.Sealed, CompressibilityClass.Moderate, DressCode.Outdoor,
                0.98, 0.69, 1.34, 34.0, 21.0, 54.0, 1.28, 1.18, 1.42, 0.88, 0.64, 1.20, "Wet-cold synthetic insulated jacket"),

            Entry("outer.insulated_ski_jacket", "Waterproof Insulated Ski Jacket", LayerSlot.Outer, hipJacket,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, HasVents: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.WaterResistance, ["waterproof_breathable"])),
                "assembly.synth_insulated_waterproof", ["assembly.synth_insulated_waterproof"],
                FitEaseClass.Regular, GarmentBulkClass.Bulky, OpeningVentilationClass.Sealed, CompressibilityClass.Moderate, DressCode.Outdoor,
                0.85, 0.60, 1.16, 33.0, 20.0, 54.0, 1.25, 1.16, 1.38, 1.05, 0.78, 1.40, "Stormproof insulated ski jacket"),

            Entry("outer.winter_parka_mid", "Mid-Thigh Insulated Winter Parka", LayerSlot.Outer, thighCoat,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["regular", "relaxed"]), (GarmentModifierKind.HemLength, hemMods), (GarmentModifierKind.WaterResistance, ["water_resistant", "waterproof_breathable"])),
                "assembly.down_waterproof_parka", ["assembly.down_heavy_parka", "assembly.down_waterproof_parka", "assembly.synth_insulated_waterproof"],
                FitEaseClass.Relaxed, GarmentBulkClass.VeryBulky, OpeningVentilationClass.Sealed, CompressibilityClass.Low, DressCode.Casual | DressCode.Outdoor,
                1.22, 0.86, 1.66, 40.0, 25.0, 64.0, 1.33, 1.22, 1.48, 1.35, 0.98, 1.80, "Subzero mid-thigh winter parka"),

            Entry("outer.expedition_parka_long", "Knee-Length Expedition Down Parka", LayerSlot.Outer, kneeCoat,
                new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, IsRemovableInTransit: true),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FitEase, ["relaxed", "oversized"]), (GarmentModifierKind.WaterResistance, ["waterproof_breathable"])),
                "assembly.down_waterproof_parka", ["assembly.down_waterproof_parka"],
                FitEaseClass.Oversized, GarmentBulkClass.VeryBulky, OpeningVentilationClass.Sealed, CompressibilityClass.Low, DressCode.Outdoor | DressCode.Casual,
                1.48, 1.04, 2.02, 46.0, 29.0, 74.0, 1.38, 1.26, 1.54, 1.75, 1.30, 2.35, "Extreme cold knee-length parka")
        ];
    }
}

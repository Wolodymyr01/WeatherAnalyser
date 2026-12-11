namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

/// <summary>
/// CA-03.06 (#101): Footwear and socks with fit, toe-box volume, and sole/ground-contact metadata (22 archetypes).
/// </summary>
public static class FootwearAndSocksCatalog
{
    public static IReadOnlyList<CatalogGarmentEntry> CreateV1(AnatomyCatalog anatomy)
    {
        ArgumentNullException.ThrowIfNull(anatomy);

        static TrackedQuantity SoleQty(string id, double mm, double minMm, double maxMm, string note) =>
            CatalogSourceRegistry.CreateEngineeringEstimate(
                $"{id}.sole_thickness", mm * 1e-3, minMm * 1e-3, maxMm * 1e-3,
                SiUnit.Meters, "mm->m", MeasurementScope.Garment, note);

        static TrackedQuantity WaterproofQty(string id, double? mm, double minMm, double maxMm, string note) =>
            mm.HasValue
                ? CatalogSourceRegistry.CreateEngineeringEstimate(
                    $"{id}.waterproof_height", mm.Value * 1e-3, minMm * 1e-3, maxMm * 1e-3,
                    SiUnit.Meters, "mm->m", MeasurementScope.Garment, note)
                : CatalogSourceRegistry.CreateMissing($"{id}.waterproof_height");

        static CatalogGarmentEntry Sock(
            string id,
            string name,
            LayerSlot slot,
            CoverageMask coverage,
            IReadOnlyDictionary<GarmentModifierKind, IReadOnlyList<string>> mods,
            string defaultAsm,
            string[] allowedAsms,
            double thicknessMm,
            bool linerCompatible,
            DressCode dressCodes,
            double clo, double cloMin, double cloMax,
            double? ret, double retMin, double retMax,
            double fcl, double fclMin, double fclMax,
            double mass, double massMin, double massMax,
            string note) =>
            new(
                new GarmentArchetype(id, name, GarmentFamily.Socks, slot, coverage,
                    new ClothingStateCapabilities(IsRemovableInTransit: false), mods, $"mesh.{id}"),
                defaultAsm,
                allowedAsms,
                new GarmentConstructionProfile(
                    FitEaseClass.Close,
                    thicknessMm >= 3.5 ? GarmentBulkClass.Medium : GarmentBulkClass.Light,
                    OpeningVentilationClass.Restricted,
                    CompressibilityClass.High,
                    dressCodes,
                    sockFit: new SockFitProfile(thicknessMm, linerCompatible)),
                CatalogBuilderHelpers.Thermal(id, clo, cloMin, cloMax, ret, retMin, retMax, fcl, fclMin, fclMax, mass, massMin, massMax, note),
                supportsAsymmetricSingleSide: true,
                shortDescription: note);

        static CatalogGarmentEntry Shoe(
            string id,
            string name,
            CoverageMask coverage,
            IReadOnlyDictionary<GarmentModifierKind, IReadOnlyList<string>> mods,
            string defaultAsm,
            string[] allowedAsms,
            FootwearFitProfile fwFit,
            GarmentBulkClass bulk,
            DressCode dressCodes,
            double clo, double cloMin, double cloMax,
            double? ret, double retMin, double retMax,
            double fcl, double fclMin, double fclMax,
            double mass, double massMin, double massMax,
            string note) =>
            new(
                new GarmentArchetype(id, name, GarmentFamily.Footwear, LayerSlot.Outer, coverage,
                    new ClothingStateCapabilities(HasClosure: fwFit.ShaftHeight != FootwearShaftHeightClass.Open, IsRemovableInTransit: false),
                    mods, $"mesh.{id}"),
                defaultAsm,
                allowedAsms,
                new GarmentConstructionProfile(
                    FitEaseClass.Regular,
                    bulk,
                    fwFit.Ventilation == FootwearVentilationClass.Open ? OpeningVentilationClass.FullyOpen : OpeningVentilationClass.Restricted,
                    CompressibilityClass.Rigid,
                    dressCodes,
                    footwearFit: fwFit),
                CatalogBuilderHelpers.Thermal(id, clo, cloMin, cloMax, ret, retMin, retMax, fcl, fclMin, fclMax, mass, massMin, massMax, note),
                supportsAsymmetricSingleSide: true,
                shortDescription: note);

        var footOnly = new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.LFoot, 1.0)
            .AddSegment(PhysiologicalSegmentId.RFoot, 1.0)
            .Build();
        var footAnkle = new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.LFoot, 1.0)
            .AddSegment(PhysiologicalSegmentId.RFoot, 1.0)
            .AddBilateral("leg.{side}.ankle", 1.0)
            .Build();
        var footMidCalf = new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.LFoot, 1.0)
            .AddSegment(PhysiologicalSegmentId.RFoot, 1.0)
            .AddBilateral("leg.{side}.ankle", 1.0)
            .AddBilateral("leg.{side}.shin", 0.55)
            .AddBilateral("leg.{side}.calf", 0.55)
            .Build();
        var footKneeHigh = new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.LFoot, 1.0)
            .AddSegment(PhysiologicalSegmentId.RFoot, 1.0)
            .AddSegment(PhysiologicalSegmentId.LLeg, 1.0)
            .AddSegment(PhysiologicalSegmentId.RLeg, 1.0)
            .Build();

        var soleAll = new[] { "thin", "standard", "thick", "platform" };
        var soleStd = new[] { "thin", "standard", "thick" };

        return
        [
            // --- Socks & Hosiery (7) ---
            Sock("socks.liner_thin", "Thin Moisture-Wicking Liner Socks", LayerSlot.SkinContact, footAnkle,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["merino", "synthetic"])),
                "assembly.poly_wicking", ["assembly.poly_wicking", "assembly.merino_base_light"],
                0.8, true, DressCode.Outdoor | DressCode.Athletic,
                0.015, 0.010, 0.025, 4.0, 2.5, 7.0, 1.01, 1.00, 1.02, 0.03, 0.02, 0.05, "Thin liner sock for layering under thermal socks"),

            Sock("socks.no_show", "No-Show Low-Cut Socks", LayerSlot.Base,
                new CoverageMaskBuilder(anatomy).AddBilateral("foot.{side}.sole", 1.0).AddBilateral("foot.{side}.toes", 1.0).AddBilateral("foot.{side}.instep", 0.50).Build(),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["cotton", "synthetic"])),
                "assembly.cotton_jersey_light", ["assembly.cotton_jersey_light", "assembly.poly_wicking"],
                1.2, false, DressCode.Casual | DressCode.Athletic,
                0.015, 0.010, 0.025, 4.2, 2.5, 7.5, 1.01, 1.00, 1.02, 0.03, 0.02, 0.05, "Low-cut sneaker socks"),

            Sock("socks.ankle_athletic", "Cushioned Ankle Athletic Socks", LayerSlot.Base, footAnkle,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["cotton", "synthetic", "merino"])),
                "assembly.poly_wicking", ["assembly.poly_wicking", "assembly.cotton_jersey_mid", "assembly.merino_base_light"],
                2.0, false, DressCode.Athletic | DressCode.Casual,
                0.025, 0.016, 0.038, 5.5, 3.2, 9.0, 1.01, 1.00, 1.03, 0.05, 0.03, 0.08, "Ankle running socks"),

            Sock("socks.dress_thin", "Thin Dress Socks", LayerSlot.Base, footMidCalf,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["cotton", "merino", "silk"])),
                "assembly.cotton_jersey_light", ["assembly.cotton_jersey_light", "assembly.merino_base_light", "assembly.silk_light"],
                1.0, false, DressCode.Business | DressCode.Formal,
                0.020, 0.012, 0.032, 4.8, 2.8, 8.0, 1.01, 1.00, 1.02, 0.04, 0.03, 0.06, "Low-volume formal dress socks"),

            Sock("socks.crew_cotton", "Everyday Crew Socks", LayerSlot.Base, footMidCalf,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["cotton", "merino"])),
                "assembly.cotton_jersey_mid", ["assembly.cotton_jersey_mid", "assembly.merino_base_light"],
                2.2, false, DressCode.Casual,
                0.030, 0.020, 0.045, 6.2, 3.8, 10.0, 1.01, 1.00, 1.03, 0.06, 0.04, 0.09, "Standard crew socks"),

            Sock("socks.merino_hiking_heavy", "Heavy Cushioned Merino Hiking Socks", LayerSlot.Base, footMidCalf,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["mid", "heavy"])),
                "assembly.merino_base_mid", ["assembly.merino_base_mid", "assembly.wool_knit_mid"],
                4.2, true, DressCode.Outdoor | DressCode.Casual,
                0.055, 0.038, 0.080, 9.5, 6.0, 15.5, 1.03, 1.01, 1.05, 0.11, 0.08, 0.16, "Thick cushioned winter/hiking wool socks"),

            Sock("socks.tights_sheer", "Sheer Nylon Tights / Pantyhose", LayerSlot.SkinContact,
                CatalogBuilderHelpers.FullLegs(anatomy, 1.0).AddSegment(PhysiologicalSegmentId.LFoot, 1.0).AddSegment(PhysiologicalSegmentId.RFoot, 1.0).Build(),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["light", "mid"])),
                "assembly.nylon_sheer", ["assembly.nylon_sheer", "assembly.merino_base_light"],
                0.6, true, DressCode.Formal | DressCode.Business | DressCode.SmartCasual,
                0.040, 0.025, 0.065, 5.0, 3.0, 8.5, 1.01, 1.00, 1.03, 0.05, 0.03, 0.09, "Full-leg sheer tights"),

            // --- Footwear (16) ---
            Shoe("footwear.flip_flops", "Flip-Flops / Open Slides",
                new CoverageMaskBuilder(anatomy).AddBilateral("foot.{side}.sole", 1.0).AddBilateral("foot.{side}.instep", 0.20).Build(),
                CatalogBuilderHelpers.Mods(
                    (GarmentModifierKind.WaterResistance, ["water_resistant"]),
                    (GarmentModifierKind.SoleThickness, soleAll),
                    (GarmentModifierKind.FootwearExposure, ["minimal", "open_strapped"])),
                "assembly.footwear_sandal_rubber", ["assembly.footwear_sandal_rubber"],
                new FootwearFitProfile(ToeBoxVolumeClass.Oversized, 0.0, FootwearShaftHeightClass.Open, FootwearVentilationClass.Open,
                    SoleQty("footwear.flip_flops", 14, 8, 22, "Thin open sandal sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.flip_flops", 0, 0, 0, "Open sandal")),
                GarmentBulkClass.Minimal, DressCode.Relaxed,
                0.015, 0.008, 0.028, null, 0, 0, 1.01, 1.00, 1.03, 0.24, 0.16, 0.36, "Open-top rubber slides with exposed toes and instep"),

            Shoe("footwear.sandals_strapped", "Open Strapped Walking Sandals",
                new CoverageMaskBuilder(anatomy).AddBilateral("foot.{side}.sole", 1.0).AddBilateral("foot.{side}.instep", 0.45).AddBilateral("foot.{side}.toes", 0.20).Build(),
                CatalogBuilderHelpers.Mods(
                    (GarmentModifierKind.WaterResistance, ["none", "water_resistant"]),
                    (GarmentModifierKind.SoleThickness, soleAll),
                    (GarmentModifierKind.FootwearExposure, ["minimal", "open_strapped", "semi_closed"])),
                "assembly.footwear_sandal_rubber", ["assembly.footwear_sandal_rubber", "assembly.footwear_leather_unlined"],
                new FootwearFitProfile(ToeBoxVolumeClass.Roomy, 1.5, FootwearShaftHeightClass.Open, FootwearVentilationClass.Open,
                    SoleQty("footwear.sandals_strapped", 18, 12, 26, "Cushioned sandal sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.sandals_strapped", 0, 0, 0, "Open sandal")),
                GarmentBulkClass.Light, DressCode.Casual | DressCode.Outdoor,
                0.020, 0.012, 0.035, null, 0, 0, 1.02, 1.00, 1.04, 0.42, 0.30, 0.58, "Open-toe strapped walking sandals with high airflow"),

            Shoe("footwear.sandals_closed_toe", "Closed-Toe Ventilated Sandals",
                new CoverageMaskBuilder(anatomy).AddBilateral("foot.{side}.sole", 1.0).AddBilateral("foot.{side}.toes", 1.0).AddBilateral("foot.{side}.instep", 0.65).Build(),
                CatalogBuilderHelpers.Mods(
                    (GarmentModifierKind.WaterResistance, ["none", "water_resistant"]),
                    (GarmentModifierKind.SoleThickness, soleStd),
                    (GarmentModifierKind.FootwearExposure, ["semi_closed", "closed_toe_vented"])),
                "assembly.footwear_mesh_runner", ["assembly.footwear_mesh_runner", "assembly.footwear_leather_unlined"],
                new FootwearFitProfile(ToeBoxVolumeClass.Roomy, 2.5, FootwearShaftHeightClass.BelowAnkle, FootwearVentilationClass.Mesh,
                    SoleQty("footwear.sandals_closed_toe", 22, 15, 30, "Lugged hiking sandal sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.sandals_closed_toe", 0, 0, 0, "Vented side ports")),
                GarmentBulkClass.Light, DressCode.Outdoor | DressCode.Casual,
                0.032, 0.020, 0.050, null, 0, 0, 1.03, 1.01, 1.05, 0.58, 0.42, 0.78, "Closed-toe fisherman/hiking sandals with vented side cutouts"),

            Shoe("footwear.sandals_dress_closed", "Closed-Toe Leather Dress Sandals",
                new CoverageMaskBuilder(anatomy).AddBilateral("foot.{side}.sole", 1.0).AddBilateral("foot.{side}.toes", 1.0).AddBilateral("foot.{side}.instep", 0.60).Build(),
                CatalogBuilderHelpers.Mods(
                    (GarmentModifierKind.SoleThickness, soleStd),
                    (GarmentModifierKind.FootwearExposure, ["semi_closed", "closed_toe_vented"])),
                "assembly.footwear_leather_unlined", ["assembly.footwear_leather_unlined"],
                new FootwearFitProfile(ToeBoxVolumeClass.Standard, 1.5, FootwearShaftHeightClass.BelowAnkle, FootwearVentilationClass.Open,
                    SoleQty("footwear.sandals_dress_closed", 14, 10, 20, "Low-profile leather sandal sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.sandals_dress_closed", 0, 0, 0, "Woven/vented leather upper")),
                GarmentBulkClass.Light, DressCode.Casual | DressCode.SmartCasual,
                0.028, 0.018, 0.044, null, 0, 0, 1.02, 1.00, 1.04, 0.48, 0.34, 0.66, "Closed-toe woven/fisherman leather dress sandals"),

            Shoe("footwear.sandals_dress_open", "Open-Toe Leather Dress Sandals",
                new CoverageMaskBuilder(anatomy).AddBilateral("foot.{side}.sole", 1.0).AddBilateral("foot.{side}.instep", 0.35).AddBilateral("foot.{side}.toes", 0.15).Build(),
                CatalogBuilderHelpers.Mods(
                    (GarmentModifierKind.SoleThickness, soleStd),
                    (GarmentModifierKind.FootwearExposure, ["minimal", "open_strapped"])),
                "assembly.footwear_leather_unlined", ["assembly.footwear_leather_unlined"],
                new FootwearFitProfile(ToeBoxVolumeClass.Standard, 0.0, FootwearShaftHeightClass.Open, FootwearVentilationClass.Open,
                    SoleQty("footwear.sandals_dress_open", 12, 8, 18, "Slim dress sandal sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.sandals_dress_open", 0, 0, 0, "Open-toe dress sandal")),
                GarmentBulkClass.Minimal, DressCode.SmartCasual | DressCode.BusinessCasual | DressCode.Business,
                0.018, 0.010, 0.032, null, 0, 0, 1.01, 1.00, 1.03, 0.34, 0.24, 0.48, "Tailored open-toe leather dress sandals"),

            Shoe("footwear.ballet_flats", "Leather Ballet Flats / Slip-Ons",
                new CoverageMaskBuilder(anatomy).AddBilateral("foot.{side}.sole", 1.0).AddBilateral("foot.{side}.toes", 1.0).AddBilateral("foot.{side}.instep", 0.35).Build(),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["leather", "canvas"]), (GarmentModifierKind.SoleThickness, soleStd)),
                "assembly.footwear_leather_unlined", ["assembly.footwear_leather_unlined", "assembly.footwear_canvas_casual"],
                new FootwearFitProfile(ToeBoxVolumeClass.Snug, 1.2, FootwearShaftHeightClass.BelowAnkle, FootwearVentilationClass.Open,
                    SoleQty("footwear.ballet_flats", 8, 5, 14, "Thin dress flat sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.ballet_flats", 5, 0, 12, "Low vamp")),
                GarmentBulkClass.Minimal, DressCode.Business | DressCode.Formal | DressCode.SmartCasual,
                0.025, 0.015, 0.042, null, 0, 0, 1.02, 1.00, 1.04, 0.36, 0.25, 0.50, "Snug low-profile leather flats"),

            Shoe("footwear.canvas_sneakers", "Low-Top Canvas Sneakers", footOnly,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["none"]), (GarmentModifierKind.SoleThickness, soleAll)),
                "assembly.footwear_canvas_casual", ["assembly.footwear_canvas_casual"],
                new FootwearFitProfile(ToeBoxVolumeClass.Standard, 2.5, FootwearShaftHeightClass.BelowAnkle, FootwearVentilationClass.Closed,
                    SoleQty("footwear.canvas_sneakers", 18, 12, 26, "Vulcanized rubber sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.canvas_sneakers", 12, 5, 20, "Rubber foxing")),
                GarmentBulkClass.Light, DressCode.Casual,
                0.040, 0.026, 0.060, null, 0, 0, 1.03, 1.01, 1.06, 0.65, 0.48, 0.86, "Everyday low-top canvas sneakers"),

            Shoe("footwear.running_mesh", "Breathable Mesh Running Shoes", footOnly,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["none"]), (GarmentModifierKind.SoleThickness, soleAll)),
                "assembly.footwear_mesh_runner", ["assembly.footwear_mesh_runner"],
                new FootwearFitProfile(ToeBoxVolumeClass.Standard, 3.0, FootwearShaftHeightClass.BelowAnkle, FootwearVentilationClass.Mesh,
                    SoleQty("footwear.running_mesh", 26, 18, 36, "Cushioned EVA running sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.running_mesh", 10, 0, 18, "Permeable mesh upper")),
                GarmentBulkClass.Medium, DressCode.Athletic | DressCode.Casual,
                0.045, 0.030, 0.068, null, 0, 0, 1.04, 1.02, 1.07, 0.56, 0.40, 0.76, "High-ventilation cushioned mesh runners"),

            Shoe("footwear.leather_sneakers", "Leather Low-Top Sneakers", footOnly,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["dwr", "water_resistant"]), (GarmentModifierKind.SoleThickness, soleAll)),
                "assembly.footwear_leather_unlined", ["assembly.footwear_leather_unlined"],
                new FootwearFitProfile(ToeBoxVolumeClass.Standard, 2.8, FootwearShaftHeightClass.BelowAnkle, FootwearVentilationClass.Closed,
                    SoleQty("footwear.leather_sneakers", 22, 15, 30, "Rubber cupsole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.leather_sneakers", 20, 10, 35, "Stitched leather upper")),
                GarmentBulkClass.Medium, DressCode.Casual | DressCode.SmartCasual,
                0.055, 0.038, 0.080, null, 0, 0, 1.04, 1.02, 1.07, 0.78, 0.58, 1.02, "Closed leather low-top sneakers"),

            Shoe("footwear.loafers", "Leather Loafers / Moccasins",
                new CoverageMaskBuilder(anatomy).AddBilateral("foot.{side}.sole", 1.0).AddBilateral("foot.{side}.toes", 1.0).AddBilateral("foot.{side}.instep", 0.75).Build(),
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["leather"]), (GarmentModifierKind.SoleThickness, soleStd)),
                "assembly.footwear_leather_unlined", ["assembly.footwear_leather_unlined"],
                new FootwearFitProfile(ToeBoxVolumeClass.Snug, 1.8, FootwearShaftHeightClass.BelowAnkle, FootwearVentilationClass.Closed,
                    SoleQty("footwear.loafers", 14, 10, 22, "Dress loafer sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.loafers", 12, 5, 22, "Unsealed loafer")),
                GarmentBulkClass.Light, DressCode.SmartCasual | DressCode.Business,
                0.042, 0.028, 0.062, null, 0, 0, 1.03, 1.01, 1.06, 0.68, 0.50, 0.90, "Slip-on leather loafers"),

            Shoe("footwear.dress_oxfords", "Leather Dress Oxfords / Derbies", footOnly,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.FabricClass, ["leather"]), (GarmentModifierKind.SoleThickness, soleStd)),
                "assembly.footwear_leather_unlined", ["assembly.footwear_leather_unlined"],
                new FootwearFitProfile(ToeBoxVolumeClass.Snug, 1.8, FootwearShaftHeightClass.BelowAnkle, FootwearVentilationClass.Closed,
                    SoleQty("footwear.dress_oxfords", 16, 11, 24, "Formal leather/rubber dress sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.dress_oxfords", 15, 8, 25, "Welt dress shoe")),
                GarmentBulkClass.Light, DressCode.Formal | DressCode.Business,
                0.050, 0.034, 0.074, null, 0, 0, 1.03, 1.01, 1.06, 0.84, 0.62, 1.12, "Snug formal leather dress oxfords"),

            Shoe("footwear.trail_runners_wp", "Waterproof Trail Running Shoes", footOnly,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["waterproof_breathable"]), (GarmentModifierKind.SoleThickness, soleStd)),
                "assembly.footwear_waterproof_hiker", ["assembly.footwear_waterproof_hiker"],
                new FootwearFitProfile(ToeBoxVolumeClass.Standard, 3.5, FootwearShaftHeightClass.BelowAnkle, FootwearVentilationClass.Closed,
                    SoleQty("footwear.trail_runners_wp", 28, 20, 38, "Lugged trail sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.trail_runners_wp", 55, 40, 75, "Membrane bootie to collar")),
                GarmentBulkClass.Medium, DressCode.Outdoor | DressCode.Athletic,
                0.068, 0.046, 0.098, null, 0, 0, 1.05, 1.02, 1.09, 0.68, 0.50, 0.90, "Waterproof low-cut trail running shoes"),

            Shoe("footwear.chelsea_boots", "Ankle Leather Chelsea Boots", footAnkle,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["dwr", "water_resistant"]), (GarmentModifierKind.SoleThickness, soleAll)),
                "assembly.footwear_leather_unlined", ["assembly.footwear_leather_unlined", "assembly.footwear_waterproof_hiker"],
                new FootwearFitProfile(ToeBoxVolumeClass.Standard, 3.0, FootwearShaftHeightClass.Ankle, FootwearVentilationClass.Closed,
                    SoleQty("footwear.chelsea_boots", 22, 15, 32, "Commuter boot sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.chelsea_boots", 45, 25, 80, "Elastic gore limits full submersion")),
                GarmentBulkClass.Medium, DressCode.SmartCasual | DressCode.BusinessCasual | DressCode.Casual,
                0.085, 0.058, 0.122, null, 0, 0, 1.06, 1.03, 1.10, 1.05, 0.78, 1.38, "Ankle-height leather Chelsea boots"),

            Shoe("footwear.hiking_boots_wp", "Mid-Cut Waterproof Hiking Boots", footMidCalf,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["waterproof_breathable"]), (GarmentModifierKind.SoleThickness, soleStd)),
                "assembly.footwear_waterproof_hiker", ["assembly.footwear_waterproof_hiker"],
                new FootwearFitProfile(ToeBoxVolumeClass.Roomy, 5.2, FootwearShaftHeightClass.MidCalf, FootwearVentilationClass.Closed,
                    SoleQty("footwear.hiking_boots_wp", 32, 24, 44, "Rigid Vibram-class lug sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.hiking_boots_wp", 120, 90, 160, "Gusseted tongue waterproof height")),
                GarmentBulkClass.Bulky, DressCode.Outdoor,
                0.115, 0.080, 0.162, null, 0, 0, 1.08, 1.04, 1.13, 1.28, 0.95, 1.68, "Roomy mid-cut waterproof hiking boots"),

            Shoe("footwear.knee_leather_boots", "Knee-High Leather Boots", footKneeHigh,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["dwr", "water_resistant"]), (GarmentModifierKind.SoleThickness, soleAll)),
                "assembly.footwear_leather_unlined", ["assembly.footwear_leather_unlined", "assembly.footwear_winter_insulated"],
                new FootwearFitProfile(ToeBoxVolumeClass.Standard, 2.8, FootwearShaftHeightClass.KneeHigh, FootwearVentilationClass.Closed,
                    SoleQty("footwear.knee_leather_boots", 22, 14, 32, "Boot sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.knee_leather_boots", 60, 30, 120, "Side-zipper limits submersion")),
                GarmentBulkClass.Bulky, DressCode.SmartCasual | DressCode.BusinessCasual | DressCode.Casual,
                0.145, 0.100, 0.205, null, 0, 0, 1.10, 1.05, 1.17, 1.35, 0.98, 1.80, "Tall-shaft leather boots"),

            Shoe("footwear.rain_boots_rubber", "Waterproof Rubber Rain Boots (Wellingtons)", footKneeHigh,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.WaterResistance, ["waterproof_impermeable"]), (GarmentModifierKind.SoleThickness, soleStd)),
                "assembly.footwear_rubber_rainboot", ["assembly.footwear_rubber_rainboot"],
                new FootwearFitProfile(ToeBoxVolumeClass.Roomy, 5.0, FootwearShaftHeightClass.KneeHigh, FootwearVentilationClass.Sealed,
                    SoleQty("footwear.rain_boots_rubber", 24, 16, 34, "Vulcanized rubber boot sole"), "assembly.sole_rubber_standard", WaterproofQty("footwear.rain_boots_rubber", 320, 250, 380, "Fully sealed rubber shaft")),
                GarmentBulkClass.Bulky, DressCode.Outdoor | DressCode.Casual,
                0.110, 0.075, 0.158, null, 0, 0, 1.10, 1.05, 1.17, 1.55, 1.15, 2.05, "Impermeable tall rubber rain boots"),

            Shoe("footwear.winter_boots_mid", "Insulated Waterproof Winter Boots", footMidCalf,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["mid", "heavy"]), (GarmentModifierKind.WaterResistance, ["waterproof_breathable"]), (GarmentModifierKind.SoleThickness, soleAll)),
                "assembly.footwear_winter_insulated", ["assembly.footwear_winter_insulated"],
                new FootwearFitProfile(ToeBoxVolumeClass.Roomy, 5.5, FootwearShaftHeightClass.MidCalf, FootwearVentilationClass.Sealed,
                    SoleQty("footwear.winter_boots_mid", 36, 26, 48, "Insulated winter outsole"), "assembly.sole_eva_winter", WaterproofQty("footwear.winter_boots_mid", 160, 120, 210, "Sealed lower shell")),
                GarmentBulkClass.VeryBulky, DressCode.Outdoor | DressCode.Casual,
                0.175, 0.122, 0.245, null, 0, 0, 1.11, 1.06, 1.18, 1.48, 1.10, 1.95, "Insulated waterproof subzero snow boots"),

            Shoe("footwear.pac_boots_extreme", "Extreme-Cold Insulated Pac Boots", footKneeHigh,
                CatalogBuilderHelpers.Mods((GarmentModifierKind.InsulationWeight, ["heavy"]), (GarmentModifierKind.WaterResistance, ["waterproof_impermeable"]), (GarmentModifierKind.SoleThickness, soleStd)),
                "assembly.footwear_winter_insulated", ["assembly.footwear_winter_insulated"],
                new FootwearFitProfile(ToeBoxVolumeClass.Oversized, 7.0, FootwearShaftHeightClass.KneeHigh, FootwearVentilationClass.Sealed,
                    SoleQty("footwear.pac_boots_extreme", 45, 34, 60, "Thick thermal barrier winter sole"), "assembly.sole_eva_winter", WaterproofQty("footwear.pac_boots_extreme", 220, 170, 280, "Molded waterproof lower")),
                GarmentBulkClass.VeryBulky, DressCode.Outdoor,
                0.240, 0.168, 0.335, null, 0, 0, 1.14, 1.08, 1.22, 1.95, 1.45, 2.55, "Deep-winter expedition pac boots")
        ];
    }
}

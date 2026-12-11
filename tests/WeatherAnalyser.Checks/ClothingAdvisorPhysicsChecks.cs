using System.IO;
using System.Text.Json;
using WeatherAnalyser.Core.ClothingAdvisor;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;

internal static partial class Program
{
    private static void ClothingAdvisorPhysicsChecks()
    {
        var catalog = DefaultModularCatalog.V1;
        var anatomy = catalog.Anatomy;

        static GarmentInstance Make(ModularGarmentCatalog cat, string instId, string archId, BodySide? side = null,
            IReadOnlyDictionary<GarmentModifierKind, string>? mods = null, LayerSlot? slot = null, int rank = 0)
        {
            var entry = cat.GetEntry(archId);
            var res = VariantGeometryResolver.TryResolve(cat, archId, mods, side);
            if (!res.IsValid || res.Variant is null)
                throw new InvalidOperationException($"Failed to resolve '{archId}': {string.Join(", ", res.Failures)}");
            return new GarmentInstance(instId, res.Variant, slot ?? entry.Archetype.DefaultSlot, rank);
        }

        // ------------------------------------------------------------------
        // #105 CA-04.01: SI units, surface air layer, applicability gate, Lewis fallback
        // ------------------------------------------------------------------
        var stillEnv = new ClothingPhysicsEnvironment(20.0, 20.0, 50.0, 0.10);
        static Dictionary<GarmentModifierKind, string> Modifier(GarmentModifierKind kind, string option) => new() { [kind] = option };
        var cotton = Make(catalog, "cotton-tee", "top.tshirt_crew", mods: Modifier(GarmentModifierKind.FabricClass, "cotton"));
        var merino = Make(catalog, "merino-tee", "top.tshirt_crew", mods: Modifier(GarmentModifierKind.FabricClass, "merino"));
        var cottonLayer = LocalThermalResistanceModel.EvaluateGarmentLayer(catalog, cotton, 1.0);
        var merinoLayer = LocalThermalResistanceModel.EvaluateGarmentLayer(catalog, merino, 1.0);
        True(cottonLayer.AssemblyId != merinoLayer.AssemblyId
             && cottonLayer.DryResistanceM2KPerW != merinoLayer.DryResistanceM2KPerW
             && cottonLayer.EvaporativeResistanceM2PaPerW != merinoLayer.EvaporativeResistanceM2PaPerW,
            "Resolved textile variant changes the dry and evaporative physics inputs");

        var collision = ClothingPhysicsEngine.Evaluate(catalog, [cotton, merino], null, stillEnv);
        True(collision.Applicability == PhysicsApplicabilityStatus.Unsupported && collision.Subzones.Count == 0,
            "Definite same-slot collision prevents physics evaluation");
        foreach (var invalid in new[]
        {
            ClothingPhysicsEngine.Evaluate(catalog, [cotton], null, stillEnv,
                new Dictionary<string, double> { [cotton.InstanceId] = double.NaN }),
            ClothingPhysicsEngine.Evaluate(catalog, [cotton], null, stillEnv, rainExposureHours: double.PositiveInfinity),
            ClothingPhysicsEngine.Evaluate(catalog, [cotton],
                new OutfitState(new Dictionary<string, GarmentState> { [cotton.InstanceId] = new(cotton.InstanceId, WearStatus.Worn, Hood: HoodState.Up) }), stillEnv)
        })
            True(invalid.Applicability == PhysicsApplicabilityStatus.Unsupported && invalid.Segments.Count == 0
                 && invalid.SurfaceAirLayer is null,
                "Invalid moisture, rain duration or garment capability produces no thermal segments");

        const string upperArm = "arm.right.upper";
        var fullTee = Make(catalog, "full-tee", "top.tshirt_crew", mods: Modifier(GarmentModifierKind.SleeveLength, "long"));
        var fullOuter = new GarmentInstance("full-outer", fullTee.Variant, LayerSlot.Outer);
        var partialOuter = new GarmentInstance("partial-outer", cotton.Variant, LayerSlot.Outer);
        var baseOnly = ClothingPhysicsEngine.Evaluate(catalog, [fullTee], null, stillEnv).Subzones[upperArm];
        var bothFull = ClothingPhysicsEngine.Evaluate(catalog, [fullTee, fullOuter], null, stillEnv).Subzones[upperArm];
        var partlyLayered = ClothingPhysicsEngine.Evaluate(catalog, [fullTee, partialOuter], null, stillEnv).Subzones[upperArm];
        var fraction = cotton.Variant.EffectiveCoverage.GetSubzoneCoverage(upperArm);
        var expectedDry = SeriesParallelHeatPaths.ParallelTwoPath(fraction, bothFull.TotalDryResistanceM2KPerW.Nominal, baseOnly.TotalDryResistanceM2KPerW.Nominal);
        var expectedEvap = SeriesParallelHeatPaths.ParallelTwoPath(fraction, bothFull.TotalEvaporativeResistanceM2PaPerW.Nominal,
            baseOnly.TotalEvaporativeResistanceM2PaPerW.Nominal);
        True(Math.Abs(partlyLayered.TotalDryResistanceM2KPerW.Nominal - expectedDry) < 1e-12
             && Math.Abs(partlyLayered.TotalEvaporativeResistanceM2PaPerW.Nominal - expectedEvap) < 1e-12,
            "A full base and partial outer layer conduct through separate base-only and stacked paths");
        var uncertain = ClothingPhysicsEngine.Evaluate(catalog, [cotton, partialOuter], null, stillEnv);
        True(uncertain.Warnings.Any(warning => warning.Contains(upperArm, StringComparison.Ordinal)
                                             && warning.Contains("unknown layer overlap", StringComparison.Ordinal)),
            "Two partial layers disclose assumed placement instead of claiming exact geometry");
        var bareArm = ClothingPhysicsEngine.Evaluate(catalog, [], null, stillEnv).Subzones[upperArm];
        var nestedDry = SeriesParallelHeatPaths.ParallelTwoPath(fraction, bothFull.TotalDryResistanceM2KPerW.Nominal,
            bareArm.TotalDryResistanceM2KPerW.Nominal);
        var minimumOverlap = 2.0 * fraction - 1.0;
        var minimumOverlapDry = SeriesParallelHeatPaths.ParallelTwoPath(minimumOverlap, bothFull.TotalDryResistanceM2KPerW.Nominal,
            baseOnly.TotalDryResistanceM2KPerW.Nominal);
        var uncertainDry = uncertain.Subzones[upperArm].TotalDryResistanceM2KPerW;
        True(uncertainDry.Min <= Math.Min(nestedDry, minimumOverlapDry)
             && uncertainDry.Max >= Math.Max(nestedDry, minimumOverlapDry),
            "Unspecified-placement resistance bounds include nested and minimum-overlap configurations");

        var equilibriumEnv = new ClothingPhysicsEnvironment(33, 33, 50, 0.10,
            GroundContact: new GroundContactCondition(33), ReferenceSkinTemperatureC: 33);
        var equilibrium = ClothingPhysicsEngine.Evaluate(catalog, [], null, equilibriumEnv).Segments[PhysiologicalSegmentId.RFoot];
        Equal(0.0, equilibrium.GroundConductionFluxWPerM2, "Equal skin and ground temperatures give zero ground heat flux");
        True(Math.Abs(equilibrium.AirDryConductanceWPerM2K + equilibrium.GroundDryConductanceWPerM2K
                      - 1.0 / equilibrium.TotalDryResistanceM2KPerW.Nominal) < 1e-12,
            "Separate heat sinks sum to the equivalent conductance when their boundary temperatures match");
        var airStill = LocalThermalResistanceModel.ComputeSurfaceAirLayer(stillEnv);
        True(airStill.DryResistanceM2KPerW is > 0.09 and < 0.14, "Still-air surface resistance I_a is ~0.10-0.13 m2*K/W");
        True(airStill.EvaporativeResistanceM2PaPerW is > 14.0 and < 22.0, "Still-air R_e,a is ~15-20 m2*Pa/W");

        var windyEnv = new ClothingPhysicsEnvironment(20.0, 20.0, 50.0, 8.0);
        var airWindy = LocalThermalResistanceModel.ComputeSurfaceAirLayer(windyEnv);
        True(airWindy.DryResistanceM2KPerW < airStill.DryResistanceM2KPerW, "Higher wind reduces surface air layer I_a");
        True(airWindy.EvaporativeResistanceM2PaPerW < airStill.EvaporativeResistanceM2PaPerW, "Higher wind reduces surface R_e,a");

        // Unsupported environment rejection (out of sci-spec-v1 outer bounds)
        var unsupportedEnv = new ClothingPhysicsEnvironment(-60.0, -60.0, 50.0, 1.0);
        var unsupportedEval = ClothingPhysicsEngine.Evaluate(catalog, Array.Empty<GarmentInstance>(), null, unsupportedEnv);
        Equal(PhysicsApplicabilityStatus.Unsupported, unsupportedEval.Applicability, "Air temp -60 degC rejected as Unsupported");
        True(unsupportedEval.UnsupportedReasons.Count > 0, "Unsupported evaluation reports reasons");

        // The outsole's missing evaporative resistance is handled only on the sole path.
        var rubberBoot = Make(catalog, "boot-rain", "footwear.rain_boots_rubber");
        var rubberLayer = LocalThermalResistanceModel.EvaluateGarmentLayer(catalog, rubberBoot, 1.0);
        var bootSole = ClothingPhysicsEngine.Evaluate(catalog, [rubberBoot], null, stillEnv).Subzones["foot.right.sole"];
        True(!rubberLayer.IsEvaporativeFallback && bootSole.HasEvaporativeFallback && bootSole.WorstProvenanceTier == ProvenanceTier.D,
            "Missing outsole RET uses a disclosed Tier D sole estimate and does not replace upper resistance");

        // ------------------------------------------------------------------
        // #106 CA-04.02: Series/parallel heat paths & exact heat-flux conservation
        // ------------------------------------------------------------------
        // Verify exact parallel conductance conservation across subzones -> segment
        var halfGloveOutfit = new[] { Make(catalog, "g-right", "acc.gloves_ski_insulated", BodySide.Right) };
        var halfGloveEval = ClothingPhysicsEngine.Evaluate(catalog, halfGloveOutfit, null, stillEnv);
        Equal(PhysicsApplicabilityStatus.ResearchOnly, halfGloveEval.Applicability, "Valid env is ResearchOnly");

        // Exact flux conservation: Q_seg == sum(Q_subzone) for uniform delta-T = 15 K
        const double deltaT = 15.0;
        foreach (var seg in anatomy.Segments)
        {
            var segProps = halfGloveEval.Segments[seg.Id];
            var qSeg = seg.ReferenceBsaM2 * deltaT / segProps.TotalDryResistanceM2KPerW.Nominal;
            var qSubSum = anatomy.GetSubzonesForSegment(seg.Id)
                .Sum(sz => sz.ReferenceBsaM2 * deltaT / halfGloveEval.Subzones[sz.Id].TotalDryResistanceM2KPerW.Nominal);
            True(Math.Abs(qSeg - qSubSum) < 1e-10, $"Segment {seg.Id} conserves parallel dry heat flux exactly");
        }

        // Strict bilateral asymmetry: right hand insulated, left hand nude
        True(halfGloveEval.Segments[PhysiologicalSegmentId.RHand].IntrinsicDryResistanceM2KPerW.Nominal > 0.15,
            "Single right ski glove insulates RHand");
        True(halfGloveEval.Segments[PhysiologicalSegmentId.LHand].IntrinsicDryResistanceM2KPerW.Nominal < 1e-9,
            "Single right ski glove leaves LHand nude (zero cross-segment clo transfer)");

        // Parallel vs naive series check: 50% bare / 50% heavily insulated (0.5 m2*K/W)
        var rParallel = SeriesParallelHeatPaths.ParallelTwoPath(0.5, 0.50, 0.10);
        var rNaiveSeriesAvg = 0.5 * 0.50 + 0.5 * 0.10;
        True(Math.Abs(rParallel - (1.0 / (0.5 / 0.50 + 0.5 / 0.10))) < 1e-12, "ParallelTwoPath matches exact harmonic formula");
        True(rParallel < rNaiveSeriesAvg * 0.6, "Parallel conductance is dominated by bare-skin heat leak, not series average");

        // ------------------------------------------------------------------
        // #107 CA-04.03: Fit air gap & bounded compression
        // ------------------------------------------------------------------
        var gapComp = FitAndCompressionModel.ComputeAirGapResistance(FitAndCompressionModel.GetNominalAirGapMeters(FitEaseClass.Compression), airStill.RadiativeCoefficientWPerM2K);
        var gapClose = FitAndCompressionModel.ComputeAirGapResistance(FitAndCompressionModel.GetNominalAirGapMeters(FitEaseClass.Close), airStill.RadiativeCoefficientWPerM2K);
        var gapRegular = FitAndCompressionModel.ComputeAirGapResistance(FitAndCompressionModel.GetNominalAirGapMeters(FitEaseClass.Regular), airStill.RadiativeCoefficientWPerM2K);
        var gapRelaxed = FitAndCompressionModel.ComputeAirGapResistance(FitAndCompressionModel.GetNominalAirGapMeters(FitEaseClass.Relaxed), airStill.RadiativeCoefficientWPerM2K);
        True(gapComp.DryGapM2KPerW.Nominal == 0.0 && gapClose.DryGapM2KPerW.Nominal < gapRegular.DryGapM2KPerW.Nominal &&
             gapRegular.DryGapM2KPerW.Nominal < gapRelaxed.DryGapM2KPerW.Nominal,
            "Air-gap dry insulation increases monotonically from Compression -> Close -> Regular -> Relaxed");

        var bulkyDownEntry = catalog.GetEntry("mid.packable_down_midlayer");
        var compTight = FitAndCompressionModel.ComputeCompressionRetention(bulkyDownEntry.Construction, FitEaseClass.Relaxed, FitEaseClass.Close);
        var compLoose = FitAndCompressionModel.ComputeCompressionRetention(bulkyDownEntry.Construction, FitEaseClass.Close, FitEaseClass.Oversized);
        True(compTight < compLoose && compTight >= FitAndCompressionModel.MinCompressionRetentionFloor,
            "Tight outer layer compresses compressible inner layer while staying above physical floor");

        // ------------------------------------------------------------------
        // #108 CA-04.04: Wind, air permeability, shell shielding, open closures, rolled sleeves
        // ------------------------------------------------------------------
        var fleeceOnly = new[] { Make(catalog, "mid-fleece", "mid.fleece_fullzip_200") };
        var fleeceStill = ClothingPhysicsEngine.Evaluate(catalog, fleeceOnly, null, stillEnv);
        var fleeceWindy = ClothingPhysicsEngine.Evaluate(catalog, fleeceOnly, null, windyEnv);
        True(fleeceWindy.Segments[PhysiologicalSegmentId.Chest].TotalDryResistanceM2KPerW.Nominal <
             fleeceStill.Segments[PhysiologicalSegmentId.Chest].TotalDryResistanceM2KPerW.Nominal * 0.70,
            "Permeable 200-wt fleece loses substantial chest insulation in 8 m/s wind");

        var fleecePlusShell = new[]
        {
            Make(catalog, "mid-fleece", "mid.fleece_fullzip_200"),
            Make(catalog, "shell-3l", "outer.rain_shell_3l")
        };
        var shieldedWindy = ClothingPhysicsEngine.Evaluate(catalog, fleecePlusShell, null, windyEnv);
        True(shieldedWindy.AppliedInteractions.Contains("interaction.outer_shell_shielding"),
            "3L hardshell over fleece activates outer_shell_shielding interaction");
        True(shieldedWindy.Segments[PhysiologicalSegmentId.Chest].TotalDryResistanceM2KPerW.Nominal >
             fleeceWindy.Segments[PhysiologicalSegmentId.Chest].TotalDryResistanceM2KPerW.Nominal * 1.4,
            "Windproof hardshell preserves substantially higher chest insulation in 8 m/s wind than fleece alone");

        // Open closure reduces chest insulation & evaporative resistance
        var closedState = new OutfitState(new Dictionary<string, GarmentState>
        {
            ["mid-fleece"] = new("mid-fleece", WearStatus.Worn, Closure: ClosureState.Closed),
            ["shell-3l"] = new("shell-3l", WearStatus.Worn, Closure: ClosureState.Closed, Vents: VentState.Closed)
        });
        var openState = new OutfitState(new Dictionary<string, GarmentState>
        {
            ["mid-fleece"] = new("mid-fleece", WearStatus.Worn, Closure: ClosureState.Open),
            ["shell-3l"] = new("shell-3l", WearStatus.Worn, Closure: ClosureState.Open, Vents: VentState.Open)
        });
        var evalClosed = ClothingPhysicsEngine.Evaluate(catalog, fleecePlusShell, closedState, stillEnv);
        var evalOpen = ClothingPhysicsEngine.Evaluate(catalog, fleecePlusShell, openState, stillEnv);
        True(evalOpen.Segments[PhysiologicalSegmentId.Chest].TotalDryResistanceM2KPerW.Nominal <
             evalClosed.Segments[PhysiologicalSegmentId.Chest].TotalDryResistanceM2KPerW.Nominal * 0.75,
            "Opening jacket closures and vents lowers chest dry resistance");
        True(evalOpen.Segments[PhysiologicalSegmentId.Chest].TotalEvaporativeResistanceM2PaPerW.Nominal <
             evalClosed.Segments[PhysiologicalSegmentId.Chest].TotalEvaporativeResistanceM2PaPerW.Nominal * 0.75,
            "Opening jacket closures and vents lowers chest evaporative resistance");

        // Rolled sleeves uncover wrists and lower forearm insulation
        var shirtInst = Make(catalog, "shirt-1", "top.dress_shirt_buttondown");
        var rolledState = new OutfitState(new Dictionary<string, GarmentState>
        {
            ["shirt-1"] = new("shirt-1", WearStatus.Worn, Closure: ClosureState.Closed, Sleeves: SleeveState.Rolled)
        });
        var evalFullSleeves = ClothingPhysicsEngine.Evaluate(catalog, [shirtInst], null, stillEnv);
        var evalRolled = ClothingPhysicsEngine.Evaluate(catalog, [shirtInst], rolledState, stillEnv);
        True(evalRolled.AppliedInteractions.Contains("interaction.rolled_sleeves"), "Rolled sleeves interaction recorded");
        True(evalRolled.Segments[PhysiologicalSegmentId.LArm].TotalDryResistanceM2KPerW.Nominal <
             evalFullSleeves.Segments[PhysiologicalSegmentId.LArm].TotalDryResistanceM2KPerW.Nominal,
            "Rolling sleeves lowers forearm/wrist insulation");

        // ------------------------------------------------------------------
        // #109 CA-04.05: Wetting, fiber-aware degradation, drying & E_max ceiling
        // ------------------------------------------------------------------
        var downWetRet = MoistureAndEvaporationModel.ComputeWetDryInsulationRetention(catalog.Materials, "assembly.down_heavy_parka", 0.85);
        var synthWetRet = MoistureAndEvaporationModel.ComputeWetDryInsulationRetention(catalog.Materials, "assembly.synth_insulated_mid", 0.85);
        True(downWetRet.Nominal < synthWetRet.Nominal - 0.15,
            "Wet down degrades substantially more than wet synthetic loft at 85% saturation");

        var zeroGrad = MoistureAndEvaporationModel.ComputeEvaporativeLimits(33.0, 33.0, 100.0, 20.0);
        Equal(0.0, zeroGrad.MaxEvaporativeCoolingWPerM2, "Zero vapour pressure gradient yields E_max == 0");
        Equal(0.0, zeroGrad.PotentialDryingRateKgPerM2S, "Zero vapour pressure gradient yields zero drying");
        True(zeroGrad.IsCondensationOrBlockedEvapWarning, "Zero gradient triggers blocked evaporation warning");

        // ------------------------------------------------------------------
        // #110 CA-04.06: Footwear upper/sole/ground-contact & water ingress
        // ------------------------------------------------------------------
        var coldSnowStanding = new ClothingPhysicsEnvironment(
            -10.0, -10.0, 60.0, 1.5, WalkingSpeedMs: 0.0,
            GroundContact: new GroundContactCondition(-10.0, GroundSurfaceType.PackedSnow, FootActivityMode.Standing));
        var coldSnowWalking = coldSnowStanding with
        {
            WalkingSpeedMs = 1.2,
            GroundContact = new GroundContactCondition(-10.0, GroundSurfaceType.PackedSnow, FootActivityMode.Walking)
        };

        var flatsOutfit = new[] { Make(catalog, "s-dress", "socks.dress_thin"), Make(catalog, "f-flat", "footwear.ballet_flats") };
        var winterBootOutfit = new[]
        {
            Make(catalog, "s-liner", "socks.liner_thin"),
            Make(catalog, "s-heavy", "socks.merino_hiking_heavy"),
            Make(catalog, "f-winter", "footwear.winter_boots_mid")
        };

        var flatsSnow = ClothingPhysicsEngine.Evaluate(catalog, flatsOutfit, null, coldSnowStanding);
        var bootsSnowStand = ClothingPhysicsEngine.Evaluate(catalog, winterBootOutfit, null, coldSnowStanding);
        var bootsSnowWalk = ClothingPhysicsEngine.Evaluate(catalog, winterBootOutfit, null, coldSnowWalking);

        True(flatsSnow.Segments[PhysiologicalSegmentId.LFoot].GroundConductionFluxWPerM2 >
             bootsSnowStand.Segments[PhysiologicalSegmentId.LFoot].GroundConductionFluxWPerM2 * 2.0,
            "Thin ballet flats lose >2x more heat to -10 degC snow than insulated winter boots");
        True(bootsSnowStand.Segments[PhysiologicalSegmentId.LFoot].GroundConductionFluxWPerM2 >
             bootsSnowWalk.Segments[PhysiologicalSegmentId.LFoot].GroundConductionFluxWPerM2,
            "Standing on cold snow yields higher ground-conduction heat loss than walking");

        var puddleEnv = new ClothingPhysicsEnvironment(
            5.0, 5.0, 90.0, 1.0,
            GroundContact: new GroundContactCondition(4.0, GroundSurfaceType.WetPavement, FootActivityMode.Walking, StandingWaterDepthM: 0.04));
        var puddleFlats = ClothingPhysicsEngine.Evaluate(catalog, flatsOutfit, null, puddleEnv);
        True(puddleFlats.Warnings.Any(w => w.Contains("Standing water", StringComparison.Ordinal)),
            "Standing water above footwear waterproof height emits water ingress warning");

        // Configurable categorical SoleThickness presets scale cold-ground conduction monotonically
        var sneakerThin = Make(catalog, "snk-thin", "footwear.canvas_sneakers",
            mods: new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.SoleThickness] = "thin" });
        var sneakerStd = Make(catalog, "snk-std", "footwear.canvas_sneakers",
            mods: new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.SoleThickness] = "standard" });
        var sneakerPlatform = Make(catalog, "snk-plat", "footwear.canvas_sneakers",
            mods: new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.SoleThickness] = "platform" });
        var fluxThin = ClothingPhysicsEngine.Evaluate(catalog, [sneakerThin], null, coldSnowStanding).Segments[PhysiologicalSegmentId.LFoot].GroundConductionFluxWPerM2;
        var fluxStd = ClothingPhysicsEngine.Evaluate(catalog, [sneakerStd], null, coldSnowStanding).Segments[PhysiologicalSegmentId.LFoot].GroundConductionFluxWPerM2;
        var fluxPlatform = ClothingPhysicsEngine.Evaluate(catalog, [sneakerPlatform], null, coldSnowStanding).Segments[PhysiologicalSegmentId.LFoot].GroundConductionFluxWPerM2;
        True(fluxThin > fluxStd && fluxStd > fluxPlatform,
            "Categorical SoleThickness presets (thin -> standard -> platform) monotonically reduce cold-ground heat loss");

        // Open vs closed-toe sandals with configurable exposure degree
        var sandalOpen = Make(catalog, "snd-open", "footwear.sandals_strapped",
            mods: new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.FootwearExposure] = "minimal" });
        var sandalClosed = Make(catalog, "snd-closed", "footwear.sandals_closed_toe",
            mods: new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.FootwearExposure] = "closed_toe_vented" });
        var evalSandalOpen = ClothingPhysicsEngine.Evaluate(catalog, [sandalOpen], null, windyEnv);
        var evalSandalClosed = ClothingPhysicsEngine.Evaluate(catalog, [sandalClosed], null, windyEnv);
        True(evalSandalClosed.Segments[PhysiologicalSegmentId.LFoot].TotalDryResistanceM2KPerW.Nominal >
             evalSandalOpen.Segments[PhysiologicalSegmentId.LFoot].TotalDryResistanceM2KPerW.Nominal,
            "Closed-toe vented sandals retain more foot insulation in wind than minimal open sandals");

        // ------------------------------------------------------------------
        // #111 CA-04.07: Hood-up, wrist cuff, ankle boot, and neck/collar interactions
        // ------------------------------------------------------------------
        var winterOutfit = new[]
        {
            Make(catalog, "base-top", "base.thermal_top_mid"),
            Make(catalog, "parka", "outer.winter_parka_mid", rank: 1),
            Make(catalog, "pants", "trousers.fleece_lined_winter", slot: LayerSlot.MidOuter),
            Make(catalog, "boots", "footwear.winter_boots_mid"),
            Make(catalog, "gloves", "acc.gloves_ski_insulated"),
            Make(catalog, "scarf", "acc.scarf_wool_mid")
        };
        var hoodUpState = new OutfitState(new Dictionary<string, GarmentState>
        {
            ["parka"] = new("parka", WearStatus.Worn, Closure: ClosureState.Closed, Hood: HoodState.Up, Collar: CollarState.Up)
        });
        var evalHoodDown = ClothingPhysicsEngine.Evaluate(catalog, winterOutfit, null, windyEnv);
        var evalHoodUp = ClothingPhysicsEngine.Evaluate(catalog, winterOutfit, hoodUpState, windyEnv);

        True(evalHoodUp.AppliedInteractions.Contains("interaction.hood_up_shielding"),
            $"Hood up interaction recorded. Unsupported reasons: {string.Join("; ", evalHoodUp.UnsupportedReasons)}");
        True(evalHoodUp.AppliedInteractions.Contains("interaction.wrist_cuff_seal"), "Wrist cuff seal interaction recorded");
        True(evalHoodUp.AppliedInteractions.Contains("interaction.ankle_boot_seal"), "Ankle boot seal interaction recorded");
        True(evalHoodUp.AppliedInteractions.Contains("interaction.neck_collar_seal"), "Neck/collar seal interaction recorded");
        True(evalHoodUp.Segments[PhysiologicalSegmentId.Head].TotalDryResistanceM2KPerW.Nominal >
             evalHoodDown.Segments[PhysiologicalSegmentId.Head].TotalDryResistanceM2KPerW.Nominal * 1.3,
            "Raising parka hood increases head dry thermal resistance");

        // ------------------------------------------------------------------
        // #112 CA-04.08: Reference ensemble fixture verification
        // ------------------------------------------------------------------
        var refPath = Path.Combine(FindRepoRoot(), "tests", "fixtures", "clothing-advisor", "physics-v1", "reference-ensembles.json");
        using var refDoc = JsonDocument.Parse(File.ReadAllText(refPath));
        Equal(OutfitPhysicsEvaluation.PhysicsVersion, refDoc.RootElement.GetProperty("physicsVersion").GetString(), "Reference fixture physics version");

        foreach (var c in refDoc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var caseId = c.GetProperty("id").GetString()!;
            var env = new ClothingPhysicsEnvironment(
                c.GetProperty("airTempC").GetDouble(),
                c.GetProperty("radiantTempC").GetDouble(),
                c.GetProperty("rhPct").GetDouble(),
                c.GetProperty("airSpeedMs").GetDouble(),
                c.GetProperty("walkingSpeedMs").GetDouble());

            var garments = new List<GarmentInstance>();
            int idx = 0;
            foreach (var archEl in c.GetProperty("archetypes").EnumerateArray())
            {
                var archId = archEl.GetString()!;
                LayerSlot? slot = null;
                var rank = 0;
                if (c.TryGetProperty("layerOverrides", out var overrides) && overrides.TryGetProperty(archId, out var item))
                {
                    if (item.TryGetProperty("slot", out var slotName))
                        slot = Enum.Parse<LayerSlot>(slotName.GetString()!);
                    if (item.TryGetProperty("rank", out var rankValue))
                        rank = rankValue.GetInt32();
                }
                garments.Add(Make(catalog, $"ref-{idx++}", archId, slot: slot, rank: rank));
            }

            var eval = ClothingPhysicsEngine.Evaluate(catalog, garments, null, env);
            Equal(PhysicsApplicabilityStatus.ResearchOnly, eval.Applicability,
                $"Reference case '{caseId}' is ResearchOnly. {string.Join("; ", eval.UnsupportedReasons)}");
            Equal(48, eval.Subzones.Count, $"Reference case '{caseId}' outputs all 48 subzones");
            Equal(17, eval.Segments.Count, $"Reference case '{caseId}' outputs all 17 JOS-3 segments");

            var icl = eval.EnsembleIntrinsicDryResistanceM2KPerW;
            True(icl.Min <= icl.Nominal + 1e-12 && icl.Nominal <= icl.Max + 1e-12,
                $"Reference case '{caseId}' maintains ordered sensitivity bounds");

            var expMin = c.GetProperty("expectedIntrinsicDryMinM2KPerW").GetDouble();
            var expMax = c.GetProperty("expectedIntrinsicDryMaxM2KPerW").GetDouble();
            True(icl.Nominal >= expMin && icl.Nominal <= expMax,
                $"Reference case '{caseId}' ensemble I_cl ({icl.Nominal:0.000} m2*K/W = {icl.Nominal / SiQuantity.CloToM2KPerW:0.00} clo) lies within [{expMin:0.000}, {expMax:0.000}] m2*K/W");
        }

        using var measurements = JsonDocument.Parse(File.ReadAllText(
            Path.Combine(Path.GetDirectoryName(refPath)!, "vesela-office-diagnostic.json")));
        var diagnostic = measurements.RootElement;
        Equal(OutfitPhysicsEvaluation.PhysicsVersion, diagnostic.GetProperty("physicsVersion").GetString(),
            "Published-measurement diagnostic pins its physics version");
        Equal("m2*K/W", diagnostic.GetProperty("unit").GetString(), "Published diagnostic preserves the source unit");
        var protocol = diagnostic.GetProperty("protocol");
        var operative = protocol.GetProperty("operativeTemperatureC").GetDouble();
        var diagnosticEnv = new ClothingPhysicsEnvironment(operative, operative,
            protocol.GetProperty("relativeHumidityPct").GetDouble(), protocol.GetProperty("airSpeedMs").GetDouble(),
            ReferenceSkinTemperatureC: protocol.GetProperty("skinTemperatureC").GetDouble());
        var errors = new List<double>();
        foreach (var sample in diagnostic.GetProperty("cases").EnumerateArray())
        {
            var outfit = new[]
            {
                Make(catalog, "diag-briefs", "underwear.briefs"),
                Make(catalog, "diag-tee", "top.tshirt_crew", mods: Modifier(GarmentModifierKind.FitEase, sample.GetProperty("teeFit").GetString()!)),
                Make(catalog, "diag-jeans", "trousers.jeans_mid"),
                Make(catalog, "diag-socks", "socks.ankle_athletic", slot: LayerSlot.SkinContact),
                Make(catalog, "diag-shoes", "footwear.canvas_sneakers")
            };
            var comparison = ClothingPhysicsEngine.Evaluate(catalog, outfit, null, diagnosticEnv);
            Equal(PhysicsApplicabilityStatus.ResearchOnly, comparison.Applicability, "Manikin comparison uses catalog analogues");
            foreach (var (region, name) in new[] { (PhysiologicalSegmentId.Chest, "chest"), (PhysiologicalSegmentId.Back, "back") })
            {
                var predicted = comparison.Segments[region].IntrinsicDryResistanceM2KPerW.Nominal;
                var observed = sample.GetProperty(name).GetDouble();
                True(double.IsFinite(predicted) && double.IsFinite(observed), "Manikin comparison has a finite prediction and observation");
                errors.Add(predicted - observed);
            }
        }
        Equal(4, errors.Count, "Diagnostics compare four independently measured torso values");
        Console.WriteLine(FormattableString.Invariant(
            $"Clothing manikin analogue diagnostic: RMSE {Math.Sqrt(errors.Average(error => error * error)):0.0000} m2*K/W (4 points, research only)."));
    }
}

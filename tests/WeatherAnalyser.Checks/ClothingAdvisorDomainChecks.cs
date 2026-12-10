using System.IO;
using System.Text.Json;
using WeatherAnalyser.Core.ClothingAdvisor;

internal static partial class Program
{
    private static void ClothingAdvisorDomainChecks()
    {
        var anatomy = AnatomyCatalog.DefaultV1;
        var fixtureRoot = Path.Combine(FindRepoRoot(), "tests", "fixtures", "clothing-advisor");

        // ------------------------------------------------------------------
        // #88 CA-02.01: Asymmetric anatomy, stable L/R IDs, area conservation
        // ------------------------------------------------------------------
        Equal("anatomy-v1", anatomy.Version, "Default anatomy catalog version");
        Equal(17, anatomy.Segments.Count, "Anatomy has 17 JOS-3 segments");
        Equal(48, anatomy.Subzones.Count, "Anatomy has 48 asymmetric subzones");
        using var science = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtureRoot, "sci-spec-v1", "spec-metadata.json")));
        foreach (var reference in science.RootElement.GetProperty("segments").EnumerateArray())
        {
            var id = Enum.Parse<PhysiologicalSegmentId>(reference.GetProperty("id").GetString()!);
            var segment = anatomy.GetSegment(id);
            Equal(reference.GetProperty("bsaM2").GetDouble(), segment.ReferenceBsaM2, $"Reference area for {id}");
            Equal(reference.GetProperty("areaFraction").GetDouble(), segment.ReferenceAreaFraction, $"Reference area fraction for {id}");
            Equal(reference.GetProperty("bilateralPair").GetString(), segment.BilateralPair?.ToString(), $"Reference mirror for {id}");
        }
        var malformedSegments = anatomy.Segments.Select(segment => segment.Id == PhysiologicalSegmentId.Head
            ? segment with { ReferenceBsaM2 = double.NaN } : segment).ToArray();
        ExpectClothingException<ArgumentException>(() => new AnatomyCatalog("test", malformedSegments, anatomy.Subzones),
            "Anatomy rejects nonfinite reference BSA");
        var inconsistentZones = anatomy.Subzones.Select(zone => zone.Id == "head.face"
            ? zone with { WholeBodyAreaFraction = 0.9 } : zone).ToArray();
        ExpectClothingException<ArgumentException>(() => new AnatomyCatalog("test", anatomy.Segments, inconsistentZones),
            "Anatomy rejects derived area inconsistent with its parent");
        True(Math.Abs(anatomy.TotalReferenceBsaM2 - 1.868970) < 1e-5, "Total reference BSA matches sci-spec-v1");

        double wholeBodySubzoneSum = anatomy.Subzones.Sum(z => z.WholeBodyAreaFraction);
        True(Math.Abs(wholeBodySubzoneSum - 1.0) < 1e-4, "Whole-body subzone area fractions sum to 1.0");

        foreach (var seg in anatomy.Segments)
        {
            var segSubzones = anatomy.GetSubzonesForSegment(seg.Id);
            var sumWithin = segSubzones.Sum(z => z.WithinSegmentAreaFraction);
            True(Math.Abs(sumWithin - 1.0) < 1e-9, $"Segment {seg.Id} subzone area fractions conserve 1.0");
        }

        var (leftFingers, rightFingers) = anatomy.ResolveBilateral("hand.{side}.fingers");
        Equal("hand.left.fingers", leftFingers, "Bilateral template resolves left hand fingers");
        Equal("hand.right.fingers", rightFingers, "Bilateral template resolves right hand fingers");

        var expanded = anatomy.ExpandSymmetric(["hand.left.fingers", "head.crown"]);
        Equal(3, expanded.Count, "Symmetric expansion adds bilateral mirror while keeping midline subzone");
        True(expanded.Contains("hand.right.fingers"), "Symmetric expansion includes right hand fingers");

        // ------------------------------------------------------------------
        // #89 CA-02.02: Coverage masks, partial overlap, JOS-3 projection
        // ------------------------------------------------------------------
        var shortSleeveShirt = new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.Chest, 1.0)
            .AddSegment(PhysiologicalSegmentId.Back, 1.0)
            .AddBilateral("shoulder.{side}.deltoid", 1.0)
            .AddBilateral("arm.{side}.upper", 0.5) // partial coverage of upper arm
            .Build();

        var rightGloveOnly = new CoverageMaskBuilder(anatomy)
            .AddSubzone("hand.right.palm", 1.0)
            .AddSubzone("hand.right.dorsum", 1.0)
            .AddSubzone("hand.right.fingers", 1.0)
            .AddSubzone("arm.right.wrist", 0.5) // partial wrist cuff
            .Build();

        var longCoat = new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.Chest, 1.0)
            .AddSegment(PhysiologicalSegmentId.Back, 1.0)
            .AddSegment(PhysiologicalSegmentId.Pelvis, 1.0)
            .AddSegment(PhysiologicalSegmentId.LShoulder, 1.0)
            .AddSegment(PhysiologicalSegmentId.RShoulder, 1.0)
            .AddSegment(PhysiologicalSegmentId.LArm, 1.0)
            .AddSegment(PhysiologicalSegmentId.RArm, 1.0)
            .AddBilateral("thigh.{side}.upper", 1.0)
            .Build();

        using var gloveFixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtureRoot, "domain-prep-v1", "one-glove.json")));
        var gloveCase = gloveFixture.RootElement;
        Equal(anatomy.Version, gloveCase.GetProperty("anatomyVersion").GetString(), "One-glove fixture uses the default anatomy version");
        foreach (var fixtureZone in gloveCase.GetProperty("subzones").EnumerateArray())
        {
            var zone = anatomy.GetSubzone(fixtureZone.GetProperty("id").GetString()!);
            Equal(fixtureZone.GetProperty("parentId").GetString(), zone.ParentSegment.ToString(), $"Glove fixture parent for {zone.Id}");
            Equal(fixtureZone.GetProperty("mirrorId").GetString(), zone.BilateralPairId, $"Glove fixture mirror for {zone.Id}");
            Equal(fixtureZone.GetProperty("parentAreaFraction").GetDouble(), zone.WithinSegmentAreaFraction, $"Glove fixture area for {zone.Id}");
        }
        var explicitCoverage = new CoverageMaskBuilder(anatomy);
        var mirroredCoverage = new CoverageMaskBuilder(anatomy);
        foreach (var item in gloveCase.GetProperty("gloveCoverage").EnumerateObject())
        {
            explicitCoverage.AddSubzone(item.Name, item.Value.GetDouble());
            mirroredCoverage.AddSubzone(item.Name, item.Value.GetDouble());
            mirroredCoverage.AddSubzone(anatomy.GetSubzone(item.Name).BilateralPairId!, item.Value.GetDouble());
        }
        var gloveExpected = gloveCase.GetProperty("expectedCoveredParentAreaFractions");
        foreach (var (key, mask) in new[] { ("explicitRightGlove", explicitCoverage.Build()), ("withMirroredGlove", mirroredCoverage.Build()) })
        {
            var projected = mask.ProjectToPhysiologicalSegments(anatomy);
            foreach (var hand in new[] { PhysiologicalSegmentId.LHand, PhysiologicalSegmentId.RHand })
                True(Math.Abs(gloveExpected.GetProperty(key).GetProperty(hand.ToString()).GetDouble() - projected[hand].CoveredAreaFraction) < 1e-12,
                    $"One-glove fixture projects {hand} for {key}");
        }

        const string palm = "hand.right.palm";
        var halfPalm = new CoverageMaskBuilder(anatomy).AddSubzone(palm, 0.5).Build();
        Equal(new CoverageFractionBounds(0.0, 0.5), halfPalm.GetIntersectionBounds(halfPalm, palm),
            "Two partial masks have unknown placement even with the same fractions");
        Equal(new CoverageFractionBounds(0.5, 1.0), halfPalm.GetUnionBounds(halfPalm, palm), "Half-mask union retains both bounds");
        var threeQuartersPalm = new CoverageMaskBuilder(anatomy).AddSubzone(palm, 0.75).Build();
        Equal(new CoverageFractionBounds(0.5, 0.75), threeQuartersPalm.GetIntersectionBounds(threeQuartersPalm, palm),
            "Partial masks whose fractions sum above one are guaranteed to overlap");
        var otherAnatomy = new AnatomyCatalog(anatomy.Version, anatomy.Segments, anatomy.Subzones);
        ExpectClothingException<ArgumentException>(() => halfPalm.ProjectToPhysiologicalSegments(otherAnatomy),
            "Coverage cannot silently use a different anatomy catalog with the same version label");

        Equal(new CoverageFractionBounds(1.0, 1.0),
            shortSleeveShirt.GetIntersectionBounds(longCoat, "torso.chest.upper"), "Shirt and coat overlap on upper chest");
        Equal(new CoverageFractionBounds(0.0, 0.0),
            shortSleeveShirt.GetIntersectionBounds(rightGloveOnly, "hand.right.palm"), "Shirt and glove have disjoint coverage");
        Equal(new CoverageFractionBounds(0.5, 0.5),
            longCoat.GetIntersectionBounds(rightGloveOnly, "arm.right.wrist"), "Full coverage gives exact overlap with partial coverage");

        var gloveProjection = rightGloveOnly.ProjectToPhysiologicalSegments(anatomy);
        True(Math.Abs(gloveProjection[PhysiologicalSegmentId.RHand].CoveredAreaFraction - 1.0) < 1e-9,
            "Right glove covers 100% of RHand");
        True(Math.Abs(gloveProjection[PhysiologicalSegmentId.LHand].CoveredAreaFraction - 0.0) < 1e-9,
            "Right glove leaves LHand 0% covered (strict asymmetry)");
        // arm.right.wrist is 0.25 of RArm, covered at 0.5 => 0.125 of RArm
        True(Math.Abs(gloveProjection[PhysiologicalSegmentId.RArm].CoveredAreaFraction - 0.125) < 1e-9,
            "Partial wrist coverage projects accurately onto RArm");

        var invalidCoverageThrew = false;
        try { new CoverageMaskBuilder(anatomy).AddSubzone("nonexistent.zone", 1.0); }
        catch (KeyNotFoundException) { invalidCoverageThrew = true; }
        True(invalidCoverageThrew, "CoverageMaskBuilder rejects unknown subzone ID");

        // ------------------------------------------------------------------
        // #90 CA-02.03: Archetypes, modifiers, variants, instances
        // ------------------------------------------------------------------
        var shirtArchetype = new GarmentArchetype(
            "top.tshirt_crew",
            "Crew-Neck T-Shirt",
            GarmentFamily.Top,
            LayerSlot.Base,
            shortSleeveShirt,
            new ClothingStateCapabilities(HasRollableSleeves: false, IsRemovableInTransit: false),
            new Dictionary<GarmentModifierKind, IReadOnlyList<string>>
            {
                [GarmentModifierKind.FitEase] = ["slim", "regular", "relaxed"],
                [GarmentModifierKind.FabricClass] = ["cotton", "merino", "synthetic"]
            },
            visualAssetKey: "mesh/top_tshirt_crew");

        var coatArchetype = new GarmentArchetype(
            "outerwear.parka_insulated",
            "Insulated Parka",
            GarmentFamily.Outerwear,
            LayerSlot.Outer,
            longCoat,
            new ClothingStateCapabilities(HasClosure: true, HasHood: true, HasCollar: true, HasVents: true, IsRemovableInTransit: true),
            new Dictionary<GarmentModifierKind, IReadOnlyList<string>>
            {
                [GarmentModifierKind.FitEase] = ["regular", "relaxed"],
                [GarmentModifierKind.InsulationWeight] = ["medium", "heavy"],
                [GarmentModifierKind.WaterResistance] = ["dwr", "waterproof"]
            },
            visualAssetKey: "mesh/outerwear_parka");

        var gloveArchetype = new GarmentArchetype(
            "accessory.glove_right_insulated",
            "Insulated Right Glove",
            GarmentFamily.Accessory,
            LayerSlot.AccessoryOverlay,
            rightGloveOnly,
            new ClothingStateCapabilities(IsRemovableInTransit: true));

        var v1 = shirtArchetype.CreateVariant(new Dictionary<GarmentModifierKind, string>
        {
            [GarmentModifierKind.FabricClass] = "merino",
            [GarmentModifierKind.FitEase] = "regular"
        });
        var v2 = shirtArchetype.CreateVariant(new Dictionary<GarmentModifierKind, string>
        {
            [GarmentModifierKind.FitEase] = "regular",
            [GarmentModifierKind.FabricClass] = "merino"
        });
        Equal(v1.CanonicalKey, v2.CanonicalKey, "Canonical variant key is deterministic regardless of modifier insertion order");
        var delimiterArchetype = new GarmentArchetype("top.delimiter", "Variant identity regression", GarmentFamily.Top, LayerSlot.Base, halfPalm,
            allowedModifiers: new Dictionary<GarmentModifierKind, IReadOnlyList<string>>
            {
                [GarmentModifierKind.FitEase] = ["regular", "regular;sleevelength=long", "regular%3Bsleevelength%3Dlong"],
                [GarmentModifierKind.SleeveLength] = ["long"]
            });
        var delimiterVariant = delimiterArchetype.CreateVariant(new Dictionary<GarmentModifierKind, string>
        {
            [GarmentModifierKind.FitEase] = "regular;sleevelength=long"
        });
        var multiModifierVariant = delimiterArchetype.CreateVariant(new Dictionary<GarmentModifierKind, string>
        {
            [GarmentModifierKind.FitEase] = "regular",
            [GarmentModifierKind.SleeveLength] = "long"
        });
        var escapedTextVariant = delimiterArchetype.CreateVariant(new Dictionary<GarmentModifierKind, string>
        {
            [GarmentModifierKind.FitEase] = "regular%3Bsleevelength%3Dlong"
        });
        Equal(3, new[] { delimiterVariant.CanonicalKey, multiModifierVariant.CanonicalKey, escapedTextVariant.CanonicalKey }.Distinct().Count(),
            "Modifier delimiter text cannot collide with separate modifiers or literal escapes");
        Equal(0, typeof(GarmentVariant).GetConstructors().Length, "Variants cannot bypass archetype validation via a public constructor");
        True(typeof(GarmentVariant).GetProperties().All(property => !property.CanWrite),
            "Variants cannot replace validated identity through initializers");

        var invalidModThrew = false;
        try
        {
            shirtArchetype.CreateVariant(new Dictionary<GarmentModifierKind, string>
            {
                [GarmentModifierKind.WaterResistance] = "waterproof"
            });
        }
        catch (ArgumentException) { invalidModThrew = true; }
        True(invalidModThrew, "GarmentArchetype rejects disallowed modifier kind");

        var shirtInst = new GarmentInstance("inst.shirt.1", v1, LayerSlot.Base);
        var parkaVariant = coatArchetype.CreateVariant(new Dictionary<GarmentModifierKind, string>
        {
            [GarmentModifierKind.InsulationWeight] = "heavy",
            [GarmentModifierKind.WaterResistance] = "waterproof"
        });
        var parkaInst = new GarmentInstance("inst.parka.1", parkaVariant, LayerSlot.Outer);
        var parkaDuplicateInst = new GarmentInstance("inst.parka.2", parkaVariant, LayerSlot.Outer);
        var rightGloveInst = new GarmentInstance("inst.rglove.1", gloveArchetype.CreateVariant(), LayerSlot.AccessoryOverlay);

        // ------------------------------------------------------------------
        // #91 CA-02.04: Regional layer stacks & multi-zone garments
        // ------------------------------------------------------------------
        var stack = RegionalStackBuilder.Build(anatomy, [parkaInst, shirtInst, rightGloveInst]);
        Equal(false, stack.HasSameSlotCollisions, "Distinct slots produce no stack collisions");

        var chestLayers = stack.Subzones["torso.chest.upper"].Layers;
        Equal(2, chestLayers.Count, "Upper chest has 2 layers (shirt + parka)");
        Equal("inst.shirt.1", chestLayers[0].InstanceId, "Base shirt is inner layer (index 0)");
        Equal("inst.parka.1", chestLayers[1].InstanceId, "Outer parka is outer layer (index 1)");

        Equal(1, stack.Subzones["thigh.left.upper"].Layers.Count, "Multi-zone parka covers upper thigh");
        Equal(0, stack.Subzones["hand.left.fingers"].Layers.Count, "Left hand remains uncovered");
        Equal(1, stack.Subzones["hand.right.fingers"].Layers.Count, "Right hand is covered by right glove");

        var collidingStack = RegionalStackBuilder.Build(anatomy, [shirtInst, parkaInst, parkaDuplicateInst]);
        Equal(true, collidingStack.HasSameSlotCollisions, "Two outer parkas on same subzone trigger collision diagnostics");
        var partialGarments = new[]
        {
            new GarmentInstance("partial.one", delimiterVariant, LayerSlot.Base),
            new GarmentInstance("partial.two", delimiterVariant, LayerSlot.Base)
        };
        var partialStack = RegionalStackBuilder.Build(anatomy, partialGarments);
        Equal(new CoverageFractionBounds(0.5, 1.0), partialStack.Subzones[palm].CoveredFraction, "Stacks retain partial union bounds");
        Equal(new CoverageFractionBounds(0.15, 0.30), partialStack.Segments[PhysiologicalSegmentId.RHand].CoveredAreaFraction,
            "Segment summaries weight both union bounds by subzone area");
        Equal(false, partialStack.HasSameSlotCollisions, "Unknown overlap is not reported as a confirmed collision");

        // ------------------------------------------------------------------
        // #94 CA-02.07: Provenance, units, uncertainty & version stamp
        // ------------------------------------------------------------------
        var cloQty = SiQuantity.FromClo(1.0);
        True(Math.Abs(cloQty.Value - 0.155) < 1e-12 && cloQty.Unit == SiUnit.M2KPerW, "FromClo converts to exact SI m2*K/W");
        var metQty = SiQuantity.FromMet(2.0);
        True(Math.Abs(metQty.Value - 116.30) < 1e-9 && metQty.Unit == SiUnit.WattsPerM2, "FromMet converts to exact W/m2");

        var tracked = new TrackedQuantity(
            "I_cl_resultant_local",
            new SiQuantity(0.155, SiUnit.M2KPerW),
            new ParameterProvenance(
                "SRC-LU-2015-LOCAL",
                "Synthetic value for a local-insulation measurement contract",
                "https://pubmed.ncbi.nlm.nih.gov/25605409/",
                "m2*K/W",
                MeasurementScope.LocalRegion,
                ProvenanceTier.A,
                new UncertaintyBound(0.140, 0.170, UncertaintyKind.ReportedMeasurementUncertainty)));
        Equal(ProvenanceTier.A, tracked.Provenance!.Tier, "TrackedQuantity preserves provenance tier");

        var stamp = ClothingAdvisorVersionStamp.DefaultV1("test-catalog", "test-physics", "test-physiology",
            weatherDatasetIdentity: "era5-v2");
        var stampJson = JsonSerializer.Serialize(stamp);
        var stampRoundTrip = JsonSerializer.Deserialize<ClothingAdvisorVersionStamp>(stampJson);
        Equal(stamp, stampRoundTrip, "ClothingAdvisorVersionStamp round-trips cleanly via JSON");
        Equal(gloveCase.GetProperty("anatomyReference").GetString(), stamp.AnthropometryProfileId, "Glove fixture uses the stamped reference adult");
        using var sourceRegistry = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixtureRoot, "garment-sources-v1.json")));
        Equal(sourceRegistry.RootElement.GetProperty("schemaVersion").GetString(), stamp.GarmentSourceRegistryVersion,
            "The version stamp preserves the registered garment source schema");
        var source = sourceRegistry.RootElement.GetProperty("sources").EnumerateArray()
            .Single(candidate => candidate.GetProperty("id").GetString() == tracked.Provenance.SourceId);
        Equal(source.GetProperty("locator").GetString(), tracked.Provenance.SourceLocator, "Tracked source locator matches the registry");
        Equal(source.GetProperty("originalUnits").GetProperty(tracked.QuantityId).GetString(), tracked.Provenance.ReportedUnit,
            "Tracked quantity preserves the registered original unit");
        ExpectClothingException<ArgumentOutOfRangeException>(() => new SiQuantity(1.0, (SiUnit)99),
            "Undefined canonical unit is rejected");
        ExpectClothingException<ArgumentOutOfRangeException>(() => new UncertaintyBound(0, 1, (UncertaintyKind)99),
            "Undefined uncertainty kind is rejected");
        ExpectClothingException<ArgumentOutOfRangeException>(() => new UncertaintyBound(0, 1, UncertaintyKind.NotReported),
            "Unreported uncertainty cannot acquire invented bounds");
        ExpectClothingException<ArgumentException>(() => new ParameterProvenance("source", "citation", "", "clo",
            MeasurementScope.Garment, ProvenanceTier.A), "Numeric source metadata requires a locator");
        ExpectClothingException<ArgumentNullException>(() => new TrackedQuantity("insulation", cloQty, null),
            "Numeric values require provenance");
        var analogue = new TrackedQuantity("insulation", cloQty,
            new ParameterProvenance("SRC-MCCULLOUGH-1985", "Analogue example", "source table 2", "clo",
                MeasurementScope.Garment, ProvenanceTier.B));
        var engineering = new TrackedQuantity("insulation", cloQty,
            new ParameterProvenance("engineering-model", "Sensitivity example", "model revision 1", "m2*K/W",
                MeasurementScope.Ensemble, ProvenanceTier.D, new UncertaintyBound(0.10, 0.20, UncertaintyKind.EngineeringSensitivityRange)));
        var missing = new TrackedQuantity("sole_conduction", null, null);
        foreach (var parameter in new[] { tracked, analogue, engineering, missing })
        {
            var json = JsonSerializer.Serialize(parameter);
            Equal(parameter, JsonSerializer.Deserialize<TrackedQuantity>(json), $"Parameter round-trip for {parameter.QuantityId}");
            True(!json.Contains("IsStatisticalConfidenceInterval", StringComparison.Ordinal),
                "Numeric uncertainty cannot be relabeled through an independent confidence flag");
        }
        Equal(UncertaintyKind.NotReported, analogue.Provenance!.UncertaintyKind, "Omitted uncertainty remains unreported");
        Equal(UncertaintyKind.EngineeringSensitivityRange, engineering.Provenance!.UncertaintyKind, "Engineering range stays distinct from a statistical interval");
        var statistical = new UncertaintyBound(0.10, 0.20, UncertaintyKind.ReportedStatisticalInterval);
        Equal(statistical, JsonSerializer.Deserialize<UncertaintyBound>(JsonSerializer.Serialize(statistical)),
            "Reported statistical interval remains a distinct uncertainty kind");

        // ------------------------------------------------------------------
        // #92 CA-02.05: Clothing states & transitions
        // ------------------------------------------------------------------
        var capsMap = new Dictionary<string, ClothingStateCapabilities>(StringComparer.Ordinal)
        {
            [shirtInst.InstanceId] = shirtArchetype.Capabilities,
            [parkaInst.InstanceId] = coatArchetype.Capabilities,
            [rightGloveInst.InstanceId] = gloveArchetype.Capabilities
        };

        var indoorState = new OutfitState(new Dictionary<string, GarmentState>(StringComparer.Ordinal)
        {
            [shirtInst.InstanceId] = new(shirtInst.InstanceId, WearStatus.Worn),
            [parkaInst.InstanceId] = new(parkaInst.InstanceId, WearStatus.Carried),
            [rightGloveInst.InstanceId] = new(rightGloveInst.InstanceId, WearStatus.Unavailable)
        });

        var outdoorState = new OutfitState(new Dictionary<string, GarmentState>(StringComparer.Ordinal)
        {
            [shirtInst.InstanceId] = new(shirtInst.InstanceId, WearStatus.Worn),
            [parkaInst.InstanceId] = new(parkaInst.InstanceId, WearStatus.Worn, Closure: ClosureState.Closed, Hood: HoodState.Up),
            [rightGloveInst.InstanceId] = new(rightGloveInst.InstanceId, WearStatus.Unavailable)
        });

        var transition = StateTransitionValidator.ValidateTransition(indoorState, outdoorState, capsMap);
        Equal(true, transition.IsValid, "Carried parka can be donned with closed zipper and hood up");
        Equal(1, transition.LayersDonned, "One layer donned");
        Equal(1, transition.TransitionActionCount, "Transition action count equals 1");

        var illegalUnavailableWear = new OutfitState(new Dictionary<string, GarmentState>(StringComparer.Ordinal)
        {
            [shirtInst.InstanceId] = new(shirtInst.InstanceId, WearStatus.Worn),
            [parkaInst.InstanceId] = new(parkaInst.InstanceId, WearStatus.Worn, Closure: ClosureState.Open, Hood: HoodState.Down),
            [rightGloveInst.InstanceId] = new(rightGloveInst.InstanceId, WearStatus.Worn)
        });
        var badTransition = StateTransitionValidator.ValidateTransition(indoorState, illegalUnavailableWear, capsMap);
        Equal(false, badTransition.IsValid, "Unavailable garment cannot transition to Worn");

        var invalidHoodThrew = false;
        try
        {
            new GarmentState(shirtInst.InstanceId, WearStatus.Worn, Hood: HoodState.Up)
                .ValidateAgainst(shirtArchetype.Capabilities);
        }
        catch (InvalidOperationException) { invalidHoodThrew = true; }
        True(invalidHoodThrew, "Garment without hood rejects HoodState.Up");

        // ------------------------------------------------------------------
        // #93 CA-02.06: Compatibility contracts (Physical vs Hard vs Soft)
        // ------------------------------------------------------------------
        var archetypesById = new Dictionary<string, GarmentArchetype>(StringComparer.Ordinal)
        {
            [shirtArchetype.Id] = shirtArchetype,
            [coatArchetype.Id] = coatArchetype,
            [gloveArchetype.Id] = gloveArchetype
        };

        var requireWaterproofHardRule = new CompatibilityRule(
            "hard.require_waterproof_outer",
            CompatibilityRuleCategory.HardConstraint,
            "Rainy context requires a waterproof outer layer.",
            ctx =>
            {
                var hasWaterproof = ctx.WornGarments.Any(g =>
                    g.Variant.Modifiers.TryGetValue(GarmentModifierKind.WaterResistance, out var wr) && wr == "waterproof");
                return hasWaterproof
                    ? null
                    : new CompatibilityViolation(
                        "hard.require_waterproof_outer",
                        CompatibilityRuleCategory.HardConstraint,
                        "No waterproof outer garment is worn.",
                        [],
                        OptionalRelaxationHint: "Allow DWR or umbrella instead of waterproof shell.");
            });

        var bulkSoftRule = new CompatibilityRule(
            "soft.heavy_insulation_bulk",
            CompatibilityRuleCategory.SoftPreference,
            "Prefer lower bulk when heavy insulation is worn.",
            ctx =>
            {
                var heavy = ctx.WornGarments.Where(g =>
                    g.Variant.Modifiers.TryGetValue(GarmentModifierKind.InsulationWeight, out var iw) && iw == "heavy")
                    .Select(g => g.InstanceId)
                    .ToList();
                return heavy.Count == 0
                    ? null
                    : new CompatibilityViolation(
                        "soft.heavy_insulation_bulk",
                        CompatibilityRuleCategory.SoftPreference,
                        "Heavy insulation increases bulk.",
                        heavy,
                        SoftPenalty: 0.25);
            });

        var rules = new[] { CompatibilityEvaluator.NoSameSlotStackCollisionRule, requireWaterproofHardRule, bulkSoftRule };
        var partialContext = new CompatibilityEvaluationContext(partialGarments, partialStack, archetypesById);
        var partialEval = CompatibilityEvaluator.Evaluate(partialContext, [CompatibilityEvaluator.NoSameSlotStackCollisionRule]);
        Equal(0, partialEval.PhysicalViolations.Count, "Unresolved geometry is distinct from a physical violation");
        Equal(1, partialEval.UnresolvedPhysicalChecks.Count, "Ambiguous partial coverage is surfaced explicitly");
        Equal(false, partialEval.IsFeasible, "Unresolved physical check cannot certify feasibility");
        var undefinedCategory = new CompatibilityRule("bad.category", (CompatibilityRuleCategory)99, "Invalid category",
            _ => new CompatibilityViolation("bad.category", (CompatibilityRuleCategory)99, "Invalid", []));
        ExpectClothingException<ArgumentOutOfRangeException>(() => CompatibilityEvaluator.Evaluate(partialContext, [undefinedCategory]),
            "An undefined compatibility rule cannot be silently ignored");

        var feasibleEval = CompatibilityEvaluator.Evaluate(
            new CompatibilityEvaluationContext([shirtInst, parkaInst], stack, archetypesById, "rain_commute"),
            rules);
        Equal(true, feasibleEval.IsPhysicallyValid, "Valid outfit passes physical compatibility");
        Equal(true, feasibleEval.SatisfiesHardConstraints, "Waterproof parka satisfies hard constraint");
        Equal(true, feasibleEval.IsFeasible, "Valid outfit with soft penalty remains feasible");
        True(Math.Abs(feasibleEval.TotalSoftPenalty - 0.25) < 1e-12, "Soft penalty accumulates accurately");

        var hardFailStack = RegionalStackBuilder.Build(anatomy, [shirtInst]);
        var hardFailEval = CompatibilityEvaluator.Evaluate(
            new CompatibilityEvaluationContext([shirtInst], hardFailStack, archetypesById, "rain_commute"),
            rules);
        Equal(true, hardFailEval.IsPhysicallyValid, "Shirt-only outfit is physically valid");
        Equal(false, hardFailEval.SatisfiesHardConstraints, "Shirt-only fails waterproof hard constraint without silent relaxation");
        Equal(false, hardFailEval.IsFeasible, "Hard constraint violation makes outfit infeasible");
        Equal(1, hardFailEval.OptionalRelaxationSuggestions.Count, "Hard violation surfaces explicit labeled relaxation hint");

        var physFailEval = CompatibilityEvaluator.Evaluate(
            new CompatibilityEvaluationContext([shirtInst, parkaInst, parkaDuplicateInst], collidingStack, archetypesById),
            rules);
        Equal(false, physFailEval.IsPhysicallyValid, "Same-slot collision fails physical compatibility");
        Equal(false, physFailEval.IsFeasible, "Physical collision makes outfit infeasible");

        // ------------------------------------------------------------------
        // #95 CA-02.08: Multi-day contracts (no luggage optimization)
        // ------------------------------------------------------------------
        var day0 = new DayScenario(
            0,
            new DateOnly(2026, 11, 15),
            [
                new ScenarioPhase("d0.indoor", "Morning Indoor", 30, 1.2, ExposureEnvironmentKind.Indoor),
                new ScenarioPhase("d0.commute", "Cold Commute", 45, 2.2, ExposureEnvironmentKind.Outdoor, "era5.2026-11-15T08")
            ],
            "workday");
        var day1 = new DayScenario(
            1,
            new DateOnly(2026, 11, 16),
            [
                new ScenarioPhase("d1.walk", "Outdoor Walk", 60, 2.5, ExposureEnvironmentKind.Outdoor, "era5.2026-11-16T12")
            ],
            "weekend");

        var plan = new MultiDayPlan("trip.warsaw.nov", stamp, [day0, day1], [shirtInst, parkaInst, rightGloveInst]);
        Equal(2, plan.Days.Count, "MultiDayPlan holds 2 days");
        Equal(75, day0.TotalDurationMinutes, "DayScenario sums phase durations");

        var schedule = new MultiDaySchedule(
            plan.PlanId,
            stamp,
            [
                new DayOutfitSchedule(0, new Dictionary<string, OutfitState>(StringComparer.Ordinal)
                {
                    ["d0.indoor"] = indoorState,
                    ["d0.commute"] = outdoorState
                }),
                new DayOutfitSchedule(1, new Dictionary<string, OutfitState>(StringComparer.Ordinal)
                {
                    ["d1.walk"] = outdoorState
                })
            ]);

        var schedValidation = schedule.ValidateAgainst(plan, capsMap);
        Equal(true, schedValidation.IsValid, "Valid multi-day schedule passes validation");
        Equal(1, schedValidation.TotalTransitionActions, "Multi-day schedule aggregates legal intra-day transition actions");

        var invalidHoodState = new OutfitState(new Dictionary<string, GarmentState>
        {
            [shirtInst.InstanceId] = new(shirtInst.InstanceId, WearStatus.Worn, Hood: HoodState.Up)
        });
        var badVersion = ClothingAdvisorVersionStamp.DefaultV1("other-catalog", "test-physics", "test-physiology",
            weatherDatasetIdentity: "era5-v2");
        var invalidSchedule = new MultiDaySchedule(plan.PlanId, badVersion,
            [
                schedule.DaySchedules[0],
                schedule.DaySchedules[0],
                new DayOutfitSchedule(7, new Dictionary<string, OutfitState>()),
                new DayOutfitSchedule(1, new Dictionary<string, OutfitState>
                {
                    ["d1.walk"] = invalidHoodState,
                    ["d1.extra"] = outdoorState
                })
            ]);
        var invalidScheduleResult = invalidSchedule.ValidateAgainst(plan, capsMap);
        Equal(false, invalidScheduleResult.IsValid, "Invalid input returns a schedule result");
        foreach (var diagnostic in new[] { "version stamp", "Duplicate DayOutfitSchedule", "Unexpected DayOutfitSchedule",
                     "unexpected OutfitState", "does not support hood" })
            True(invalidScheduleResult.Errors.Any(error => error.Contains(diagnostic, StringComparison.Ordinal)),
                $"Schedule validation reports {diagnostic}");

        var undefinedState = new GarmentState(shirtInst.InstanceId, (WearStatus)99);
        ExpectClothingException<InvalidOperationException>(() => undefinedState.ValidateAgainst(shirtArchetype.Capabilities),
            "Undefined wear status does not bypass capability validation");
    }

    private static void ExpectClothingException<TException>(Action action, string message) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException(message);
    }
}

using System.IO;
using System.Text.Json;
using WeatherAnalyser.Core.ClothingAdvisor;
using WeatherAnalyser.Core.ClothingAdvisor.Availability;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.FastModel;
using WeatherAnalyser.Core.ClothingAdvisor.Optimization;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

internal static partial class Program
{
    private static void ClothingAdvisorOptimizationChecks()
    {
        var catalog = DefaultModularCatalog.V1;
        var activities = ActivityCatalog.DefaultV1;
        var briskWalk = activities.Get("act.brisk_walk");
        var running = activities.Get("act.running");
        var office = activities.Get("act.office_sedentary");
        var stamp = ClothingAdvisorVersionStamp.DefaultV1(
            catalog.Version, OutfitPhysicsEvaluation.PhysicsVersion, Jos3Solver.CurrentModelVersion);
        var instant = new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

        var basePoolArchetypes = new[]
        {
            "top.tshirt_crew",
            "base.thermal_top_mid",
            "mid.sweater_crew_mid",
            "mid.fleece_fullzip_200",
            "outer.rain_shell_3l",
            "outer.winter_parka_mid",
            "trousers.shorts_casual",
            "trousers.jeans_mid",
            "socks.crew_cotton",
            "footwear.canvas_sneakers",
            "footwear.chelsea_boots",
            "acc.beanie_light",
            "acc.gloves_fleece"
        };
        var basePoolVariants = basePoolArchetypes
            .Select(id => VariantGeometryResolver.TryResolve(catalog, id).Variant!)
            .ToArray();

        // =====================================================================
        // #145 CA-09.01: Constraint engine, infeasibility explanation & fail-closed safety gate
        // =====================================================================
        var conflictingProfile = new ClothingAvailabilityProfile(
            "Conflicting Profile",
            catalog.Version,
            new AvailabilityRuleSet("conflict-prof", "1.0",
            [
                new AvailabilityRule("req-parka", AvailabilityRuleKind.Require, new AvailabilitySelector("outer.winter_parka_mid")),
                new AvailabilityRule("exc-parka", AvailabilityRuleKind.Exclude, new AvailabilitySelector("outer.winter_parka_mid"))
            ]));
        var conflictingAvail = AvailabilityScenario.Resolve(catalog, basePoolVariants, conflictingProfile, instant);
        var conflictSpec = new OptimizationConstraintSpec(conflictingAvail);

        var preflight = OutfitConstraintEngine.RunPreflight(catalog, conflictSpec);
        True(preflight is not null, "Conflicting Require + Exclude fails preflight");
        Equal(InfeasibilityStage.PreflightAvailability, preflight!.Stage, "Infeasibility reports PreflightAvailability stage");
        True(preflight.BlockingReasons.Count > 0 && preflight.ExplicitRelaxationOptions.Count > 0 &&
             preflight.ExplicitRelaxationOptions.All(r => r.RequiresExplicitUserOptIn),
            "Infeasibility report explains causes and marks all relaxation options as explicit opt-in");

        // Fail-closed physiological eligibility gate (#126, #145, #197)
        var researchSafe = new PhysiologicalRiskEvaluation(
            "risk-policy-v1", "HealthyAdult", PhysiologicalRiskOutcome.ResearchOnly,
            Array.Empty<PhysiologicalRiskFinding>(), Array.Empty<string>(), ["Disclaimer"],
            ResearchCheckpointOutcome: PhysiologicalRiskOutcome.Safe);
        var researchUnsafe = new PhysiologicalRiskEvaluation(
            "risk-policy-v1", "HealthyAdult", PhysiologicalRiskOutcome.ResearchOnly,
            [new PhysiologicalRiskFinding("risk.core_hypothermia_unsafe", PhysiologicalRiskOutcome.Unsafe, null, BodySide.Midline, "CentralBloodC", 35.2, 35.5, 5.0, "Hypothermia")],
            Array.Empty<string>(), ["Disclaimer"],
            ResearchCheckpointOutcome: PhysiologicalRiskOutcome.Unsafe);
        var unsupportedRisk = new PhysiologicalRiskEvaluation(
            "risk-policy-v1", "HealthyAdult", PhysiologicalRiskOutcome.Unsupported,
            Array.Empty<PhysiologicalRiskFinding>(), ["Upstream physics unsupported"], ["Disclaimer"]);

        var prodGateOnResearch = OutfitConstraintEngine.EvaluatePhysiologicalEligibility(researchSafe, EligibilityGateMode.ProductionFailClosed);
        True(!prodGateOnResearch.IsEligible && !prodGateOnResearch.IsProductionEligible,
            "ProductionFailClosed rejects ResearchOnly outcomes until #197 approves a scenario");
        var callerSuppliedSafe = OutfitConstraintEngine.EvaluatePhysiologicalEligibility(
            researchSafe with { Outcome = PhysiologicalRiskOutcome.Safe });
        True(!callerSuppliedSafe.IsEligible && !callerSuppliedSafe.IsProductionEligible,
            "A caller-supplied Safe classification cannot activate production eligibility");
        True(!OutfitConstraintEngine.EvaluatePhysiologicalEligibility(
            researchUnsafe with { ResearchCheckpointOutcome = PhysiologicalRiskOutcome.Safe },
            EligibilityGateMode.ResearchCheckpointFixtureOnly).IsEligible,
            "An unsafe finding overrides a contradictory checkpoint classification");

        var fixtureGateOnSafe = OutfitConstraintEngine.EvaluatePhysiologicalEligibility(researchSafe, EligibilityGateMode.ResearchCheckpointFixtureOnly);
        True(fixtureGateOnSafe.IsEligible && !fixtureGateOnSafe.IsProductionEligible,
            "ResearchCheckpointFixtureOnly admits Safe research checkpoint while keeping IsProductionEligible = false");

        var fixtureGateOnUnsafe = OutfitConstraintEngine.EvaluatePhysiologicalEligibility(researchUnsafe, EligibilityGateMode.ResearchCheckpointFixtureOnly);
        True(!fixtureGateOnUnsafe.IsEligible && !fixtureGateOnUnsafe.IsProductionEligible,
            "ResearchCheckpointFixtureOnly strictly rejects Unsafe research checkpoints");

        var fixtureGateOnUnsupported = OutfitConstraintEngine.EvaluatePhysiologicalEligibility(unsupportedRisk, EligibilityGateMode.ResearchCheckpointFixtureOnly);
        True(!fixtureGateOnUnsupported.IsEligible && !fixtureGateOnUnsupported.IsProductionEligible,
            "Unsupported risk outcome always fails closed");

        // =====================================================================
        // #146 CA-09.02: Local combinations & symmetric defaults
        // =====================================================================
        var asymmetricGlove = VariantGeometryResolver.TryResolve(catalog, "acc.gloves_fleece", asymmetricSideOverride: BodySide.Left);
        var poolWithAsymmetric = asymmetricGlove.IsValid && asymmetricGlove.Variant is not null
            ? basePoolVariants.Append(asymmetricGlove.Variant).ToArray()
            : basePoolVariants;

        var openProfile = new ClothingAvailabilityProfile(
            "Open Profile",
            catalog.Version,
            new AvailabilityRuleSet("open-prof", "1.0", Array.Empty<AvailabilityRule>()));
        var openAvail = AvailabilityScenario.Resolve(catalog, poolWithAsymmetric, openProfile, instant);
        var openSpec = new OptimizationConstraintSpec(openAvail, eligibilityGate: EligibilityGateMode.ResearchCheckpointFixtureOnly);

        var localPool = LocalCombinationGenerator.Generate(catalog, openSpec, new LocalCombinationOptions(RequireFootwear: true));
        True(localPool.UpperBody.Count > 0 && localPool.LowerBody.Count > 0 && localPool.FootwearAndSocks.Count > 0,
            "LocalCombinationGenerator produces valid upper, lower, and footwear regional stacks");
        if (asymmetricGlove.IsValid)
        {
            True(localPool.FilteredAsymmetricVariantCount >= 1,
                "Symmetric default generation filters single-side asymmetric variants unless explicitly enabled");
            True(localPool.Hands.All(c => !c.CompositionKey.Contains("side=left", StringComparison.Ordinal)),
                "No single-side asymmetric variant leaks into default symmetric combinations");
        }

        // Verify zero physical violations across all generated local stacks
        var physRules = CatalogCompatibilityRules.CreateDefaultRules(catalog)
            .Where(r => r.Category == CompatibilityRuleCategory.Physical)
            .ToArray();
        foreach (var combo in localPool.UpperBody.Concat(localPool.LowerBody).Concat(localPool.FootwearAndSocks))
        {
            var inst = LocalCombinationGenerator.InstantiateCanonical(catalog, combo.Variants);
            var stack = RegionalStackBuilder.Build(catalog.Anatomy, inst);
            var check = CompatibilityEvaluator.Evaluate(new CompatibilityEvaluationContext(inst, stack, catalog.ArchetypesById), physRules);
            True(check.IsPhysicallyValid, $"Generated local stack '{combo.CompositionKey}' is physically valid");
        }

        // =====================================================================
        // #147 CA-09.03: Contextual appropriateness (DressCode flags & activity)
        // =====================================================================
        ExpectClothingException<ArgumentOutOfRangeException>(() => ((DressCode)9999).ValidateDefinedFlags(),
            "DressCode validation rejects undefined flag bits");
        True(catalog.GetEntry("footwear.flip_flops").Construction.DressCodes == DressCode.Relaxed,
            "Flip-flops belong to the most relaxed dress code tier (Relaxed), not standard Casual");
        var closedDressSandal = catalog.GetEntry("footwear.sandals_dress_closed").Construction.DressCodes;
        var openDressSandal = catalog.GetEntry("footwear.sandals_dress_open").Construction.DressCodes;
        True(closedDressSandal.MatchesAny(DressCode.SmartCasual) && !closedDressSandal.MatchesAny(DressCode.Business),
            "Closed-toe leather dress sandals are eligible up to SmartCasual");
        True(openDressSandal.MatchesAny(DressCode.Business) && !openDressSandal.MatchesAny(DressCode.Formal),
            "Open-toe leather dress sandals are eligible up to Business, excluding Formal");

        var rainContextSpec = new OptimizationConstraintSpec(
            openAvail,
            context: new ContextualAppropriatenessSpec(
                allowedDressCodes: DressCode.Casual | DressCode.Outdoor,
                dressCodeEnforcement: CompatibilityRuleCategory.HardConstraint,
                activity: briskWalk,
                requirePrecipitationProtection: true),
            eligibilityGate: EligibilityGateMode.ResearchCheckpointFixtureOnly);

        var dryOutfit = LocalCombinationGenerator.InstantiateCanonical(catalog,
        [
            VariantGeometryResolver.TryResolve(catalog, "top.tshirt_crew").Variant!,
            VariantGeometryResolver.TryResolve(catalog, "trousers.jeans_mid").Variant!,
            VariantGeometryResolver.TryResolve(catalog, "footwear.canvas_sneakers").Variant!
        ]);
        var rainOutfit = LocalCombinationGenerator.InstantiateCanonical(catalog,
        [
            VariantGeometryResolver.TryResolve(catalog, "top.tshirt_crew").Variant!,
            VariantGeometryResolver.TryResolve(catalog, "outer.rain_shell_3l").Variant!,
            VariantGeometryResolver.TryResolve(catalog, "trousers.jeans_mid").Variant!,
            VariantGeometryResolver.TryResolve(catalog, "footwear.canvas_sneakers").Variant!
        ]);

        var dryEval = OutfitConstraintEngine.Evaluate(catalog, dryOutfit, rainContextSpec);
        var rainEval = OutfitConstraintEngine.Evaluate(catalog, rainOutfit, rainContextSpec);
        True(!dryEval.IsFeasible && dryEval.Compatibility.HardViolations.Any(v => v.RuleId == "context.hard.waterproof_outerwear"),
            "Precipitation context rejects outfit without waterproof outerwear");
        True(rainEval.IsFeasible, "Precipitation context accepts outfit with waterproof rain shell");

        // Multi-flag dress code union (Business | SmartCasual) accepts business garments and rejects pure outdoor/athletic
        var businessContextSpec = new OptimizationConstraintSpec(
            openAvail,
            context: new ContextualAppropriatenessSpec(
                allowedDressCodes: DressCode.Business | DressCode.Formal,
                dressCodeEnforcement: CompatibilityRuleCategory.HardConstraint),
            eligibilityGate: EligibilityGateMode.ResearchCheckpointFixtureOnly);
        var casualUnderBusiness = OutfitConstraintEngine.Evaluate(catalog, dryOutfit, businessContextSpec);
        True(!casualUnderBusiness.IsFeasible && casualUnderBusiness.Compatibility.HardViolations.Any(v => v.RuleId == "context.hard.dress_code"),
            "Combined Business | Formal dress-code flag rejects casual outfit");

        // High-exertion running activity rejects formal-only footwear (e.g. dress oxfords tagged business/formal)
        var oxfordVariant = VariantGeometryResolver.TryResolve(catalog, "footwear.dress_oxford").Variant;
        if (oxfordVariant is not null)
        {
            var oxfordAvail = AvailabilityScenario.Resolve(
                catalog, basePoolVariants.Append(oxfordVariant).ToArray(), openProfile, instant);
            var runningSpec = new OptimizationConstraintSpec(
                oxfordAvail,
                context: new ContextualAppropriatenessSpec(activity: running),
                eligibilityGate: EligibilityGateMode.ResearchCheckpointFixtureOnly);
            var oxfordRunOutfit = LocalCombinationGenerator.InstantiateCanonical(catalog,
            [
                VariantGeometryResolver.TryResolve(catalog, "top.tshirt_crew").Variant!,
                VariantGeometryResolver.TryResolve(catalog, "trousers.shorts_casual").Variant!,
                oxfordVariant
            ]);
            var runCheck = OutfitConstraintEngine.Evaluate(catalog, oxfordRunOutfit, runningSpec);
            True(!runCheck.IsFeasible && runCheck.Compatibility.HardViolations.Any(v => v.RuleId == "context.hard.activity_footwear"),
                "Running activity context rejects formal-only footwear via DressCode flags");
        }

        // =====================================================================
        // #149 CA-09.05: Fixed-scale normalized multiobjective ranking invariance & determinism
        // =====================================================================
        var rawA = new ObjectiveVector(0.20, 0.25, 0.22, 2.0, 1.1, 0.0, 0.30);
        var rawB = new ObjectiveVector(0.15, 0.20, 0.18, 4.0, 2.2, 2.0, 0.40);
        var rawExtreme = new ObjectiveVector(1.80, 1.50, 1.70, 12.0, 6.0, 8.0, 0.90);

        var scoredA1 = MultiObjectiveRanker.ScoreCandidate("c1", dryOutfit, null, rainEval, rawA, true, false);
        var scoredB1 = MultiObjectiveRanker.ScoreCandidate("c2", rainOutfit, null, rainEval, rawB, true, false);
        var scoredExt = MultiObjectiveRanker.ScoreCandidate("c3", rainOutfit, null, rainEval, rawExtreme, true, false);

        var rankWithoutExt = MultiObjectiveRanker.RankFeasible([scoredA1, scoredB1]);
        var rankWithExt = MultiObjectiveRanker.RankFeasible([scoredA1, scoredB1, scoredExt]);
        Equal(scoredA1.CompositeScore, rankWithExt.Single(c => c.CandidateId == "c1").CompositeScore,
            "Fixed normalization scales keep existing candidate scores invariant when extreme candidates are added");
        Equal(rankWithoutExt[0].CandidateId, rankWithExt[0].CandidateId,
            "Ranking order of existing candidates is invariant to adding dominated/extreme candidates");

        // =====================================================================
        // #150 CA-09.06: Simple dynamic transitions & TransientSimulationRunner integration
        // =====================================================================
        var indoorEnv = new ClothingPhysicsEnvironment(22.0, 22.0, 45.0, 0.15, 0.0);
        var coldOutdoorEnv = new ClothingPhysicsEnvironment(-4.0, -6.0, 70.0, 4.5, briskWalk.NominalWalkingSpeedMs);
        var noFootwearPool = basePoolVariants.Where(variant => catalog.GetEntry(variant.ArchetypeId).Archetype.Family != GarmentFamily.Footwear).ToArray();
        var noFootwearSpec = new OptimizationConstraintSpec(AvailabilityScenario.Resolve(catalog, noFootwearPool, openProfile, instant),
            eligibilityGate: EligibilityGateMode.ResearchCheckpointFixtureOnly);
        var noFootwearOptions = new CandidateSearchOptions(MaxGeneratedCandidates: 8,
            LocalOptions: new LocalCombinationOptions(RequireFootwear: true));
        var noFootwearResult = OutfitOptimizationPipeline.Optimize(new OutfitOptimizationRequest(
            catalog, noFootwearSpec, [new("indoors", 600, indoorEnv, office)], stamp, SearchOptions: noFootwearOptions));
        True(noFootwearResult.Primary is null && noFootwearResult.Infeasibility?.Stage == InfeasibilityStage.NoValidLocalCombination &&
             noFootwearResult.Infeasibility.BlockingReasons.Any(reason => reason.Contains("Required footwear", StringComparison.Ordinal)),
            "Neither socks nor an empty footwear choice can fulfill required footwear");
        var activityOnly = CandidateSearchEngine.SearchAndPrune(catalog, noFootwearSpec,
            [new("active", 600, indoorEnv, running)], stamp, options: new CandidateSearchOptions(MaxGeneratedCandidates: 8));
        True(activityOnly.ShortlistedForFullSimulation.Count == 0 &&
             activityOnly.RejectedEvaluations.Any(eval => eval.Compatibility.HardViolations.Any(v => v.RuleId == "context.hard.activity_footwear")),
            "High-exertion activity rejects the absence of footwear even without a generation rule");
        ExpectClothingException<ArgumentException>(() => CandidateSearchEngine.SearchAndPrune(catalog, openSpec,
            [new("unknown", 600, indoorEnv, office, instant, "missing-context")], stamp),
            "A phase-specific context cannot be ignored when a saved profile is missing");
        var transitionPhases = new[]
        {
            new OptimizationPhaseSpec("indoor-start", 600, indoorEnv, office),
            new OptimizationPhaseSpec("cold-commute", 1200, coldOutdoorEnv, briskWalk),
            new OptimizationPhaseSpec("indoor-arrive", 600, indoorEnv, office)
        };

        var winterKit = LocalCombinationGenerator.InstantiateCanonical(catalog,
        [
            VariantGeometryResolver.TryResolve(catalog, "base.thermal_top_mid").Variant!,
            VariantGeometryResolver.TryResolve(catalog, "outer.winter_parka_mid").Variant!,
            VariantGeometryResolver.TryResolve(catalog, "trousers.jeans_mid").Variant!,
            VariantGeometryResolver.TryResolve(catalog, "socks.crew_cotton").Variant!,
            VariantGeometryResolver.TryResolve(catalog, "footwear.chelsea_boots").Variant!,
            VariantGeometryResolver.TryResolve(catalog, "acc.beanie_light").Variant!
        ]);

        var schedule = DynamicTransitionPlanner.Plan(catalog, winterKit, transitionPhases);
        True(schedule.IsValid, $"Planned multi-phase indoor-outdoor-indoor schedule is valid ({string.Join("; ", schedule.Errors)})");
        True(schedule.Summary.TotalLayersDonned > 0 && schedule.Summary.TotalLayersDoffed > 0,
            "DynamicTransitionPlanner doffs removable outerwear/accessories indoors and dons them outdoors");

        var simPhases = DynamicTransitionPlanner.BuildTransientSimulationPhases(
            catalog, schedule, transitionPhases, timeStepSec: 60.0, out var worstPhys, out var physReasons);
        Equal(PhysicsApplicabilityStatus.ResearchOnly, worstPhys,
            $"Transition schedule produces valid coupled physics phases: {string.Join("; ", physReasons)}");
        var transSim = TransientSimulationRunner.Run(simPhases, capabilitiesByInstance: schedule.CapabilitiesByInstance);
        Equal(2400.0, transSim.TotalDurationSec, "TransientSimulationRunner executes planned multi-phase schedule cleanly");

        var parka = winterKit.Single(g => g.Variant.ArchetypeId == "outer.winter_parka_mid");
        var phasedPool = winterKit.Where(g => g.Variant.ArchetypeId != "acc.beanie_light").Select(g => g.Variant).ToArray();
        var weatherPhases = new OptimizationPhaseSpec[]
        {
            new("indoor", 600, indoorEnv, office, instant, "indoors"),
            new("outdoor", 1200, coldOutdoorEnv, briskWalk, instant.AddMinutes(10), "outdoors")
        };
        var phaseProfile = new ClothingAvailabilityProfile("Phase policy", catalog.Version,
            new AvailabilityRuleSet("phase-profile", "1", []),
            [
                new("indoors", "1", [new("no-parka", AvailabilityRuleKind.Exclude, new(parka.Variant.ArchetypeId))]),
                new("outdoors", "1", [new("need-parka", AvailabilityRuleKind.Require, new(parka.Variant.ArchetypeId))])
            ]);
        var phasedBase = AvailabilityScenario.Resolve(catalog, phasedPool, phaseProfile, instant);
        var phaseSpec = new OptimizationConstraintSpec(phasedBase, eligibilityGate: EligibilityGateMode.ResearchCheckpointFixtureOnly,
            savedProfile: phaseProfile);
        var phasedSearch = CandidateSearchEngine.SearchAndPrune(catalog, phaseSpec, weatherPhases, stamp,
            options: noFootwearOptions);
        var phasedCandidate = phasedSearch.ShortlistedForFullSimulation.First();
        var phasedParka = phasedCandidate.KitGarments.Single(g => g.Variant.ArchetypeId == parka.Variant.ArchetypeId);
        Equal(WearStatus.Carried, phasedCandidate.Schedule.PhaseStates[0].StatesByInstance[phasedParka.InstanceId].Status,
            "Indoor preset excludes worn parka");
        Equal(WearStatus.Worn, phasedCandidate.Schedule.PhaseStates[1].StatesByInstance[phasedParka.InstanceId].Status,
            "Outdoor preset requires the parka to be donned");

        var temporary = new TemporaryAvailability(
            new AvailabilityRuleSet("travel", "1", [new("no-parka", AvailabilityRuleKind.Exclude, new(parka.Variant.ArchetypeId))]),
            instant.AddMinutes(10), instant.AddHours(1));
        var travelSpec = new OptimizationConstraintSpec(phasedBase, eligibilityGate: EligibilityGateMode.ResearchCheckpointFixtureOnly,
            savedProfile: phaseProfile, temporaryAvailability: temporary);
        var blockedTrip = OutfitOptimizationPipeline.Optimize(new OutfitOptimizationRequest(catalog, travelSpec, weatherPhases, stamp));
        True(blockedTrip.Infeasibility?.Stage == InfeasibilityStage.PreflightAvailability &&
             blockedTrip.Infeasibility.BlockingReasons.Any(reason => reason.Contains("Phase 'outdoor'", StringComparison.Ordinal) &&
                 reason.Contains("travel", StringComparison.Ordinal)), "Temporary exclusion conflicts with the later phase before search");
        ExpectClothingException<ArgumentException>(() => CandidateSearchEngine.SearchAndPrune(catalog, travelSpec,
            [new("crosses-window", 1200, indoorEnv, office, instant, "indoors")], stamp),
            "A phase spanning an availability change cannot be evaluated against just its start");

        var phaseTuples = weatherPhases.Select(p => (p.PhaseId, p.DurationSec, p.Environment, p.Activity)).ToArray();
        var phaseCache = new FastEvaluationCache(8);
        var withStates = new FastBatchCandidate("per-phase", phasedCandidate.KitGarments, null, phaseTuples,
            phasedCandidate.Schedule.PhaseStates);
        var fixedState = withStates with
        {
            PhaseStates = [phasedCandidate.Schedule.PhaseStates[1], phasedCandidate.Schedule.PhaseStates[1]]
        };
        var actualFast = FastBatchEvaluator.EvaluateBatch(catalog, [withStates], stamp, cache: phaseCache);
        var fixedFast = FastBatchEvaluator.EvaluateBatch(catalog, [fixedState], stamp, cache: phaseCache);
        var repeatFast = FastBatchEvaluator.EvaluateBatch(catalog, [withStates], stamp, cache: phaseCache);
        True(actualFast.CacheMisses == 1 && fixedFast.CacheMisses == 1 && repeatFast.CacheHits == 1 &&
             actualFast.Results[0].Estimate.PredictedTSkinMeanC != fixedFast.Results[0].Estimate.PredictedTSkinMeanC,
            "The fast model and cache distinguish changes to just one phase's clothing state");

        // Explicit invalid transition: carrying a non-removable base layer or exceeding MaxCarriedItems
        var jeansInstance = winterKit.Single(g => g.Variant.ArchetypeId == "trousers.jeans_mid");
        var badStateDict = schedule.PhaseStates[0].StatesByInstance.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        badStateDict[jeansInstance.InstanceId] = new GarmentState(jeansInstance.InstanceId, WearStatus.Carried);
        var invalidSchedule = DynamicTransitionPlanner.ValidateExplicitSchedule(
            catalog, winterKit, [schedule.PhaseStates[0], new OutfitState(badStateDict)]);
        True(!invalidSchedule.IsValid, "ValidateExplicitSchedule rejects doffing non-removable garments in transit");

        // =====================================================================
        // #148, #151, #152, #153: End-to-end progressive pipeline, near-neighbors, Pareto,
        // explanations, cancellation, and exhaustive small-space benchmark
        // =====================================================================
        var dataset = ReferenceSimulationDataset.GenerateDefaultV1(catalog);
        var calReport = FastModelCalibrator.Calibrate(dataset);
        var calibration = calReport.Parameters;

        var optFixturePath = Path.Combine(RepoRoot(), "tests", "fixtures", "clothing-advisor", "optimization-v1", "optimization-spec-v1.json");
        True(File.Exists(optFixturePath), $"CA-09 optimization fixture exists at {optFixturePath}");
        using var optDoc = JsonDocument.Parse(File.ReadAllText(optFixturePath));
        var benchTargets = optDoc.RootElement.GetProperty("benchmarkTargets");

        // 1. Fail-closed production check in full pipeline (#145, #153, #197)
        var prodOnlySpec = new OptimizationConstraintSpec(
            openAvail,
            context: new ContextualAppropriatenessSpec(activity: briskWalk),
            eligibilityGate: EligibilityGateMode.ProductionFailClosed);
        var productionProgress = new List<OptimizationProgressSnapshot>();
        var prodResult = OutfitOptimizationPipeline.Optimize(new OutfitOptimizationRequest(
            catalog, prodOnlySpec, [new OptimizationPhaseSpec("p1", 1200, coldOutdoorEnv, briskWalk)],
            stamp, FastCalibration: calibration,
            SearchOptions: new CandidateSearchOptions(MaxGeneratedCandidates: 24, ShortlistTopK: 4, LocalOptions: new LocalCombinationOptions(RequireFootwear: true))),
            new SynchronousProgress<OptimizationProgressSnapshot>(productionProgress.Add));
        Equal(OptimizationStatus.Infeasible, prodResult.Status,
            "Full pipeline fails closed under default ProductionFailClosed when physiology returns ResearchOnly");
        Equal(InfeasibilityStage.PhysiologicalRiskGate, prodResult.Infeasibility!.Stage,
            "Fail-closed pipeline reports PhysiologicalRiskGate infeasibility stage");
        True(!prodResult.IsProductionEligible, "Infeasible production result is not production-eligible");
        True(productionProgress.Any(s => s.Stage == OptimizationStage.FastScreeningComplete) &&
             productionProgress.All(s => s.ProvisionalPrimary is null), "Fast candidates are not surfaced as a production recommendation");

        // 2. End-to-end progressive research-mode optimization (#153, #151, #152)
        var stagesSeen = new List<OptimizationStage>();
        var progress = new SynchronousProgress<OptimizationProgressSnapshot>(s => stagesSeen.Add(s.Stage));

        var researchSpec = new OptimizationConstraintSpec(
            openAvail,
            context: new ContextualAppropriatenessSpec(activity: briskWalk),
            eligibilityGate: EligibilityGateMode.ResearchCheckpointFixtureOnly);

        var coolEnv = new ClothingPhysicsEnvironment(10.0, 10.0, 65.0, 2.0, briskWalk.NominalWalkingSpeedMs);
        var conditioning = new TransientSimulationPhase("conditioning", 300,
            Jos3StepInput.Uniform(22, 22, 50, 0.1, 0.5));
        var optResult = OutfitOptimizationPipeline.Optimize(
            new OutfitOptimizationRequest(
                catalog, researchSpec, [new OptimizationPhaseSpec("commute", 1800, coolEnv, briskWalk)],
                stamp, FastCalibration: calibration,
                SearchOptions: new CandidateSearchOptions(
                    MaxGeneratedCandidates: 96, ShortlistTopK: 16, SecondaryObjectiveRetentionCount: 4,
                    LocalOptions: new LocalCombinationOptions(RequireFootwear: true)),
                PreConditioningPhase: conditioning),
            progress: progress);

        Equal(OptimizationStatus.Feasible, optResult.Status, "End-to-end optimization succeeds in research checkpoint mode");
        True(!optResult.IsProductionEligible, "Research checkpoint optimization explicitly marks IsProductionEligible = false");
        True(optResult.Primary is not null && optResult.Primary.IsFullSimulation, "Primary recommendation is verified by full JOS-3 simulation");
        Equal(30.0, optResult.Primary!.FullComfortReport!.Duration!.TotalDurationMinutes,
            "Unstated conditioning state does not abort verification or enter the integrated exposure duration");
        Equal(ObjectiveWeights.DefaultV1, optResult.AppliedWeights!, "Ranking policy weights are retained with the result");
        Equal(RankingScaleSpec.DefaultV1, optResult.AppliedScales!, "Ranking scale values are retained with the result");
        Equal(ParetoSelectionPolicy.DefaultV1, optResult.AppliedParetoPolicy!, "Effective alternative policy is retained");
        var impossibleState = new OutfitState(new Dictionary<string, GarmentState> { ["other-kit"] = new("other-kit", WearStatus.Worn) });
        var failedConditioning = OutfitOptimizationPipeline.Optimize(new OutfitOptimizationRequest(catalog, researchSpec,
            [new("commute", 600, coolEnv, briskWalk)], stamp,
            SearchOptions: new CandidateSearchOptions(MaxGeneratedCandidates: 8),
            PreConditioningPhase: conditioning with { OutfitState = impossibleState }));
        True(failedConditioning.Infeasibility?.Stage == InfeasibilityStage.FullSimulationUnsupported &&
             failedConditioning.Infeasibility.BlockingReasons.Any(reason => reason.Contains("conditioning", StringComparison.Ordinal)),
            "Incompatible conditioning state is reported with the phase and candidate instead of aborting the batch");
        True(stagesSeen.Contains(OptimizationStage.PreflightComplete) &&
             stagesSeen.Contains(OptimizationStage.FastScreeningComplete) &&
             stagesSeen.Contains(OptimizationStage.FullSimulationComplete),
            "Progressive pipeline reports Preflight, FastScreening, and FullSimulation stages");

        // Determinism check (repeat call yields identical primary & ordering)
        var optResultRepeat = OutfitOptimizationPipeline.Optimize(
            new OutfitOptimizationRequest(
                catalog, researchSpec, [new OptimizationPhaseSpec("commute", 1800, coolEnv, briskWalk)],
                stamp, FastCalibration: calibration,
                SearchOptions: new CandidateSearchOptions(
                    MaxGeneratedCandidates: 96, ShortlistTopK: 16, SecondaryObjectiveRetentionCount: 4,
                    LocalOptions: new LocalCombinationOptions(RequireFootwear: true)),
                PreConditioningPhase: conditioning));
        Equal(optResult.Primary!.CompositionKey, optResultRepeat.Primary!.CompositionKey,
            "Optimization pipeline produces deterministic primary recommendation across repeated runs");

        // Near-neighbor invariants (#151)
        var nnKeys = optResult.NearNeighbors.Select(n => n.Candidate.CompositionKey).ToList();
        True(nnKeys.Count <= NearNeighborPolicy.DefaultV1.MaxAlternatives, "Near-neighbor count respects configured cap");
        Equal(nnKeys.Count, nnKeys.Distinct(StringComparer.Ordinal).Count(), "Near-neighbors are deduplicated by composition");
        True(!nnKeys.Contains(optResult.Primary.CompositionKey, StringComparer.Ordinal), "Primary is not duplicated in near-neighbors");
        foreach (var nn in optResult.NearNeighbors)
        {
            True(nn.WeightedObjectiveDistance <= NearNeighborPolicy.DefaultV1.MaxWeightedObjectiveDistance + 1e-9,
                "Every near-neighbor is within weighted objective distance tolerance");
            True(nn.CompositeScoreDelta <= NearNeighborPolicy.DefaultV1.MaxCompositeScoreDelta + 1e-9,
                "Every near-neighbor is within scalar quality tolerance");
        }

        // Pareto & explanation invariants (#152)
        var paretoKeys = optResult.ParetoAlternatives.Select(p => p.Candidate.CompositionKey).ToList();
        True(paretoKeys.Count <= ParetoSelectionPolicy.DefaultV1.MaxParetoAlternatives, "Pareto trade-off count respects configured cap");
        Equal(paretoKeys.Count, paretoKeys.Distinct(StringComparer.Ordinal).Count(), "Pareto alternatives are deduplicated by composition");
        True(!paretoKeys.Any(k => k == optResult.Primary.CompositionKey || nnKeys.Contains(k, StringComparer.Ordinal)),
            "Pareto trade-offs are strictly distinct by composition from primary and near-neighbors");

        var frontierKeys = ParetoFrontierAnalyzer.ComputeFrontier(optResult.AllVerifiedFeasibleCandidates)
            .Select(c => c.CompositionKey).ToHashSet(StringComparer.Ordinal);
        foreach (var pa in optResult.ParetoAlternatives)
        {
            True(frontierKeys.Contains(pa.Candidate.CompositionKey), "Every returned Pareto alternative is non-dominated");
            True(pa.ImprovementOnPrimaryAxis > 0.0, "Every Pareto alternative strictly improves at least one objective vs. primary");
        }

        Equal(1 + optResult.NearNeighbors.Count + optResult.ParetoAlternatives.Count, optResult.Explanations.Count,
            "Structured explanations cover primary, all near-neighbors, and all Pareto alternatives");
        True(optResult.Explanations.All(e => !string.IsNullOrWhiteSpace(e.Summary) && e.Caveats.Count > 0),
            "Every explanation has a non-empty summary and explicit research/uncertainty caveats");

        var baselineVector = new ObjectiveVector(0.30, 0.30, 0.30, 0.40, 0.40, 0.30, 0.30);
        var fixturePrimary = scoredA1 with { NormalizedObjectives = baselineVector, CompositeScore = 0.32 };
        var fixtureNear = scoredB1 with { NormalizedObjectives = baselineVector with { Mass = 0.43 }, CompositeScore = 0.33 };
        var fixturePareto = MultiObjectiveRanker.ScoreCandidate("tradeoff", winterKit, null, rainEval, rawB, true, false) with
        {
            NormalizedObjectives = baselineVector with { Mass = 0.16, GlobalDiscomfort = 0.66 }, CompositeScore = 0.46
        };
        var fixtureCandidates = new[] { fixturePrimary, fixtureNear, fixtureNear with { CandidateId = "duplicate" }, fixturePareto };
        var knownNeighbors = AlternativeSelector.SelectNearNeighbors(fixturePrimary, fixtureCandidates);
        Equal(fixtureNear.CandidateId, knownNeighbors.Single().Candidate.CandidateId, "A distinct nearby outfit is returned once");
        var knownPareto = ParetoFrontierAnalyzer.SelectDiverseTradeOffs(fixturePrimary, fixtureCandidates, knownNeighbors).Single();
        Equal(fixturePareto.CandidateId, knownPareto.Candidate.CandidateId, "Mass improvement survives Pareto filtering");
        var knownExplanation = RecommendationExplainer.ExplainParetoTradeOff(fixturePrimary, knownPareto);
        True(knownExplanation.DominantTradeOffAxis == ObjectiveAxis.Mass && knownExplanation.AddedVariantKeys.Count > 0 &&
             knownExplanation.NormalizedObjectiveDeltasVsPrimary[ObjectiveAxis.GlobalDiscomfort] > 0,
            "Trade-off explanations identify the added garments, improvement, and cost");
        var safetyOnlyReport = new ComfortAssessmentReport(Jos3Solver.CurrentModelVersion, "risk-v1", researchSafe, null, null,
            new(false, true, [new("comp.blocked_by_safety_gate", null, BodySide.Midline, 0, 0, "Research policy")]),
            null, null, [], ProvenanceTier.D, []);
        var safetyOnlyRaw = MultiObjectiveRanker.ComputeRawObjectivesFromFull(catalog, dryOutfit, safetyOnlyReport);
        Equal(1.5, safetyOnlyRaw.LocalDiscomfort, "A policy block alone contributes no local compensation penalty");
        True(!RecommendationExplainer.ExplainPrimary(fixturePrimary with { FullComfortReport = safetyOnlyReport })
            .Caveats.Any(caveat => caveat.Contains("body segment", StringComparison.Ordinal)),
            "Explanations do not invent a local violation when compensation is blocked by policy alone");

        // Cancellation propagation check (#153)
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        ExpectClothingException<OperationCanceledException>(() =>
            OutfitOptimizationPipeline.Optimize(
                new OutfitOptimizationRequest(catalog, researchSpec, [new OptimizationPhaseSpec("p1", 600, coolEnv, briskWalk)], stamp),
                cancellationToken: cts.Token),
            "Optimization pipeline propagates CancellationToken cleanly");
        using var midRun = new CancellationTokenSource();
        var interrupted = new List<OptimizationStage>();
        var cancelAfterFast = new SynchronousProgress<OptimizationProgressSnapshot>(snapshot =>
        {
            interrupted.Add(snapshot.Stage);
            if (snapshot.Stage == OptimizationStage.FastScreeningComplete)
                midRun.Cancel();
        });
        ExpectClothingException<OperationCanceledException>(() => OutfitOptimizationPipeline.Optimize(
            new OutfitOptimizationRequest(catalog, researchSpec, [new("phase", 600, coolEnv, briskWalk)], stamp,
                SearchOptions: new CandidateSearchOptions(MaxGeneratedCandidates: 12)), cancelAfterFast, midRun.Token),
            "Cancellation after fast screening stops full verification");
        True(interrupted.Contains(OptimizationStage.FastScreeningComplete) && !interrupted.Contains(OptimizationStage.FullSimulationComplete),
            "Cancellation regression reaches the fast stage and emits no full completion");

        // 3. Exhaustive small-space benchmark (#148)
        var bench = OptimizationBenchmarkRunner.RunSmallSpaceBenchmark(calibration, catalog, shortlistTopK: 8);
        foreach (var sc in bench.Scenarios)
            Console.WriteLine($"CA-09 {sc.ScenarioId}: exhaustive {sc.ExhaustiveGeneratedCount}, feasible {sc.ExhaustiveFeasibleCount}, shortlisted {sc.ShortlistedCount}, lost generation/constraints/shortlist/verification {sc.ReferenceFeasibleLostAtGeneration}/{sc.ReferenceFeasibleLostAtConstraintFiltering}/{sc.ReferenceFeasibleLostAtShortlist}/{sc.ReferenceFeasibleLostAtVerification}, top1={sc.TrueTop1Recalled}, top3={sc.TrueTop3RecallRate:P0}, regret={sc.PrimaryCompositeScoreRegret:F4}.");
        True(bench.Scenarios.Count == benchTargets.GetProperty("exhaustiveScenarioCount").GetInt32() &&
             bench.Scenarios.All(s => s.ExhaustiveGeneratedCount == benchTargets.GetProperty("referenceKitsPerScenario").GetInt32()) &&
             bench.Scenarios.Any(s => s.ScenarioId == "wx.phased_asymmetric" && s.ExhaustiveFeasibleCount > 0),
            "Benchmarks exhaust independently specified spaces, including a phased rare-variant fixture");
        True(bench.Scenarios.All(s => s.ReferenceFeasibleLostAtGeneration == 0 &&
             s.ReferenceFeasibleLostAtConstraintFiltering == 0 && s.ReferenceFeasibleLostAtVerification == 0) &&
             bench.Scenarios.Any(s => s.ReferenceFeasibleLostAtShortlist > 0),
            "The fixtures measure real shortlist pruning independently of any upstream misses");
        True(bench.Scenarios.All(s => s.ExhaustiveFeasibleCount > 0), "Every CA-09 benchmark regime has feasible outfits");
        True(bench.MeanTop1RecallRate >= benchTargets.GetProperty("minMeanTop1RecallRate").GetDouble(),
            $"CA-09 small-space Top-1 recall ({bench.MeanTop1RecallRate:P0}) meets target");
        True(bench.MeanTop3RecallRate >= benchTargets.GetProperty("minMeanTop3RecallRate").GetDouble(),
            $"CA-09 small-space Top-3 recall ({bench.MeanTop3RecallRate:P0}) meets target");
        True(bench.MaxCompositeScoreRegret <= benchTargets.GetProperty("maxCompositeScoreRegret").GetDouble(),
            $"CA-09 small-space max composite score regret ({bench.MaxCompositeScoreRegret:F4}) within bound");
        Console.WriteLine($"CA-09 small-space benchmark: Top-1 recall {bench.MeanTop1RecallRate:P0}, Top-3 recall {bench.MeanTop3RecallRate:P0}, max regret {bench.MaxCompositeScoreRegret:F4}, speedup {bench.OverallNetSpeedupFactor:F2}x.");
    }

    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }
}

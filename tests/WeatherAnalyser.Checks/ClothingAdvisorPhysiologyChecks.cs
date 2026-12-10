using System.IO;
using System.Text.Json;
using WeatherAnalyser.Core.ClothingAdvisor;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

internal static partial class Program
{
    private static void ClothingAdvisorPhysiologyChecks()
    {
        var repoRoot = FindRepoRoot();

        // ------------------------------------------------------------------
        // #116 CA-05.04: Optional anthropometry defaults & range validation
        // ------------------------------------------------------------------
        var refAdult = AnthropometryProfile.ReferenceAdultV1;
        Equal("ref-adult-v1", refAdult.ProfileId, "Default anthropometry profile ID");
        True(Math.Abs(refAdult.ComputeTotalBsaM2() - 1.868970) < 1e-5, "ref-adult-v1 DuBois BSA matches sci-spec-v1");

        var customFemale = new AnthropometryProfile("custom-female", 1.63, 58.0, 24.0, 42, BiologicalSex.Female);
        True(customFemale.ComputeTotalBsaM2() < refAdult.ComputeTotalBsaM2(), "Smaller custom anthropometry reduces BSA");
        ExpectClothingException<ArgumentOutOfRangeException>(
            () => new AnthropometryProfile("bad-height", 0.4, 70.0, 15.0, 25),
            "AnthropometryProfile rejects out-of-range height");

        // ------------------------------------------------------------------
        // #115 CA-05.03: Activity and MET catalog
        // ------------------------------------------------------------------
        var activities = ActivityCatalog.DefaultV1;
        Equal("activities-v1", activities.Version, "Activity catalog version");
        True(activities.Activities.Count >= 10, "Activity catalog defines core activity levels");
        var desk = activities.Get("act.office_sedentary");
        var briskWalk = activities.Get("act.brisk_walk");
        True(Math.Abs(desk.MetabolicRateWPerM2 - desk.MetabolicRateMet * SiQuantity.MetToWPerM2) < 1e-9,
            "Activity W/m2 matches exact MET conversion");
        True(Math.Abs(ActivityCatalog.InterpolatePar(desk, briskWalk, 0.5) - 0.5 * (desk.PhysicalActivityRatio + briskWalk.PhysicalActivityRatio)) < 1e-9,
            "Activity PAR interpolation is exact");

        // ------------------------------------------------------------------
        // #113, #118, #120: Pure-C# JOS-3 parity against all 5 reference-benchmarks.json cases
        // ------------------------------------------------------------------
        var casesPath = Path.Combine(repoRoot, "tools", "thermal-spike", "cases.json");
        var benchPath = Path.Combine(repoRoot, "tests", "fixtures", "clothing-advisor", "sci-spec-v1", "reference-benchmarks.json");
        using var casesDoc = JsonDocument.Parse(File.ReadAllText(casesPath));
        using var benchDoc = JsonDocument.Parse(File.ReadAllText(benchPath));

        var tol = benchDoc.RootElement.GetProperty("tolerances");
        double tolCore = tol.GetProperty("tCoreC").GetDouble();
        double tolSkinMean = tol.GetProperty("tSkinMeanC").GetDouble();
        double tolSkinSeg = tol.GetProperty("tSkinSegmentC").GetDouble();
        double tolWet = tol.GetProperty("wetMean").GetDouble();
        double tolFlux = tol.GetProperty("heatFluxW").GetDouble();

        var benchById = benchDoc.RootElement.GetProperty("cases")
            .EnumerateArray()
            .ToDictionary(c => c.GetProperty("id").GetString()!, c => c, StringComparer.Ordinal);

        IReadOnlyList<TransientSimulationPhase>? transientPhasesForConv = null;

        foreach (var caseEl in casesDoc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var caseId = caseEl.GetProperty("id").GetString()!;
            var phases = BuildPhasesFromCase(caseEl, 60.0);
            if (caseId == "transient_indoor_outdoor_90m")
                transientPhasesForConv = phases;

            var sim = TransientSimulationRunner.Run(phases, refAdult, recordTrajectory: caseId == "transient_indoor_outdoor_90m");
            var actual = sim.FinalStep;
            CheckReference(benchById[caseId], actual, caseId);
            if (caseId == "transient_indoor_outdoor_90m")
            {
                foreach (var checkpoint in benchDoc.RootElement.GetProperty("transientCheckpoints").EnumerateArray())
                {
                    int minute = checkpoint.GetProperty("elapsedMin").GetInt32();
                    var step = sim.Trajectory[minute - 1];
                    AssertWithin(minute * 60, step.ElapsedTimeSec, 1e-6, "Oracle checkpoint elapsed time");
                    CheckReference(checkpoint, step, $"{caseId} at {minute} min");
                }
            }

            if (caseId == "asymmetric_cold_left_hand_60m")
            {
                True(actual.TSkinBySegmentC[PhysiologicalSegmentId.LHand] < actual.TSkinBySegmentC[PhysiologicalSegmentId.RHand] - 10.0,
                    "Asymmetric bare left hand cools >10 C below gloved right hand");
                True(actual.TSkinBySegmentC[PhysiologicalSegmentId.LArm] < actual.TSkinBySegmentC[PhysiologicalSegmentId.RArm],
                    "Venous return cools LArm relative to RArm");
            }
        }

        var chamber = casesDoc.RootElement.GetProperty("chamberComparison");
        var chamberReference = benchDoc.RootElement.GetProperty("chamberComparison");
        var chamberPhases = BuildPhasesFromCase(chamber, 60);
        var chamberRuns = chamber.GetProperty("subjects").EnumerateArray().Select((subject, index) =>
        {
            var profile = new AnthropometryProfile($"chamber-{index + 1}",
                subject.GetProperty("heightM").GetDouble(), subject.GetProperty("weightKg").GetDouble(),
                subject.GetProperty("fatPct").GetDouble(), subject.GetProperty("ageYears").GetInt32(),
                subject.GetProperty("sex").GetString() == "male" ? BiologicalSex.Male : BiologicalSex.Female,
                subject.GetProperty("ci").GetDouble());
            return TransientSimulationRunner.Run(chamberPhases, profile).Trajectory.ToDictionary(s => s.ElapsedTimeSec);
        }).ToArray();
        int conditioningMinutes = chamber.GetProperty("conditioningMin").GetInt32();
        var chamberErrors = chamberReference.GetProperty("points").EnumerateArray().Select(point =>
        {
            double elapsed = (conditioningMinutes + point.GetProperty("measurementMin").GetInt32()) * 60.0;
            double meanSkin = chamberRuns.Average(run => run[elapsed].TSkinMeanC);
            double pelvisCore = chamberRuns.Average(run => run[elapsed].TCoreBySegmentC[PhysiologicalSegmentId.Pelvis]);
            AssertWithin(point.GetProperty("simulatedMeanSkinC").GetDouble(), meanSkin, tolSkinMean, "Chamber port parity: mean skin");
            AssertWithin(point.GetProperty("simulatedPelvisCoreC").GetDouble(), pelvisCore, tolCore, "Chamber port parity: pelvis core");
            return (Skin: meanSkin - point.GetProperty("observedMeanSkinC").GetDouble(),
                Core: pelvisCore - point.GetProperty("observedRectalC").GetDouble());
        }).ToArray();
        double skinRmse = Math.Sqrt(chamberErrors.Average(e => e.Skin * e.Skin));
        double coreRmse = Math.Sqrt(chamberErrors.Average(e => e.Core * e.Core));
        Console.WriteLine($"Clothing chamber diagnostic: mean skin RMSE {skinRmse:0.000} °C, pelvis core versus rectal RMSE {coreRmse:0.000} °C ({chamberErrors.Length} observations).");

        void CheckReference(JsonElement expected, Jos3StepOutput actual, string caseId)
        {
            AssertWithin(expected.GetProperty("tCoreHeadC").GetDouble(), actual.TCoreBySegmentC[PhysiologicalSegmentId.Head], tolCore, $"{caseId} tCoreHeadC");
            AssertWithin(expected.GetProperty("tCoreChestC").GetDouble(), actual.TCoreBySegmentC[PhysiologicalSegmentId.Chest], tolCore, $"{caseId} tCoreChestC");
            AssertWithin(expected.GetProperty("tCorePelvisC").GetDouble(), actual.TCoreBySegmentC[PhysiologicalSegmentId.Pelvis], tolCore, $"{caseId} tCorePelvisC");
            AssertWithin(expected.GetProperty("tCentralBloodC").GetDouble(), actual.TCentralBloodC, tolCore, $"{caseId} tCentralBloodC");
            AssertWithin(expected.GetProperty("tSkinMeanC").GetDouble(), actual.TSkinMeanC, tolSkinMean, $"{caseId} tSkinMeanC");
            AssertWithin(expected.GetProperty("wetMean").GetDouble(), actual.WetMean, tolWet, $"{caseId} wetMean");
            AssertWithin(expected.GetProperty("qThermogenesisTotalW").GetDouble(), actual.QThermogenesisTotalW, tolFlux, $"{caseId} qThermogenesisTotalW");
            AssertWithin(expected.GetProperty("qWorkW").GetDouble(), actual.QWorkW, tolFlux, $"{caseId} qWorkW");
            AssertWithin(expected.GetProperty("qRespirationW").GetDouble(), actual.QRespirationW, tolFlux, $"{caseId} qRespirationW");
            AssertWithin(expected.GetProperty("qSkinSensibleW").GetDouble(), actual.QSkinSensibleW, tolFlux, $"{caseId} qSkinSensibleW");
            AssertWithin(expected.GetProperty("qSkinLatentW").GetDouble(), actual.QSkinLatentW, tolFlux, $"{caseId} qSkinLatentW");
            AssertWithin(expected.GetProperty("netHeatStorageW").GetDouble(), actual.NetHeatStorageW, tolFlux, $"{caseId} netHeatStorageW");

            var expSkin = expected.GetProperty("tSkinBySegmentC");
            foreach (var segId in Enum.GetValues<PhysiologicalSegmentId>())
            {
                AssertWithin(
                    expSkin.GetProperty(segId.ToString()).GetDouble(),
                    actual.TSkinBySegmentC[segId],
                    tolSkinSeg,
                    $"{caseId} tSkin[{segId}]");
            }

            AssertWithin(0.0, actual.ImplicitEnergyBalanceResidualW!.Value, 1e-5, $"{caseId} implicit energy balance");
        }

        // ------------------------------------------------------------------
        // #119 CA-05.07: Time-step convergence (10 s vs 5 s meets sci-spec-v1 targets) & pre-conditioning
        // ------------------------------------------------------------------
        True(transientPhasesForConv is not null, "Loaded transient_indoor_outdoor_90m phases");
        var conv10vs5 = TransientSimulationRunner.EvaluateConvergence(transientPhasesForConv!, 10.0, 5.0, refAdult);
        True(conv10vs5.MeetsSciSpecTargets,
            $"10s vs 5s transient convergence meets sci-spec-v1 targets (core={conv10vs5.MaxCoreDiffC:0.000}, mean={conv10vs5.MaxMeanSkinDiffC:0.000}, seg={conv10vs5.MaxSegmentSkinDiffC:0.000})");

        // Pre-conditioning check: 30m cold pre-conditioning lowers initial skin temp vs unconditioned start
        var neutralPhase = new TransientSimulationPhase("neutral", 600.0, Jos3StepInput.Uniform(22.0, 22.0, 50.0, 0.1, 0.5, 1.2, BodyPosture.Sitting, 60.0));
        var coldPre = new TransientSimulationPhase("cold-pre", 1800.0, Jos3StepInput.Uniform(5.0, 5.0, 60.0, 1.5, 0.5, 1.2, BodyPosture.Standing, 60.0));
        var uncond = TransientSimulationRunner.Run([neutralPhase], refAdult, recordTrajectory: false);
        var precond = TransientSimulationRunner.Run([neutralPhase], refAdult, preConditioningPhase: coldPre, recordTrajectory: false);
        True(precond.FinalStep.TSkinMeanC < uncond.FinalStep.TSkinMeanC - 1.0,
            "Cold pre-conditioning shifts starting physiological state cleanly");
        AssertWithin(600, precond.FinalStep.ElapsedTimeSec, 1e-8, "Preconditioning excluded from exposure clock");
        True(!precond.HasCompleteTrajectory, "Endpoint-only runs identify incomplete recordings");

        var shortPhases = new[] { neutralPhase with { DurationSec = 95 }, neutralPhase with { DurationSec = 25 } };
        var fractional = TransientSimulationRunner.Run(shortPhases, refAdult, preConditioningPhase: coldPre);
        True(fractional.HasCompleteTrajectory && fractional.Trajectory.Select(s => s.ElapsedTimeSec).SequenceEqual([60.0, 95.0, 120.0]),
            "Each phase consumes its full duration, including a partial step and phases shorter than dt");
        AssertWithin(120, fractional.Trajectory.Sum(s => s.TimeStepSec), 1e-8, "Recorded intervals cover the entire exposure");
        ExpectClothingException<ArgumentException>(
            () => TransientSimulationRunner.EvaluateConvergence(shortPhases, 7, 5),
            "Convergence refuses an unaligned grid");
        True(TransientSimulationRunner.EvaluateConvergence(shortPhases, 10, 5).MeetsSciSpecTargets,
            "Aligned grids include partial phase endpoints");
        ExpectClothingException<ArgumentOutOfRangeException>(
            () => TransientSimulationRunner.Run([neutralPhase with { DurationSec = 86_401 }]),
            "Excessive execution time fails before stepping");
        ExpectClothingException<ArgumentOutOfRangeException>(
            () => Jos3StepInput.Uniform(20, 20, 200, 1, 0), "Humidity rejects values above 100 percent");
        ExpectClothingException<ArgumentOutOfRangeException>(
            () => Jos3StepInput.Uniform(20, 20, 50, -4, 0), "Negative wind cannot reach the solver");
        ExpectClothingException<ArgumentOutOfRangeException>(
            () => Jos3StepInput.Uniform(20, 20, 50, 1, -1), "Negative clo cannot reach the solver");
        ExpectClothingException<ArgumentException>(
            () => new Jos3StepInput(Jos3StepInput.Fill(20), Jos3StepInput.Fill(20), Jos3StepInput.Fill(50),
                Jos3StepInput.Fill(1), Jos3StepInput.Fill(0), evaporativeMode: EvaporativeCouplingMode.ExplicitLocalEvaporativeResistance),
            "Explicit evaporative mode requires all local resistances");

        // ------------------------------------------------------------------
        // #117 CA-05.05: Coupled CA-03 + CA-04 + CA-05 (no double counting of I_a, ground conduction)
        // ------------------------------------------------------------------
        var catalog = DefaultModularCatalog.V1;
        var stillEnv = new ClothingPhysicsEnvironment(22.0, 22.0, 50.0, 0.1);
        var nudePhys = ClothingPhysicsEngine.Evaluate(catalog, Array.Empty<GarmentInstance>(), null, stillEnv);
        var nudeCoupled = ClothingPhysiologyCoupler.BuildCoupledStepInput(nudePhys, stillEnv, desk, 60.0, includeFootwearGroundConduction: false);
        True(nudeCoupled.ClothingInsulationClo.All(c => c < 1e-9),
            "Coupled nude outfit passes 0.0 clo to JOS-3 (zero double-counting of surface air resistance I_a)");

        // Coupled cold-snow footwear comparison: winter boots keep LFoot warmer than ballet flats
        var snowEnv = new ClothingPhysicsEnvironment(
            -5.0, -5.0, 60.0, 1.5, WalkingSpeedMs: 0.0,
            GroundContact: new GroundContactCondition(-10.0, GroundSurfaceType.PackedSnow, FootActivityMode.Standing));
        var flatShoe = new GarmentInstance("fw-flat", VariantGeometryResolver.TryResolve(catalog, "footwear.ballet_flats").Variant!, LayerSlot.Outer);
        var winterBoot = new GarmentInstance("fw-winter", VariantGeometryResolver.TryResolve(catalog, "footwear.winter_boots_mid").Variant!, LayerSlot.Outer);
        var heavySock = new GarmentInstance("sk-heavy", VariantGeometryResolver.TryResolve(catalog, "socks.merino_hiking_heavy").Variant!, LayerSlot.Base);

        var physFlats = ClothingPhysicsEngine.Evaluate(catalog, [flatShoe], null, snowEnv);
        var physBoots = ClothingPhysicsEngine.Evaluate(catalog, [heavySock, winterBoot], null, snowEnv);
        var stepFlats = ClothingPhysiologyCoupler.BuildCoupledStepInput(physFlats, snowEnv, activities.Get("act.standing_light"),
            60.0, weatherDatasetIdentity: "synthetic:snow-v1");
        var stepBoots = ClothingPhysiologyCoupler.BuildCoupledStepInput(physBoots, snowEnv, activities.Get("act.standing_light"), 60.0);
        var stepFlatsAirOnly = ClothingPhysiologyCoupler.BuildCoupledStepInput(physFlats, snowEnv,
            activities.Get("act.standing_light"), 60.0, includeFootwearGroundConduction: false);
        ExpectClothingException<ArgumentException>(
            () => ClothingPhysiologyCoupler.BuildCoupledStepInput(physFlats, snowEnv with { AirSpeedMs = 3 }, desk),
            "Coupled boundaries reject an environment different from the one used to compute conductances");
        True(stepFlats.ExtraSkinHeatLossWBySegment is null && stepFlatsAirOnly.GroundDryConductanceWPerM2K is null &&
             stepFlats.AirDryConductanceWPerM2K!.SequenceEqual(stepFlatsAirOnly.AirDryConductanceWPerM2K!),
            "Ground conduction is a separate path from the CA-04 air conductance");
        var fluxSolver = new Jos3Solver(customFemale);
        var firstSnow = fluxSolver.Step(stepFlats);
        var secondSnow = fluxSolver.Step(stepFlats);
        double expectedGround = physFlats.Segments.Values.Sum(seg => seg.GroundDryConductanceWPerM2K * seg.ReferenceBsaM2 *
            (firstSnow.TSkinBySegmentC[seg.SegmentId] - snowEnv.GroundContact!.GroundTemperatureC)) *
            customFemale.ComputeTotalBsaM2() / refAdult.ComputeTotalBsaM2();
        AssertWithin(expectedGround, secondSnow.GroundHeatLossW, 0.02, "Ground flux uses current segment temperature and custom body area");
        AssertWithin(0, secondSnow.ImplicitEnergyBalanceResidualW!.Value, 1e-5, "Coupled implicit energy balance");

        var resFlats = new Jos3Solver(refAdult).Simulate(stepFlats, 30, recordTrajectory: false);
        var resBoots = new Jos3Solver(refAdult).Simulate(stepBoots, 30, recordTrajectory: false);
        var flatsProvenance = resFlats.CoupledPhases!.Single();
        Equal(activities.Version, flatsProvenance.ActivityCatalogVersion!, "Physiology result retains activity catalog version");
        Equal(catalog.Materials.Version, flatsProvenance.MaterialsVersion!, "Physiology result retains materials version");
        Equal("synthetic:snow-v1", flatsProvenance.Versions.WeatherDatasetIdentity!, "Physiology result retains supplied weather identity");
        var phaseProvenance = TransientSimulationRunner.Run([new TransientSimulationPhase("snow", 95, stepFlats)]).CoupledPhases!.Single();
        Equal(flatsProvenance.Versions, phaseProvenance.Versions, "Transient simulation retains its phase provenance");
        True(resBoots.FinalStep.TSkinBySegmentC[PhysiologicalSegmentId.LFoot] >
             resFlats.FinalStep.TSkinBySegmentC[PhysiologicalSegmentId.LFoot] + 3.0,
            "Coupled CA-04 + JOS-3 predicts warmer foot skin temperature in winter boots than ballet flats on cold snow");

        // ------------------------------------------------------------------
        // #114 CA-05.02: BoundedPhysiologyRuntime batching, fault isolation, cancellation & recovery
        // ------------------------------------------------------------------
        using var runtime = new BoundedPhysiologyRuntime(maxWorkers: 2, maxBatchSize: 16);
        var validPhase = new TransientSimulationPhase("p1", 600.0, Jos3StepInput.Uniform(20.0, 20.0, 50.0, 0.2, 0.6, 1.4, BodyPosture.Standing, 60.0));
        var badPhase = new TransientSimulationPhase("bad", -10.0, Jos3StepInput.Uniform(20.0, 20.0, 50.0, 0.2, 0.6, 1.4, BodyPosture.Standing, 60.0));
        var garment = new OutfitState(new Dictionary<string, GarmentState> { ["jacket"] = new("jacket", WearStatus.Worn) });
        var garmentPhase = validPhase with { OutfitState = garment };
        var capabilities = new Dictionary<string, ClothingStateCapabilities> { ["jacket"] = new() };
        ExpectClothingException<ArgumentException>(() => TransientSimulationRunner.Run([garmentPhase]),
            "The initial state is checked even when it is the only phase");
        ExpectClothingException<ArgumentException>(() => TransientSimulationRunner.Run([validPhase, garmentPhase],
            capabilitiesByInstance: capabilities), "A stateful schedule cannot skip its initial outfit");
        Equal(1, runtime.ExecuteBatchAsync([new PhysiologyJobRequest("stateful", [garmentPhase],
            CapabilitiesByInstance: capabilities)]).GetAwaiter().GetResult().SucceededCount,
            "Runtime forwards garment capabilities to the transition validator");

        var batch = runtime.ExecuteBatchAsync(
        [
            new PhysiologyJobRequest("job-ok-1", [validPhase]),
            new PhysiologyJobRequest("job-bad", [badPhase]),
            new PhysiologyJobRequest("job-ok-2", [validPhase], customFemale)
        ]).GetAwaiter().GetResult();

        Equal(2, batch.SucceededCount, "Bounded runtime completes valid jobs in batch despite sibling fault");
        Equal(1, batch.FailedCount, "Bounded runtime isolates failing job");
        True(batch.Outcomes[0].IsSuccess && !batch.Outcomes[1].IsSuccess && batch.Outcomes[2].IsSuccess,
            "Batch outcomes preserve deterministic request ordering");

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        ExpectClothingException<OperationCanceledException>(
            () => runtime.ExecuteBatchAsync([new PhysiologyJobRequest("job-cancel", [validPhase])], cts.Token).GetAwaiter().GetResult(),
            "Bounded runtime honors CancellationToken immediately");

        using var queuedCancellation = new CancellationTokenSource();
        var longPhase = validPhase with { DurationSec = 86_400 };
        var queuedBatch = runtime.ExecuteBatchAsync(Enumerable.Range(0, 8)
            .Select(i => new PhysiologyJobRequest($"queued-{i}", [longPhase])).ToArray(), queuedCancellation.Token);
        queuedCancellation.Cancel();
        ExpectClothingException<OperationCanceledException>(() => queuedBatch.GetAwaiter().GetResult(),
            "Cancellation reaches an admitted batch with queued jobs");

        // Recovery after cancellation
        var recoveryBatch = runtime.ExecuteBatchAsync([new PhysiologyJobRequest("job-recover", [validPhase])]).GetAwaiter().GetResult();
        Equal(1, recoveryBatch.SucceededCount, "Bounded runtime recovers cleanly after fault and cancellation");

        var disposingRuntime = new BoundedPhysiologyRuntime(maxWorkers: 1);
        var activeBatch = disposingRuntime.ExecuteBatchAsync(
            Enumerable.Range(0, 4).Select(i => new PhysiologyJobRequest($"dispose-{i}", [validPhase])).ToArray());
        disposingRuntime.Dispose();
        Equal(4, activeBatch.GetAwaiter().GetResult().SucceededCount, "Disposal drains admitted work without invalidating the worker gate");
        ExpectClothingException<ObjectDisposedException>(
            () => disposingRuntime.ExecuteBatchAsync([new PhysiologyJobRequest("new-job", [validPhase])]).GetAwaiter().GetResult(),
            "Disposal rejects new work");
    }

    private static IReadOnlyList<TransientSimulationPhase> BuildPhasesFromCase(JsonElement caseEl, double dtSec)
    {
        var phases = new List<TransientSimulationPhase>();
        int idx = 0;
        foreach (var p in caseEl.GetProperty("phases").EnumerateArray())
        {
            double durSec = p.GetProperty("durationMin").GetDouble() * 60.0;
            double ta = p.GetProperty("taC").GetDouble();
            double tr = p.GetProperty("trC").GetDouble();
            double rh = p.GetProperty("rhPct").GetDouble();
            double va = p.GetProperty("vaMs").GetDouble();
            double par = p.GetProperty("par").GetDouble();
            var posture = p.GetProperty("posture").GetString() switch
            {
                "sitting" or "sedentary" => BodyPosture.Sitting,
                "lying" or "supine" => BodyPosture.Lying,
                _ => BodyPosture.Standing
            };

            double[] clo = new double[Jos3StepInput.SegmentCount];
            if (p.TryGetProperty("cloUniform", out var uClo))
            {
                Array.Fill(clo, uClo.GetDouble());
            }
            else
            {
                var map = p.TryGetProperty("cloBySegment", out var localMap) ? localMap : caseEl.GetProperty("cloBySegment");
                for (int i = 0; i < Jos3StepInput.SegmentCount; i++)
                    clo[i] = map.GetProperty(((PhysiologicalSegmentId)i).ToString()).GetDouble();
            }

            var input = new Jos3StepInput(
                Jos3StepInput.Fill(ta),
                Jos3StepInput.Fill(tr),
                Jos3StepInput.Fill(rh),
                Jos3StepInput.Fill(va),
                clo,
                par,
                posture,
                p.TryGetProperty("stepSeconds", out var configuredStep) ? configuredStep.GetDouble() : dtSec);
            phases.Add(new TransientSimulationPhase($"phase-{idx++}", durSec, input));
        }
        return phases;
    }

    private static void AssertWithin(double expected, double actual, double tolerance, string label)
    {
        var diff = Math.Abs(expected - actual);
        True(diff <= tolerance, $"{label}: expected {expected:0.00}, got {actual:0.00} (|diff|={diff:0.000} > tol={tolerance:0.000})");
    }
}

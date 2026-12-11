using System.IO;
using System.Text.Json;
using WeatherAnalyser.Core.ClothingAdvisor;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

internal static partial class Program
{
    private static void ClothingAdvisorComfortChecks()
    {
        var repoRoot = FindRepoRoot();
        var refAdult = AnthropometryProfile.ReferenceAdultV1;

        static Jos3StepOutput MakeSyntheticStep(
            double elapsedSec,
            double dtSec,
            double coreC = 37.0,
            double centralBloodC = 36.8,
            double skinC = 34.5,
            double wetMean = 0.06,
            Dictionary<PhysiologicalSegmentId, double>? skinOverrides = null,
            Dictionary<PhysiologicalSegmentId, double>? coreOverrides = null)
        {
            var tCore = new Dictionary<PhysiologicalSegmentId, double>(17);
            var tSkin = new Dictionary<PhysiologicalSegmentId, double>(17);
            var wet = new Dictionary<PhysiologicalSegmentId, double>(17);
            var bf = new Dictionary<PhysiologicalSegmentId, double>(17);
            foreach (var seg in Enum.GetValues<PhysiologicalSegmentId>())
            {
                tCore[seg] = coreOverrides is not null && coreOverrides.TryGetValue(seg, out var cv) ? cv : coreC;
                tSkin[seg] = skinOverrides is not null && skinOverrides.TryGetValue(seg, out var sv) ? sv : skinC;
                wet[seg] = wetMean;
                bf[seg] = 1.0;
            }
            double meanSkin = tSkin.Values.Average();
            return new Jos3StepOutput(
                elapsedSec, dtSec, tCore, tSkin, centralBloodC, meanSkin, wet, wetMean,
                290.0, bf, bf, 1.0, 1.0, 100.0, 15.0, 0.0, 0.0, 10.0, 75.0, 15.0, 0.0, 0.0, 0.0);
        }

        // ------------------------------------------------------------------
        // #121 CA-06.01: Local sensation (neutral, cold extremity, dynamic overshoot, missing Face/Breath)
        // ------------------------------------------------------------------
        var neutralStep = MakeSyntheticStep(60.0, 60.0);
        var lsNeutral = LocalSensationModel.EvaluateStep(neutralStep);
        True(lsNeutral.MissingSubRegions.Contains("Face") && lsNeutral.MissingSubRegions.Contains("Breath"),
            "LocalSensationModel explicitly discloses missing Face and Breath sub-regions");
        True(lsNeutral.LocalSensationBySegment.Values.All(v => Math.Abs(v) < 0.6),
            "Neutral skin temperatures produce near-zero local sensation");

        var warmedStep = MakeSyntheticStep(120.0, 60.0, skinC: 35.5);
        var lsDynamic = LocalSensationModel.EvaluateStep(warmedStep, neutralStep);
        True(lsDynamic.DynamicComponentBySegment[PhysiologicalSegmentId.Chest] > 0.2,
            "Warming skin transient produces positive dynamic sensation overshoot");

        // ------------------------------------------------------------------
        // #122 CA-06.02: Distinct global vs local sensation, alliesthesia, complaint-driven comfort
        // ------------------------------------------------------------------
        var cRelief = GlobalComfortModel.ComputeLocalComfort(sLocal: -0.8, sOverall: +1.5);
        var cSameSign = GlobalComfortModel.ComputeLocalComfort(sLocal: -0.8, sOverall: -1.5);
        True(cRelief > cSameSign + 0.3,
            "Alliesthesia: mild local cooling feels more comfortable on a warm body than on a cold body");

        // Complaint-driven overall comfort: one severely cold segment overrides 16 neutral segments
        var oneColdComfort = Enum.GetValues<PhysiologicalSegmentId>()
            .ToDictionary(s => s, s => s == PhysiologicalSegmentId.LHand ? -3.2 : +2.4);
        var overallOneCold = GlobalComfortModel.ComputeComplaintDrivenOverallComfort(oneColdComfort);
        True(overallOneCold < -1.0, "Complaint-driven overall comfort cannot be masked by 16 comfortable segments");

        // ------------------------------------------------------------------
        // #123 CA-06.03: Bounded compensation strict-inequality boundaries
        // ------------------------------------------------------------------
        var safeRisk = new PhysiologicalRiskEvaluation("risk-policy-v1", "HealthyAdult", PhysiologicalRiskOutcome.Safe, [], [], []);

        // Helper for boundary tests
        static BoundedCompensationEvaluation EvalComp(
            Dictionary<PhysiologicalSegmentId, double> sMap,
            Dictionary<PhysiologicalSegmentId, double> cMap,
            PhysiologicalRiskEvaluation risk)
        {
            var ls = new LocalSensationStepResult(60, sMap, sMap, sMap.ToDictionary(k => k.Key, _ => 0.0), LocalSensationModel.UnsupportedSubRegions, ProvenanceTier.C);
            var gc = new GlobalComfortStepResult(60, 0.0, cMap.Values.Min(), 0.0, cMap, PhysiologicalSegmentId.LHand, PhysiologicalSegmentId.Head, PhysiologicalSegmentId.LHand, cMap.Values.Min());
            return BoundedCompensationEvaluator.Evaluate(ls, gc, risk);
        }

        // Exact equality at -1.5 local comfort and 2.5 |sensation| leaves higher severity INACTIVE (strict inequality)
        var sAtBound = Enum.GetValues<PhysiologicalSegmentId>().ToDictionary(s => s, s => s == PhysiologicalSegmentId.LHand ? -2.5 : 0.4);
        var cAtBound = Enum.GetValues<PhysiologicalSegmentId>().ToDictionary(s => s, s => s == PhysiologicalSegmentId.LHand ? -1.5 : 2.0);
        True(EvalComp(sAtBound, cAtBound, safeRisk).IsCompensationAllowed,
            "Strict inequality: exact equality at C_local=-1.5 and |S_local|=2.5 keeps compensation allowed");

        var sOverBound = new Dictionary<PhysiologicalSegmentId, double>(sAtBound) { [PhysiologicalSegmentId.LHand] = -2.51 };
        var cOverBound = new Dictionary<PhysiologicalSegmentId, double>(cAtBound) { [PhysiologicalSegmentId.LHand] = -1.51 };
        var compViol = EvalComp(sOverBound, cOverBound, safeRisk);
        True(!compViol.IsCompensationAllowed &&
             compViol.Violations.Any(v => v.RuleId == "comp.min_local_comfort_exceeded" && v.Side == BodySide.Left) &&
             compViol.Violations.Any(v => v.RuleId == "comp.max_abs_local_sensation_exceeded" && v.Side == BodySide.Left),
            "Values strictly past -1.5 comfort / 2.5 |sensation| reject compensation with Left-side attribution");

        // Head overheat (+1.51) with cold foot (-1.1) rejected; equality (+1.50) allowed
        var sHeadOk = Enum.GetValues<PhysiologicalSegmentId>().ToDictionary(s => s, s => s == PhysiologicalSegmentId.Head ? 1.50 : s == PhysiologicalSegmentId.LFoot ? -1.1 : 0.2);
        var cMild = Enum.GetValues<PhysiologicalSegmentId>().ToDictionary(s => s, _ => 0.5);
        True(EvalComp(sHeadOk, cMild, safeRisk).IsCompensationAllowed, "Head sensation == +1.50 does not trigger head overheat cap");
        var sHeadHot = new Dictionary<PhysiologicalSegmentId, double>(sHeadOk) { [PhysiologicalSegmentId.Head] = 1.51 };
        True(EvalComp(sHeadHot, cMild, safeRisk).Violations.Any(v => v.RuleId == "comp.head_overheat_during_limb_cold"),
            "Head sensation > +1.50 with cold limb rejects compensation");

        // Unsafe physiological risk blocks compensation even if local comfort were mild
        var unsafeRisk = new PhysiologicalRiskEvaluation("risk-policy-v1", "HealthyAdult", PhysiologicalRiskOutcome.Unsafe, [], [], []);
        var compBlocked = EvalComp(sHeadOk, cMild, unsafeRisk);
        True(!compBlocked.IsCompensationAllowed && compBlocked.IsBlockedBySafetyOrUnsupported,
            "Unsafe physiological risk unconditionally blocks compensation");

        // ------------------------------------------------------------------
        // #124 CA-06.04: Duration discomfort distinguishes equal intensity over different durations
        // ------------------------------------------------------------------
        var coldStep = MakeSyntheticStep(60.0, 60.0, skinC: 26.0);
        var gcCold = GlobalComfortModel.EvaluateStep(LocalSensationModel.EvaluateStep(coldStep));
        var shortDur = DurationDiscomfortIntegrator.Integrate(
            Enumerable.Range(1, 10).Select(m => MakeSyntheticStep(m * 60.0, 60.0, skinC: 26.0)).ToList(),
            Enumerable.Range(1, 10).Select(m => gcCold with { ElapsedTimeSec = m * 60.0 }).ToList());
        var longDur = DurationDiscomfortIntegrator.Integrate(
            Enumerable.Range(1, 60).Select(m => MakeSyntheticStep(m * 60.0, 60.0, skinC: 26.0)).ToList(),
            Enumerable.Range(1, 60).Select(m => gcCold with { ElapsedTimeSec = m * 60.0 }).ToList());
        ExpectClothingException<ArgumentException>(
            () => DurationDiscomfortIntegrator.Integrate([coldStep with { ElapsedTimeSec = 120 }], [gcCold]),
            "Duration rejects unaligned samples");
        True(Math.Abs(shortDur.NormalizedDiscomfortIntensity - longDur.NormalizedDiscomfortIntensity) < 1e-9,
            "Equal-intensity exposures have identical normalized discomfort intensity");
        True(Math.Abs(longDur.UnnormalizedDiscomfortMinutes - 6.0 * shortDur.UnnormalizedDiscomfortMinutes) < 1e-6,
            "Unnormalized discomfort-minutes preserves 6x duration difference");

        // ------------------------------------------------------------------
        // #125 CA-06.05: Presets & asymmetric custom sensation intervals
        // ------------------------------------------------------------------
        var customAsym = PreferenceIntervalEvaluator.CreateCustom("Brisk Asymmetric", -1.8, -0.3, coldDeviationWeight: 1.5, warmDeviationWeight: 0.8);
        True(customAsym.IsAsymmetric, "Custom interval [-1.8, -0.3] is flagged as asymmetric");
        var gcInRange = new GlobalComfortStepResult(60, -1.0, 1.0, 0.0, cMild, PhysiologicalSegmentId.LHand, PhysiologicalSegmentId.Head, PhysiologicalSegmentId.LHand, 0.5);
        var evalIn = PreferenceIntervalEvaluator.Evaluate(customAsym, lsNeutral, gcInRange);
        True(evalIn.IsWithinTargetInterval && evalIn.NormalizedIntervalPenalty == 0.0, "Sensation inside asymmetric interval has zero penalty");

        var gcTooCold = gcInRange with { OverallSensation = -2.8 }; // 1.0 below min
        var gcTooWarm = gcInRange with { OverallSensation = +0.7 }; // 1.0 above max
        var evalCold = PreferenceIntervalEvaluator.Evaluate(customAsym, lsNeutral, gcTooCold);
        var evalWarm = PreferenceIntervalEvaluator.Evaluate(customAsym, lsNeutral, gcTooWarm);
        True(evalCold.NormalizedIntervalPenalty > evalWarm.NormalizedIntervalPenalty,
            "Asymmetric weights penalize cold deviation (1.5x) more heavily than equal warm deviation (0.8x)");

        ExpectClothingException<ArgumentOutOfRangeException>(
            () => PreferenceIntervalEvaluator.CreateCustom("Invalid", 1.0, -1.0),
            "SensationPreferenceInterval rejects min >= max");

        // ------------------------------------------------------------------
        // #126 CA-06.06: Independent risk constraints & strict boundary checks + Unsupported propagation
        // ------------------------------------------------------------------
        // Exact equality at 36.0 C core and 15.0 C hand stays Safe (strict inequality)
        var atSafeEdge = MakeSyntheticStep(60.0, 60.0, coreC: 36.0, centralBloodC: 36.0,
            skinOverrides: new() { [PhysiologicalSegmentId.LHand] = 15.0 }, wetMean: 0.50);
        var neutralRisk = IndependentRiskEvaluator.Evaluate([atSafeEdge]);
        Equal(PhysiologicalRiskOutcome.ResearchOnly, neutralRisk.Outcome, "Research physiology is ineligible");
        True(!neutralRisk.IsFeasible, "Research checkpoints never establish feasibility");
        Equal(PhysiologicalRiskOutcome.Safe, neutralRisk.ResearchCheckpointOutcome!.Value,
            "Strict inequality: exact equality at 36.0 C core / 15.0 C hand / 0.50 wet remains Safe");

        var warnCore = MakeSyntheticStep(60.0, 60.0, coreC: 35.99, centralBloodC: 36.0);
        Equal(PhysiologicalRiskOutcome.Warning, IndependentRiskEvaluator.Evaluate([warnCore]).ResearchCheckpointOutcome!.Value,
            "Core < 36.0 C triggers Warning");

        var failCore = MakeSyntheticStep(60.0, 60.0, coreC: 35.49, centralBloodC: 36.0);
        Equal(PhysiologicalRiskOutcome.Unsafe, IndependentRiskEvaluator.Evaluate([failCore]).ResearchCheckpointOutcome!.Value,
            "Core < 35.5 C triggers Unsafe");

        var nanStep = MakeSyntheticStep(60.0, 60.0, centralBloodC: double.NaN);
        Equal(PhysiologicalRiskOutcome.Unsupported, IndependentRiskEvaluator.Evaluate([nanStep]).Outcome,
            "Non-finite physiological state propagates Unsupported");

        Equal(PhysiologicalRiskOutcome.Unsupported,
            IndependentRiskEvaluator.Evaluate([neutralStep], upstreamApplicability: PhysicsApplicabilityStatus.Unsupported).Outcome,
            "Upstream Unsupported physics propagates Unsupported");

        var missingSkin = neutralStep.TSkinBySegmentC.Where(kv => kv.Key != PhysiologicalSegmentId.LHand).ToDictionary();
        Equal(PhysiologicalRiskOutcome.Unsupported,
            IndependentRiskEvaluator.Evaluate([neutralStep with { TSkinBySegmentC = missingSkin }]).Outcome,
            "Missing segment is classified Unsupported without throwing");
        Equal(PhysiologicalRiskOutcome.Unsupported,
            IndependentRiskEvaluator.Evaluate([neutralStep, warmedStep with { ElapsedTimeSec = 180 }]).Outcome,
            "A missing interval cannot silently shorten physiological risk duration");
        Equal(PhysiologicalRiskOutcome.Unsupported,
            IndependentRiskEvaluator.Evaluate([neutralStep], PhysiologicalRiskPolicy.DefaultV1 with { MeanWettednessWarn = double.NaN }).Outcome,
            "An invalid risk policy fails closed");

        var frozen = MakeSyntheticStep(60, 60, skinOverrides: new() { [PhysiologicalSegmentId.LFoot] = -1 });
        var recovered = MakeSyntheticStep(120, 60);
        var freezing = IndependentRiskEvaluator.Evaluate([frozen, recovered, frozen with { ElapsedTimeSec = 180 }]);
        AssertWithin(1.0, freezing.Findings.Single(f => f.RuleId == "risk.extremity_freezing_checkpoint")
            .ContinuousDurationMinutes!.Value, 1e-12, "Disconnected subzero intervals do not combine");
        var synthetic = new Jos3SimulationResult("test", "synthetic", refAdult.ProfileId, 120, 60, recovered, [frozen, recovered], true);
        var suppressed = ComfortAssessmentEngine.Evaluate(synthetic,
            upstreamPhysicsApplicability: PhysicsApplicabilityStatus.Unsupported);
        True(suppressed.FinalLocalSensation is null && suppressed.FinalGlobalComfort is null &&
             suppressed.Duration is null && suppressed.Preference is null && suppressed.ComfortTrajectory.Count == 0 &&
             !suppressed.Compensation.IsCompensationAllowed,
            "Unsupported input produces no comfort, preference or duration scores");
        var earlyCap = ComfortAssessmentEngine.Evaluate(synthetic);
        True(earlyCap.Compensation.Violations.Any(v => v.SegmentId == PhysiologicalSegmentId.LFoot && v.FirstObservedAtSec == 60),
            "An earlier local violation survives recovery at the final sample");

        var failedEnd = failCore with { ElapsedTimeSec = 120 };
        var endpointOnly = ComfortAssessmentEngine.Evaluate(synthetic with
        {
            FinalStep = failedEnd, Trajectory = [failedEnd], HasCompleteTrajectory = false
        });
        True(endpointOnly.Duration is null && !endpointOnly.Risk.IsFeasible &&
             endpointOnly.Risk.Findings.Count > 0 && endpointOnly.Risk.Findings.All(f => f.ContinuousDurationMinutes is null),
            "Endpoint findings and discomfort carry no duration or eligibility");
        Equal(PhysiologicalRiskOutcome.Unsupported,
            ComfortAssessmentEngine.Evaluate(synthetic with { Trajectory = [recovered] }).Risk.Outcome,
            "A false claim of complete trajectory suppresses scores");

        // ------------------------------------------------------------------
        // #127 CA-06.07: End-to-end calibration across all 5 JOS-3 reference cases
        // ------------------------------------------------------------------
        var casesPath = Path.Combine(repoRoot, "tools", "thermal-spike", "cases.json");
        var calPath = Path.Combine(repoRoot, "tests", "fixtures", "clothing-advisor", "comfort-v1", "calibration-scenarios.json");
        using var casesDoc = JsonDocument.Parse(File.ReadAllText(casesPath));
        using var calDoc = JsonDocument.Parse(File.ReadAllText(calPath));

        var casesById = casesDoc.RootElement.GetProperty("cases")
            .EnumerateArray()
            .ToDictionary(c => c.GetProperty("id").GetString()!, c => c, StringComparer.Ordinal);

        foreach (var sc in calDoc.RootElement.GetProperty("scenarios").EnumerateArray())
        {
            var caseId = sc.GetProperty("caseId").GetString()!;
            var phases = BuildPhasesFromCase(casesById[caseId], 60.0);
            var sim = TransientSimulationRunner.Run(phases, refAdult, recordTrajectory: true);
            var report = ComfortAssessmentEngine.Evaluate(sim);

            var expRisk = Enum.Parse<PhysiologicalRiskOutcome>(sc.GetProperty("expectedCheckpointOutcome").GetString()!);
            Equal(expRisk, report.Risk.ResearchCheckpointOutcome!.Value, $"Scenario '{caseId}' risk checkpoint");
            True(!report.Risk.IsFeasible && !report.Compensation.IsCompensationAllowed, $"Scenario '{caseId}' research eligibility");
            var final = report.FinalGlobalComfort ?? throw new InvalidOperationException($"Missing comfort for {caseId}");
            var duration = report.Duration ?? throw new InvalidOperationException($"Missing duration for {caseId}");

            if (sc.TryGetProperty("expectedOverallSensationMin", out var sMin))
                True(final.OverallSensation >= sMin.GetDouble(),
                    $"Scenario '{caseId}' overall sensation ({final.OverallSensation:0.00}) >= {sMin.GetDouble():0.00}");
            if (sc.TryGetProperty("expectedOverallSensationMax", out var sMax))
                True(final.OverallSensation <= sMax.GetDouble(),
                    $"Scenario '{caseId}' overall sensation ({final.OverallSensation:0.00}) <= {sMax.GetDouble():0.00}");
            if (sc.TryGetProperty("expectedOverallComfortMin", out var cMin))
                True(final.OverallComfort >= cMin.GetDouble(),
                    $"Scenario '{caseId}' overall comfort ({final.OverallComfort:0.00}) >= {cMin.GetDouble():0.00}");
            if (sc.TryGetProperty("expectedOverallComfortMax", out var cMax))
                True(final.OverallComfort <= cMax.GetDouble(),
                    $"Scenario '{caseId}' overall comfort ({final.OverallComfort:0.00}) <= {cMax.GetDouble():0.00}");
            if (sc.TryGetProperty("expectedLocalCompensationViolation", out var localViolation))
                Equal(localViolation.GetBoolean(), report.Compensation.Violations.Any(v => v.SegmentId is not null),
                    $"Scenario '{caseId}' local compensation cap");
            if (sc.TryGetProperty("expectedRiskRule", out var riskRule))
                True(report.Risk.Findings.Any(f => f.RuleId == riskRule.GetString()),
                    $"Calibration '{caseId}' triggers risk rule '{riskRule.GetString()}'");
            if (sc.TryGetProperty("expectedAffectedSide", out var sideEl))
            {
                var expSide = Enum.Parse<BodySide>(sideEl.GetString()!);
                True(report.Risk.Findings.Any(f => f.Side == expSide),
                    $"Calibration '{caseId}' attributes risk to '{expSide}' side");
            }
            if (sc.TryGetProperty("expectedPeakDiscomfortGreaterThanFinal", out var peakGt) && peakGt.GetBoolean())
            {
                double finalDiscomfort = Math.Max(0.0, -final.OverallComfort);
                True(duration.PeakOverallDiscomfort > finalDiscomfort + 0.5,
                    $"Scenario '{caseId}' captures peak outdoor discomfort ({duration.PeakOverallDiscomfort:0.00}) > final recovered discomfort ({finalDiscomfort:0.00})");
            }
        }
    }
}

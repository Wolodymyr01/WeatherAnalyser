using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.FastModel;

/// <summary>
/// CA-08.01 (#135): Sub-millisecond physics-informed 17-segment reduced-order thermal and comfort estimator.
/// Consumes CA-04 segment conductances directly and reuses CA-06 sensation/comfort/preference models.
/// </summary>
public static class FastSegmentedEstimator
{
    private const double NeutralCoreC = 36.85;
    private const double NeutralMeanSkinC = 33.70;
    private const double NeutralWet = 0.06;

    // Neutral resting skin temperatures aligned with JOS-3 / Zhang neutral setpoints.
    private static readonly double[] NeutralSkinBySegment =
    [
        35.3, // Head
        35.0, // Neck
        34.7, // Chest
        34.6, // Back
        34.4, // Pelvis
        34.2, // LShoulder
        33.6, // LArm
        33.2, // LHand
        34.2, // RShoulder
        33.6, // RArm
        33.2, // RHand
        33.8, // LThigh
        33.0, // LLeg
        32.5, // LFoot
        33.8, // RThigh
        33.0, // RLeg
        32.5  // RFoot
    ];

    // Nominal core-to-skin effective conductance (W/(m2*K)) paired with segment metabolic heat generation.
    private static readonly double[] BasalInternalConductance =
    [
        12.0, // Head
        10.5, // Neck
        9.0,  // Chest
        8.8,  // Back
        8.5,  // Pelvis
        7.8,  // LShoulder
        7.2,  // LArm
        5.5,  // LHand
        7.8,  // RShoulder
        7.2,  // RArm
        5.5,  // RHand
        8.0,  // LThigh
        7.0,  // LLeg
        5.0,  // LFoot
        8.0,  // RThigh
        7.0,  // RLeg
        5.0   // RFoot
    ];

    // Segment BSA weights matching sci-spec-v1 ref-adult-v1.
    private static readonly double[] SegmentBsaWeights =
    [
        0.059, 0.015, 0.094, 0.086, 0.119,
        0.051, 0.073, 0.027,
        0.051, 0.073, 0.027,
        0.108, 0.066, 0.032,
        0.108, 0.066, 0.032
    ];

    public static FastSegmentGroup GroupOf(PhysiologicalSegmentId segment) => segment switch
    {
        PhysiologicalSegmentId.Head or PhysiologicalSegmentId.Neck => FastSegmentGroup.HeadNeck,
        PhysiologicalSegmentId.Chest or PhysiologicalSegmentId.Back or PhysiologicalSegmentId.Pelvis => FastSegmentGroup.Torso,
        PhysiologicalSegmentId.LHand or PhysiologicalSegmentId.RHand => FastSegmentGroup.Hands,
        PhysiologicalSegmentId.LFoot or PhysiologicalSegmentId.RFoot => FastSegmentGroup.Feet,
        _ => FastSegmentGroup.ProximalLimbs
    };

    /// <summary>
    /// Computes the canonical scalar screening discomfort score from CA-06 outputs so fast estimates
    /// and full ComfortAssessmentReports are ranked on the exact same objective scale.
    /// Lower is better (0.0 = ideal).
    /// </summary>
    public static double ComputeScreeningDiscomfortScore(
        GlobalComfortStepResult globalComfort,
        PreferenceIntervalEvaluation preference)
    {
        ArgumentNullException.ThrowIfNull(globalComfort);
        ArgumentNullException.ThrowIfNull(preference);

        var worstLocalDiscomfort = Math.Clamp((4.0 - globalComfort.WorstLocalComfort) / 8.0, 0.0, 1.0);
        return 0.45 * preference.NormalizedIntervalPenalty
             + 0.35 * globalComfort.NormalizedOverallDiscomfort
             + 0.20 * worstLocalDiscomfort;
    }

    public static double ComputeScreeningDiscomfortScore(ComfortAssessmentReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.FinalGlobalComfort is null || report.Preference is null)
            return double.PositiveInfinity;
        return ComputeScreeningDiscomfortScore(report.FinalGlobalComfort, report.Preference);
    }

    public static FastThermalEstimate Estimate(
        IReadOnlyList<FastThermalPhaseInput> phases,
        ClothingAdvisorVersionStamp versionStamp,
        AnthropometryProfile? anthropometry = null,
        SensationPreferenceInterval? preferenceTarget = null,
        FastCalibrationParameters? calibration = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(phases);
        ArgumentNullException.ThrowIfNull(versionStamp);

        var cal = calibration ?? FastCalibrationParameters.UncalibratedIdentity;
        var profile = anthropometry ?? AnthropometryProfile.ReferenceAdultV1;
        var target = preferenceTarget ?? PreferenceIntervalEvaluator.FromPreset(ComfortPreset.Neutral);

        var warnings = new List<string>();
        var unsupported = new List<string>();

        if (phases.Count == 0)
            unsupported.Add("At least one thermal exposure phase is required.");
        if (profile.ProfileId != versionStamp.AnthropometryProfileId)
            unsupported.Add("Anthropometry does not match the scenario version stamp.");

        double totalDurationSec = 0.0;
        for (var i = 0; i < phases.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ph = phases[i];
            if (ph is null)
            {
                unsupported.Add($"Phase[{i}] is null.");
                continue;
            }
            totalDurationSec += ph.DurationSec;
            if (!double.IsFinite(ph.DurationSec) || ph.DurationSec <= 0.0 || ph.DurationSec > TransientSimulationRunner.MaxDurationSec)
                unsupported.Add($"Phase '{ph.PhaseId}' duration ({ph.DurationSec} s) must be finite in (0, 86400].");
            if (ph.Physics is null || ph.Physics.Applicability != PhysicsApplicabilityStatus.ResearchOnly ||
                ph.Physics.SurfaceAirLayer is not { } film ||
                !double.IsFinite(film.ConvectiveCoefficientWPerM2K + film.RadiativeCoefficientWPerM2K) ||
                film.ConvectiveCoefficientWPerM2K <= 0 || film.RadiativeCoefficientWPerM2K <= 0)
                unsupported.Add($"Phase '{ph.PhaseId}' has Unsupported clothing physics.");
            else if (ph.Environment is null || ph.Physics.Environment != ph.Environment ||
                LocalThermalResistanceModel.ValidateEnvironment(ph.Environment).Status != PhysicsApplicabilityStatus.ResearchOnly ||
                ph.Physics.AnatomyVersion != versionStamp.AnatomyVersion || ph.Physics.CatalogVersion != versionStamp.CatalogVersion ||
                ph.Physics.Version != versionStamp.PhysicsVersion ||
                Enum.GetValues<PhysiologicalSegmentId>().Any(id => !HasValidSegment(ph.Physics, id)))
                unsupported.Add($"Phase '{ph.PhaseId}' has inconsistent boundary provenance or incomplete local heat transfer.");
            if (ph.Activity is null || !double.IsFinite(ph.Activity.PhysicalActivityRatio) ||
                ph.Activity.PhysicalActivityRatio is < 1 or > 8 || !Enum.IsDefined(ph.Activity.DefaultPosture))
                unsupported.Add($"Phase '{ph.PhaseId}' needs a supported activity with PAR in [1, 8].");
        }
        if (totalDurationSec > TransientSimulationRunner.MaxDurationSec)
            unsupported.Add("Total exposure exceeds the solver's 24-hour research limit.");

        if (unsupported.Count > 0)
            return Unsupported(cal, versionStamp, warnings, unsupported);

        var refBsa = AnthropometryProfile.ReferenceAdultV1.ComputeTotalBsaM2();
        var bsaRatio = Math.Clamp(profile.ComputeTotalBsaM2() / refBsa, 0.65, 1.50);
        // Slightly higher metabolic density for heavier/younger profiles (bounded, physically smooth)
        var metabolicScale = Math.Clamp(Math.Pow(profile.WeightKg / 74.43, 0.25) / Math.Pow(bsaRatio, 0.25), 0.85, 1.20);

        var tSkin = (double[])NeutralSkinBySegment.Clone();
        var tCore = NeutralCoreC;
        var wet = NeutralWet;
        foreach (var phase in phases)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var env = phase.Environment;
            var phys = phase.Physics;
            var air = phys.SurfaceAirLayer!;
            var par = phase.Activity.PhysicalActivityRatio;

            var tOp = (air.ConvectiveCoefficientWPerM2K * env.AirTemperatureC
                     + air.RadiativeCoefficientWPerM2K * env.MeanRadiantTemperatureC)
                     / (air.ConvectiveCoefficientWPerM2K + air.RadiativeCoefficientWPerM2K);

            var pAmbPa = SaturationVaporPressurePa(env.AirTemperatureC) * Math.Clamp(env.RelativeHumidityPct / 100.0, 0.0, 1.0);
            var ground = env.GroundContact;
            var tGround = ground?.GroundTemperatureC ?? env.AirTemperatureC;

            // Total metabolic heat flux per m2 (ISO 8996 / JOS-3 basal ~46 W/m2 * PAR)
            var qMetTotalWPerM2 = 46.0 * par * metabolicScale;
            // Respiratory sensible + latent loss (approx 8-12% of M)
            var qRespWPerM2 = 0.0014 * qMetTotalWPerM2 * (34.0 - env.AirTemperatureC)
                            + 0.0173 * qMetTotalWPerM2 * (5.87 - pAmbPa / 1000.0);
            var qNetMetWPerM2 = Math.Max(20.0, qMetTotalWPerM2 - qRespWPerM2);

            // Damped fixed-point skin-core-wettedness equilibrium so evaporative resistance
            // converges monotonically without oscillation in warm/active regimes.
            var tSkinEq = (double[])tSkin.Clone();
            var effCore = tCore;
            var effWet = wet;
            var tCoreEq = tCore;
            var wetEq = wet;

            for (var iter = 0; iter < 4; iter++)
            {
                double areaWeightedLossWPerM2 = 0.0;

                for (var i = 0; i < Jos3Parameters.NumSegments; i++)
                {
                    var segId = (PhysiologicalSegmentId)i;
                    var seg = phys.Segments[segId];
                    var uAir = Math.Max(0.1, seg.AirDryConductanceWPerM2K);
                    var uGnd = ground is not null ? Math.Max(0.0, seg.GroundDryConductanceWPerM2K) : 0.0;
                    var reTot = Math.Max(5.0, seg.TotalEvaporativeResistanceM2PaPerW.Nominal);

                    // Vasomotor modulation: hands & feet vasoconstrict strongly when cold, vasodilate when warm/active
                    var grp = GroupOf(segId);
                    var isExtremity = grp is FastSegmentGroup.Hands or FastSegmentGroup.Feet;
                    var coldDrive = Math.Max(0.0, 22.0 - tOp);
                    var warmDrive = Math.Max(0.0, tOp - 26.0) + Math.Max(0.0, par - 1.5) * 4.0;

                    var vasoFactor = isExtremity
                        ? Math.Clamp(1.0 - 0.020 * coldDrive + 0.06 * warmDrive, 0.20, 2.5)
                        : Math.Clamp(1.0 - 0.008 * coldDrive + 0.05 * warmDrive, 0.55, 2.2);

                    var uInt = BasalInternalConductance[i] * vasoFactor * (1.0 + 0.12 * (par - 1.0));
                    // Local metabolic heat flux reaching the segment thermal shell (hands/feet have low muscle mass)
                    var qLocalMet = isExtremity ? qNetMetWPerM2 * 0.35 : qNetMetWPerM2 * 0.85;

                    var pSkinSat = SaturationVaporPressurePa(tSkinEq[i]);
                    var eMax = Math.Max(0.0, (pSkinSat - pAmbPa) / reTot);
                    var qLat = Math.Min(eMax, Math.Max(0.06 * eMax, effWet * eMax));

                    // Closed-form energy-conserving segment skin balance:
                    // uInt * (effCore - T_sk) + qLocalMet = uAir * (T_sk - tOp) + uGnd * (T_sk - tGround) + qLat
                    var denom = uInt + uAir + uGnd;
                    var eq = Math.Clamp((uInt * effCore + uAir * tOp + uGnd * tGround + qLocalMet - qLat) / denom, 5.0, 41.5);
                    tSkinEq[i] = iter == 0 ? eq : 0.65 * tSkinEq[i] + 0.35 * eq;

                    var qDry = uAir * (tSkinEq[i] - tOp) + uGnd * (tSkinEq[i] - tGround);
                    areaWeightedLossWPerM2 += SegmentBsaWeights[i] * (qDry + qLat);
                }

                var heatImbalanceWPerM2 = qNetMetWPerM2 - areaWeightedLossWPerM2;
                tCoreEq = Math.Clamp(NeutralCoreC + 0.0085 * heatImbalanceWPerM2 + 0.10 * Math.Max(0.0, par - 1.25), 34.5, 39.5);
                wetEq = Math.Clamp(NeutralWet + Math.Max(0.0, heatImbalanceWPerM2) / 95.0 + Math.Max(0.0, par - 1.5) * 0.06, 0.06, 0.98);
                effCore = 0.65 * effCore + 0.35 * tCoreEq;
                effWet = 0.65 * effWet + 0.35 * wetEq;
            }
            tCoreEq = effCore;
            wetEq = effWet;

            // First-order thermal inertia relaxation over phase.DurationSec
            var alphaCore = 1.0 - Math.Exp(-phase.DurationSec / 2700.0); // 45 min core tau
            var alphaWet = 1.0 - Math.Exp(-phase.DurationSec / 600.0);   // 10 min sweat tau
            tCore += (tCoreEq - tCore) * alphaCore;
            wet += (wetEq - wet) * alphaWet;

            for (var i = 0; i < Jos3Parameters.NumSegments; i++)
            {
                var tauSec = GroupOf((PhysiologicalSegmentId)i) switch
                {
                    FastSegmentGroup.Hands or FastSegmentGroup.Feet => 720.0,   // 12 min
                    FastSegmentGroup.HeadNeck => 1080.0,                        // 18 min
                    FastSegmentGroup.ProximalLimbs => 1320.0,                   // 22 min
                    _ => 1680.0                                                 // 28 min torso
                };
                var alphaSeg = 1.0 - Math.Exp(-phase.DurationSec / tauSec);
                tSkin[i] += (tSkinEq[i] - tSkin[i]) * alphaSeg;
            }
        }

        // Apply calibrated residual corrections (#137)
        var tCoreCal = Math.Clamp(cal.CoreCorrection.Apply(tCore), 34.0, 40.5);
        var wetCal = Math.Clamp(cal.WettednessCorrection.Apply(wet), 0.06, 1.0);

        var tSkinBySeg = new Dictionary<PhysiologicalSegmentId, double>(Jos3Parameters.NumSegments);
        var tCoreBySeg = new Dictionary<PhysiologicalSegmentId, double>(Jos3Parameters.NumSegments);
        var wetBySeg = new Dictionary<PhysiologicalSegmentId, double>(Jos3Parameters.NumSegments);
        var zeroBf = new Dictionary<PhysiologicalSegmentId, double>(Jos3Parameters.NumSegments);
        var meanSkin = 0.0;

        for (var i = 0; i < Jos3Parameters.NumSegments; i++)
        {
            var segId = (PhysiologicalSegmentId)i;
            var grp = GroupOf(segId);
            var corr = cal.SkinCorrectionsByGroup[grp];
            var calSkin = Math.Clamp(corr.Apply(tSkin[i]), 5.0, 42.0);
            tSkinBySeg[segId] = calSkin;
            tCoreBySeg[segId] = tCoreCal;
            wetBySeg[segId] = wetCal;
            zeroBf[segId] = 0.0;
            meanSkin += SegmentBsaWeights[i] * calSkin;
        }

        // Reuse CA-06 LocalSensationModel, GlobalComfortModel, PreferenceIntervalEvaluator directly
        var syntheticStep = new Jos3StepOutput(
            ElapsedTimeSec: totalDurationSec,
            TimeStepSec: totalDurationSec,
            TCoreBySegmentC: tCoreBySeg,
            TSkinBySegmentC: tSkinBySeg,
            TCentralBloodC: tCoreCal,
            TSkinMeanC: meanSkin,
            WettednessBySegment: wetBySeg,
            WetMean: wetCal,
            CardiacOutputLPerH: 300.0,
            BfCoreLPerH: zeroBf,
            BfSkinLPerH: zeroBf,
            BfAvaHandLPerH: 0.0,
            BfAvaFootLPerH: 0.0,
            QThermogenesisTotalW: 0.0,
            QWorkW: 0.0,
            QShiveringW: 0.0,
            QNstW: 0.0,
            QRespirationW: 0.0,
            QSkinSensibleW: 0.0,
            QSkinLatentW: 0.0,
            ExtraSkinHeatLossTotalW: 0.0,
            NetHeatStorageW: 0.0,
            NodeEnergyChangeW: 0.0);

        var localSensation = LocalSensationModel.EvaluateStep(syntheticStep, null);
        var globalComfort = GlobalComfortModel.EvaluateStep(localSensation);
        var prefEval = PreferenceIntervalEvaluator.Evaluate(target, localSensation, globalComfort);
        var score = ComputeScreeningDiscomfortScore(globalComfort, prefEval);

        // Conservative screening-only risk flag (never replaces #126 or enables #197 production eligibility)
        var riskReasons = new List<string>();
        if (tCoreCal <= 36.0) riskReasons.Add($"Estimated core temperature ({tCoreCal:F2} C) <= 36.0 C cold checkpoint.");
        if (tCoreCal >= 37.8) riskReasons.Add($"Estimated core temperature ({tCoreCal:F2} C) >= 37.8 C heat checkpoint.");
        if (Math.Min(tSkinBySeg[PhysiologicalSegmentId.LHand], tSkinBySeg[PhysiologicalSegmentId.RHand]) <= 15.0)
            riskReasons.Add("Estimated hand skin temperature <= 15.0 C cold extremity screening checkpoint.");
        if (Math.Min(tSkinBySeg[PhysiologicalSegmentId.LFoot], tSkinBySeg[PhysiologicalSegmentId.RFoot]) <= 15.0)
            riskReasons.Add("Estimated foot skin temperature <= 15.0 C cold extremity screening checkpoint.");
        if (wetCal >= 0.85) riskReasons.Add($"Estimated mean wettedness ({wetCal:F2}) >= 0.85 heat-strain checkpoint.");

        return new FastThermalEstimate(
            FastModelVersions.EstimatorVersion,
            cal.CalibrationVersion,
            versionStamp,
            FastEstimatorApplicability.ResearchOnly,
            totalDurationSec,
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(tSkinBySeg),
            tCoreCal,
            meanSkin,
            wetCal,
            localSensation,
            globalComfort,
            prefEval,
            score,
            cal.PruningSafetyMargin,
            riskReasons.Count > 0,
            new ReadOnlyCollection<string>(riskReasons),
            new ReadOnlyCollection<string>(warnings),
            new ReadOnlyCollection<string>(unsupported));
    }

    private static bool HasValidSegment(OutfitPhysicsEvaluation physics, PhysiologicalSegmentId id) =>
        physics.Segments.TryGetValue(id, out var segment) &&
        double.IsFinite(segment.AirDryConductanceWPerM2K) && segment.AirDryConductanceWPerM2K > 0 &&
        double.IsFinite(segment.GroundDryConductanceWPerM2K) && segment.GroundDryConductanceWPerM2K >= 0 &&
        double.IsFinite(segment.TotalEvaporativeResistanceM2PaPerW.Nominal) && segment.TotalEvaporativeResistanceM2PaPerW.Nominal > 0;

    private static double SaturationVaporPressurePa(double tempC)
    {
        // Antoine / Tetens equation in Pa
        return 610.78 * Math.Exp(17.27 * tempC / (tempC + 237.3));
    }

    private static FastThermalEstimate Unsupported(
        FastCalibrationParameters cal,
        ClothingAdvisorVersionStamp stamp,
        List<string> warnings,
        List<string> unsupported) =>
        new(
            FastModelVersions.EstimatorVersion,
            cal.CalibrationVersion,
            stamp,
            FastEstimatorApplicability.Unsupported,
            0.0,
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(new Dictionary<PhysiologicalSegmentId, double>()),
            double.NaN,
            double.NaN,
            double.NaN,
            null,
            null,
            null,
            double.PositiveInfinity,
            cal.PruningSafetyMargin,
            true,
            Array.Empty<string>(),
            new ReadOnlyCollection<string>(warnings),
            new ReadOnlyCollection<string>(unsupported));
}

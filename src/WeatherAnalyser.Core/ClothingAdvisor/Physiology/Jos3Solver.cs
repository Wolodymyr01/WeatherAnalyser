using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physiology;

/// <summary>
/// Pure-C# 85-node, 17-segment JOS-3 thermoregulation solver (#113, #118).
/// Ported from MIT-licensed pythermalcomfort==3.0.0 (Copyright (c) 2019 Federico Tartarini).
/// See docs/clothing-advisor/pythermalcomfort-LICENSE.txt.
/// JOS-3: Takahashi et al., Energy &amp; Buildings, 2020, doi:10.1016/j.enbuild.2020.110575.
/// Zero external runtime dependencies.
/// </summary>
public sealed class Jos3Solver : IPhysiologySolver
{
    public const string CurrentModelVersion = "jos3-cs-v1";
    public const string CurrentUpstreamAttribution =
        "Ported from MIT-licensed pythermalcomfort==3.0.0 (JOS-3; Takahashi et al., 2020, doi:10.1016/j.enbuild.2020.110575)";

    private readonly double[] _localBsa;
    private readonly double _bsaRate;
    private readonly double _bfbRate;
    private readonly double[,] _cdt;
    private readonly double[] _cap;
    private readonly double[] _bmrCore;
    private readonly double[] _bmrMuscle;
    private readonly double[] _bmrFat;
    private readonly double[] _bmrSkin;
    private readonly double _bmrTotalW;

    private readonly double[] _crSetPoint = new double[Jos3Parameters.NumSegments];
    private readonly double[] _skSetPoint = new double[Jos3Parameters.NumSegments];
    private double[] _tBody = new double[Jos3Parameters.NumNodes];
    private double _elapsedTimeSec;

    public string ModelVersion => CurrentModelVersion;
    public string UpstreamAttribution => CurrentUpstreamAttribution;
    public AnthropometryProfile Anthropometry { get; }
    public double ElapsedTimeSec => _elapsedTimeSec;

    public Jos3Solver(AnthropometryProfile? anthropometry = null)
    {
        Anthropometry = anthropometry ?? AnthropometryProfile.ReferenceAdultV1;
        _bsaRate = Jos3Parameters.BsaRate(Anthropometry);
        _localBsa = Jos3Parameters.LocalBsa(Anthropometry);
        _bfbRate = Jos3Parameters.BfbRate(Anthropometry);
        _cdt = Jos3Parameters.BuildConductanceMatrix(Anthropometry);
        _cap = Jos3Parameters.BuildCapacityVectorJPerK(Anthropometry);

        _bmrTotalW = Jos3Parameters.BasalMetW(Anthropometry);
        _bmrCore = new double[Jos3Parameters.NumSegments];
        _bmrMuscle = new double[Jos3Parameters.NumSegments];
        _bmrFat = new double[Jos3Parameters.NumSegments];
        _bmrSkin = new double[Jos3Parameters.NumSegments];
        for (int i = 0; i < Jos3Parameters.NumSegments; i++)
        {
            _bmrCore[i] = Jos3Parameters.BmrCoreDist[i] * _bmrTotalW;
            _bmrMuscle[i] = Jos3Parameters.BmrMuscleDist[i] * _bmrTotalW;
            _bmrFat[i] = Jos3Parameters.BmrFatDist[i] * _bmrTotalW;
            _bmrSkin[i] = Jos3Parameters.BmrSkinDist[i] * _bmrTotalW;
        }

        ResetSetpoints();
    }

    /// <summary>
    /// Resets body node temperatures and computes neutral core/skin setpoints for a nude person
    /// at PMV = 0, 50% RH, 0.1 m/s, PAR = 1.25 (matching pythermalcomfort==3.0.0 _reset_setpt).
    /// </summary>
    public void ResetSetpoints()
    {
        Array.Fill(_crSetPoint, 37.0);
        Array.Fill(_skSetPoint, 34.0);
        Array.Fill(_tBody, 36.0);
        _elapsedTimeSec = 0.0;

        const double par = 1.25;
        double bmrPerM2 = _bmrTotalW / Anthropometry.ComputeTotalBsaM2();
        double met = bmrPerM2 * par / SiQuantity.MetToWPerM2;
        double neutralTo = Jos3Parameters.FindNeutralOperativeTempC(met, rhPct: 50.0, v: 0.1, clo: 0.0);

        var initInput = Jos3StepInput.Uniform(neutralTo, neutralTo, 50.0, 0.1, 0.0, par, BodyPosture.Standing, 600.0);
        for (int i = 0; i < 10; i++)
            RunStepInternal(initInput, passive: true, avaZero: true, advanceClock: false, initializationStepSec: 60_000.0);

        for (int s = 0; s < Jos3Parameters.NumSegments; s++)
        {
            _crSetPoint[s] = _tBody[Jos3Parameters.CoreIndex[s]];
            _skSetPoint[s] = _tBody[Jos3Parameters.SkinIndex[s]];
        }
        _elapsedTimeSec = 0.0;
    }

    public Jos3StepOutput Step(Jos3StepInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return RunStepInternal(input, passive: false, avaZero: false, advanceClock: true);
    }

    public Jos3SimulationResult Simulate(
        Jos3StepInput input,
        int steps,
        bool recordTrajectory = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (steps <= 0 || steps > (recordTrajectory ? TransientSimulationRunner.MaxRecordedSteps : TransientSimulationRunner.MaxSteps) ||
            steps * input.TimeStepSec > TransientSimulationRunner.MaxDurationSec)
            throw new ArgumentOutOfRangeException(nameof(steps), "Simulation exceeds the research duration or step budget.");

        double start = _elapsedTimeSec;
        var trajectory = recordTrajectory ? new List<Jos3StepOutput>(steps) : new List<Jos3StepOutput>(1);
        Jos3StepOutput? last = null;
        for (int i = 0; i < steps; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = Step(input);
            last = output with { ElapsedTimeSec = output.ElapsedTimeSec - start };
            if (recordTrajectory)
                trajectory.Add(last);
        }

        if (!recordTrajectory && last is not null)
            trajectory.Add(last);

        return new Jos3SimulationResult(
            ModelVersion,
            UpstreamAttribution,
            Anthropometry.ProfileId,
            steps * input.TimeStepSec,
            input.TimeStepSec,
            last!,
            new ReadOnlyCollection<Jos3StepOutput>(trajectory),
            recordTrajectory,
            input.DescribePhase("uniform", false, ModelVersion, Anthropometry.ProfileId) is { } phase
                ? Array.AsReadOnly(new[] { phase }) : null);
    }

    private Jos3StepOutput RunStepInternal(Jos3StepInput input, bool passive, bool avaZero, bool advanceClock, double? initializationStepSec = null)
    {
        const int nSeg = Jos3Parameters.NumSegments;
        const int nNodes = Jos3Parameters.NumNodes;
        double dt = initializationStepSec ?? input.TimeStepSec;

        var tcr = new double[nSeg];
        var tsk = new double[nSeg];
        for (int i = 0; i < nSeg; i++)
        {
            tcr[i] = _tBody[Jos3Parameters.CoreIndex[i]];
            tsk[i] = _tBody[Jos3Parameters.SkinIndex[i]];
        }

        var hc = Jos3Parameters.FixedConvectiveCoef(input.Posture, input.AirSpeedMs, input.AirTemperatureC, tsk);
        var hr = Jos3Parameters.FixedRadiativeCoef(input.Posture);

        var to = new double[nSeg];
        var rt = new double[nSeg];
        var retKPa = new double[nSeg]; // [m2*kPa/W] matching JOS-3 internal units

        for (int i = 0; i < nSeg; i++)
        {
            to[i] = (hc[i] * input.AirTemperatureC[i] + hr[i] * input.MeanRadiantTemperatureC[i]) / (hc[i] + hr[i]);
            double clo = Math.Max(0.0, input.ClothingInsulationClo[i]);
            double fcl = input.ClothingAreaFactorOverride is not null
                ? Math.Max(1.0, input.ClothingAreaFactorOverride[i])
                : (clo < 0.5 ? clo * 0.2 + 1.0 : clo * 0.1 + 1.05);

            double ra = 1.0 / (hc[i] + hr[i]);
            double rcl = SiQuantity.CloToM2KPerW * clo;
            rt[i] = ra / fcl + rcl;

            double reaKPa = 1.0 / (Jos3Parameters.LewisRateKPerKPa * hc[i]);
            if (input.EvaporativeMode == EvaporativeCouplingMode.ExplicitLocalEvaporativeResistance &&
                input.ExplicitIntrinsicEvapResistanceM2PaPerW is not null)
            {
                // Convert m2*Pa/W -> m2*kPa/W; combine once with boundary reaKPa / fcl (zero double counting)
                double reclKPa = Math.Max(0.0, input.ExplicitIntrinsicEvapResistanceM2PaPerW[i]) * 1e-3;
                retKPa[i] = reaKPa / fcl + reclKPa;
            }
            else
            {
                double reclKPa = rcl / (Jos3Parameters.LewisRateKPerKPa * input.ClothingVaporPermeationEfficiency);
                retKPa[i] = reaKPa / fcl + reclKPa;
            }
        }

        // Error signals relative to setpoints
        var errCr = new double[nSeg];
        var errSk = new double[nSeg];
        double wrms = 0.0, clds = 0.0;
        for (int i = 0; i < nSeg; i++)
        {
            errCr[i] = passive ? 0.0 : tcr[i] - _crSetPoint[i];
            errSk[i] = passive ? 0.0 : tsk[i] - _skSetPoint[i];
            if (errSk[i] > 0.0) wrms += errSk[i] * Jos3Parameters.ThermalReceptorWeights[i];
            else clds += -errSk[i] * Jos3Parameters.ThermalReceptorWeights[i];
        }

        // 1. Sweating & skin evaporation [W]
        var wet = new double[nSeg];
        var eSk = new double[nSeg];
        var eMax = new double[nSeg];
        double sigSweat = Math.Max(0.0, 371.2 * errCr[0] + 33.64 * (wrms - clds)) * _bsaRate;
        for (int i = 0; i < nSeg; i++)
        {
            double pA = Jos3Parameters.AntoineKPa(input.AirTemperatureC[i]) * input.RelativeHumidityPct[i] / 100.0;
            double pSkS = Jos3Parameters.AntoineKPa(tsk[i]);
            double em = (pSkS - pA) / retKPa[i] * _localBsa[i];
            if (em == 0.0) em = 0.001;
            eMax[i] = em;

            double sdSweat = Anthropometry.AgeYears < 60 ? 1.0 : Jos3Parameters.SkinSweatAge60Factor[i];
            double eSw = Jos3Parameters.SkinSweatDistribution[i] * sigSweat * sdSweat * Math.Pow(2.0, errSk[i] / 10.0);
            double w = Math.Min(1.0, 0.06 + 0.94 * (eSw / em));
            wet[i] = w;
            eSk[i] = w * em;
        }

        // 2. Skin blood flow & AVA blood flow [L/h]
        var bfSkin = new double[nSeg];
        double sigDilat = Math.Max(0.0, 100.5 * errCr[0] + 6.4 * (wrms - clds));
        double sigStric = Math.Max(0.0, -10.8 * errCr[0] - 10.8 * (wrms - clds));
        for (int i = 0; i < nSeg; i++)
        {
            double sdDilat = Anthropometry.AgeYears < 60 ? 1.0 : Jos3Parameters.SkinDilatationAge60Factor[i];
            bfSkin[i] = (1.0 + Jos3Parameters.SkinDilatationDistribution[i] * sdDilat * sigDilat)
                        / (1.0 + Jos3Parameters.SkinConstrictionDistribution[i] * sigStric)
                        * Jos3Parameters.BasalSkinBloodFlow[i]
                        * Math.Pow(2.0, errSk[i] / 6.0)
                        * _bfbRate;
        }

        double bfAvaHand = 0.0, bfAvaFoot = 0.0;
        if (!(avaZero && passive))
        {
            double errBcr = (errCr[2] * 10.2975 + errCr[3] * 9.3935 + errCr[4] * 4.488) / (10.2975 + 9.3935 + 4.488);
            double errMsk = 0.0;
            for (int i = 0; i < nSeg; i++)
                errMsk += errSk[i] * Jos3Parameters.DefaultLocalBsa[i];
            errMsk /= Jos3Parameters.DefaultLocalBsaSum;

            double sigAvaHand = Math.Clamp(0.265 * (errMsk + 0.43) + 0.953 * (errBcr + 0.1905) + 0.9126, 0.0, 1.0);
            double sigAvaFoot = Math.Clamp(0.265 * (errMsk - 0.997) + 0.953 * (errBcr + 0.0095) + 0.9126, 0.0, 1.0);
            bfAvaHand = 1.71 * _bfbRate * sigAvaHand;
            bfAvaFoot = 2.16 * _bfbRate * sigAvaFoot;
        }

        // 3. Shivering & Non-shivering thermogenesis [W]
        double sigShiv = Math.Max(0.0, 24.36 * clds * (-errCr[0]));
        double sdShiv = Anthropometry.AgeYears switch
        {
            < 30 => 1.0,
            < 40 => 0.97514,
            < 50 => 0.95028,
            < 60 => 0.92818,
            < 70 => 0.90055,
            < 80 => 0.86188,
            _ => 0.82597
        };
        var qShiv = new double[nSeg];
        for (int i = 0; i < nSeg; i++)
            qShiv[i] = Jos3Parameters.ShiveringDistribution[i] * _bsaRate * sdShiv * sigShiv;

        // NST (Asaka 2016, default bat_positive = False, cold_acclimated = False in JOS-3)
        double bmi = Anthropometry.WeightKg / (Anthropometry.HeightM * Anthropometry.HeightM);
        double bat = Math.Pow(10.0, -0.10502 * bmi + 2.7708);
        bat *= Anthropometry.AgeYears < 30 ? 1.61 : Anthropometry.AgeYears < 40 ? 1.00 : 0.80;
        // Default JOS-3 option bat_positive = False
        bat *= Anthropometry.AgeYears < 30 ? 44.0 / 83.0
             : Anthropometry.AgeYears < 40 ? 15.0 / 38.0
             : Anthropometry.AgeYears < 50 ? 7.0 / 26.0
             : Anthropometry.AgeYears < 60 ? 1.0 / 8.0
             : 0.0;
        double nstThres = (1.80 * bat + 2.43) + 5.62;
        double sigNst = Math.Min(2.8 * clds, nstThres);
        var qNst = new double[nSeg];
        for (int i = 0; i < nSeg; i++)
            qNst[i] = _bsaRate * Jos3Parameters.NstDistribution[i] * sigNst;

        // 4. Work & total thermogenesis [W]
        double qWorkAll = (input.PhysicalActivityRatio - 1.0) * _bmrTotalW;
        var qWork = new double[nSeg];
        var qCore = new double[nSeg];
        var qMuscle = new double[nSeg];
        var qFat = new double[nSeg];
        var qSkin = new double[nSeg];
        double qThermTotal = 0.0, qWorkSum = 0.0, qShivSum = 0.0, qNstSum = 0.0;

        for (int i = 0; i < nSeg; i++)
        {
            qWork[i] = qWorkAll * Jos3Parameters.WorkDistribution[i];
            qCore[i] = _bmrCore[i] + qNst[i];
            qMuscle[i] = _bmrMuscle[i];
            qFat[i] = _bmrFat[i];
            qSkin[i] = _bmrSkin[i];

            if (Jos3Parameters.MuscleIndex[i] >= 0)
                qMuscle[i] += qWork[i] + qShiv[i];
            else
                qCore[i] += qWork[i] + qShiv[i];

            qThermTotal += qCore[i] + qMuscle[i] + qFat[i] + qSkin[i];
            qWorkSum += qWork[i];
            qShivSum += qShiv[i];
            qNstSum += qNst[i];
        }

        // 5. Core, muscle, fat blood flow [L/h]
        var bfCore = new double[nSeg];
        var bfMuscle = new double[nSeg];
        var bfFat = new double[nSeg];
        double cardiacOutput = 2.0 * bfAvaHand + 2.0 * bfAvaFoot;
        for (int i = 0; i < nSeg; i++)
        {
            bfCore[i] = Jos3Parameters.BasalCoreBloodFlow[i] * _bfbRate;
            bfMuscle[i] = Jos3Parameters.BasalMuscleBloodFlow[i] * _bfbRate;
            bfFat[i] = Jos3Parameters.BasalFatBloodFlow[i] * _bfbRate;
            if (Jos3Parameters.MuscleIndex[i] >= 0)
                bfMuscle[i] += (qWork[i] + qShiv[i]) / 1.163;
            else
                bfCore[i] += (qWork[i] + qShiv[i]) / 1.163;
            cardiacOutput += bfCore[i] + bfMuscle[i] + bfFat[i] + bfSkin[i];
        }

        // 6. Respiration & skin sensible heat loss [W]
        double pAHead = Jos3Parameters.AntoineKPa(input.AirTemperatureC[0]) * input.RelativeHumidityPct[0] / 100.0;
        double resSh = 0.0014 * qThermTotal * (34.0 - input.AirTemperatureC[0]);
        double resLh = 0.0173 * qThermTotal * (5.87 - pAHead);
        double qResTotal = resSh + resLh;

        double qSkinSensTotal = 0.0, qSkinLatTotal = 0.0, extraLossTotal = 0.0, groundHeatLossW = 0.0;
        double groundSink = input.GroundTemperatureC.GetValueOrDefault();
        for (int i = 0; i < nSeg; i++)
        {
            double airConductance = input.AirDryConductanceWPerM2K?[i] ?? 1.0 / rt[i];
            double airSink = input.DryAirOperativeTemperatureC ?? to[i];
            double groundConductance = input.GroundDryConductanceWPerM2K?[i] ?? 0.0;
            qSkinSensTotal += (tsk[i] - airSink) * airConductance * _localBsa[i];
            groundHeatLossW += (tsk[i] - groundSink) * groundConductance * _localBsa[i];
            qSkinLatTotal += eSk[i];
            if (input.ExtraSkinHeatLossWBySegment is not null)
                extraLossTotal += input.ExtraSkinHeatLossWBySegment[i];
        }

        // 7. Assemble 85x85 blood-flow + conductance implicit system: A * T_new = rhs
        var arrBf = BuildBloodFlowMatrix(bfCore, bfMuscle, bfFat, bfSkin, bfAvaHand, bfAvaFoot);
        var arrA = new double[nNodes, nNodes];
        var arrB = new double[nNodes];
        var arrQ = new double[nNodes];
        var arrTo = new double[nNodes];

        for (int i = 0; i < nSeg; i++)
        {
            int skIdx = Jos3Parameters.SkinIndex[i];
            double airConductance = input.AirDryConductanceWPerM2K?[i] ?? 1.0 / rt[i];
            double airSink = input.DryAirOperativeTemperatureC ?? to[i];
            double groundConductance = input.GroundDryConductanceWPerM2K?[i] ?? 0.0;
            double totalConductance = airConductance + groundConductance;
            arrB[skIdx] = totalConductance * _localBsa[i] / _cap[skIdx] * dt;
            arrTo[skIdx] = groundConductance == 0.0 ? airSink :
                (airConductance * airSink + groundConductance * groundSink) / totalConductance;

            arrQ[Jos3Parameters.CoreIndex[i]] += qCore[i];
            if (Jos3Parameters.MuscleIndex[i] >= 0) arrQ[Jos3Parameters.MuscleIndex[i]] += qMuscle[i];
            if (Jos3Parameters.FatIndex[i] >= 0) arrQ[Jos3Parameters.FatIndex[i]] += qFat[i];
            arrQ[skIdx] += qSkin[i] - eSk[i];
            if (input.ExtraSkinHeatLossWBySegment is not null)
                arrQ[skIdx] -= input.ExtraSkinHeatLossWBySegment[i];
        }
        arrQ[Jos3Parameters.CoreIndex[2]] -= qResTotal; // Chest core respiration loss

        var rhs = new double[nNodes];
        for (int r = 0; r < nNodes; r++)
        {
            double invCapDt = dt / _cap[r];
            double rowSum = 0.0;
            for (int c = 0; c < nNodes; c++)
            {
                double coeff = (_cdt[r, c] + arrBf[r, c]) * invCapDt;
                arrA[r, c] = -coeff;
                rowSum += coeff;
            }
            arrA[r, r] += 1.0 + rowSum + arrB[r];
            rhs[r] = _tBody[r] + arrB[r] * arrTo[r] + arrQ[r] * invCapDt;
        }

        var tOld = _tBody;
        var tNew = SolveLinearSystem(arrA, rhs);
        _tBody = tNew;
        if (advanceClock)
            _elapsedTimeSec += dt;

        // Exact node heat-capacity energy change [W]
        double nodeEnergyChangeW = 0.0, implicitExternalHeatW = 0.0;
        for (int k = 0; k < nNodes; k++)
        {
            nodeEnergyChangeW += _cap[k] * (tNew[k] - tOld[k]) / dt;
            implicitExternalHeatW += arrQ[k] - arrB[k] * _cap[k] / dt * (tNew[k] - arrTo[k]);
        }

        // Package typed segment dictionaries
        var tCoreDict = new Dictionary<PhysiologicalSegmentId, double>(nSeg);
        var tSkinDict = new Dictionary<PhysiologicalSegmentId, double>(nSeg);
        var wetDict = new Dictionary<PhysiologicalSegmentId, double>(nSeg);
        var bfCoreDict = new Dictionary<PhysiologicalSegmentId, double>(nSeg);
        var bfSkinDict = new Dictionary<PhysiologicalSegmentId, double>(nSeg);

        double tSkinMean = 0.0, wetMean = 0.0;
        for (int i = 0; i < nSeg; i++)
        {
            var segId = (PhysiologicalSegmentId)i;
            double tc = _tBody[Jos3Parameters.CoreIndex[i]];
            double ts = _tBody[Jos3Parameters.SkinIndex[i]];
            tCoreDict[segId] = tc;
            tSkinDict[segId] = ts;
            wetDict[segId] = wet[i];
            bfCoreDict[segId] = bfCore[i];
            bfSkinDict[segId] = bfSkin[i];
            tSkinMean += ts * Jos3Parameters.DefaultLocalBsa[i];
            wetMean += wet[i] * Jos3Parameters.DefaultLocalBsa[i];
        }
        tSkinMean /= Jos3Parameters.DefaultLocalBsaSum;
        wetMean /= Jos3Parameters.DefaultLocalBsaSum;

        // Net heat storage flux residual (qThermTotal already includes qWork)
        double netStorageW = qThermTotal - qResTotal - qSkinSensTotal - qSkinLatTotal - extraLossTotal - groundHeatLossW;

        return new Jos3StepOutput(
            _elapsedTimeSec,
            dt,
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(tCoreDict),
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(tSkinDict),
            _tBody[Jos3Parameters.CentralBloodIndex],
            tSkinMean,
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(wetDict),
            wetMean,
            cardiacOutput,
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(bfCoreDict),
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(bfSkinDict),
            bfAvaHand,
            bfAvaFoot,
            qThermTotal,
            qWorkSum,
            qShivSum,
            qNstSum,
            qResTotal,
            qSkinSensTotal,
            qSkinLatTotal,
            extraLossTotal,
            netStorageW,
            nodeEnergyChangeW,
            implicitExternalHeatW - nodeEnergyChangeW,
            groundHeatLossW);
    }

    private static double[,] BuildBloodFlowMatrix(
        double[] bfCore,
        double[] bfMuscle,
        double[] bfFat,
        double[] bfSkin,
        double bfAvaHand,
        double bfAvaFoot)
    {
        const int nSeg = Jos3Parameters.NumSegments;
        var m = new double[Jos3Parameters.NumNodes, Jos3Parameters.NumNodes];
        const double c = Jos3Parameters.BloodHeatCapacityWhPerLK;

        // Local tissue perfusion
        for (int i = 0; i < nSeg; i++)
        {
            int art = Jos3Parameters.ArteryIndex[i];
            int vein = Jos3Parameters.VeinIndex[i];
            int cr = Jos3Parameters.CoreIndex[i];
            int sk = Jos3Parameters.SkinIndex[i];

            m[cr, art] += c * bfCore[i];
            m[sk, art] += c * bfSkin[i];
            m[vein, cr] += c * bfCore[i];
            m[vein, sk] += c * bfSkin[i];

            if (Jos3Parameters.MuscleIndex[i] >= 0)
            {
                int ms = Jos3Parameters.MuscleIndex[i];
                m[ms, art] += c * bfMuscle[i];
                m[vein, ms] += c * bfMuscle[i];
            }
            if (Jos3Parameters.FatIndex[i] >= 0)
            {
                int ft = Jos3Parameters.FatIndex[i];
                m[ft, art] += c * bfFat[i];
                m[vein, ft] += c * bfFat[i];
            }
            if (i is 7 or 10) // LHand, RHand AVA
                m[Jos3Parameters.SfVeinIndex[i], art] += c * bfAvaHand;
            if (i is 13 or 16) // LFoot, RFoot AVA
                m[Jos3Parameters.SfVeinIndex[i], art] += c * bfAvaFoot;
        }

        // Vessel blood flow totals
        var xbf = new double[nSeg];
        for (int i = 0; i < nSeg; i++)
            xbf[i] = bfCore[i] + bfMuscle[i] + bfFat[i] + bfSkin[i];

        var bfArt = new double[nSeg];
        var bfVein = new double[nSeg];
        bfArt[0] = bfVein[0] = xbf[0];
        bfArt[1] = bfVein[1] = xbf[1] + xbf[0];
        bfArt[2] = bfVein[2] = xbf[2];
        bfArt[3] = bfVein[3] = xbf[3];
        double lowerSum = xbf[11] + xbf[12] + xbf[13] + xbf[14] + xbf[15] + xbf[16];
        bfArt[4] = bfVein[4] = xbf[4] + lowerSum + 2.0 * bfAvaFoot;

        bfArt[5] = xbf[5] + xbf[6] + xbf[7] + bfAvaHand; bfVein[5] = xbf[5] + xbf[6] + xbf[7];
        bfArt[6] = xbf[6] + xbf[7] + bfAvaHand;          bfVein[6] = xbf[6] + xbf[7];
        bfArt[7] = xbf[7] + bfAvaHand;                   bfVein[7] = xbf[7];

        bfArt[8] = xbf[8] + xbf[9] + xbf[10] + bfAvaHand; bfVein[8] = xbf[8] + xbf[9] + xbf[10];
        bfArt[9] = xbf[9] + xbf[10] + bfAvaHand;          bfVein[9] = xbf[9] + xbf[10];
        bfArt[10] = xbf[10] + bfAvaHand;                  bfVein[10] = xbf[10];

        bfArt[11] = xbf[11] + xbf[12] + xbf[13] + bfAvaFoot; bfVein[11] = xbf[11] + xbf[12] + xbf[13];
        bfArt[12] = xbf[12] + xbf[13] + bfAvaFoot;           bfVein[12] = xbf[12] + xbf[13];
        bfArt[13] = xbf[13] + bfAvaFoot;                     bfVein[13] = xbf[13];

        bfArt[14] = xbf[14] + xbf[15] + xbf[16] + bfAvaFoot; bfVein[14] = xbf[14] + xbf[15] + xbf[16];
        bfArt[15] = xbf[15] + xbf[16] + bfAvaFoot;           bfVein[15] = xbf[15] + xbf[16];
        bfArt[16] = xbf[16] + bfAvaFoot;                     bfVein[16] = xbf[16];

        void Flow(int up, int down, double bf) => m[down, up] += c * bf;

        int cb = Jos3Parameters.CentralBloodIndex;
        int[] artIdx = Jos3Parameters.ArteryIndex;
        int[] veinIdx = Jos3Parameters.VeinIndex;
        int[] sfvIdx = Jos3Parameters.SfVeinIndex;

        // Head & Neck
        Flow(cb, artIdx[1], bfArt[1]);
        Flow(artIdx[1], artIdx[0], bfArt[0]);
        Flow(veinIdx[0], veinIdx[1], bfVein[0]);
        Flow(veinIdx[1], cb, bfVein[1]);

        // Chest, Back, Pelvis
        Flow(cb, artIdx[2], bfArt[2]); Flow(veinIdx[2], cb, bfVein[2]);
        Flow(cb, artIdx[3], bfArt[3]); Flow(veinIdx[3], cb, bfVein[3]);
        Flow(cb, artIdx[4], bfArt[4]); Flow(veinIdx[4], cb, bfVein[4]);

        // Left arm
        Flow(cb, artIdx[5], bfArt[5]);
        Flow(artIdx[5], artIdx[6], bfArt[6]);
        Flow(artIdx[6], artIdx[7], bfArt[7]);
        Flow(veinIdx[7], veinIdx[6], bfVein[7]);
        Flow(veinIdx[6], veinIdx[5], bfVein[6]);
        Flow(veinIdx[5], cb, bfVein[5]);
        Flow(sfvIdx[7], sfvIdx[6], bfAvaHand);
        Flow(sfvIdx[6], sfvIdx[5], bfAvaHand);
        Flow(sfvIdx[5], cb, bfAvaHand);

        // Right arm
        Flow(cb, artIdx[8], bfArt[8]);
        Flow(artIdx[8], artIdx[9], bfArt[9]);
        Flow(artIdx[9], artIdx[10], bfArt[10]);
        Flow(veinIdx[10], veinIdx[9], bfVein[10]);
        Flow(veinIdx[9], veinIdx[8], bfVein[9]);
        Flow(veinIdx[8], cb, bfVein[8]);
        Flow(sfvIdx[10], sfvIdx[9], bfAvaHand);
        Flow(sfvIdx[9], sfvIdx[8], bfAvaHand);
        Flow(sfvIdx[8], cb, bfAvaHand);

        // Left leg (branched from Pelvis)
        Flow(artIdx[4], artIdx[11], bfArt[11]);
        Flow(artIdx[11], artIdx[12], bfArt[12]);
        Flow(artIdx[12], artIdx[13], bfArt[13]);
        Flow(veinIdx[13], veinIdx[12], bfVein[13]);
        Flow(veinIdx[12], veinIdx[11], bfVein[12]);
        Flow(veinIdx[11], veinIdx[4], bfVein[11]);
        Flow(sfvIdx[13], sfvIdx[12], bfAvaFoot);
        Flow(sfvIdx[12], sfvIdx[11], bfAvaFoot);
        Flow(sfvIdx[11], veinIdx[4], bfAvaFoot);

        // Right leg (branched from Pelvis)
        Flow(artIdx[4], artIdx[14], bfArt[14]);
        Flow(artIdx[14], artIdx[15], bfArt[15]);
        Flow(artIdx[15], artIdx[16], bfArt[16]);
        Flow(veinIdx[16], veinIdx[15], bfVein[16]);
        Flow(veinIdx[15], veinIdx[14], bfVein[15]);
        Flow(veinIdx[14], veinIdx[4], bfVein[14]);
        Flow(sfvIdx[16], sfvIdx[15], bfAvaFoot);
        Flow(sfvIdx[15], sfvIdx[14], bfAvaFoot);
        Flow(sfvIdx[14], veinIdx[4], bfAvaFoot);

        return m;
    }

    private static double[] SolveLinearSystem(double[,] a, double[] b)
    {
        int n = b.Length;
        var x = new double[n];
        var rhs = (double[])b.Clone();

        for (int col = 0; col < n; col++)
        {
            int pivot = col;
            double maxAbs = Math.Abs(a[col, col]);
            for (int r = col + 1; r < n; r++)
            {
                double abs = Math.Abs(a[r, col]);
                if (abs > maxAbs)
                {
                    maxAbs = abs;
                    pivot = r;
                }
            }

            if (pivot != col)
            {
                for (int c = col; c < n; c++)
                    (a[col, c], a[pivot, c]) = (a[pivot, c], a[col, c]);
                (rhs[col], rhs[pivot]) = (rhs[pivot], rhs[col]);
            }

            double diag = a[col, col];
            if (Math.Abs(diag) < 1e-18)
                throw new InvalidOperationException("JOS-3 thermal system matrix is singular.");

            for (int r = col + 1; r < n; r++)
            {
                double factor = a[r, col] / diag;
                if (factor == 0.0) continue;
                for (int c = col + 1; c < n; c++)
                    a[r, c] -= factor * a[col, c];
                rhs[r] -= factor * rhs[col];
            }
        }

        for (int r = n - 1; r >= 0; r--)
        {
            double sum = rhs[r];
            for (int c = r + 1; c < n; c++)
                sum -= a[r, c] * x[c];
            x[r] = sum / a[r, r];
        }

        return x;
    }
}

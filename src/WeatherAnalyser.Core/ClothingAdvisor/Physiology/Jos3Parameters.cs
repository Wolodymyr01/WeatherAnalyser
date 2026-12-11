namespace WeatherAnalyser.Core.ClothingAdvisor.Physiology;

/// <summary>
/// Canonical 85-node, 17-segment JOS-3 parameter tables and construction helpers (#113, #118).
/// Ported from MIT-licensed pythermalcomfort==3.0.0 (Copyright (c) Federico Tartarini / CBE;
/// JOS-3 model by Takahashi et al., Energy &amp; Buildings, 2020, doi:10.1016/j.enbuild.2020.110575).
/// </summary>
internal static class Jos3Parameters
{
    public const int NumSegments = 17;
    public const int NumNodes = 85;
    public const int CentralBloodIndex = 0;

    public const double DefaultWeightKg = 74.43;
    public const double DefaultBloodFlowRateLPerH = 290.0;
    public const double LewisRateKPerKPa = 16.5;
    public const double BloodHeatCapacityWhPerLK = 1.067;

    // Reference segment BSA [m2] summing to 1.870 m2 (scaled by BsaRate to 1.868970 m2 for ref-adult-v1)
    public static readonly double[] DefaultLocalBsa =
    [
        0.110, 0.029, 0.175, 0.161, 0.221,
        0.096, 0.063, 0.050,
        0.096, 0.063, 0.050,
        0.209, 0.112, 0.056,
        0.209, 0.112, 0.056
    ];

    public static readonly double DefaultLocalBsaSum = DefaultLocalBsa.Sum();

    public static readonly double[] ThermalReceptorWeights =
    [
        0.0549, 0.0146, 0.1492, 0.1321, 0.2122,
        0.0227, 0.0117, 0.0923,
        0.0227, 0.0117, 0.0923,
        0.0501, 0.0251, 0.0167,
        0.0501, 0.0251, 0.0167
    ];

    public static readonly double[] SkinSweatDistribution =
    [
        0.064, 0.017, 0.146, 0.129, 0.206,
        0.051, 0.026, 0.0155,
        0.051, 0.026, 0.0155,
        0.073, 0.036, 0.0175,
        0.073, 0.036, 0.0175
    ];

    public static readonly double[] SkinSweatAge60Factor =
    [
        0.69, 0.69, 0.59, 0.52, 0.40,
        0.75, 0.75, 0.75,
        0.75, 0.75, 0.75,
        0.40, 0.40, 0.40,
        0.40, 0.40, 0.40
    ];

    public static readonly double[] BasalSkinBloodFlow =
    [
        1.754, 0.325, 1.967, 1.475, 2.272,
        0.91, 0.508, 1.114,
        0.91, 0.508, 1.114,
        1.456, 0.651, 0.934,
        1.456, 0.651, 0.934
    ];

    public static readonly double[] SkinDilatationDistribution =
    [
        0.0692, 0.0992, 0.0580, 0.0679, 0.0707,
        0.0400, 0.0373, 0.0632,
        0.0400, 0.0373, 0.0632,
        0.0736, 0.0411, 0.0623,
        0.0736, 0.0411, 0.0623
    ];

    public static readonly double[] SkinConstrictionDistribution =
    [
        0.0213, 0.0213, 0.0638, 0.0638, 0.0638,
        0.0213, 0.0213, 0.1489,
        0.0213, 0.0213, 0.1489,
        0.0213, 0.0213, 0.1489,
        0.0213, 0.0213, 0.1489
    ];

    public static readonly double[] SkinDilatationAge60Factor =
    [
        0.91, 0.91, 0.47, 0.47, 0.31,
        0.47, 0.47, 0.47,
        0.47, 0.47, 0.47,
        0.31, 0.31, 0.31,
        0.31, 0.31, 0.31
    ];

    public static readonly double[] BasalCoreBloodFlow =
    [
        35.251, 15.240, 89.214, 87.663, 18.686,
        1.808, 0.940, 0.217,
        1.808, 0.940, 0.217,
        1.406, 0.164, 0.080,
        1.406, 0.164, 0.080
    ];

    public static readonly double[] BasalMuscleBloodFlow =
    [
        0.682, 0, 0, 0, 12.614, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
    ];

    public static readonly double[] BasalFatBloodFlow =
    [
        0.265, 0, 0, 0, 2.219, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
    ];

    public static readonly double[] BmrCoreDist =
    [
        0.19551, 0.00324, 0.28689, 0.25677, 0.09509,
        0.01435, 0.00409, 0.00106,
        0.01435, 0.00409, 0.00106,
        0.01557, 0.00422, 0.00250,
        0.01557, 0.00422, 0.00250
    ];

    public static readonly double[] BmrMuscleDist =
    [
        0.00252, 0, 0, 0, 0.04804, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
    ];

    public static readonly double[] BmrFatDist =
    [
        0.00127, 0, 0, 0, 0.00950, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0
    ];

    public static readonly double[] BmrSkinDist =
    [
        0.00152, 0.00033, 0.00211, 0.00187, 0.00300,
        0.00059, 0.00031, 0.00059,
        0.00059, 0.00031, 0.00059,
        0.00144, 0.00027, 0.00118,
        0.00144, 0.00027, 0.00118
    ];

    public static readonly double[] WorkDistribution =
    [
        0, 0, 0.091, 0.08, 0.129,
        0.0262, 0.0139, 0.005,
        0.0262, 0.0139, 0.005,
        0.2010, 0.0990, 0.005,
        0.2010, 0.0990, 0.005
    ];

    public static readonly double[] ShiveringDistribution =
    [
        0.0339, 0.0436, 0.27394, 0.24102, 0.38754,
        0.00243, 0.00137, 0.0002,
        0.00243, 0.00137, 0.0002,
        0.0039, 0.00175, 0.00035,
        0.0039, 0.00175, 0.00035
    ];

    public static readonly double[] NstDistribution =
    [
        0.000, 0.190, 0.000, 0.190, 0.190,
        0.215, 0.000, 0.000,
        0.215, 0.000, 0.000,
        0.000, 0.000, 0.000,
        0.000, 0.000, 0.000
    ];

    // Node index tables for the 85-node vector (CB = 0, then per-segment artery/vein/[sfvein]/core/[muscle/fat]/skin)
    public static readonly int[] ArteryIndex = new int[NumSegments];
    public static readonly int[] VeinIndex = new int[NumSegments];
    public static readonly int[] SfVeinIndex = new int[NumSegments]; // -1 if absent
    public static readonly int[] CoreIndex = new int[NumSegments];
    public static readonly int[] MuscleIndex = new int[NumSegments]; // -1 if absent
    public static readonly int[] FatIndex = new int[NumSegments];    // -1 if absent
    public static readonly int[] SkinIndex = new int[NumSegments];

    static Jos3Parameters()
    {
        int cursor = 1;
        for (int i = 0; i < NumSegments; i++)
        {
            bool hasMuscleFat = i == 0 || i == 4; // Head, Pelvis
            bool hasSfVein = i >= 5;              // All 12 limb segments

            ArteryIndex[i] = cursor++;
            VeinIndex[i] = cursor++;
            SfVeinIndex[i] = hasSfVein ? cursor++ : -1;
            CoreIndex[i] = cursor++;
            MuscleIndex[i] = hasMuscleFat ? cursor++ : -1;
            FatIndex[i] = hasMuscleFat ? cursor++ : -1;
            SkinIndex[i] = cursor++;
        }

        if (cursor != NumNodes)
            throw new InvalidOperationException($"Expected {NumNodes} JOS-3 nodes, computed {cursor}.");
    }

    public static double BsaRate(AnthropometryProfile p) => p.ComputeTotalBsaM2() / DefaultLocalBsaSum;

    public static double[] LocalBsa(AnthropometryProfile p)
    {
        var r = BsaRate(p);
        var arr = new double[NumSegments];
        for (int i = 0; i < NumSegments; i++)
            arr[i] = DefaultLocalBsa[i] * r;
        return arr;
    }

    public static double WeightRate(AnthropometryProfile p) => p.WeightKg / DefaultWeightKg;

    public static double BfbRate(AnthropometryProfile p)
    {
        double ciPerHour = p.CardiacIndexLPerMinM2 * 60.0;
        if (p.AgeYears < 50) ciPerHour *= 1.0;
        else if (p.AgeYears < 60) ciPerHour *= 0.85;
        else if (p.AgeYears < 70) ciPerHour *= 0.75;
        else ciPerHour *= 0.70;

        double bfbAll = ciPerHour * BsaRate(p) * DefaultLocalBsaSum;
        return bfbAll / DefaultBloodFlowRateLPerH;
    }

    public static double BasalMetW(AnthropometryProfile p)
    {
        double bmrKcalDay = p.BmrEquation switch
        {
            BmrEquation.HarrisBenedict => p.Sex == BiologicalSex.Male
                ? 88.362 + 13.397 * p.WeightKg + 500.3 * p.HeightM - 5.677 * p.AgeYears
                : 447.593 + 9.247 * p.WeightKg + 479.9 * p.HeightM - 4.330 * p.AgeYears,
            BmrEquation.HarrisBenedictOrigin => p.Sex == BiologicalSex.Male
                ? 66.4730 + 13.7516 * p.WeightKg + 500.33 * p.HeightM - 6.7550 * p.AgeYears
                : 655.0955 + 9.5634 * p.WeightKg + 184.96 * p.HeightM - 4.6756 * p.AgeYears,
            BmrEquation.Ganpule => (p.Sex == BiologicalSex.Male
                ? 0.0481 * p.WeightKg + 2.34 * p.HeightM - 0.0138 * p.AgeYears - 0.4235
                : 0.0481 * p.WeightKg + 2.34 * p.HeightM - 0.0138 * p.AgeYears - 0.9708) * (1000.0 / 4.186),
            _ => 88.362 + 13.397 * p.WeightKg + 500.3 * p.HeightM - 5.677 * p.AgeYears
        };

        return Math.Max(68.0, bmrKcalDay * 0.048);
    }

    public static double AntoineKPa(double tempC) =>
        Math.Exp(16.6536 - 4030.183 / (tempC + 235.0));

    public static double[,] BuildConductanceMatrix(AnthropometryProfile p)
    {
        double[] cdtCrSk = p.BodyFatPct switch
        {
            < 12.5 => [1.341, 0.930, 1.879, 1.729, 2.370, 1.557, 1.018, 2.210, 1.557, 1.018, 2.210, 2.565, 1.378, 3.404, 2.565, 1.378, 3.404],
            < 17.5 => [1.311, 0.909, 1.785, 1.643, 2.251, 1.501, 0.982, 2.183, 1.501, 0.982, 2.183, 2.468, 1.326, 3.370, 2.468, 1.326, 3.370],
            < 22.5 => [1.282, 0.889, 1.698, 1.563, 2.142, 1.448, 0.947, 2.156, 1.448, 0.947, 2.156, 2.375, 1.276, 3.337, 2.375, 1.276, 3.337],
            < 27.5 => [1.255, 0.870, 1.618, 1.488, 2.040, 1.396, 0.913, 2.130, 1.396, 0.913, 2.130, 2.285, 1.227, 3.304, 2.285, 1.227, 3.304],
            _ => [1.227, 0.852, 1.542, 1.419, 1.945, 1.346, 0.880, 1.945, 1.346, 0.880, 1.945, 2.198, 1.181, 3.271, 2.198, 1.181, 3.271]
        };

        var cdtCrMs = new double[NumSegments];
        var cdtMsFat = new double[NumSegments];
        var cdtFatSk = new double[NumSegments];
        cdtCrMs[0] = 1.601; cdtMsFat[0] = 13.222; cdtFatSk[0] = 16.008;
        cdtCrMs[4] = 3.0813; cdtMsFat[4] = 10.3738; cdtFatSk[4] = 41.4954;

        double[] cdtVesCr = [0, 0, 0, 0, 0, 0.586, 0.383, 1.534, 0.586, 0.383, 1.534, 0.810, 0.435, 1.816, 0.810, 0.435, 1.816];
        double[] cdtSfvSk = [0, 0, 0, 0, 0, 57.735, 37.768, 16.634, 57.735, 37.768, 16.634, 102.012, 54.784, 24.277, 102.012, 54.784, 24.277];
        double[] cdtArtVein = [0, 0, 0, 0, 0, 0.537, 0.351, 0.762, 0.537, 0.351, 0.762, 0.826, 0.444, 0.992, 0.826, 0.444, 0.992];

        double wr = WeightRate(p);
        double bsar = BsaRate(p);
        double sphereScale = wr / bsar;
        double cylScale = (bsar * bsar) / wr;

        for (int i = 0; i < NumSegments; i++)
        {
            double s = i < 2 ? sphereScale : cylScale;
            cdtCrSk[i] *= s;
            cdtCrMs[i] *= s;
            cdtMsFat[i] *= s;
            cdtFatSk[i] *= s;
            cdtVesCr[i] *= s;
            cdtSfvSk[i] *= s;
            cdtArtVein[i] *= s;
        }

        var cdt = new double[NumNodes, NumNodes];
        void Sym(int a, int b, double val)
        {
            cdt[a, b] += val;
            cdt[b, a] += val;
        }

        for (int i = 0; i < NumSegments; i++)
        {
            Sym(ArteryIndex[i], VeinIndex[i], cdtArtVein[i]);
            Sym(ArteryIndex[i], CoreIndex[i], cdtVesCr[i]);
            Sym(VeinIndex[i], CoreIndex[i], cdtVesCr[i]);

            if (SfVeinIndex[i] >= 0)
                Sym(SfVeinIndex[i], SkinIndex[i], cdtSfvSk[i]);

            if (MuscleIndex[i] >= 0)
            {
                Sym(CoreIndex[i], MuscleIndex[i], cdtCrMs[i]);
                Sym(MuscleIndex[i], FatIndex[i], cdtMsFat[i]);
                Sym(FatIndex[i], SkinIndex[i], cdtFatSk[i]);
            }
            else
            {
                Sym(CoreIndex[i], SkinIndex[i], cdtCrSk[i]);
            }
        }

        return cdt;
    }

    public static double[] BuildCapacityVectorJPerK(AnthropometryProfile p)
    {
        double[] capArt = [0.096, 0.025, 0.12, 0.111, 0.265, 0.0186, 0.0091, 0.0044, 0.0186, 0.0091, 0.0044, 0.0813, 0.04, 0.0103, 0.0813, 0.04, 0.0103];
        double[] capVein = [0.321, 0.085, 0.424, 0.39, 0.832, 0.046, 0.024, 0.01, 0.046, 0.024, 0.01, 0.207, 0.1, 0.024, 0.207, 0.1, 0.024];
        double[] capSfv = [0, 0, 0, 0, 0, 0.025, 0.015, 0.011, 0.025, 0.015, 0.011, 0.074, 0.05, 0.021, 0.074, 0.05, 0.021];
        double capCb = 1.999;
        double[] capCr = [1.7229, 0.564, 10.2975, 9.3935, 4.488, 1.6994, 1.1209, 0.1536, 1.6994, 1.1209, 0.1536, 5.3117, 2.867, 0.2097, 5.3117, 2.867, 0.2097];
        double[] capMs = [0.305, 0, 0, 0, 7.409, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        double[] capFat = [0.203, 0, 0, 0, 1.947, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        double[] capSk = [0.1885, 0.058, 0.441, 0.406, 0.556, 0.126, 0.084, 0.088, 0.126, 0.084, 0.088, 0.334, 0.169, 0.107, 0.334, 0.169, 0.107];

        double bfbr = BfbRate(p);
        double wr = WeightRate(p);

        var cap = new double[NumNodes];
        cap[CentralBloodIndex] = capCb * bfbr;
        for (int i = 0; i < NumSegments; i++)
        {
            cap[ArteryIndex[i]] = capArt[i] * bfbr;
            cap[VeinIndex[i]] = capVein[i] * bfbr;
            if (SfVeinIndex[i] >= 0) cap[SfVeinIndex[i]] = capSfv[i] * bfbr;
            cap[CoreIndex[i]] = capCr[i] * wr;
            if (MuscleIndex[i] >= 0)
            {
                cap[MuscleIndex[i]] = capMs[i] * wr;
                cap[FatIndex[i]] = capFat[i] * wr;
            }
            cap[SkinIndex[i]] = capSk[i] * wr;
        }

        for (int k = 0; k < NumNodes; k++)
            cap[k] *= 3600.0; // Wh/K -> J/K

        return cap;
    }

    public static double[] FixedConvectiveCoef(BodyPosture posture, IReadOnlyList<double> v, IReadOnlyList<double> tdb, double[] tsk)
    {
        double[] hcNat = posture switch
        {
            BodyPosture.Standing => [4.48, 4.48, 2.97, 2.91, 2.85, 3.61, 3.55, 3.67, 3.61, 3.55, 3.67, 2.80, 2.04, 2.04, 2.80, 2.04, 2.04],
            BodyPosture.Sitting => [4.75, 4.75, 3.12, 2.48, 1.84, 3.76, 3.62, 2.06, 3.76, 3.62, 2.06, 2.98, 2.98, 2.62, 2.98, 2.98, 2.62],
            BodyPosture.Lying => ComputeLyingNaturalHc(tdb, tsk),
            _ => [4.48, 4.48, 2.97, 2.91, 2.85, 3.61, 3.55, 3.67, 3.61, 3.55, 3.67, 2.80, 2.04, 2.04, 2.80, 2.04, 2.04]
        };

        double[] hcA = [15.0, 15.0, 11.0, 17.0, 13.0, 17.0, 17.0, 20.0, 17.0, 17.0, 20.0, 14.0, 15.8, 15.1, 14.0, 15.8, 15.1];
        double[] hcB = [0.62, 0.62, 0.67, 0.49, 0.60, 0.59, 0.61, 0.60, 0.59, 0.61, 0.60, 0.61, 0.74, 0.62, 0.61, 0.74, 0.62];

        var hc = new double[NumSegments];
        double meanHc = 0.0, meanVa = 0.0;
        for (int i = 0; i < NumSegments; i++)
        {
            hc[i] = v[i] < 0.2 ? hcNat[i] : hcA[i] * Math.Pow(v[i], hcB[i]);
            meanHc += hc[i] * DefaultLocalBsa[i];
            meanVa += v[i] * DefaultLocalBsa[i];
        }
        meanHc /= DefaultLocalBsaSum;
        meanVa /= DefaultLocalBsaSum;

        double meanHcWhole = Math.Max(3.0, 8.600001 * Math.Pow(meanVa, 0.53));
        double scale = meanHcWhole / meanHc;
        for (int i = 0; i < NumSegments; i++)
            hc[i] *= scale;

        return hc;
    }

    private static double[] ComputeLyingNaturalHc(IReadOnlyList<double> tdb, double[] tsk)
    {
        double[] a = [1.105, 1.105, 1.211, 1.211, 1.211, 0.913, 2.081, 2.178, 0.913, 2.081, 2.178, 0.945, 0.385, 0.200, 0.945, 0.385, 0.200];
        double[] b = [0.345, 0.345, 0.046, 0.046, 0.046, 0.373, 0.850, 0.297, 0.373, 0.850, 0.297, 0.447, 0.580, 0.966, 0.447, 0.580, 0.966];
        var hc = new double[NumSegments];
        for (int i = 0; i < NumSegments; i++)
            hc[i] = a[i] * Math.Pow(Math.Abs(tdb[i] - tsk[i]), b[i]);
        return hc;
    }

    public static double[] FixedRadiativeCoef(BodyPosture posture)
    {
        double[] hr = posture switch
        {
            BodyPosture.Standing => [4.89, 4.89, 4.32, 4.09, 4.32, 4.55, 4.43, 4.21, 4.55, 4.43, 4.21, 4.77, 5.34, 6.14, 4.77, 5.34, 6.14],
            BodyPosture.Sitting => [4.96, 4.96, 3.99, 4.64, 4.21, 4.96, 4.21, 4.74, 4.96, 4.21, 4.74, 4.10, 4.74, 6.36, 4.10, 4.74, 6.36],
            BodyPosture.Lying => [5.475, 5.475, 3.463, 3.463, 3.463, 4.249, 4.835, 4.119, 4.249, 4.835, 4.119, 4.440, 5.547, 6.085, 4.440, 5.547, 6.085],
            _ => [4.89, 4.89, 4.32, 4.09, 4.32, 4.55, 4.43, 4.21, 4.55, 4.43, 4.21, 4.77, 5.34, 6.14, 4.77, 5.34, 6.14]
        };

        double meanHr = 0.0;
        for (int i = 0; i < NumSegments; i++)
            meanHr += hr[i] * DefaultLocalBsa[i];
        meanHr /= DefaultLocalBsaSum;

        double scale = 4.7 / meanHr;
        for (int i = 0; i < NumSegments; i++)
            hr[i] *= scale;
        return hr;
    }

    /// <summary>
    /// ISO 7730 Fanger PMV equation used solely during JOS-3 initialization to find the neutral
    /// operative temperature (PMV = 0) for nude setpoint calibration, matching pythermalcomfort==3.0.0.
    /// </summary>
    public static double FindNeutralOperativeTempC(double met, double rhPct = 50.0, double v = 0.1, double clo = 0.0)
    {
        double to = 28.0;
        for (int iter = 0; iter < 100; iter++)
        {
            double pmv = ComputeIso7730Pmv(to, to, v, rhPct, met, clo);
            if (Math.Abs(pmv) < 0.001)
                return to;
            to -= pmv / 3.0;
        }
        return to;
    }

    private static double ComputeIso7730Pmv(double tdb, double tr, double vr, double rh, double met, double clo)
    {
        double pa = rh * 10.0 * Math.Exp(16.6536 - 4030.183 / (tdb + 235.0)); // Pa
        double icl = 0.155 * clo;
        double m = met * 58.15;
        double mw = m; // external work = 0
        double fcl = icl <= 0.078 ? 1.0 + 1.29 * icl : 1.05 + 0.645 * icl;
        double hcf = 12.1 * Math.Sqrt(vr);
        double taa = tdb + 273.0;
        double tra = tr + 273.0;
        double tcla = taa + (35.5 - tdb) / (3.5 * icl + 0.1);

        double p1 = icl * fcl;
        double p2 = p1 * 3.96;
        double p3 = p1 * 100.0;
        double p4 = p1 * taa;
        double p5 = 308.7 - 0.028 * mw + p2 * Math.Pow(tra / 100.0, 4);

        double xn = tcla / 100.0;
        double xf = xn;
        double hc = hcf;
        for (int i = 0; i < 150; i++)
        {
            xf = 0.5 * (xf + xn);
            double hcn = 2.38 * Math.Pow(Math.Abs(100.0 * xf - taa), 0.25);
            hc = Math.Max(hcf, hcn);
            xn = (p5 + p4 * hc - p2 * Math.Pow(xf, 4)) / (100.0 + p3 * hc);
            if (Math.Abs(xn - xf) <= 0.00015)
                break;
        }
        double tcl = 100.0 * xn - 273.0;

        double hl1 = 3.05 * 0.001 * (5733.0 - 6.99 * mw - pa);
        double hl2 = mw > 58.15 ? 0.42 * (mw - 58.15) : 0.0;
        double hl3 = 1.7 * 0.00001 * m * (5867.0 - pa);
        double hl4 = 0.0014 * m * (34.0 - tdb);
        double hl5 = 3.96 * fcl * (Math.Pow(xn, 4) - Math.Pow(tra / 100.0, 4));
        double hl6 = fcl * hc * (tcl - tdb);

        double ts = 0.303 * Math.Exp(-0.036 * m) + 0.028;
        return ts * (mw - hl1 - hl2 - hl3 - hl4 - hl5 - hl6);
    }
}

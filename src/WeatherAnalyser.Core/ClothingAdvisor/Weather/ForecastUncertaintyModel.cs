using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Weather;

/// <summary>
/// Separate provenance contract for weather forecasts (#132).
/// Intentionally distinct from DatasetIdentity (reanalysis) and ClimateProjectionIdentity (CMIP6)
/// so forecasts can never be silently mixed with historical archives or climatology.
/// </summary>
public sealed record ForecastIdentity
{
    public string Provider { get; }
    public string Model { get; }
    public long RunIssueTimeUtc { get; }
    public double GridLatitude { get; }
    public double GridLongitude { get; }
    public double Elevation { get; }
    public double ResolutionDegrees { get; }
    public int MemberCount { get; }
    public bool IsEnsemble { get; }

    public ForecastIdentity(
        string provider,
        string model,
        long runIssueTimeUtc,
        double gridLatitude,
        double gridLongitude,
        double elevation,
        double resolutionDegrees,
        int memberCount,
        bool isEnsemble)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        if (!double.IsFinite(gridLatitude) || gridLatitude is < -90.0 or > 90.0)
            throw new ArgumentOutOfRangeException(nameof(gridLatitude));
        if (!double.IsFinite(gridLongitude) || gridLongitude is < -180.0 or > 180.0)
            throw new ArgumentOutOfRangeException(nameof(gridLongitude));
        if (!double.IsFinite(elevation))
            throw new ArgumentOutOfRangeException(nameof(elevation));
        if (!double.IsFinite(resolutionDegrees) || resolutionDegrees <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(resolutionDegrees));
        if (memberCount < 1 || (isEnsemble && memberCount < 2))
            throw new ArgumentOutOfRangeException(nameof(memberCount), "Ensemble forecasts require at least 2 members.");

        Provider = provider;
        Model = model;
        RunIssueTimeUtc = runIssueTimeUtc;
        GridLatitude = gridLatitude;
        GridLongitude = gridLongitude;
        Elevation = elevation;
        ResolutionDegrees = resolutionDegrees;
        MemberCount = memberCount;
        IsEnsemble = isEnsemble;
    }
}

public enum ForecastUncertaintyBasis
{
    EnsembleMembers = 0,
    CalibratedErrorModel = 1,
    DeterministicPointOnly = 2
}

/// <summary>
/// Explicitly separate climatology reference baseline for skill comparison only — never merged into forecast members (#132).
/// </summary>
public sealed record ClimatologyReference(
    string ReferenceId,
    DatasetIdentity SourceDataset,
    YearRange SourceYears,
    double MeanAirTemperatureC,
    double StdDevAirTemperatureC,
    double MeanWindSpeed10mMs,
    int SampleDays)
{
    public WeatherSourceKind SourceKind => WeatherSourceKind.ClimatologySummary;
}

public sealed record ForecastMemberTrajectory(
    string MemberId,
    double Weight,
    IReadOnlyList<WeatherExposurePoint> Points);

public sealed record DeterministicForecastSlice(
    ForecastIdentity Identity,
    City City,
    LocalWindow Window,
    IReadOnlyList<WeatherExposurePoint> Points)
{
    public WeatherSourceKind SourceKind => WeatherSourceKind.ForecastDeterministic;
}

public sealed record EnsembleForecastSlice(
    ForecastIdentity Identity,
    City City,
    LocalWindow Window,
    IReadOnlyList<ForecastMemberTrajectory> Members)
{
    public WeatherSourceKind SourceKind => WeatherSourceKind.ForecastEnsemble;
}

/// <summary>
/// Versioned, empirically calibrated lead-time error profile for generating correlated perturbations
/// around a deterministic forecast when native ensemble members are unavailable (#132).
/// </summary>
public sealed record LeadTimeErrorProfile
{
    public string ProfileVersion { get; }
    public string CalibrationSource { get; }
    public IReadOnlyList<double> LeadHours { get; }
    public IReadOnlyList<double> AirTempErrorSdC { get; }
    public IReadOnlyList<double> RelativeHumidityErrorSdPct { get; }
    public IReadOnlyList<double> WindSpeed10mErrorSdMs { get; }
    public double TemporalAr1Phi { get; }
    public double TempRhCorrelation { get; }
    public double TempWindCorrelation { get; }
    public double RhWindCorrelation { get; }

    public LeadTimeErrorProfile(
        string profileVersion,
        string calibrationSource,
        IReadOnlyList<double> leadHours,
        IReadOnlyList<double> airTempErrorSdC,
        IReadOnlyList<double> relativeHumidityErrorSdPct,
        IReadOnlyList<double> windSpeed10mErrorSdMs,
        double temporalAr1Phi = 0.85,
        double tempRhCorrelation = -0.35,
        double tempWindCorrelation = 0.0,
        double rhWindCorrelation = 0.0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(calibrationSource);
        ArgumentNullException.ThrowIfNull(leadHours);
        ArgumentNullException.ThrowIfNull(airTempErrorSdC);
        ArgumentNullException.ThrowIfNull(relativeHumidityErrorSdPct);
        ArgumentNullException.ThrowIfNull(windSpeed10mErrorSdMs);
        if (leadHours.Count == 0 ||
            airTempErrorSdC.Count != leadHours.Count ||
            relativeHumidityErrorSdPct.Count != leadHours.Count ||
            windSpeed10mErrorSdMs.Count != leadHours.Count)
            throw new ArgumentException("LeadTimeErrorProfile arrays must be non-empty and equal length.");

        for (var i = 0; i < leadHours.Count; i++)
        {
            if (!double.IsFinite(leadHours[i]) || leadHours[i] < 0.0 || (i > 0 && leadHours[i] <= leadHours[i - 1]))
                throw new ArgumentException("LeadHours must be strictly increasing and non-negative.", nameof(leadHours));
            if (!double.IsFinite(airTempErrorSdC[i]) || airTempErrorSdC[i] < 0.0 ||
                !double.IsFinite(relativeHumidityErrorSdPct[i]) || relativeHumidityErrorSdPct[i] < 0.0 ||
                !double.IsFinite(windSpeed10mErrorSdMs[i]) || windSpeed10mErrorSdMs[i] < 0.0)
                throw new ArgumentOutOfRangeException(nameof(airTempErrorSdC), "Error SDs must be finite and non-negative.");
        }

        if (!double.IsFinite(temporalAr1Phi) || temporalAr1Phi is < 0.0 or >= 0.999)
            throw new ArgumentOutOfRangeException(nameof(temporalAr1Phi), "TemporalAr1Phi must be in [0, 0.999).");

        // Validate 3x3 correlation matrix is symmetric positive semi-definite (Sylvester's criterion).
        if (!IsValidCorrelation(tempRhCorrelation) || !IsValidCorrelation(tempWindCorrelation) || !IsValidCorrelation(rhWindCorrelation))
            throw new ArgumentOutOfRangeException(nameof(tempRhCorrelation), "Correlations must be finite in [-0.99, 0.99].");
        var det = 1.0
            - tempRhCorrelation * tempRhCorrelation
            - tempWindCorrelation * tempWindCorrelation
            - rhWindCorrelation * rhWindCorrelation
            + 2.0 * tempRhCorrelation * tempWindCorrelation * rhWindCorrelation;
        if (det <= 1e-6)
            throw new ArgumentException("Cross-variable correlation matrix must be positive definite.");

        ProfileVersion = profileVersion;
        CalibrationSource = calibrationSource;
        LeadHours = new ReadOnlyCollection<double>(leadHours.ToList());
        AirTempErrorSdC = new ReadOnlyCollection<double>(airTempErrorSdC.ToList());
        RelativeHumidityErrorSdPct = new ReadOnlyCollection<double>(relativeHumidityErrorSdPct.ToList());
        WindSpeed10mErrorSdMs = new ReadOnlyCollection<double>(windSpeed10mErrorSdMs.ToList());
        TemporalAr1Phi = temporalAr1Phi;
        TempRhCorrelation = tempRhCorrelation;
        TempWindCorrelation = tempWindCorrelation;
        RhWindCorrelation = rhWindCorrelation;
    }

    public (double TempSdC, double RhSdPct, double WindSdMs) InterpolateAtLeadHours(double leadHours)
    {
        if (leadHours <= LeadHours[0])
            return (AirTempErrorSdC[0], RelativeHumidityErrorSdPct[0], WindSpeed10mErrorSdMs[0]);
        if (leadHours >= LeadHours[^1])
            return (AirTempErrorSdC[^1], RelativeHumidityErrorSdPct[^1], WindSpeed10mErrorSdMs[^1]);

        for (var i = 1; i < LeadHours.Count; i++)
        {
            if (leadHours <= LeadHours[i])
            {
                var f = (leadHours - LeadHours[i - 1]) / (LeadHours[i] - LeadHours[i - 1]);
                return (
                    AirTempErrorSdC[i - 1] + (AirTempErrorSdC[i] - AirTempErrorSdC[i - 1]) * f,
                    RelativeHumidityErrorSdPct[i - 1] + (RelativeHumidityErrorSdPct[i] - RelativeHumidityErrorSdPct[i - 1]) * f,
                    WindSpeed10mErrorSdMs[i - 1] + (WindSpeed10mErrorSdMs[i] - WindSpeed10mErrorSdMs[i - 1]) * f);
            }
        }
        return (AirTempErrorSdC[^1], RelativeHumidityErrorSdPct[^1], WindSpeed10mErrorSdMs[^1]);
    }

    private static bool IsValidCorrelation(double r) => double.IsFinite(r) && r is >= -0.99 and <= 0.99;
}

public sealed record ForecastLeadSummary(
    long UtcSeconds,
    double LeadTimeHours,
    int ValidMemberCount,
    double AirTempP10C,
    double AirTempP50C,
    double AirTempP90C,
    double AirTempSpreadSdC,
    double Wind10mP50Ms,
    double Wind10mP90Ms);

public sealed record ForecastUncertaintySet(
    string ScenariosVersion,
    WeatherSourceKind SourceKind,
    ForecastIdentity Identity,
    City City,
    ForecastUncertaintyBasis UncertaintyBasis,
    string? ErrorProfileVersion,
    int? Seed,
    IReadOnlyList<ForecastMemberTrajectory> Members,
    IReadOnlyList<ForecastLeadSummary> LeadSummaries,
    ClimatologyReference? ClimatologyBaseline,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Limitations);

/// <summary>
/// CA-07.05 (#132): Forecast uncertainty representation and correlated lead-time perturbation generator.
/// Strictly separates forecasts from historical reanalysis and climatology baselines.
/// </summary>
public static class ForecastUncertaintyModel
{
    public static ForecastUncertaintySet FromEnsemble(
        EnsembleForecastSlice ensemble,
        ClimatologyReference? climatologyBaseline = null)
    {
        ArgumentNullException.ThrowIfNull(ensemble);
        if (!ensemble.Identity.IsEnsemble || ensemble.Members.Count < 2)
            throw new ArgumentException("EnsembleForecastSlice must contain at least 2 members.", nameof(ensemble));
        if (ensemble.Members.Count != ensemble.Identity.MemberCount)
            throw new ArgumentException("Member count does not match ForecastIdentity.MemberCount.", nameof(ensemble));

        var members = Array.AsReadOnly(ensemble.Members.Select(m => m with { Points = Array.AsReadOnly(m.Points.ToArray()) }).ToArray());
        ValidateAlignedMembers(ensemble.Identity, members);

        var summaries = BuildLeadSummaries(members, ensemble.Identity.RunIssueTimeUtc);
        var limitations = new List<string>
        {
            $"Forecast ensemble from {ensemble.Identity.Provider}/{ensemble.Identity.Model} issued at UTC {ensemble.Identity.RunIssueTimeUtc} ({ensemble.Members.Count} members).",
            "Ensemble members preserve joint temporal and cross-variable trajectories; strictly separated from historical reanalysis and climatology."
        };
        if (climatologyBaseline is not null)
            limitations.Add($"ClimatologyReference '{climatologyBaseline.ReferenceId}' is attached strictly as a separate comparison baseline and not merged into forecast members.");

        return new ForecastUncertaintySet(
            WeatherExposureVersions.ScenariosVersion,
            WeatherSourceKind.ForecastEnsemble,
            ensemble.Identity,
            ensemble.City,
            ForecastUncertaintyBasis.EnsembleMembers,
            ErrorProfileVersion: null,
            Seed: null,
            members,
            new ReadOnlyCollection<ForecastLeadSummary>(summaries),
            climatologyBaseline,
            Array.Empty<string>(),
            new ReadOnlyCollection<string>(limitations));
    }

    public static ForecastUncertaintySet FromDeterministic(
        DeterministicForecastSlice deterministic,
        LeadTimeErrorProfile? calibratedErrorProfile = null,
        int memberCount = 32,
        int seed = 7405,
        ClimatologyReference? climatologyBaseline = null)
    {
        ArgumentNullException.ThrowIfNull(deterministic);
        if (deterministic.Identity.IsEnsemble || deterministic.Identity.MemberCount != 1)
            throw new ArgumentException("Deterministic forecasts require a single-member identity.", nameof(deterministic));
        if (deterministic.Points.Count == 0)
            throw new ArgumentException("DeterministicForecastSlice must contain at least one point.", nameof(deterministic));

        ValidatePointLeadTimes(deterministic.Identity.RunIssueTimeUtc, deterministic.Points);

        var warnings = new List<string>();
        var limitations = new List<string>
        {
            $"Deterministic forecast from {deterministic.Identity.Provider}/{deterministic.Identity.Model} issued at UTC {deterministic.Identity.RunIssueTimeUtc}.",
            "Strictly separated from historical reanalysis and climatology."
        };

        if (calibratedErrorProfile is null)
        {
            warnings.Add("UncalibratedDeterministicOnly: no calibrated LeadTimeErrorProfile supplied; refusing to fabricate forecast uncertainty bounds.");
            var single = new ForecastMemberTrajectory("det:nominal", 1.0, Array.AsReadOnly(deterministic.Points.ToArray()));
            var singleList = new List<ForecastMemberTrajectory> { single };
            return new ForecastUncertaintySet(
                WeatherExposureVersions.ScenariosVersion,
                WeatherSourceKind.ForecastDeterministic,
                deterministic.Identity,
                deterministic.City,
                ForecastUncertaintyBasis.DeterministicPointOnly,
                ErrorProfileVersion: null,
                Seed: null,
                new ReadOnlyCollection<ForecastMemberTrajectory>(singleList),
                new ReadOnlyCollection<ForecastLeadSummary>(BuildLeadSummaries(singleList, deterministic.Identity.RunIssueTimeUtc)),
                climatologyBaseline,
                new ReadOnlyCollection<string>(warnings),
                new ReadOnlyCollection<string>(limitations));
        }

        if (memberCount < 2)
            throw new ArgumentOutOfRangeException(nameof(memberCount), "Calibrated perturbation requires at least 2 members.");

        // Cholesky factor L of 3x3 cross-variable correlation matrix [T, RH, Wind]
        var r12 = calibratedErrorProfile.TempRhCorrelation;
        var r13 = calibratedErrorProfile.TempWindCorrelation;
        var r23 = calibratedErrorProfile.RhWindCorrelation;
        var l11 = 1.0;
        var l21 = r12;
        var l22 = Math.Sqrt(Math.Max(1e-12, 1.0 - l21 * l21));
        var l31 = r13;
        var l32 = (r23 - l21 * l31) / l22;
        var l33 = Math.Sqrt(Math.Max(1e-12, 1.0 - l31 * l31 - l32 * l32));

        var phi = calibratedErrorProfile.TemporalAr1Phi;
        var rng = new Random(seed);
        var members = new List<ForecastMemberTrajectory>(memberCount);
        var weight = 1.0 / memberCount;

        for (var m = 0; m < memberCount; m++)
        {
            var pts = new List<WeatherExposurePoint>(deterministic.Points.Count);
            double zT = 0.0, zRh = 0.0, zW = 0.0;

            for (var t = 0; t < deterministic.Points.Count; t++)
            {
                var p = deterministic.Points[t];
                var leadH = p.LeadTimeHours ?? Math.Max(0.0, (p.UtcSeconds - deterministic.Identity.RunIssueTimeUtc) / 3600.0);
                var (sdT, sdRh, sdW) = calibratedErrorProfile.InterpolateAtLeadHours(leadH);

                var u1 = NextStandardNormal(rng);
                var u2 = NextStandardNormal(rng);
                var u3 = NextStandardNormal(rng);
                var eT = l11 * u1;
                var eRh = l21 * u1 + l22 * u2;
                var eW = l31 * u1 + l32 * u2 + l33 * u3;

                if (t == 0)
                {
                    zT = eT;
                    zRh = eRh;
                    zW = eW;
                }
                else
                {
                    double elapsedHours = (p.UtcSeconds - deterministic.Points[t - 1].UtcSeconds) / 3600.0;
                    double persistence = Math.Pow(phi, elapsedHours);
                    double innovation = Math.Sqrt(1.0 - persistence * persistence);
                    zT = persistence * zT + innovation * eT;
                    zRh = persistence * zRh + innovation * eRh;
                    zW = persistence * zW + innovation * eW;
                }

                var perturbedT = p.AirTemperatureC.HasValue ? p.AirTemperatureC.Value + sdT * zT : (double?)null;
                var perturbedRh = p.RelativeHumidityPct.HasValue
                    ? Math.Clamp(p.RelativeHumidityPct.Value + sdRh * zRh, 0.0, 100.0)
                    : (double?)null;
                var perturbedW = p.WindSpeed10mMs.HasValue
                    ? Math.Max(0.0, p.WindSpeed10mMs.Value + sdW * zW)
                    : (double?)null;

                pts.Add(new WeatherExposurePoint(
                    p.UtcSeconds,
                    p.LocalTime,
                    p.AnalysisDate,
                    perturbedT,
                    perturbedRh,
                    p.DewPointC,
                    perturbedW,
                    p.WindGust10mMs,
                    p.ShortwaveRadiationWPerM2,
                    p.CloudCoverPct,
                    p.SunshineDurationSec,
                    p.PrecipitationMmPerHr,
                    p.RainMmPerHr,
                    p.SnowfallCmPerHr,
                    p.WeatherCode,
                    leadH));
            }

            members.Add(new ForecastMemberTrajectory($"cal:{calibratedErrorProfile.ProfileVersion}:m{m:D3}", weight, pts.AsReadOnly()));
        }

        limitations.Add($"Perturbed using calibrated profile '{calibratedErrorProfile.ProfileVersion}' ({calibratedErrorProfile.CalibrationSource}) with seed={seed}, AR(1) phi={phi:0.##}.");

        var updatedIdentity = new ForecastIdentity(
            deterministic.Identity.Provider,
            deterministic.Identity.Model,
            deterministic.Identity.RunIssueTimeUtc,
            deterministic.Identity.GridLatitude,
            deterministic.Identity.GridLongitude,
            deterministic.Identity.Elevation,
            deterministic.Identity.ResolutionDegrees,
            memberCount,
            isEnsemble: true);

        return new ForecastUncertaintySet(
            WeatherExposureVersions.ScenariosVersion,
            WeatherSourceKind.ForecastEnsemble,
            updatedIdentity,
            deterministic.City,
            ForecastUncertaintyBasis.CalibratedErrorModel,
            calibratedErrorProfile.ProfileVersion,
            seed,
            new ReadOnlyCollection<ForecastMemberTrajectory>(members),
            new ReadOnlyCollection<ForecastLeadSummary>(BuildLeadSummaries(members, deterministic.Identity.RunIssueTimeUtc)),
            climatologyBaseline,
            new ReadOnlyCollection<string>(warnings),
            new ReadOnlyCollection<string>(limitations));
    }

    /// <summary>
    /// Guard helper preventing non-forecast slices from entering forecast uncertainty pipelines.
    /// </summary>
    public static void EnsureForecastSource(WeatherSourceKind sourceKind)
    {
        if (sourceKind is not (WeatherSourceKind.ForecastDeterministic or WeatherSourceKind.ForecastEnsemble))
            throw new InvalidOperationException($"Source kind '{sourceKind}' is not a forecast; forecasts must remain strictly separated from reanalysis and climatology.");
    }

    private static void ValidateAlignedMembers(ForecastIdentity identity, IReadOnlyList<ForecastMemberTrajectory> members)
    {
        var count = members[0].Points.Count;
        if (count == 0)
            throw new ArgumentException("Forecast members must contain at least one point.");

        var weightSum = 0.0;
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        for (var m = 0; m < members.Count; m++)
        {
            var member = members[m];
            if (!seenIds.Add(member.MemberId))
                throw new ArgumentException($"Duplicate forecast MemberId '{member.MemberId}'.");
            if (!double.IsFinite(member.Weight) || member.Weight <= 0.0)
                throw new ArgumentOutOfRangeException(nameof(members), "Member weights must be finite and positive.");
            weightSum += member.Weight;
            if (member.Points.Count != count)
                throw new ArgumentException("All ensemble members must have identical point counts.");

            ValidatePointLeadTimes(identity.RunIssueTimeUtc, member.Points);
            if (m > 0)
            {
                for (var t = 0; t < count; t++)
                {
                    if (member.Points[t].UtcSeconds != members[0].Points[t].UtcSeconds)
                        throw new ArgumentException($"Ensemble member '{member.MemberId}' timestamp mismatch at index {t}.");
                }
            }
        }
        if (Math.Abs(weightSum - 1.0) > 1e-4)
            throw new ArgumentException($"Ensemble member weights must sum to 1.0 (got {weightSum:F6}).");
    }

    private static void ValidatePointLeadTimes(long issueUtc, IReadOnlyList<WeatherExposurePoint> points)
    {
        for (var i = 0; i < points.Count; i++)
        {
            if (points[i].UtcSeconds < issueUtc)
                throw new ArgumentException($"Forecast point at index {i} precedes RunIssueTimeUtc ({points[i].UtcSeconds} < {issueUtc}).");
            if (i > 0 && points[i].UtcSeconds <= points[i - 1].UtcSeconds)
                throw new ArgumentException($"Forecast timestamps must be strictly increasing at index {i}.");
            double elapsed = (points[i].UtcSeconds - (double)issueUtc) / 3600.0;
            if (points[i].LeadTimeHours is double reported && Math.Abs(reported - elapsed) > 1e-8)
                throw new ArgumentException($"Forecast point at index {i} has a lead time inconsistent with its UTC timestamp.");
        }
    }

    private static List<ForecastLeadSummary> BuildLeadSummaries(IReadOnlyList<ForecastMemberTrajectory> members, long issueUtc)
    {
        var count = members[0].Points.Count;
        var list = new List<ForecastLeadSummary>(count);
        for (var t = 0; t < count; t++)
        {
            var utc = members[0].Points[t].UtcSeconds;
            var leadH = members[0].Points[t].LeadTimeHours ?? (utc - issueUtc) / 3600.0;
            var temps = GetWeightedMembers(members, t, p => p.AirTemperatureC);
            var winds = GetWeightedMembers(members, t, p => p.WindSpeed10mMs);
            var meanT = temps.Sum(v => v.Value * v.Weight);
            var sdT = temps.Length > 0
                ? Math.Sqrt(temps.Sum(v => v.Weight * Math.Pow(v.Value - meanT, 2)))
                : double.NaN;

            list.Add(new ForecastLeadSummary(
                utc,
                leadH,
                temps.Length,
                WeightedQuantile(temps, 0.10),
                WeightedQuantile(temps, 0.50),
                WeightedQuantile(temps, 0.90),
                sdT,
                WeightedQuantile(winds, 0.50),
                WeightedQuantile(winds, 0.90)));
        }
        return list;
    }

    internal static (double Value, double Weight)[] GetWeightedMembers(
        IReadOnlyList<ForecastMemberTrajectory> members, int pointIndex, Func<WeatherExposurePoint, double?> select)
    {
        var samples = members.Where(m => pointIndex < m.Points.Count)
            .Select(m => (Value: select(m.Points[pointIndex]), m.Weight))
            .Where(s => s.Value.HasValue && double.IsFinite(s.Weight) && s.Weight > 0)
            .OrderBy(s => s.Value).ToArray();
        double weight = samples.Sum(s => s.Weight);
        return samples.Select(s => (s.Value!.Value, s.Weight / weight)).ToArray();
    }

    internal static double WeightedQuantile(IReadOnlyList<(double Value, double Weight)> samples, double quantile)
    {
        double cumulativeWeight = 0.0;
        foreach (var sample in samples)
        {
            cumulativeWeight += sample.Weight;
            if (cumulativeWeight + 1e-12 >= quantile)
                return sample.Value;
        }
        return samples.Count == 0 ? double.NaN : samples[^1].Value;
    }

    private static double NextStandardNormal(Random rng)
    {
        var u1 = Math.Max(1e-12, 1.0 - rng.NextDouble());
        var u2 = rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
    }
}

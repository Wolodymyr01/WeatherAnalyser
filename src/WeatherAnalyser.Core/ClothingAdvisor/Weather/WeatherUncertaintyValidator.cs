using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;

namespace WeatherAnalyser.Core.ClothingAdvisor.Weather;

public sealed record ExposureValidationScore(
    int EvaluatedCases,
    int ExcludedCases,
    double BrierScore,
    double LogLoss,
    double? BaselineBrierScore,
    double? BrierSkillScore,
    IReadOnlyList<CalibrationBin> CalibrationBins);

public sealed record HistoricalBacktestReport(
    string ScenariosVersion,
    City City,
    YearRange TestedYears,
    int MinimumTrainingYears,
    int TotalCandidateYears,
    int ValidTestYears,
    int ExcludedTestYears,
    bool IsSampleSufficient,
    string EventDescription,
    ExposureValidationScore MultivariateBlockScore,
    ExposureValidationScore MarginalIndependentScore,
    int? IndependentBaselineSeed,
    IReadOnlyList<string> Limitations)
{
    public bool BlockPreservesDependenceBetter =>
        double.IsFinite(MultivariateBlockScore.BrierScore) &&
        double.IsFinite(MarginalIndependentScore.BrierScore) &&
        MultivariateBlockScore.BrierScore <= MarginalIndependentScore.BrierScore;
}

public sealed record ForecastVerificationCase(
    string CaseId,
    ForecastUncertaintySet Forecast,
    int PointIndex,
    double ObservedAirTemperatureC,
    double? ObservedWind10mMs = null,
    long? ObservedValidTimeUtc = null);

public sealed record ForecastValidationReport(
    string ScenariosVersion,
    int TotalCases,
    int ValidCases,
    int ExcludedCases,
    int MinimumRequiredCases,
    bool IsSampleSufficient,
    double MeanCrpsC,
    double Nominal80IntervalCoverageRate,
    ExposureValidationScore? BinaryThresholdScore,
    IReadOnlyList<int> PitHistogramBins,
    IReadOnlyList<string> Limitations,
    IReadOnlyList<ForecastLeadVerificationCoverage>? LeadCoverage = null);

public sealed record ForecastLeadVerificationCoverage(double LeadTimeHours, int ValidCases, int ExcludedCases);

public sealed record GarmentUncertaintyAuditResult(
    bool Passed,
    IReadOnlyList<string> Violations);

/// <summary>
/// CA-07.07 (#134): Chronological holdout backtesting, proper scoring (Brier, LogLoss, CRPS),
/// calibration reliability bins, interval coverage, dependence checks, explicit denominators,
/// and garment uncertainty honesty audits for CA-07.04–06 (#131–#133).
/// </summary>
public static class WeatherUncertaintyValidator
{
    public const double LogLossFloor = 1e-6;
    public const int CalibrationBinCount = 10;
    public const int DefaultMinimumTestYears = 5;
    public const int DefaultMinimumForecastCases = 10;

    /// <summary>
    /// Strict chronological expanding-window backtest for HistoricalScenarioGenerator (#131).
    /// Training blocks strictly use years &lt; testYear (zero future leakage).
    /// Evaluates a joint or single-variable exposure event and compares multivariate blocks
    /// against an independent-marginal baseline to verify cross-variable/temporal dependence preservation.
    /// </summary>
    public static HistoricalBacktestReport BacktestHistoricalScenarios(
        CityHistory history,
        YearRange fullYears,
        int targetStartMonth,
        int targetStartDay,
        int durationDays,
        LocalWindow window,
        Func<WeatherExposureSlice, bool> eventPredicate,
        Func<double, double, bool>? marginalJointPredicate = null,
        IReadOnlyDictionary<int, OptionalChunk>? humidityAndWindChunks = null,
        IReadOnlyDictionary<int, OptionalChunk>? solarAndCloudChunks = null,
        ScenarioRequiredVariables requiredVariables = ScenarioRequiredVariables.CoreThermal,
        int minimumTrainingYears = 5,
        int independentDraws = 256,
        int seed = 7407,
        string eventDescription = "Exposure threshold exceedance",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(eventPredicate);
        if (minimumTrainingYears < 2)
            throw new ArgumentOutOfRangeException(nameof(minimumTrainingYears));
        if (independentDraws < 16)
            throw new ArgumentOutOfRangeException(nameof(independentDraws));

        var blockAcc = new BinaryScoreAccumulator();
        var indepAcc = new BinaryScoreAccumulator();

        var totalCandidateTestYears = 0;
        var validTestYears = 0;
        var excludedTestYears = 0;
        var firstTested = int.MaxValue;
        var lastTested = int.MinValue;

        for (var testYear = fullYears.First + minimumTrainingYears; testYear <= fullYears.Last; testYear++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            totalCandidateTestYears++;

            // Strictly chronological training set: years [fullYears.First .. testYear - 1]
            var trainingRange = new YearRange(fullYears.First, testYear - 1);
            var trainSet = HistoricalScenarioGenerator.GenerateAllBlocks(
                history, trainingRange, targetStartMonth, targetStartDay, durationDays, window,
                humidityAndWindChunks, solarAndCloudChunks, calendarSlackDays: 0,
                requiredVariables: requiredVariables, cancellationToken: cancellationToken);

            var testSet = HistoricalScenarioGenerator.GenerateAllBlocks(
                history, new YearRange(testYear, testYear), targetStartMonth, targetStartDay, durationDays, window,
                humidityAndWindChunks, solarAndCloudChunks, calendarSlackDays: 0,
                requiredVariables: requiredVariables, cancellationToken: cancellationToken);

            if (testSet.EligibleBlocks != 1)
            {
                excludedTestYears++;
                continue;
            }

            var testSlice = testSet.Scenarios[0].Slice;
            var eligibleTrain = trainSet.Scenarios.Where(s => s.Slice.EndUtc <= testSlice.StartUtc).ToArray();
            if (eligibleTrain.Length < minimumTrainingYears)
            {
                excludedTestYears++;
                continue;
            }
            var observed = eventPredicate(testSlice) ? 1 : 0;

            // Multivariate block probability (exact historical joint trajectory)
            var pBlock = eligibleTrain.Average(s => eventPredicate(s.Slice) ? 1.0 : 0.0);

            blockAcc.Add(pBlock, observed);
            if (marginalJointPredicate is not null)
            {
                if (!eligibleTrain.Append(testSet.Scenarios[0]).All(s =>
                    double.IsFinite(s.MeanWindSpeed10mMs) &&
                    marginalJointPredicate(s.MeanAirTemperatureC, s.MeanWindSpeed10mMs) == eventPredicate(s.Slice)))
                    throw new ArgumentException("The joint comparator must represent the same event with valid temperature and wind data.", nameof(marginalJointPredicate));
                indepAcc.Add(ComputeShuffledJointProbability(eligibleTrain, marginalJointPredicate, independentDraws, seed + testYear * 31), observed);
            }

            validTestYears++;
            firstTested = Math.Min(firstTested, testYear);
            lastTested = Math.Max(lastTested, testYear);
        }

        var testedRange = validTestYears > 0
            ? new YearRange(firstTested, lastTested)
            : new YearRange(fullYears.First, fullYears.First);

        var indepScore = indepAcc.Build(excludedTestYears, baselineBrier: null);
        var blockScore = blockAcc.Build(excludedTestYears, baselineBrier: double.IsFinite(indepScore.BrierScore) ? indepScore.BrierScore : null);
        var sufficient = validTestYears >= DefaultMinimumTestYears;

        var limitations = new List<string>
        {
            $"Strict chronological holdout: every test year was predicted using only prior years (minimumTrainingYears={minimumTrainingYears}, zero leakage).",
            $"Evaluated {validTestYears} valid test years out of {totalCandidateTestYears} candidates ({excludedTestYears} excluded due to incomplete data).",
            "Historical backtest calibration measures past reanalysis skill and is not a guarantee of future nonstationary climate."
        };
        if (!sufficient)
            limitations.Add($"Sample size ({validTestYears}) is below minimum recommended threshold ({DefaultMinimumTestYears}); treat scores as provisional.");
        if (marginalJointPredicate is null)
            limitations.Add("Marginal-independent skill is unavailable without a matching joint-event comparator.");

        return new HistoricalBacktestReport(
            WeatherExposureVersions.ScenariosVersion,
            history.City,
            testedRange,
            minimumTrainingYears,
            totalCandidateTestYears,
            validTestYears,
            excludedTestYears,
            sufficient,
            eventDescription,
            blockScore,
            indepScore,
            marginalJointPredicate is not null ? seed : null,
            new ReadOnlyCollection<string>(limitations));
    }

    /// <summary>
    /// Validates forecast uncertainty sets (#132) against paired observations using empirical CRPS,
    /// nominal 80% interval coverage, PIT rank histogram, and optional binary threshold Brier/LogLoss.
    /// </summary>
    public static ForecastValidationReport ValidateForecastEnsemble(
        IReadOnlyList<ForecastVerificationCase> cases,
        double? coldThresholdC = null,
        int minimumRequiredCases = DefaultMinimumForecastCases,
        int pitBinCount = 5)
    {
        ArgumentNullException.ThrowIfNull(cases);
        if (minimumRequiredCases < 1)
            throw new ArgumentOutOfRangeException(nameof(minimumRequiredCases));
        if (pitBinCount < 2)
            throw new ArgumentOutOfRangeException(nameof(pitBinCount));

        var validCases = 0;
        var excludedCases = 0;
        var crpsSum = 0.0;
        var in80Hits = 0;
        var pitBins = new int[pitBinCount];
        var binaryAcc = coldThresholdC.HasValue ? new BinaryScoreAccumulator() : null;
        var climBrierSum = 0.0;
        var climCount = 0;
        var leadCoverage = new SortedDictionary<double, (int Valid, int Excluded)>();

        foreach (var c in cases)
        {
            ForecastUncertaintyModel.EnsureForecastSource(c.Forecast.SourceKind);
            var lead = c.PointIndex >= 0 && c.PointIndex < c.Forecast.LeadSummaries.Count ? c.Forecast.LeadSummaries[c.PointIndex] : null;
            if (!double.IsFinite(c.ObservedAirTemperatureC) ||
                c.Forecast.UncertaintyBasis == ForecastUncertaintyBasis.DeterministicPointOnly ||
                lead is null ||
                (c.ObservedValidTimeUtc is long observedUtc && observedUtc != lead.UtcSeconds))
            {
                excludedCases++;
                if (lead is not null)
                    RecordLead(lead.LeadTimeHours, valid: false);
                continue;
            }

            var memberTemps = ForecastUncertaintyModel.GetWeightedMembers(c.Forecast.Members, c.PointIndex, p => p.AirTemperatureC);

            if (memberTemps.Length < 2)
            {
                excludedCases++;
                RecordLead(lead.LeadTimeHours, valid: false);
                continue;
            }

            var y = c.ObservedAirTemperatureC;
            double below = 0, belowTemperature = 0, pit = 0, spread = 0, error = 0, pCold = 0;
            foreach (var (value, weight) in memberTemps)
            {
                error += weight * Math.Abs(value - y);
                spread += weight * (value * below - belowTemperature);
                below += weight;
                belowTemperature += weight * value;
                if (value < y)
                    pit += weight;
                else if (value == y)
                    pit += 0.5 * weight;
                if (coldThresholdC is double threshold && value <= threshold)
                    pCold += weight;
            }
            crpsSum += Math.Max(0, error - spread);

            var p10 = ForecastUncertaintyModel.WeightedQuantile(memberTemps, 0.10);
            var p90 = ForecastUncertaintyModel.WeightedQuantile(memberTemps, 0.90);
            if (y >= p10 && y <= p90)
                in80Hits++;

            // Rank / PIT bin
            var bin = Math.Min(pitBinCount - 1, (int)(pit * pitBinCount));
            pitBins[bin]++;

            if (coldThresholdC is double thresh && binaryAcc is not null)
            {
                var obsCold = y <= thresh ? 1 : 0;
                binaryAcc.Add(pCold, obsCold);

                if (c.Forecast.ClimatologyBaseline is { } clim && double.IsFinite(clim.MeanAirTemperatureC) &&
                    double.IsFinite(clim.StdDevAirTemperatureC) && clim.StdDevAirTemperatureC > 0.0 &&
                    clim.SourceYears.Last < DateTimeOffset.FromUnixTimeSeconds(c.Forecast.Identity.RunIssueTimeUtc).Year)
                {
                    var z = (thresh - clim.MeanAirTemperatureC) / clim.StdDevAirTemperatureC;
                    var pClim = TemperatureProbability.NormalCdf(z);
                    climBrierSum += (obsCold - pClim) * (obsCold - pClim);
                    climCount++;
                }
            }

            validCases++;
            RecordLead(lead.LeadTimeHours, valid: true);
        }

        var meanCrps = validCases > 0 ? crpsSum / validCases : double.NaN;
        var coverage80 = validCases > 0 ? (double)in80Hits / validCases : double.NaN;
        double? climBrier = climCount == validCases && climCount > 0 ? climBrierSum / climCount : null;
        var binaryScore = binaryAcc is not null ? binaryAcc.Build(excludedCases, climBrier) : null;
        var sufficient = validCases >= minimumRequiredCases;

        var limitations = new List<string>
        {
            $"Validated {validCases} forecast cases out of {cases.Count} ({excludedCases} excluded).",
            "Forecast verification uses normalized available ensemble mass. A climatology baseline must end before the forecast issue year."
        };
        if (!sufficient)
            limitations.Add($"Valid forecast cases ({validCases}) are below MinimumRequiredCases ({minimumRequiredCases}); calibration diagnostics are provisional.");

        return new ForecastValidationReport(
            WeatherExposureVersions.ScenariosVersion,
            cases.Count,
            validCases,
            excludedCases,
            minimumRequiredCases,
            sufficient,
            meanCrps,
            coverage80,
            binaryScore,
            Array.AsReadOnly(pitBins),
            new ReadOnlyCollection<string>(limitations),
            Array.AsReadOnly(leadCoverage.Select(kv => new ForecastLeadVerificationCoverage(kv.Key, kv.Value.Valid, kv.Value.Excluded)).ToArray()));

        void RecordLead(double hours, bool valid)
        {
            var counts = leadCoverage.GetValueOrDefault(hours);
            leadCoverage[hours] = valid ? (counts.Valid + 1, counts.Excluded) : (counts.Valid, counts.Excluded + 1);
        }
    }

    /// <summary>
    /// Programmatic honesty audit for CA-07.06 (#133): verifies that EngineeringSensitivityRange inputs
    /// are never mislabeled as statistical confidence intervals or probabilistic bounds.
    /// </summary>
    public static GarmentUncertaintyAuditResult AuditGarmentUncertaintyHonesty(GarmentUncertaintyReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var violations = new List<string>();

        if (report.HasEngineeringSensitivityBounds && report.IsStatisticalConfidenceInterval)
            violations.Add("Report contains EngineeringSensitivityBounds but claims IsStatisticalConfidenceInterval=true.");
        if (report.HasEngineeringSensitivityBounds && report.EffectiveUncertaintyKind != UncertaintyKind.EngineeringSensitivityRange)
            violations.Add($"Report contains EngineeringSensitivityBounds but EffectiveUncertaintyKind is {report.EffectiveUncertaintyKind}.");
        if (report.WorstProvenanceTier != ProvenanceTier.A && report.IsStatisticalConfidenceInterval)
            violations.Add($"WorstProvenanceTier is {report.WorstProvenanceTier} (non-Tier-A) but report claims IsStatisticalConfidenceInterval=true.");
        if (report.Applicability == PhysicsApplicabilityStatus.ResearchOnly)
        {
            var r = report.EnsembleTotalDryResistanceM2KPerW;
            if (r.Min > r.Nominal + 1e-12 || r.Nominal > r.Max + 1e-12)
                violations.Add("EnsembleTotalDryResistanceM2KPerW does not satisfy Min <= Nominal <= Max.");
        }

        return new GarmentUncertaintyAuditResult(violations.Count == 0, new ReadOnlyCollection<string>(violations));
    }

    /// <summary>
    /// Exact finite-ensemble empirical CRPS: (1/M) sum |x_i - y| - (1/(2 M^2)) sum_i sum_j |x_i - x_j|.
    /// </summary>
    public static double EmpiricalCrps(double[] sortedMembers, double observation)
    {
        ArgumentNullException.ThrowIfNull(sortedMembers);
        var m = sortedMembers.Length;
        if (m == 0 || !double.IsFinite(observation))
            return double.NaN;

        var term1 = 0.0;
        for (var i = 0; i < m; i++)
            term1 += Math.Abs(sortedMembers[i] - observation);
        term1 /= m;

        // For sorted x_0 <= ... <= x_{m-1}, sum_{i,j} |x_i - x_j| = 2 * sum_{i=0}^{m-1} (2*i - m + 1) * x_i
        var spreadSum = 0.0;
        for (var i = 0; i < m; i++)
            spreadSum += (2 * i - m + 1) * sortedMembers[i];
        var term2 = spreadSum / ((double)m * m);

        return Math.Max(0.0, term1 - term2);
    }

    private static double ComputeShuffledJointProbability(
        IReadOnlyList<HistoricalWeatherScenario> scenarios,
        Func<double, double, bool> jointPredicate,
        int draws,
        int seed)
    {
        var rng = new Random(seed);
        var n = scenarios.Count;
        var hits = 0;
        for (var i = 0; i < draws; i++)
        {
            var t = scenarios[rng.Next(n)].MeanAirTemperatureC;
            var w = scenarios[rng.Next(n)].MeanWindSpeed10mMs;
            if (jointPredicate(t, w))
                hits++;
        }
        return (double)hits / draws;
    }

    private sealed class BinaryScoreAccumulator
    {
        private readonly (int Count, double PredSum, int HitSum)[] _bins = new (int, double, int)[CalibrationBinCount];
        private int _count;
        private double _brierSum;
        private double _logLossSum;

        public void Add(double probability, int observed)
        {
            if (!double.IsFinite(probability))
                return;
            var p = Math.Clamp(probability, 0.0, 1.0);
            var pClipped = Math.Clamp(p, LogLossFloor, 1.0 - LogLossFloor);
            _brierSum += (p - observed) * (p - observed);
            _logLossSum += -(observed * Math.Log(pClipped) + (1 - observed) * Math.Log(1.0 - pClipped));
            _count++;

            var bin = Math.Min(CalibrationBinCount - 1, (int)(p * CalibrationBinCount));
            var prior = _bins[bin];
            _bins[bin] = (prior.Count + 1, prior.PredSum + p, prior.HitSum + observed);
        }

        public ExposureValidationScore Build(int excludedCases, double? baselineBrier)
        {
            var brier = _count > 0 ? _brierSum / _count : double.NaN;
            var logLoss = _count > 0 ? _logLossSum / _count : double.NaN;
            double? bss = null;
            if (baselineBrier is double bb && double.IsFinite(bb) && bb > 1e-12 && double.IsFinite(brier))
                bss = 1.0 - brier / bb;

            var bins = _bins.Select(b => b.Count == 0
                ? new CalibrationBin(0, double.NaN, double.NaN)
                : new CalibrationBin(b.Count, b.PredSum / b.Count, (double)b.HitSum / b.Count)).ToArray();

            return new ExposureValidationScore(_count, excludedCases, brier, logLoss, baselineBrier, bss, Array.AsReadOnly(bins));
        }
    }
}

using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.FastModel;

public sealed record FastPartitionMetrics(
    DatasetPartition Partition,
    int RecordCount,
    int ScenarioGroupCount,
    double MeanSkinMaeC,
    double MeanSkinRmseC,
    double CoreTempMaeC,
    double WorstSegmentSkinMaeC,
    double OverallSensationMae,
    double ScreeningScoreMae,
    double ScreeningScoreP90AbsError,
    double MeanSpearmanRankCorrelation,
    double Top2InTop3RecallRate,
    double Top1InTop2RecallRate,
    double? DurationProxyMae = null);

public sealed record FastCalibrationReport(
    string CalibrationVersion,
    string ReferenceDatasetVersion,
    string DatasetFingerprint,
    FastCalibrationParameters Parameters,
    FastPartitionMetrics UncalibratedHoldoutMetrics,
    FastPartitionMetrics TrainingMetrics,
    FastPartitionMetrics HoldoutMetrics,
    IReadOnlyList<string> Limitations,
    FastPartitionMetrics? TransitionHoldoutMetrics = null);

/// <summary>
/// CA-08.03 (#137): Fits ridge-regularized affine segment-group corrections strictly on the Calibration
/// partition of ReferenceSimulationDataset (#136) and evaluates prediction error and candidate recall
/// on the disjoint Holdout partition.
/// </summary>
public static class FastModelCalibrator
{
    private const double RidgeLambda = 1e-2;

    public static FastCalibrationReport Calibrate(
        ReferenceSimulationDatasetResult dataset,
        AnthropometryProfile? anthropometry = null,
        SensationPreferenceInterval? preferenceTarget = null,
        string? calibrationVersion = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var train = dataset.CalibrationRecords;
        var holdout = dataset.HoldoutRecords;
        if (train.Count < 4)
            throw new ArgumentException("Calibration requires at least 4 training records.", nameof(dataset));
        if (holdout.Count < 2)
            throw new ArgumentException("Calibration requires at least 2 holdout records.", nameof(dataset));

        var profile = anthropometry ?? dataset.Anthropometry ?? AnthropometryProfile.ReferenceAdultV1;
        var target = preferenceTarget ?? dataset.PreferenceTarget ?? PreferenceIntervalEvaluator.FromPreset(ComfortPreset.Neutral);
        if ((dataset.Anthropometry is not null && dataset.Anthropometry != profile) ||
            (dataset.PreferenceTarget is not null && dataset.PreferenceTarget != target))
            throw new ArgumentException("Calibration inputs must match the reference simulation dataset.", nameof(dataset));
        if (train.Select(r => r.GroupKey).Intersect(holdout.Concat(dataset.TransitionHoldoutRecords)
            .Select(r => r.GroupKey), StringComparer.Ordinal).Any())
            throw new ArgumentException("Calibration and holdout groups overlap.", nameof(dataset));

        // 1. Run uncalibrated fast estimator on training split to collect (raw, true) pairs
        var groupPairs = Enum.GetValues<FastSegmentGroup>()
            .ToDictionary(g => g, _ => new List<(double Raw, double True)>());
        var corePairs = new List<(double Raw, double True)>(train.Count);
        var wetPairs = new List<(double Raw, double True)>(train.Count);

        foreach (var rec in train)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rawEst = FastSegmentedEstimator.Estimate(
                rec.PhaseInputs, dataset.VersionStamp, profile, target, FastCalibrationParameters.UncalibratedIdentity, cancellationToken);
            if (rawEst.Applicability != FastEstimatorApplicability.ResearchOnly)
                throw new ArgumentException($"Training scenario '{rec.ScenarioId}' is unsupported by the fast estimator.", nameof(dataset));
            var finalStep = rec.FullSimulation.FinalStep;

            corePairs.Add((rawEst.PredictedTCoreC, finalStep.TCentralBloodC));
            wetPairs.Add((rawEst.PredictedWetMean, finalStep.WetMean));

            for (var i = 0; i < Jos3Parameters.NumSegments; i++)
            {
                var segId = (PhysiologicalSegmentId)i;
                var grp = FastSegmentedEstimator.GroupOf(segId);
                groupPairs[grp].Add((rawEst.PredictedTSkinBySegmentC[segId], finalStep.TSkinBySegmentC[segId]));
            }
        }

        // 2. Fit ridge-regularized affine corrections strictly on training split
        var skinCorr = new Dictionary<FastSegmentGroup, AffineCorrection>();
        foreach (var (grp, pairs) in groupPairs)
            skinCorr[grp] = FitRegularizedAffine(pairs, minScale: 0.5, maxScale: 1.6, maxAbsBias: 6.0);

        var coreCorr = FitRegularizedAffine(corePairs, minScale: 0.5, maxScale: 1.5, maxAbsBias: 2.0);
        var wetCorr = FitRegularizedAffine(wetPairs, minScale: 0.5, maxScale: 1.6, maxAbsBias: 0.35);

        var version = string.IsNullOrWhiteSpace(calibrationVersion)
            ? FastModelVersions.CalibrationVersion
            : calibrationVersion;

        var provisionalParams = new FastCalibrationParameters(
            version,
            dataset.DatasetVersion,
            skinCorr,
            coreCorr,
            wetCorr,
            pruningSafetyMargin: 0.08);

        // 3. Evaluate on training split to set PruningSafetyMargin = P90 abs screening score residual
        var trainMetrics = EvaluatePartition(train, DatasetPartition.Calibration, dataset.VersionStamp, profile, target, provisionalParams, cancellationToken);
        var calibratedMargin = Math.Clamp(trainMetrics.ScreeningScoreP90AbsError, 0.03, 0.35);

        // 4. Evaluate uncalibrated vs calibrated on disjoint holdout split
        var uncalHoldout = EvaluatePartition(holdout, DatasetPartition.Holdout, dataset.VersionStamp, profile, target, FastCalibrationParameters.UncalibratedIdentity, cancellationToken);
        var calHoldout = EvaluatePartition(holdout, DatasetPartition.Holdout, dataset.VersionStamp, profile, target, provisionalParams, cancellationToken);
        var transitions = dataset.TransitionHoldoutRecords;
        var transitionMetrics = transitions.Count > 0
            ? EvaluatePartition(transitions, DatasetPartition.TransitionHoldout, dataset.VersionStamp, profile, target, provisionalParams, cancellationToken)
            : null;

        var finalParams = new FastCalibrationParameters(
            version,
            dataset.DatasetVersion,
            skinCorr,
            coreCorr,
            wetCorr,
            pruningSafetyMargin: calibratedMargin,
            holdoutMeanSkinMaeC: calHoldout.MeanSkinMaeC,
            holdoutScreeningScoreMae: calHoldout.ScreeningScoreMae);

        var limitations = new List<string>
        {
            $"Fitted strictly on {train.Count} Calibration records; evaluated on {holdout.Count} disjoint Holdout records (zero scenario leakage).",
            "Calibration targets JOS-3 research simulation outputs; independent human chamber calibration remains downstream (#196)."
        };

        return new FastCalibrationReport(
            version,
            dataset.DatasetVersion,
            dataset.DatasetFingerprint,
            finalParams,
            uncalHoldout,
            trainMetrics,
            calHoldout,
            new ReadOnlyCollection<string>(limitations),
            transitionMetrics);
    }

    public static FastPartitionMetrics EvaluatePartition(
        IReadOnlyList<ReferenceSimulationRecord> records,
        DatasetPartition partition,
        ClothingAdvisorVersionStamp versionStamp,
        AnthropometryProfile profile,
        SensationPreferenceInterval target,
        FastCalibrationParameters parameters,
        CancellationToken cancellationToken = default)
    {
        var meanSkinErrs = new List<double>(records.Count);
        var coreErrs = new List<double>(records.Count);
        var worstSegErrs = new List<double>(records.Count);
        var sensErrs = new List<double>(records.Count);
        var scoreErrs = new List<double>(records.Count);
        var durationErrors = new List<double>();

        var byGroup = new Dictionary<string, List<(string OutfitId, double FastScore, double FullScore)>>(StringComparer.Ordinal);

        foreach (var rec in records)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var phases = rec.PhaseInputs;
            var est = FastSegmentedEstimator.Estimate(phases, versionStamp, profile, target, parameters, cancellationToken);
            if (est.Applicability != FastEstimatorApplicability.ResearchOnly)
                throw new ArgumentException($"Reference scenario '{rec.ScenarioId}' is unsupported by the fast estimator.", nameof(records));
            var finalStep = rec.FullSimulation.FinalStep;
            if (partition == DatasetPartition.TransitionHoldout && rec.FullComfort.Duration is { } duration)
            {
                double weightedDiscomfort = 0.0;
                for (int i = 0; i < phases.Count; i++)
                {
                    var end = i == phases.Count - 1 ? est :
                        FastSegmentedEstimator.Estimate(phases.Take(i + 1).ToArray(), versionStamp, profile, target, parameters, cancellationToken);
                    weightedDiscomfort += phases[i].DurationSec * end.GlobalComfort!.NormalizedOverallDiscomfort;
                }
                durationErrors.Add(Math.Abs(weightedDiscomfort / rec.DurationSec - duration.NormalizedDiscomfortIntensity));
            }

            meanSkinErrs.Add(Math.Abs(est.PredictedTSkinMeanC - finalStep.TSkinMeanC));
            coreErrs.Add(Math.Abs(est.PredictedTCoreC - finalStep.TCentralBloodC));

            var maxSegDiff = 0.0;
            for (var i = 0; i < Jos3Parameters.NumSegments; i++)
            {
                var segId = (PhysiologicalSegmentId)i;
                maxSegDiff = Math.Max(maxSegDiff, Math.Abs(est.PredictedTSkinBySegmentC[segId] - finalStep.TSkinBySegmentC[segId]));
            }
            worstSegErrs.Add(maxSegDiff);

            var fullSens = rec.FullComfort.FinalGlobalComfort?.OverallSensation ?? double.NaN;
            var fastSens = est.GlobalComfort?.OverallSensation ?? double.NaN;
            if (double.IsFinite(fullSens) && double.IsFinite(fastSens))
                sensErrs.Add(Math.Abs(fastSens - fullSens));

            scoreErrs.Add(Math.Abs(est.ScreeningDiscomfortScore - rec.FullScreeningDiscomfortScore));

            if (!byGroup.TryGetValue(rec.GroupKey, out var list))
                byGroup[rec.GroupKey] = list = [];
            list.Add((rec.OutfitId, est.ScreeningDiscomfortScore, rec.FullScreeningDiscomfortScore));
        }

        var sortedScoreErrs = scoreErrs.OrderBy(v => v).ToArray();
        var p90ScoreErr = sortedScoreErrs.Length > 0 ? Summary.Quantile(sortedScoreErrs, 0.90) : double.NaN;

        var spearmanValues = new List<double>();
        var top2In3Recalls = new List<double>();
        var top1In2Hits = 0;
        var validGroups = 0;

        foreach (var group in byGroup.Values)
        {
            if (group.Count < 3)
                continue;
            validGroups++;

            spearmanValues.Add(ComputeSpearmanRankCorrelation(
                group.Select(g => g.FastScore).ToArray(),
                group.Select(g => g.FullScore).ToArray()));

            var trueRanked = group.OrderBy(g => g.FullScore).ThenBy(g => g.OutfitId, StringComparer.Ordinal).Select(g => g.OutfitId).ToList();
            var fastRanked = group.OrderBy(g => g.FastScore).ThenBy(g => g.OutfitId, StringComparer.Ordinal).Select(g => g.OutfitId).ToList();

            var fastTop2 = fastRanked.Take(2).ToHashSet(StringComparer.Ordinal);
            var fastTop3 = fastRanked.Take(3).ToHashSet(StringComparer.Ordinal);

            if (fastTop2.Contains(trueRanked[0]))
                top1In2Hits++;

            var trueTop2 = trueRanked.Take(2).ToList();
            top2In3Recalls.Add(trueTop2.Count(id => fastTop3.Contains(id)) / 2.0);
        }

        return new FastPartitionMetrics(
            partition,
            records.Count,
            validGroups,
            meanSkinErrs.Average(),
            Math.Sqrt(meanSkinErrs.Average(e => e * e)),
            coreErrs.Average(),
            worstSegErrs.Average(),
            sensErrs.Count > 0 ? sensErrs.Average() : double.NaN,
            scoreErrs.Average(),
            p90ScoreErr,
            spearmanValues.Count > 0 ? spearmanValues.Average() : double.NaN,
            top2In3Recalls.Count > 0 ? top2In3Recalls.Average() : double.NaN,
            validGroups > 0 ? (double)top1In2Hits / validGroups : double.NaN,
            durationErrors.Count > 0 ? durationErrors.Average() : null);
    }

    /// <summary>
    /// Computes Spearman rank correlation between two equal-length arrays (handling ties with average ranks).
    /// </summary>
    public static double ComputeSpearmanRankCorrelation(double[] x, double[] y)
    {
        if (x.Length != y.Length || x.Length < 2)
            return double.NaN;

        var rx = AverageRanks(x);
        var ry = AverageRanks(y);
        var meanX = rx.Average();
        var meanY = ry.Average();
        double cov = 0.0, varX = 0.0, varY = 0.0;
        for (var i = 0; i < rx.Length; i++)
        {
            var dx = rx[i] - meanX;
            var dy = ry[i] - meanY;
            cov += dx * dy;
            varX += dx * dx;
            varY += dy * dy;
        }
        return varX > 1e-12 && varY > 1e-12 ? cov / Math.Sqrt(varX * varY) : 0.0;
    }

    private static double[] AverageRanks(double[] values)
    {
        var n = values.Length;
        var indexed = values.Select((v, i) => (Value: v, Index: i)).OrderBy(p => p.Value).ToArray();
        var ranks = new double[n];
        var i = 0;
        while (i < n)
        {
            var j = i + 1;
            while (j < n && Math.Abs(indexed[j].Value - indexed[i].Value) <= 1e-12)
                j++;
            var avgRank = 0.5 * (i + j - 1) + 1.0;
            for (var k = i; k < j; k++)
                ranks[indexed[k].Index] = avgRank;
            i = j;
        }
        return ranks;
    }

    private static AffineCorrection FitRegularizedAffine(
        List<(double Raw, double True)> pairs,
        double minScale,
        double maxScale,
        double maxAbsBias)
    {
        if (pairs.Count < 2)
            return AffineCorrection.Identity;

        var meanX = pairs.Average(p => p.Raw);
        var meanY = pairs.Average(p => p.True);
        double sxx = 0.0, sxy = 0.0;
        foreach (var (x, y) in pairs)
        {
            var dx = x - meanX;
            sxx += dx * dx;
            sxy += dx * (y - meanY);
        }

        // Ridge shrink slope toward 1.0 so low-variance quantities remain stable.
        var rawSlope = (sxy + RidgeLambda * 1.0) / (sxx + RidgeLambda);
        var scale = Math.Clamp(rawSlope, minScale, maxScale);
        // Clamp only the centered mean shift (meanY - meanX), not the uncentered intercept,
        // so y_cal = (meanX + clampedShift) + scale * (x - meanX) stays unbiased at meanX.
        var clampedMeanShift = Math.Clamp(meanY - meanX, -maxAbsBias, maxAbsBias);
        var intercept = (meanX + clampedMeanShift) - scale * meanX;
        return new AffineCorrection(scale, intercept);
    }
}

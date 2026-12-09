namespace WeatherAnalyser.Core;

public enum ProbabilityModel
{
    Empirical,
    Normal,
    SkewNormal,
    KernelDensity,
    Autoregressive,
    RollingEmpirical5,
    RollingEmpirical10,
    RollingEmpirical15,
    RecencyWeightedEmpirical,
    TrendAdjustedNormal,
    ReferenceNormal30
}

public sealed record BacktestRecommendation(ProbabilityModel Model, bool PromotesNonstationary, string Reason);

public sealed record CalibrationBin(int Count, double Prediction, double Observed);

public sealed record ForecastScore(int Count, double Brier, double LogLoss, CalibrationBin[] Calibration);

public sealed record YearForecastScore(int Year, int Count, double Brier, double LogLoss, double NormalBrier, double NormalLogLoss,
    int EmpiricalCount = 0, double? EmpiricalBrier = null, double? EmpiricalLogLoss = null);

public sealed record PairedScoreInterval(double BrierLow, double BrierHigh, double LogLossLow, double LogLossHigh,
    int BlockYears, int Draws, int Seed);

public sealed record ModelComparison(ProbabilityModel Model, ProbabilityEvent Event, YearForecastScore[] Years,
    ForecastScore Candidate, ForecastScore Normal, int BetterYears,
    ForecastScore? MatchedEmpirical = null, int BetterEmpiricalYears = 0, PairedScoreInterval? EmpiricalDifference = null)
{
    public bool SupportsCandidate => Years.Length >= 5 && BetterYears > Years.Length / 2 &&
        Candidate.Brier < Normal.Brier && Candidate.LogLoss < Normal.LogLoss;

    public bool ImprovesMatchedEmpirical => MatchedEmpirical is { } empirical && empirical.Count == Candidate.Count &&
        Candidate.Brier < empirical.Brier && Candidate.LogLoss < empirical.LogLoss && BetterEmpiricalYears > Years.Length / 2;
}

public sealed record BacktestResult(YearRange InitialTraining, ModelComparison[] Comparisons)
{
    public BacktestRecommendation RecommendedFor(ProbabilityEvent evt)
    {
        var forEvent = Comparisons.Where(c => c.Event == evt).ToArray();
        var bestNonstationary = forEvent
            .Where(c => IsNonstationary(c.Model) && c.SupportsCandidate && c.ImprovesMatchedEmpirical)
            .OrderBy(c => c.Candidate.LogLoss)
            .ThenBy(c => c.Candidate.Brier)
            .FirstOrDefault();

        if (bestNonstationary is not null)
        {
            return new BacktestRecommendation(
                bestNonstationary.Model,
                PromotesNonstationary: true,
                $"{bestNonstationary.Model} improved both Brier ({bestNonstationary.Candidate.Brier:0.0000}) and log loss ({bestNonstationary.Candidate.LogLoss:0.0000}) over baselines in {bestNonstationary.BetterYears}/{bestNonstationary.Years.Length} held-out years (historical backtest, not a forecast guarantee).");
        }
        return new BacktestRecommendation(
            ProbabilityModel.Empirical,
            PromotesNonstationary: false,
            "No nonstationary alternative outperformed both Normal and long-term Empirical baselines across held-out years; defaulting to historical Empirical baseline.");
    }

    public static bool IsNonstationary(ProbabilityModel model) => model is
        ProbabilityModel.RollingEmpirical5 or
        ProbabilityModel.RollingEmpirical10 or
        ProbabilityModel.RollingEmpirical15 or
        ProbabilityModel.RecencyWeightedEmpirical or
        ProbabilityModel.TrendAdjustedNormal;
}

public static class ProbabilityBacktest
{
    public const int TrainingYears = 10;
    public const double LogLossFloor = 1e-6;
    private const int Simulations = 1024;
    private const int BinCount = 10;
    private const int ReferenceNormalYears = 30;
    public const int PairBootstrapSeed = 19367;
    public const int PairBootstrapDraws = 1000;

    public static BacktestResult Calculate(ClimateCity city, YearRange range, ProbabilitySettings settings,
        CancellationToken token = default)
    {
        if (!settings.IsValid() || settings.Thresholds.Length != 1)
            throw new ArgumentException("Select one threshold to backtest.", nameof(settings));
        var trainingYears = new YearRange(range.First, Math.Min(range.Last, range.First + TrainingYears - 1));
        var comparisons = new Dictionary<(ProbabilityModel, ProbabilityEvent), PairedScores>();
        var threshold = settings.Thresholds[0];
        foreach (var segment in TemperatureSegments.Create(city, range, settings, token))
        {
            for (var index = TrainingYears; index < segment.Years.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var test = segment.Years[index];
                if (test.Values.Length == 0) continue;
                var training = segment.Years[..index];
                var fit = TemperatureProbability.Fit(training);
                var normal = fit.Predict(threshold, settings.Direction, test.ExpectedDays);
                if (!double.IsFinite(normal.Day)) continue;
                var events = test.Count(threshold, settings.Direction);
                var counts = training.Select(year => year.Count(threshold, settings.Direction)).ToArray();
                var sample = training.SelectMany(year => year.Values).ToArray();
                var complete = counts.Where(count => count.Complete).ToArray();
                var completeValues = training.Where(year => year.Complete).Select(year => year.Values).ToArray();
                var empiricalDay = EmpiricalProbability.MinimumYears <= counts.Count(count => count.Days > 0)
                    ? (double)counts.Sum(count => count.Hits) / counts.Sum(count => count.Days) : double.NaN;
                var empiricalAny = complete.Length >= EmpiricalProbability.MinimumYears
                    ? complete.Average(count => count.Hits > 0 ? 1d : 0) : double.NaN;
                var empiricalAll = complete.Length >= EmpiricalProbability.MinimumYears
                    ? complete.Average(count => count.Hits == count.Days ? 1d : 0) : double.NaN;
                var reference = training.Length >= ReferenceNormalYears && training[..ReferenceNormalYears].All(year => year.Complete)
                    ? TemperatureProbability.Fit(training[..ReferenceNormalYears]).Predict(threshold, settings.Direction, test.ExpectedDays)
                    : (Day: double.NaN, Any: double.NaN, All: double.NaN);

                Score(ProbabilityModel.Normal, ProbabilityEvent.Day, normal.Day, normal.Day, events.Hits, events.Days);
                Score(ProbabilityModel.Empirical, ProbabilityEvent.Day, empiricalDay, normal.Day, events.Hits, events.Days);
                Score(ProbabilityModel.ReferenceNormal30, ProbabilityEvent.Day, reference.Day, normal.Day, events.Hits, events.Days);
                Score(ProbabilityModel.KernelDensity, ProbabilityEvent.Day, Kernel(sample, fit, threshold, settings.Direction),
                    normal.Day, events.Hits, events.Days);
                Score(ProbabilityModel.SkewNormal, ProbabilityEvent.Day, SkewNormal(sample, fit, threshold, settings.Direction),
                    normal.Day, events.Hits, events.Days);

                // Nonstationary daily candidates (strictly chronological training-only, require nonconstant training data)
                var trendNormal = (Day: double.NaN, Any: double.NaN, All: double.NaN);
                if (fit.Deviation > 0)
                {
                    Score(ProbabilityModel.RollingEmpirical5, ProbabilityEvent.Day, RollingEmpiricalDay(counts, 5),
                        normal.Day, events.Hits, events.Days);
                    Score(ProbabilityModel.RollingEmpirical10, ProbabilityEvent.Day, RollingEmpiricalDay(counts, 10),
                        normal.Day, events.Hits, events.Days);
                    Score(ProbabilityModel.RollingEmpirical15, ProbabilityEvent.Day, RollingEmpiricalDay(counts, 15),
                        normal.Day, events.Hits, events.Days);
                    Score(ProbabilityModel.RecencyWeightedEmpirical, ProbabilityEvent.Day, RecencyWeightedDay(training, counts),
                        normal.Day, events.Hits, events.Days);
                    trendNormal = TrendAdjustedNormalPredict(training, fit, test.Year, test.ExpectedDays, threshold, settings.Direction);
                    Score(ProbabilityModel.TrendAdjustedNormal, ProbabilityEvent.Day, trendNormal.Day,
                        normal.Day, events.Hits, events.Days);
                }

                if (!test.Complete || !double.IsFinite(normal.Any)) continue;
                var any = events.Hits > 0 ? 1 : 0;
                var all = events.Hits == events.Days ? 1 : 0;
                Score(ProbabilityModel.Normal, ProbabilityEvent.AnyDay, normal.Any, normal.Any, any, 1);
                Score(ProbabilityModel.Normal, ProbabilityEvent.EveryDay, normal.All, normal.All, all, 1);
                Score(ProbabilityModel.Empirical, ProbabilityEvent.AnyDay, empiricalAny, normal.Any, any, 1);
                Score(ProbabilityModel.Empirical, ProbabilityEvent.EveryDay, empiricalAll, normal.All, all, 1);
                Score(ProbabilityModel.ReferenceNormal30, ProbabilityEvent.AnyDay, reference.Any, normal.Any, any, 1);
                Score(ProbabilityModel.ReferenceNormal30, ProbabilityEvent.EveryDay, reference.All, normal.All, all, 1);
                var ar = Autoregressive(completeValues, fit, test, threshold, settings.Direction, token);
                Score(ProbabilityModel.Autoregressive, ProbabilityEvent.AnyDay, ar.Any, normal.Any, any, 1);
                Score(ProbabilityModel.Autoregressive, ProbabilityEvent.EveryDay, ar.All, normal.All, all, 1);

                // Nonstationary multi-day candidates (preserving joint temporal dependence)
                if (fit.Deviation > 0)
                {
                    var roll5 = RollingEmpiricalJoint(counts, 5);
                    Score(ProbabilityModel.RollingEmpirical5, ProbabilityEvent.AnyDay, roll5.Any, normal.Any, any, 1);
                    Score(ProbabilityModel.RollingEmpirical5, ProbabilityEvent.EveryDay, roll5.All, normal.All, all, 1);
                    var roll10 = RollingEmpiricalJoint(counts, 10);
                    Score(ProbabilityModel.RollingEmpirical10, ProbabilityEvent.AnyDay, roll10.Any, normal.Any, any, 1);
                    Score(ProbabilityModel.RollingEmpirical10, ProbabilityEvent.EveryDay, roll10.All, normal.All, all, 1);
                    var roll15 = RollingEmpiricalJoint(counts, 15);
                    Score(ProbabilityModel.RollingEmpirical15, ProbabilityEvent.AnyDay, roll15.Any, normal.Any, any, 1);
                    Score(ProbabilityModel.RollingEmpirical15, ProbabilityEvent.EveryDay, roll15.All, normal.All, all, 1);
                    var recency = RecencyWeightedJoint(training, counts);
                    Score(ProbabilityModel.RecencyWeightedEmpirical, ProbabilityEvent.AnyDay, recency.Any, normal.Any, any, 1);
                    Score(ProbabilityModel.RecencyWeightedEmpirical, ProbabilityEvent.EveryDay, recency.All, normal.All, all, 1);
                    Score(ProbabilityModel.TrendAdjustedNormal, ProbabilityEvent.AnyDay, trendNormal.Any, normal.Any, any, 1);
                    Score(ProbabilityModel.TrendAdjustedNormal, ProbabilityEvent.EveryDay, trendNormal.All, normal.All, all, 1);
                }

                void Score(ProbabilityModel model, ProbabilityEvent kind, double candidate, double baseline, int hits, int count)
                {
                    if (!double.IsFinite(candidate)) return;
                    if (!comparisons.TryGetValue((model, kind), out var scores))
                        comparisons.Add((model, kind), scores = new());
                    var empirical = kind switch
                    {
                        ProbabilityEvent.Day => empiricalDay,
                        ProbabilityEvent.AnyDay => empiricalAny,
                        _ => empiricalAll
                    };
                    scores.Add(test.Year, candidate, baseline, empirical, hits, count);
                }
            }
        }
        return new(trainingYears, comparisons.Select(entry => entry.Value.Result(entry.Key.Item1, entry.Key.Item2))
            .OrderBy(item => item.Event).ThenBy(item => item.Model).ToArray());
    }

    private const double RecencyHalfLifeYears = 10.0;

    private static double RollingEmpiricalDay((int Hits, int Days, bool Complete)[] counts, int windowYears)
    {
        if (counts.Length < windowYears) return double.NaN;
        var recent = counts[^windowYears..];
        var eligibleYears = recent.Count(c => c.Days > 0);
        if (eligibleYears < EmpiricalProbability.MinimumYears) return double.NaN;
        var totalDays = recent.Sum(c => c.Days);
        return totalDays > 0 ? (double)recent.Sum(c => c.Hits) / totalDays : double.NaN;
    }

    private static (double Any, double All) RollingEmpiricalJoint((int Hits, int Days, bool Complete)[] counts, int windowYears)
    {
        if (counts.Length < windowYears) return (double.NaN, double.NaN);
        var complete = counts[^windowYears..].Where(c => c.Complete).ToArray();
        if (complete.Length < EmpiricalProbability.MinimumYears) return (double.NaN, double.NaN);
        return (complete.Average(c => c.Hits > 0 ? 1d : 0d), complete.Average(c => c.Hits == c.Days ? 1d : 0d));
    }

    private static double RecencyWeightedDay(TemperatureYearSegment[] training, (int Hits, int Days, bool Complete)[] counts)
    {
        var eligible = 0;
        var lastYear = training[^1].Year;
        double weightedHits = 0, weightedDays = 0;
        for (var i = 0; i < training.Length; i++)
        {
            if (counts[i].Days <= 0) continue;
            eligible++;
            var w = Math.Pow(0.5, Math.Max(0, lastYear - training[i].Year) / RecencyHalfLifeYears);
            weightedHits += w * counts[i].Hits;
            weightedDays += w * counts[i].Days;
        }
        return eligible >= EmpiricalProbability.MinimumYears && weightedDays > 0 ? weightedHits / weightedDays : double.NaN;
    }

    private static (double Any, double All) RecencyWeightedJoint(TemperatureYearSegment[] training, (int Hits, int Days, bool Complete)[] counts)
    {
        var eligible = 0;
        var lastYear = training[^1].Year;
        double wAny = 0, wAll = 0, wTotal = 0;
        for (var i = 0; i < training.Length; i++)
        {
            if (!counts[i].Complete) continue;
            eligible++;
            var w = Math.Pow(0.5, Math.Max(0, lastYear - training[i].Year) / RecencyHalfLifeYears);
            wAny += w * (counts[i].Hits > 0 ? 1d : 0d);
            wAll += w * (counts[i].Hits == counts[i].Days ? 1d : 0d);
            wTotal += w;
        }
        return eligible >= EmpiricalProbability.MinimumYears && wTotal > 0 ? (wAny / wTotal, wAll / wTotal) : (double.NaN, double.NaN);
    }

    private static (double Day, double Any, double All) TrendAdjustedNormalPredict(
        TemperatureYearSegment[] training,
        TemperatureProbability.NormalFit baseFit,
        int targetYear,
        int expectedDays,
        double threshold,
        ThresholdDirection direction)
    {
        var points = training.Where(y => y.Values.Length > 0)
            .Select(y => (Year: (double)y.Year, Mean: y.Values.Average()))
            .ToArray();
        if (points.Length < TrainingYears || !(baseFit.Deviation > 0))
            return (double.NaN, double.NaN, double.NaN);

        var meanX = points.Average(p => p.Year);
        var meanY = points.Average(p => p.Mean);
        double sxx = 0, sxy = 0;
        foreach (var (x, y) in points)
        {
            var dx = x - meanX;
            sxx += dx * dx;
            sxy += dx * (y - meanY);
        }
        if (!(sxx > 0)) return (double.NaN, double.NaN, double.NaN);
        var slope = sxy / sxx;
        var intercept = meanY - slope * meanX;
        var predictedMean = intercept + slope * targetYear;

        // Compute detrended daily residual SD strictly on training data
        double ss = 0;
        var n = 0;
        foreach (var year in training)
        {
            var trendAtYear = intercept + slope * year.Year;
            foreach (var v in year.Values)
            {
                var r = v - trendAtYear;
                ss += r * r;
                n++;
            }
        }
        if (n <= 2) return (double.NaN, double.NaN, double.NaN);
        var residualSd = Math.Sqrt(ss / (n - 2));
        if (!double.IsFinite(residualSd) || !(residualSd > 0)) return (double.NaN, double.NaN, double.NaN);

        var shiftedFit = baseFit with { Mean = predictedMean, Deviation = residualSd };
        return shiftedFit.Predict(threshold, direction, expectedDays);
    }

    private static double Kernel(double[] sample, TemperatureProbability.NormalFit fit, double threshold, ThresholdDirection direction)
    {
        if (sample.Length < 30 || !(fit.Deviation > 0)) return double.NaN;
        var bandwidth = 1.06 * fit.Deviation * Math.Pow(sample.Length, -.2);
        var sign = direction == ThresholdDirection.AtOrAbove ? 1 : -1;
        var boundary = TemperatureThreshold.Boundary(threshold, direction);
        return sample.Average(value => TemperatureProbability.NormalCdf(sign * (value - boundary) / bandwidth));
    }

    private static double SkewNormal(double[] sample, TemperatureProbability.NormalFit fit, double threshold, ThresholdDirection direction)
    {
        if (sample.Length < 30 || !(fit.Deviation > 0)) return double.NaN;
        var variance = sample.Average(value => Math.Pow(value - fit.Mean, 2));
        var skew = sample.Average(value => Math.Pow((value - fit.Mean) / Math.Sqrt(variance), 3));
        var magnitude = Math.Pow(2 * Math.Abs(skew) / (4 - Math.PI), 2d / 3);
        var delta = Math.CopySign(Math.Sqrt(Math.PI / 2 * magnitude / (1 + magnitude)), skew);
        if (!double.IsFinite(delta) || Math.Abs(delta) >= .995) return double.NaN;
        var scale = Math.Sqrt(variance / (1 - 2 * delta * delta / Math.PI));
        var location = fit.Mean - scale * delta * Math.Sqrt(2 / Math.PI);
        var z = (TemperatureThreshold.Boundary(threshold, direction) - location) / scale;
        var angle = Math.Asin(delta);
        // Integrate Owen's T after substituting t = tan(angle).
        const int steps = 64;
        var integral = 0d;
        for (var index = 0; index < steps; index++)
        {
            var cosine = Math.Cos(angle * (index + .5) / steps);
            integral += Math.Exp(-.5 * (z / cosine) * (z / cosine));
        }
        var cdf = Math.Clamp(TemperatureProbability.NormalCdf(z) - angle * integral / (steps * Math.PI), 0, 1);
        return direction == ThresholdDirection.AtOrAbove ? 1 - cdf : cdf;
    }

    private static (double Any, double All) Autoregressive(double[][] complete, TemperatureProbability.NormalFit fit,
        TemperatureYearSegment test, double threshold, ThresholdDirection direction, CancellationToken token)
    {
        if (complete.Length < 8 || !(fit.Deviation > 0)) return (double.NaN, double.NaN);
        var covariance = 0d;
        var variance = 0d;
        foreach (var year in complete)
        {
            for (var day = 1; day < year.Length; day++)
            {
                var previous = year[day - 1] - fit.Mean;
                covariance += previous * (year[day] - fit.Mean);
                variance += previous * previous;
            }
        }
        var coefficient = covariance / variance;
        if (!double.IsFinite(coefficient) || Math.Abs(coefficient) is < .2 or >= .98) return (double.NaN, double.NaN);
        var innovation = fit.Deviation * Math.Sqrt(1 - coefficient * coefficient);
        var random = new Random(5317 + test.Year * 13 + test.ExpectedDays);
        var any = 0;
        var all = 0;
        for (var trial = 0; trial < Simulations; trial++)
        {
            if (trial % 64 == 0) token.ThrowIfCancellationRequested();
            var residual = fit.Deviation * NormalDraw();
            var hits = TemperatureThreshold.Crosses(fit.Mean + residual, threshold, direction) ? 1 : 0;
            for (var day = 1; day < test.ExpectedDays; day++)
            {
                residual = coefficient * residual + innovation * NormalDraw();
                if (TemperatureThreshold.Crosses(fit.Mean + residual, threshold, direction)) hits++;
            }
            if (hits > 0) any++;
            if (hits == test.ExpectedDays) all++;
        }
        return ((double)any / Simulations, (double)all / Simulations);

        double NormalDraw() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
    }

    private sealed class PairedScores
    {
        private readonly Scores candidate = new();
        private readonly Scores normal = new();
        private readonly Scores empirical = new();
        private readonly SortedDictionary<int, ScoreTotals> years = [];

        internal void Add(int year, double prediction, double baseline, double empiricalPrediction, int hits, int count)
        {
            var first = candidate.Add(prediction, hits, count);
            var second = normal.Add(baseline, hits, count);
            var prior = years.GetValueOrDefault(year);
            var matched = double.IsFinite(empiricalPrediction);
            var third = matched ? empirical.Add(empiricalPrediction, hits, count) : default;
            years[year] = new(prior.Count + count, prior.Brier + first.Brier, prior.LogLoss + first.LogLoss,
                prior.NormalBrier + second.Brier, prior.NormalLogLoss + second.LogLoss,
                prior.EmpiricalCount + (matched ? count : 0), prior.EmpiricalBrier + third.Brier, prior.EmpiricalLogLoss + third.LogLoss);
        }

        internal ModelComparison Result(ProbabilityModel model, ProbabilityEvent kind)
        {
            var byYear = years.Select(pair =>
            {
                var year = pair.Value;
                return new YearForecastScore(pair.Key, year.Count, year.Brier / year.Count, year.LogLoss / year.Count,
                    year.NormalBrier / year.Count, year.NormalLogLoss / year.Count, year.EmpiricalCount,
                    year.EmpiricalCount == 0 ? null : year.EmpiricalBrier / year.EmpiricalCount,
                    year.EmpiricalCount == 0 ? null : year.EmpiricalLogLoss / year.EmpiricalCount);
            }).ToArray();
            return new(model, kind, byYear, candidate.Result(), normal.Result(),
                byYear.Count(year => year.Brier < year.NormalBrier && year.LogLoss < year.NormalLogLoss),
                empirical.Count > 0 ? empirical.Result() : null,
                byYear.Count(year => year.EmpiricalCount == year.Count && year.Brier < year.EmpiricalBrier &&
                    year.LogLoss < year.EmpiricalLogLoss),
                model == ProbabilityModel.Empirical ? null : EmpiricalInterval(byYear));
        }

        private static PairedScoreInterval? EmpiricalInterval(YearForecastScore[] years)
        {
            if (years.Length < 8 || years.Any(year => year.EmpiricalCount != year.Count)) return null;
            var starts = Enumerable.Range(0, years.Length - 1).Where(i => years[i + 1].Year == years[i].Year + 1).ToArray();
            if (starts.Length != years.Length - 1) return null;
            var random = new Random(PairBootstrapSeed);
            var brier = new double[PairBootstrapDraws];
            var logLoss = new double[PairBootstrapDraws];
            for (var draw = 0; draw < PairBootstrapDraws; draw++)
            {
                var count = 0;
                for (var slot = 0; slot < years.Length; slot += 2)
                {
                    var start = random.Next(years.Length);
                    for (var offset = 0; offset < Math.Min(2, years.Length - slot); offset++)
                    {
                        var year = years[(start + offset) % years.Length];
                        count += year.Count;
                        brier[draw] += year.Count * (year.Brier - year.EmpiricalBrier!.Value);
                        logLoss[draw] += year.Count * (year.LogLoss - year.EmpiricalLogLoss!.Value);
                    }
                }
                brier[draw] /= count;
                logLoss[draw] /= count;
            }
            Array.Sort(brier);
            Array.Sort(logLoss);
            return new(Summary.Quantile(brier, .025), Summary.Quantile(brier, .975),
                Summary.Quantile(logLoss, .025), Summary.Quantile(logLoss, .975), 2, PairBootstrapDraws, PairBootstrapSeed);
        }

        private readonly record struct ScoreTotals(int Count, double Brier, double LogLoss, double NormalBrier,
            double NormalLogLoss, int EmpiricalCount, double EmpiricalBrier, double EmpiricalLogLoss);
    }

    private sealed class Scores
    {
        private readonly (int Count, double Predicted, int Hits)[] bins = new (int, double, int)[BinCount];
        private int total;
        private double brier;
        private double logLoss;
        internal int Count => total;

        internal (double Brier, double LogLoss) Add(double probability, int hits, int count)
        {
            var errors = count - hits;
            var clipped = Math.Clamp(probability, LogLossFloor, 1 - LogLossFloor);
            var square = hits * (1 - probability) * (1 - probability) + errors * probability * probability;
            var log = -hits * Math.Log(clipped) - errors * Math.Log(1 - clipped);
            total += count;
            brier += square;
            logLoss += log;
            var bin = Math.Min(BinCount - 1, (int)(BinCount * probability));
            var prior = bins[bin];
            bins[bin] = (prior.Count + count, prior.Predicted + probability * count, prior.Hits + hits);
            return (square, log);
        }

        internal ForecastScore Result() => new(total, brier / total, logLoss / total, bins.Select(bin => bin.Count == 0
            ? new CalibrationBin(0, double.NaN, double.NaN)
            : new CalibrationBin(bin.Count, bin.Predicted / bin.Count, (double)bin.Hits / bin.Count)).ToArray());
    }
}

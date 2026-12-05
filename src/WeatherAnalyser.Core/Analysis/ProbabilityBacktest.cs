namespace WeatherAnalyser.Core;

public enum ProbabilityModel { Empirical, Normal, SkewNormal, KernelDensity, Autoregressive }

public sealed record CalibrationBin(int Count, double Prediction, double Observed);

public sealed record ForecastScore(int Count, double Brier, double LogLoss, CalibrationBin[] Calibration);

public sealed record YearForecastScore(int Year, int Count, double Brier, double LogLoss, double NormalBrier, double NormalLogLoss);

public sealed record ModelComparison(ProbabilityModel Model, ProbabilityEvent Event, YearForecastScore[] Years,
    ForecastScore Candidate, ForecastScore Normal, int BetterYears)
{
    public bool SupportsCandidate => Years.Length >= 5 && BetterYears > Years.Length / 2 &&
        Candidate.Brier < Normal.Brier && Candidate.LogLoss < Normal.LogLoss;
}

public sealed record BacktestResult(YearRange InitialTraining, ModelComparison[] Comparisons);

public static class ProbabilityBacktest
{
    public const int TrainingYears = 10;
    public const double LogLossFloor = 1e-6;
    private const int Simulations = 1024;
    private const int BinCount = 10;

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

                Score(ProbabilityModel.Normal, ProbabilityEvent.Day, normal.Day, normal.Day, events.Hits, events.Days);
                Score(ProbabilityModel.Empirical, ProbabilityEvent.Day, EmpiricalProbability.MinimumYears <= counts.Count(count => count.Days > 0)
                    ? (double)counts.Sum(count => count.Hits) / counts.Sum(count => count.Days) : double.NaN,
                    normal.Day, events.Hits, events.Days);
                Score(ProbabilityModel.KernelDensity, ProbabilityEvent.Day, Kernel(sample, fit, threshold, settings.Direction),
                    normal.Day, events.Hits, events.Days);
                Score(ProbabilityModel.SkewNormal, ProbabilityEvent.Day, SkewNormal(sample, fit, threshold, settings.Direction),
                    normal.Day, events.Hits, events.Days);

                if (!test.Complete || !double.IsFinite(normal.Any)) continue;
                var any = events.Hits > 0 ? 1 : 0;
                var all = events.Hits == events.Days ? 1 : 0;
                Score(ProbabilityModel.Normal, ProbabilityEvent.AnyDay, normal.Any, normal.Any, any, 1);
                Score(ProbabilityModel.Normal, ProbabilityEvent.EveryDay, normal.All, normal.All, all, 1);
                Score(ProbabilityModel.Empirical, ProbabilityEvent.AnyDay, complete.Average(count => count.Hits > 0 ? 1d : 0), normal.Any, any, 1);
                Score(ProbabilityModel.Empirical, ProbabilityEvent.EveryDay, complete.Average(count => count.Hits == count.Days ? 1d : 0), normal.All, all, 1);
                var ar = Autoregressive(completeValues, fit, test, threshold, settings.Direction, token);
                Score(ProbabilityModel.Autoregressive, ProbabilityEvent.AnyDay, ar.Any, normal.Any, any, 1);
                Score(ProbabilityModel.Autoregressive, ProbabilityEvent.EveryDay, ar.All, normal.All, all, 1);

                void Score(ProbabilityModel model, ProbabilityEvent kind, double candidate, double baseline, int hits, int count)
                {
                    if (!double.IsFinite(candidate)) return;
                    if (!comparisons.TryGetValue((model, kind), out var scores))
                        comparisons.Add((model, kind), scores = new());
                    scores.Add(test.Year, candidate, baseline, hits, count);
                }
            }
        }
        return new(trainingYears, comparisons.Select(entry => entry.Value.Result(entry.Key.Item1, entry.Key.Item2))
            .OrderBy(item => item.Event).ThenBy(item => item.Model).ToArray());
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
        private readonly SortedDictionary<int, (int Count, double Brier, double LogLoss, double NormalBrier, double NormalLogLoss)> years = [];

        internal void Add(int year, double prediction, double baseline, int hits, int count)
        {
            var first = candidate.Add(prediction, hits, count);
            var second = normal.Add(baseline, hits, count);
            var prior = years.GetValueOrDefault(year);
            years[year] = (prior.Count + count, prior.Brier + first.Brier, prior.LogLoss + first.LogLoss,
                prior.NormalBrier + second.Brier, prior.NormalLogLoss + second.LogLoss);
        }

        internal ModelComparison Result(ProbabilityModel model, ProbabilityEvent kind) => new(model, kind,
            years.Select(pair =>
            {
                var year = pair.Value;
                return new YearForecastScore(pair.Key, year.Count, year.Brier / year.Count, year.LogLoss / year.Count,
                    year.NormalBrier / year.Count, year.NormalLogLoss / year.Count);
            }).ToArray(),
            candidate.Result(), normal.Result(), years.Values.Count(year => year.Brier < year.NormalBrier && year.LogLoss < year.NormalLogLoss));
    }

    private sealed class Scores
    {
        private readonly (int Count, double Predicted, int Hits)[] bins = new (int, double, int)[BinCount];
        private int total;
        private double brier;
        private double logLoss;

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

namespace WeatherAnalyser.Core;

public enum ExtremeFitMethod { Gev, Gpd }
public enum ExtremeFitStatus { Available, TooFewSamples, Unstable, PoorFit, InsufficientBootstrap }
public sealed record ExtremeReturnLevel(int Years, double? Empirical, double? Estimate, double? Low, double? High);
public sealed record ExtremeFitPoint(double Modelled, double Observed);
public sealed record ExtremeThreshold(double Percentile, double Value, int Clusters, double? Shape, double? Scale, double? ReturnLevel = null);
public enum ThresholdSensitivity { WithinInterval, OutsideInterval, Inconclusive }
public sealed record ExtremeThresholdAssessment(int Years, ThresholdSensitivity Status);
public sealed record ExtremeFitResult(ExtremeFitStatus Status, int Years, int Samples, double? Shape, double? Agreement,
    ExtremeReturnLevel[] Levels, ExtremeFitPoint[] Diagnostics, ExtremeThreshold[] Thresholds,
    ExtremeThresholdAssessment? Sensitivity = null);

public static class ExtremeValue
{
    public const int MinimumYears = 30;
    public const int MinimumClusters = 30;
    public const int MaximumReturnPeriod = 20;
    public const int DeclusteringDays = 3;
    private static readonly int[] Periods = [2, 5, 10, 20];
    private const int BootstrapCount = 300;
    private const double Euler = .5772156649015329;

    public static ExtremeFitResult Calculate(DailyWeather weather, ExtremeSummary summary, ExtremeMetric metric,
        ExtremeFitMethod method, CancellationToken token = default)
    {
        if (metric is not (ExtremeMetric.TXx or ExtremeMetric.Rx1day) || !Enum.IsDefined(method))
            throw new ArgumentOutOfRangeException(nameof(metric));
        var annual = summary.Years.Where(year => year.Get(metric).HasValue).ToArray();
        var maxima = annual.Select(year => year.Get(metric)!.Value).Order().ToArray();
        var trials = new List<(ExtremeThreshold Threshold, Tail? Fit)>();
        ExtremeThresholdAssessment? assessment = null;
        double? threshold = null;
        var clusters = new Dictionary<int, double[]>();
        var samples = maxima;
        if (method == ExtremeFitMethod.Gpd && annual.Length > 0)
        {
            double? Value(WeatherDay day) => metric == ExtremeMetric.TXx ? day.Maximum : day.Precipitation;
            var years = annual.Select(year => year.Year).ToHashSet();
            var sorted = weather.Days.Where(day => years.Contains(day.Date.Year)).Select(Value).OfType<double>()
                .Where(value => double.IsFinite(value) && (metric == ExtremeMetric.TXx || value >= 1)).Order().ToArray();
            if (sorted.Length > 0)
            {
                foreach (var percentile in new[] { .90, .95, .97 })
                {
                    var cutoff = Quantile(sorted, percentile);
                    var peaks = IndependentPeaks(weather.Days, Value, years, cutoff, token);
                    var excess = peaks.Values.SelectMany(group => group).Order().ToArray();
                    var candidate = excess.Length >= MinimumClusters ? FitGpd(excess, cutoff) : null;
                    var checkedFit = candidate is { } alternative &&
                        Agreement(DiagnosticPoints(alternative, excess, cutoff)) >= .90 ? candidate : null;
                    trials.Add((new(percentile, cutoff, excess.Length, candidate?.Shape, candidate?.Scale), checkedFit));
                    if (percentile == .95)
                    {
                        clusters = peaks;
                        samples = excess;
                        threshold = cutoff;
                    }
                }
            }
            else samples = [];
        }

        ExtremeReturnLevel[] levels = Periods.Select(period => new ExtremeReturnLevel(period,
            maxima.Length >= period && maxima.Length >= 3 ? Quantile(maxima, 1d - 1d / period) : null, null, null, null)).ToArray();
        ExtremeFitResult Result(ExtremeFitStatus status, Tail? fit = null, double? agreement = null, ExtremeFitPoint[]? points = null) =>
            new(status, annual.Length, samples.Length, fit?.Shape, agreement, levels, points ?? [],
                trials.Select(trial => trial.Threshold).ToArray(), assessment);

        if (annual.Length < MinimumYears || method == ExtremeFitMethod.Gpd && samples.Length < MinimumClusters)
            return Result(ExtremeFitStatus.TooFewSamples);
        var fitted = method == ExtremeFitMethod.Gev ? FitGev(samples) : FitGpd(samples, threshold!.Value);
        if (fitted is not { } fit) return Result(ExtremeFitStatus.Unstable);
        var points = DiagnosticPoints(fit, samples, threshold ?? 0);
        var agreement = Agreement(points);
        if (!double.IsFinite(agreement) || agreement < .90) return Result(ExtremeFitStatus.PoorFit, fit, agreement, points);

        var rate = (double)samples.Length / annual.Length;
        var allowed = Periods.Where(period => period <= Math.Min(MaximumReturnPeriod, annual.Length / 2) &&
            double.IsFinite(ReturnLevel(fit, method, period, rate))).ToArray();
        var draws = Bootstrap(annual, clusters, method, threshold, allowed, token);
        var published = false;
        for (var index = 0; index < levels.Length; index++)
        {
            var level = levels[index];
            if (!draws.TryGetValue(level.Years, out var estimates) || estimates.Count < BootstrapCount * .8) continue;
            estimates.Sort();
            levels[index] = level with
            {
                Estimate = ReturnLevel(fit, method, level.Years, rate),
                Low = Quantile(estimates, .025), High = Quantile(estimates, .975)
            };
            published = true;
        }
        if (method == ExtremeFitMethod.Gpd && levels.LastOrDefault(level => level.Estimate.HasValue) is { } main)
        {
            for (var index = 0; index < trials.Count; index++)
            {
                var (details, candidate) = trials[index];
                var value = candidate is { } tail
                    ? ReturnLevel(tail, method, main.Years, (double)details.Clusters / annual.Length) : double.NaN;
                trials[index] = (details with { ReturnLevel = double.IsFinite(value) ? value : null }, candidate);
            }
            var neighbors = trials.Where(trial => trial.Threshold.Percentile != .95)
                .Select(trial => trial.Threshold.ReturnLevel).ToArray();
            var status = neighbors.Any(level => level < main.Low || level > main.High) ? ThresholdSensitivity.OutsideInterval
                : neighbors.Any(level => level is null) ? ThresholdSensitivity.Inconclusive : ThresholdSensitivity.WithinInterval;
            assessment = new(main.Years, status);
        }
        return Result(published ? ExtremeFitStatus.Available : ExtremeFitStatus.InsufficientBootstrap, fit, agreement, points);

        Dictionary<int, List<double>> Bootstrap(ExtremeAnnual[] eligible, Dictionary<int, double[]> peaks, ExtremeFitMethod model,
            double? cutoff, int[] periods, CancellationToken ct)
        {
            var output = periods.ToDictionary(period => period, _ => new List<double>(BootstrapCount));
            if (output.Count == 0) return output;
            var random = new Random(52122);
            var sample = new List<double>();
            var block = eligible[^1].Year - eligible[0].Year + 1 == eligible.Length ? 2 : 1;
            for (var index = 0; index < BootstrapCount; index++)
            {
                ct.ThrowIfCancellationRequested();
                sample.Clear();
                for (var draw = 0; draw < eligible.Length; draw += block)
                {
                    var origin = random.Next(eligible.Length);
                    for (var offset = 0; offset < block && draw + offset < eligible.Length; offset++)
                    {
                        var year = eligible[(origin + offset) % eligible.Length];
                        if (model == ExtremeFitMethod.Gev) sample.Add(year.Get(metric)!.Value);
                        else if (peaks.TryGetValue(year.Year, out var values)) sample.AddRange(values);
                    }
                }
                sample.Sort();
                var next = model == ExtremeFitMethod.Gev ? FitGev(sample) : FitGpd(sample, cutoff!.Value);
                if (next is not { } parameters) continue;
                foreach (var (period, values) in output)
                {
                    var estimate = ReturnLevel(parameters, model, period, (double)sample.Count / eligible.Length);
                    if (double.IsFinite(estimate)) values.Add(estimate);
                }
            }
            return output;
        }
    }

    private static ExtremeFitPoint[] DiagnosticPoints(Tail fit, double[] samples, double cutoff) =>
        samples.Select((value, index) => new ExtremeFitPoint(fit.At((index + .5) / samples.Length), value + cutoff)).ToArray();

    private static Dictionary<int, double[]> IndependentPeaks(WeatherDay[] days, Func<WeatherDay, double?> select,
        IReadOnlySet<int> years, double threshold, CancellationToken token)
    {
        var peaks = new List<(int Year, double Excess)>();
        var below = 0;
        var observedStart = false;
        double? peak = null;
        var peakYear = 0;
        DateOnly? previous = null;
        foreach (var day in days)
        {
            if (day.Date.DayOfYear == 1) token.ThrowIfCancellationRequested();
            if (previous is null || day.Date.DayNumber != previous.Value.DayNumber + 1)
            {
                below = 0;
                peak = null;
            }
            previous = day.Date;
            if (select(day) is not double value || !double.IsFinite(value))
            {
                below = 0;
                peak = null;
                continue;
            }
            if (value > threshold)
            {
                if (peak is null) observedStart = below >= DeclusteringDays;
                if (peak is null || value > peak)
                {
                    peak = value;
                    peakYear = day.Date.Year;
                }
                below = 0;
            }
            else if (++below == DeclusteringDays && peak is double confirmed)
            {
                if (observedStart && years.Contains(peakYear)) peaks.Add((peakYear, confirmed - threshold));
                peak = null;
            }
        }
        return peaks.GroupBy(peak => peak.Year).ToDictionary(group => group.Key, group => group.Select(peak => peak.Excess).ToArray());
    }

    private readonly record struct Tail(double Location, double Scale, double Shape, bool Pareto)
    {
        internal double At(double probability)
        {
            if (!(probability > 0 && probability < 1)) return double.NaN;
            var rate = Pareto ? -Math.Log(1 - probability) : -Math.Log(-Math.Log(probability));
            return Location + Scale * (Math.Abs(Shape) < 1e-6 ? rate : (Math.Exp(Shape * rate) - 1) / Shape);
        }
    }

    private static Tail? FitGev(IReadOnlyList<double> sorted)
    {
        if (sorted.Count < 3 || sorted[0] == sorted[^1]) return null;
        var (mean, spread, skew) = LMoments(sorted);
        if (!(spread > 0)) return null;
        var c = 2 / (3 + skew / spread) - Math.Log(2) / Math.Log(3);
        var shape = -(7.8590 * c + 2.9554 * c * c);
        if (!double.IsFinite(shape) || Math.Abs(shape) > .5) return null;
        if (Math.Abs(shape) < 1e-6)
        {
            var scale = spread / Math.Log(2);
            return new Tail(mean - Euler * scale, scale, 0, false);
        }
        var gamma = Gamma(1 - shape);
        var sigma = spread * shape / (gamma * (Math.Pow(2, shape) - 1));
        var location = mean - sigma * (gamma - 1) / shape;
        return Supported(new(location, sigma, shape, false), sorted[0], sorted[^1]);
    }

    private static Tail? FitGpd(IReadOnlyList<double> sorted, double threshold)
    {
        if (sorted.Count < 3 || sorted[0] == sorted[^1]) return null;
        var (mean, spread, _) = LMoments(sorted);
        if (!(spread > 0) || !(mean > 0)) return null;
        var shape = 2 - mean / spread;
        if (!double.IsFinite(shape) || Math.Abs(shape) > .5) return null;
        return Supported(new(threshold, mean * (1 - shape), shape, true), threshold + sorted[0], threshold + sorted[^1]);
    }

    private static Tail? Supported(Tail tail, double low, double high) =>
        double.IsFinite(tail.Location) && double.IsFinite(tail.Scale) && tail.Scale > 0 &&
        1 + tail.Shape * (low - tail.Location) / tail.Scale > 0 &&
        1 + tail.Shape * (high - tail.Location) / tail.Scale > 0 ? tail : null;

    private static (double Mean, double Spread, double Skew) LMoments(IReadOnlyList<double> sorted)
    {
        var n = sorted.Count;
        if (n < 3) return default;
        double b0 = 0, b1 = 0, b2 = 0;
        for (var i = 0; i < n; i++)
        {
            var value = sorted[i] / n;
            b0 += value;
            b1 += value * i / (n - 1);
            b2 += value * i / (n - 1) * (i - 1) / (n - 2);
        }
        return (b0, 2 * b1 - b0, 6 * b2 - 6 * b1 + b0);
    }

    private static readonly double[] GammaCoefficients =
    [
        676.5203681218851, -1259.1392167224028, 771.3234287776531, -176.6150291621406,
        12.507343278686905, -.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7
    ];

    // Lanczos approximation on the positive argument range used by the bounded GEV fit.
    private static double Gamma(double argument)
    {
        var z = argument - 1;
        var a = .99999999999980993;
        for (var i = 0; i < GammaCoefficients.Length; i++) a += GammaCoefficients[i] / (z + i + 1);
        var t = z + 7.5;
        return Math.Sqrt(2 * Math.PI) * Math.Pow(t, z + .5) * Math.Exp(-t) * a;
    }

    private static double ReturnLevel(Tail fit, ExtremeFitMethod method, int period, double rate)
    {
        var probability = 1 - 1d / period;
        return fit.At(method == ExtremeFitMethod.Gev ? probability : 1 + Math.Log(probability) / rate);
    }

    private static double Agreement(ExtremeFitPoint[] values)
    {
        var meanX = values.Average(point => point.Modelled);
        var meanY = values.Average(point => point.Observed);
        var covariance = values.Sum(point => (point.Modelled - meanX) * (point.Observed - meanY));
        var x = values.Sum(point => Math.Pow(point.Modelled - meanX, 2));
        var y = values.Sum(point => Math.Pow(point.Observed - meanY, 2));
        return covariance / Math.Sqrt(x * y);
    }

    private static double Quantile(IReadOnlyList<double> sorted, double probability)
    {
        var position = (sorted.Count - 1) * probability;
        var index = (int)position;
        return sorted[index] + (sorted[Math.Min(index + 1, sorted.Count - 1)] - sorted[index]) * (position - index);
    }
}

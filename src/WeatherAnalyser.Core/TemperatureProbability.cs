namespace WeatherAnalyser.Core;

public enum ThresholdDirection { AtOrAbove, AtOrBelow }

internal static class TemperatureThreshold
{
    // Allow for Float32 rounding in archive temperatures.
    private const double Tolerance = 0.00001;

    internal static double Boundary(double threshold, ThresholdDirection direction) =>
        direction == ThresholdDirection.AtOrAbove ? threshold - Tolerance : threshold + Tolerance;

    internal static bool Crosses(double value, double threshold, ThresholdDirection direction) =>
        direction == ThresholdDirection.AtOrAbove ? value >= Boundary(threshold, direction) : value <= Boundary(threshold, direction);
}

public sealed record ProbabilitySettings(double[] Thresholds, TemperatureMeasure Measure, ThresholdDirection Direction, int? CityId)
{
    public bool IsValid() => Thresholds is { Length: >= 1 and <= 5 } && Thresholds.All(double.IsFinite) &&
        Thresholds.Distinct().Count() == Thresholds.Length && Enum.IsDefined(Measure) && Enum.IsDefined(Direction);
}

public readonly record struct PeriodProbability(int Month, int Segment, double Threshold, int ValidDays,
    int CompleteYears, double Mean, double StandardDeviation, double Correlation,
    double DayPercent, double AnyPercent, double AllPercent);

public static class TemperatureProbability
{
    public const int MinimumCompleteYears = 3;
    public static int SegmentForDay(int day) => Math.Min(2, (day - 1) / 10);

    public static PeriodProbability[] Calculate(ClimateCity city, YearRange range, ProbabilitySettings settings,
        CancellationToken token = default)
    {
        var result = new List<PeriodProbability>(36 * settings.Thresholds.Length);
        foreach (var segment in TemperatureSegments.Create(city, range, settings, token))
        {
            token.ThrowIfCancellationRequested();
            var fit = Fit(segment.Years);
            foreach (var threshold in settings.Thresholds)
            {
                var daily = fit.Predict(threshold, settings.Direction, 1).Day;
                var any = 0d;
                var all = 0d;
                foreach (var length in fit.Lengths)
                {
                    var joint = fit.Predict(threshold, settings.Direction, length.Days);
                    any += length.Weight * joint.Any;
                    all += length.Weight * joint.All;
                }
                result.Add(new(segment.Month, segment.Segment, threshold, fit.ValidDays, fit.CompleteYears, fit.Mean, fit.Deviation,
                    fit.Correlation, 100 * daily, 100 * Math.Clamp(double.IsFinite(fit.Correlation) ? any : double.NaN, daily, 1),
                    100 * Math.Clamp(double.IsFinite(fit.Correlation) ? all : double.NaN, 0, daily)));
            }
        }
        return result.ToArray();
    }

    internal static NormalFit Fit(IEnumerable<TemperatureYearSegment> years)
    {
        var training = years.ToArray();
        var sample = training.SelectMany(year => year.Values).ToArray();
        var complete = training.Where(year => year.Complete).Select(year => year.Values).ToArray();
        var mean = sample.Length == 0 ? double.NaN : sample.Average();
        var deviation = sample.Length < 2 ? double.NaN :
            Math.Sqrt(sample.Sum(value => (value - mean) * (value - mean)) / (sample.Length - 1));
        var correlation = complete.Length >= MinimumCompleteYears ? EstimateCorrelation(complete) : double.NaN;
        var lengths = complete.GroupBy(year => year.Length)
            .Select(group => (Days: group.Key, Weight: (double)group.Count() / complete.Length)).ToArray();
        return new(sample.Length, complete.Length, mean, deviation, correlation, lengths);
    }

    internal sealed record NormalFit(int ValidDays, int CompleteYears, double Mean, double Deviation, double Correlation,
        (int Days, double Weight)[] Lengths)
    {
        internal (double Day, double Any, double All) Predict(double threshold, ThresholdDirection direction, int days)
        {
            var sign = direction == ThresholdDirection.AtOrAbove ? 1 : -1;
            var z = Deviation > 0 ? sign * (Mean - TemperatureThreshold.Boundary(threshold, direction)) / Deviation : double.NaN;
            var day = Deviation == 0
                ? (TemperatureThreshold.Crosses(Mean, threshold, direction) ? 1d : 0d)
                : NormalCdf(z);
            if (days == 1) return (day, day, day);
            if (!double.IsFinite(Correlation)) return (day, double.NaN, double.NaN);
            if (Deviation == 0) return (day, day, day);
            return (day, Math.Clamp(1 - Joint(-z, Correlation, days), day, 1),
                Math.Clamp(Joint(z, Correlation, days), 0, day));
        }
    }

    private static double EstimateCorrelation(double[][] periods)
    {
        var mean = periods.SelectMany(period => period).Average();
        var covariance = 0d;
        var variance = 0d;
        foreach (var period in periods)
        {
            double sum = 0, squares = 0;
            foreach (var value in period)
            {
                var delta = value - mean;
                sum += delta;
                squares += delta * delta;
            }
            covariance += sum * sum - squares;
            variance += (period.Length - 1) * squares;
        }
        return variance > 0 ? Math.Clamp(covariance / variance, 0, 1) : 0;
    }

    private static double Joint(double z, double correlation, int days)
    {
        if (correlation == 0) return Math.Pow(NormalCdf(z), days);
        if (correlation == 1) return NormalCdf(z);

        // A shared Gaussian term gives every pair the fitted correlation. Conditional on it,
        // the daily events are independent, so only a one-dimensional integral is needed.
        var shared = Math.Sqrt(correlation);
        var residual = Math.Sqrt(1 - correlation);
        const double step = .025;
        var total = 0d;
        for (var index = 0; index < 640; index++)
        {
            var factor = -8 + (index + .5) * step;
            var conditional = NormalCdf((z + shared * factor) / residual);
            total += Math.Exp(-.5 * factor * factor) * Math.Pow(conditional, days);
        }
        return Math.Clamp(total * step / Math.Sqrt(2 * Math.PI), 0, 1);
    }

    internal static double NormalCdf(double z)
    {
        if (z == 0) return .5;
        // Abramowitz and Stegun 26.2.17, with absolute error below 0.00000008.
        var t = 1 / (1 + .2316419 * Math.Abs(z));
        var tail = Math.Exp(-.5 * z * z) / Math.Sqrt(2 * Math.PI) *
            t * (.319381530 + t * (-.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
        return z < 0 ? tail : 1 - tail;
    }
}

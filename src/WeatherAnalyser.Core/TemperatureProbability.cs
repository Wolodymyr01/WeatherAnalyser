namespace WeatherAnalyser.Core;

public enum ThresholdDirection { AtOrAbove, AtOrBelow }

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

    public static PeriodProbability[] Calculate(ClimateCity city, YearRange range, ProbabilitySettings settings)
    {
        if (!settings.IsValid()) throw new ArgumentException("Choose one to five distinct finite thresholds.", nameof(settings));
        var result = new List<PeriodProbability>(36 * settings.Thresholds.Length);
        foreach (var month in city.Months)
        {
            var groups = month.Days.Where(day => day.Date.Year >= range.First && day.Date.Year <= range.Last)
                .ToLookup(day => (day.Date.Year, Segment: SegmentForDay(day.Date.Day)), day => day.Get(settings.Measure));
            for (var segment = 0; segment < 3; segment++)
            {
                var yearSamples = Enumerable.Range(range.First, range.Count).Select(year =>
                {
                    var values = groups[(year, segment)].ToArray();
                    var requiredDays = segment < 2 ? 10 : DateTime.DaysInMonth(year, month.Month) - 20;
                    return (Values: values, Complete: values.Length == requiredDays);
                }).ToArray();
                var sample = yearSamples.SelectMany(year => year.Values).ToArray();
                var complete = yearSamples.Where(year => year.Complete).Select(year => year.Values).ToArray();
                var mean = sample.Length == 0 ? double.NaN : sample.Average();
                var deviation = sample.Length < 2 ? double.NaN
                    : Math.Sqrt(sample.Sum(value => (value - mean) * (value - mean)) / (sample.Length - 1));
                var correlation = complete.Length >= MinimumCompleteYears ? EstimateCorrelation(complete) : double.NaN;
                var lengths = complete.GroupBy(year => year.Length)
                    .Select(group => (Days: group.Key, Weight: (double)group.Count() / complete.Length)).ToArray();

                foreach (var threshold in settings.Thresholds)
                {
                    var direction = settings.Direction == ThresholdDirection.AtOrAbove ? 1 : -1;
                    var z = deviation > 0 ? direction * (mean - threshold) / deviation : double.NaN;
                    var day = deviation == 0
                        ? (ClimateMonth.CompareToThreshold(mean, threshold) * direction >= 0 ? 1d : 0d)
                        : NormalCdf(z);
                    var any = !double.IsFinite(correlation) ? double.NaN
                        : deviation == 0 ? day : 1 - lengths.Sum(length => length.Weight * Joint(-z, correlation, length.Days));
                    var all = !double.IsFinite(correlation) ? double.NaN
                        : deviation == 0 ? day : lengths.Sum(length => length.Weight * Joint(z, correlation, length.Days));
                    result.Add(new(month.Month, segment, threshold, sample.Length, complete.Length, mean, deviation, correlation,
                        100 * day, 100 * Math.Clamp(any, day, 1), 100 * Math.Clamp(all, 0, day)));
                }
            }
        }
        return result.ToArray();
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

    private static double NormalCdf(double z)
    {
        if (z == 0) return .5;
        // Abramowitz and Stegun 26.2.17, with absolute error below 0.00000008.
        var t = 1 / (1 + .2316419 * Math.Abs(z));
        var tail = Math.Exp(-.5 * z * z) / Math.Sqrt(2 * Math.PI) *
            t * (.319381530 + t * (-.356563782 + t * (1.781477937 + t * (-1.821255978 + t * 1.330274429))));
        return z < 0 ? tail : 1 - tail;
    }
}

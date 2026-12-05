namespace WeatherAnalyser.Core;

public enum ProbabilityEvent { Day, AnyDay, EveryDay }

public sealed record EventFrequency(int Events, int Observations, int Years, double? Percent, double? Low95, double? High95);

public sealed record EmpiricalPeriod(int Month, int Segment, double Threshold, EventFrequency Day, EventFrequency Any,
    EventFrequency All, int ExpectedDays, int ExpectedYears, int BlockYears);

public static class EmpiricalProbability
{
    public const int MinimumYears = 3;
    public const int MinimumIntervalYears = 8;
    private const int Resamples = 1000;

    public static EmpiricalPeriod[] Calculate(ClimateCity city, YearRange range, ProbabilitySettings settings,
        CancellationToken token = default)
    {
        return TemperatureSegments.Create(city, range, settings, token).SelectMany(segment =>
        {
            token.ThrowIfCancellationRequested();
            var block = BlockLength(segment.Years);
            return settings.Thresholds.Select(threshold =>
            {
                var counts = segment.Years.Select(year => year.Count(threshold, settings.Direction)).ToArray();
                var daily = Estimate(counts.Select(count => (count.Hits, count.Days)).ToArray(), block, token);
                var any = Estimate(counts.Select(count => (count.Complete && count.Hits > 0 ? 1 : 0,
                    count.Complete ? 1 : 0)).ToArray(), block, token);
                var all = Estimate(counts.Select(count => (count.Complete && count.Hits == count.Days ? 1 : 0,
                    count.Complete ? 1 : 0)).ToArray(), block, token);
                return new EmpiricalPeriod(segment.Month, segment.Segment, threshold, daily, any, all,
                    segment.Years.Sum(year => year.ExpectedDays), segment.Years.Length, block);
            });
        }).ToArray();
    }

    private static int BlockLength(TemperatureYearSegment[] years)
    {
        if (years.Length < 20) return 1;
        var pairs = years.Zip(years.Skip(1))
            .Where(pair => pair.First.Complete && pair.Second.Complete)
            .Select(pair => (First: pair.First.Values.Average(), Second: pair.Second.Values.Average())).ToArray();
        if (pairs.Length < 12) return 1;
        var firstMean = pairs.Average(pair => pair.First);
        var secondMean = pairs.Average(pair => pair.Second);
        var covariance = pairs.Sum(pair => (pair.First - firstMean) * (pair.Second - secondMean));
        var scale = Math.Sqrt(pairs.Sum(pair => Math.Pow(pair.First - firstMean, 2)) *
            pairs.Sum(pair => Math.Pow(pair.Second - secondMean, 2)));
        return scale > 0 && Math.Abs(covariance / scale) >= .2 ? 2 : 1;
    }

    private static EventFrequency Estimate((int Hits, int Count)[] years, int block, CancellationToken token)
    {
        var hits = years.Sum(year => year.Hits);
        var count = years.Sum(year => year.Count);
        var eligible = years.Count(year => year.Count > 0);
        if (eligible < MinimumYears) return new(hits, count, eligible, null, null, null);
        var estimate = 100d * hits / count;
        if (eligible < MinimumIntervalYears || hits == 0 || hits == count)
            return new(hits, count, eligible, estimate, null, null);

        var random = new Random(27615);
        var samples = new List<double>(Resamples);
        for (var draw = 0; draw < Resamples; draw++)
        {
            if (draw % 32 == 0) token.ThrowIfCancellationRequested();
            var sampleHits = 0;
            var sampleCount = 0;
            for (var offset = 0; offset < years.Length; offset += block)
            {
                var start = random.Next(years.Length);
                for (var index = 0; index < block && offset + index < years.Length; index++)
                {
                    var year = years[(start + index) % years.Length];
                    sampleHits += year.Hits;
                    sampleCount += year.Count;
                }
            }
            if (sampleCount > 0) samples.Add(100d * sampleHits / sampleCount);
        }
        samples.Sort();
        return new(hits, count, eligible, estimate, Summary.Quantile(samples, .025), Summary.Quantile(samples, .975));
    }
}

internal sealed record TemperatureSegment(int Month, int Segment, TemperatureYearSegment[] Years);

internal sealed record TemperatureYearSegment(int Year, int ExpectedDays, double[] Values)
{
    internal bool Complete => Values.Length == ExpectedDays;

    internal (int Hits, int Days, bool Complete) Count(double threshold, ThresholdDirection direction) =>
        (Values.Count(value => Crosses(value, threshold, direction)), Values.Length, Complete);

    internal static bool Crosses(double value, double threshold, ThresholdDirection direction)
    {
        var comparison = ClimateMonth.CompareToThreshold(value, threshold);
        return direction == ThresholdDirection.AtOrAbove ? comparison >= 0 : comparison <= 0;
    }
}

internal static class TemperatureSegments
{
    internal static TemperatureSegment[] Create(ClimateCity city, YearRange range, ProbabilitySettings settings, CancellationToken token)
    {
        if (!settings.IsValid()) throw new ArgumentException("Choose one to five distinct finite thresholds.", nameof(settings));
        var dates = DailyTemperature.Index(city, range, settings.Measure, token);
        return (from month in Enumerable.Range(1, 12)
                from segment in Enumerable.Range(0, 3)
                select new TemperatureSegment(month, segment, Enumerable.Range(range.First, range.Count)
                    .Select(year => CreateYear(year, month, segment, dates)).ToArray())).ToArray();
    }

    private static TemperatureYearSegment CreateYear(int year, int month, int segment, Dictionary<DateOnly, double> dates)
    {
        var first = segment * 10 + 1;
        var expected = segment < 2 ? 10 : DateTime.DaysInMonth(year, month) - 20;
        var values = new List<double>(expected);
        for (var day = first; day < first + expected; day++)
            if (dates.TryGetValue(new DateOnly(year, month, day), out var value)) values.Add(value);
        return new(year, expected, values.ToArray());
    }
}

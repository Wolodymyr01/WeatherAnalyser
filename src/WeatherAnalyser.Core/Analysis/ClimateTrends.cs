namespace WeatherAnalyser.Core;

public enum ClimateSeason { Annual, Winter, Spring, Summer, Autumn }

public sealed record TrendSettings(TemperatureMeasure Measure, ClimateSeason Season, YearRange? Reference, int RollingYears = 5)
{
    public bool IsValid(YearRange available) => Enum.IsDefined(Measure) && Enum.IsDefined(Season) &&
        RollingYears is >= 2 and <= 30 && (Reference is not { } range ||
            range.First <= range.Last && range.First >= available.First && range.Last <= available.Last);
}

public sealed record TrendPoint(int Year, int ValidDays, int ExpectedDays, double? Temperature,
    double? Anomaly, double? RollingTemperature)
{
    public double? RollingAnomaly => RollingTemperature + (Anomaly - Temperature);
}

public sealed record CityTrend(City City, TrendPoint[] Series, int[] ReferenceYearsUsed, int ExpectedReferenceYears,
    double? Normal, int[] TrendYearsUsed, double? RegressionPerDecade, double? SenPerDecade, double? KendallTau, int? KendallScore)
{
    public int ReferenceYears => ReferenceYearsUsed.Length;
    public int TrendYears => TrendYearsUsed.Length;
}

public static class ClimateTrends
{
    public const int MinimumReferenceYears = 3;
    public const int MinimumTrendYears = 3;

    public static CityTrend Calculate(ClimateCity city, YearRange years, TrendSettings settings, CancellationToken token = default) =>
        Calculate([city], years, settings, token)[0];

    public static CityTrend[] Calculate(IReadOnlyList<ClimateCity> cities, YearRange years, TrendSettings settings,
        CancellationToken token = default)
    {
        if (!settings.IsValid(years)) throw new ArgumentException("Choose a reference range within the available years.", nameof(settings));
        if (cities.Count == 0) return [];
        var series = cities.Select(city => BuildSeries(city, years, settings, token)).ToArray();
        var reference = settings.Reference ?? years;
        var common = Enumerable.Range(0, years.Count).Where(index => series.All(points => points[index].Temperature.HasValue)).ToArray();
        var referenceIndices = common.Where(index => index + years.First >= reference.First && index + years.First <= reference.Last).ToArray();
        var referenceYears = referenceIndices.Select(index => index + years.First).ToArray();
        var trendYears = common.Select(index => index + years.First).ToArray();
        return cities.Select((city, index) => Summarize(city.City, series[index], referenceIndices, referenceYears,
            reference.Count, common, trendYears, settings.RollingYears, token)).ToArray();
    }

    private static TrendPoint[] BuildSeries(ClimateCity city, YearRange years, TrendSettings settings, CancellationToken token)
    {
        var dates = DailyTemperature.Index(city, years, settings.Measure, token);
        var series = new TrendPoint[years.Count];
        for (var index = 0; index < series.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var year = years.First + index;
            var (start, end) = Bounds(year, settings.Season);
            var expected = end.DayNumber - start.DayNumber;
            var valid = 0;
            var total = 0d;
            for (var date = start; date < end; date = date.AddDays(1))
            {
                if (!dates.TryGetValue(date, out var value)) continue;
                valid++;
                total += value;
            }
            series[index] = new(year, valid, expected, valid == expected ? total / expected : null, null, null);
        }
        return series;
    }

    private static CityTrend Summarize(City city, TrendPoint[] series, int[] referenceIndices, int[] referenceYears,
        int expectedReferenceYears, int[] common, int[] trendYears, int rollingYears, CancellationToken token)
    {
        double? normal = referenceIndices.Length >= MinimumReferenceYears
            ? referenceIndices.Average(index => series[index].Temperature) : null;
        for (var index = 0; index < series.Length; index++)
        {
            var anomaly = series[index].Temperature - normal;
            series[index] = series[index] with { Anomaly = anomaly };
            if (index + 1 < rollingYears) continue;
            var window = series.AsSpan(index + 1 - rollingYears, rollingYears);
            var total = 0d;
            var valid = 0;
            foreach (var point in window)
            {
                if (point.Temperature is not { } value) continue;
                total += value;
                valid++;
            }
            if (valid == window.Length) series[index] = series[index] with { RollingTemperature = total / valid };
        }

        var points = common.Select(index => (series[index].Year, Value: series[index].Temperature!.Value)).ToArray();
        if (points.Length < MinimumTrendYears)
            return new(city, series, referenceYears, expectedReferenceYears, normal, trendYears, null, null, null, null);

        var meanYear = points.Average(point => point.Year);
        var meanValue = points.Average(point => point.Value);
        var regression = points.Sum(point => (point.Year - meanYear) * (point.Value - meanValue)) /
            points.Sum(point => Math.Pow(point.Year - meanYear, 2));
        var slopes = new List<double>();
        var score = 0;
        var ties = 0;
        for (var first = 0; first < points.Length; first++)
        {
            token.ThrowIfCancellationRequested();
            for (var second = first + 1; second < points.Length; second++)
            {
                var difference = points[second].Value - points[first].Value;
                slopes.Add(difference / (points[second].Year - points[first].Year));
                score += Math.Sign(difference);
                if (difference == 0) ties++;
            }
        }
        slopes.Sort();
        var tau = ties == slopes.Count ? (double?)null : score / Math.Sqrt((double)slopes.Count * (slopes.Count - ties));
        return new(city, series, referenceYears, expectedReferenceYears, normal, trendYears,
            10 * regression, 10 * Summary.Quantile(slopes, .5), tau, score);
    }

    private static (DateOnly Start, DateOnly End) Bounds(int year, ClimateSeason season) => season switch
    {
        ClimateSeason.Winter => (new(year - 1, 12, 1), new(year, 3, 1)),
        ClimateSeason.Spring => (new(year, 3, 1), new(year, 6, 1)),
        ClimateSeason.Summer => (new(year, 6, 1), new(year, 9, 1)),
        ClimateSeason.Autumn => (new(year, 9, 1), new(year, 12, 1)),
        _ => (new(year, 1, 1), new(year + 1, 1, 1))
    };
}

internal static class DailyTemperature
{
    internal static Dictionary<DateOnly, double> Index(ClimateCity city, YearRange years, TemperatureMeasure measure,
        CancellationToken token)
    {
        var values = new Dictionary<DateOnly, double>();
        var duplicates = new HashSet<DateOnly>();
        foreach (var month in city.Months)
        {
            token.ThrowIfCancellationRequested();
            foreach (var day in month.Days)
            {
                if (day.Date.Year < years.First || day.Date.Year > years.Last || duplicates.Contains(day.Date)) continue;
                if (!values.TryAdd(day.Date, day.Get(measure)))
                {
                    values.Remove(day.Date);
                    duplicates.Add(day.Date);
                }
            }
        }
        return values.Where(pair => double.IsFinite(pair.Value)).ToDictionary();
    }
}

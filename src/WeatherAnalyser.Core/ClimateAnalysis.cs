namespace WeatherAnalyser.Core;

public sealed record Summary(int Count, double Mean, double StandardDeviation, double P10, double Median, double P90,
    double Minimum, double Maximum, double Skewness)
{
    public static Summary From(IEnumerable<double> observations)
    {
        var sorted = observations.Order().ToArray();
        if (sorted.Length == 0) return new(0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
            double.NaN, double.NaN, double.NaN);
        var mean = sorted.Average();
        var squareSum = 0d;
        var cubeSum = 0d;
        foreach (var value in sorted)
        {
            var delta = value - mean;
            squareSum += delta * delta;
            cubeSum += delta * delta * delta;
        }
        var n = sorted.Length;
        var skew = n > 2 && squareSum > 0
            ? Math.Sqrt(n * (n - 1d)) / (n - 2) * (cubeSum / n) / Math.Pow(squareSum / n, 1.5)
            : double.NaN;
        return new(n, mean, n > 1 ? Math.Sqrt(squareSum / (n - 1)) : double.NaN,
            Quantile(sorted, .1), Quantile(sorted, .5), Quantile(sorted, .9), sorted[0], sorted[^1], skew);
    }

    public static double Quantile(IReadOnlyList<double> sorted, double p)
    {
        var position = (sorted.Count - 1) * p;
        var lower = (int)position;
        return sorted[lower] + (sorted[Math.Min(lower + 1, sorted.Count - 1)] - sorted[lower]) * (position - lower);
    }
}

public sealed record TemperatureDay(DateOnly Date, double Minimum, double Mean, double Maximum)
{
    public double Get(TemperatureMeasure measure) => measure switch
    {
        TemperatureMeasure.Minimum => Minimum,
        TemperatureMeasure.Maximum => Maximum,
        _ => Mean
    };
}

public sealed record PrecipitationMonth(int Year, double Rain, double Snowfall, double Total)
{
    public double Get(PrecipitationMeasure measure) => measure switch
    {
        PrecipitationMeasure.Rain => Rain,
        PrecipitationMeasure.Snowfall => Snowfall,
        _ => Total
    };
}

public sealed record WeatherMonth(int Year, int[] Counts, int Expected)
{
    public int Valid => Counts.Sum();
}

public sealed record ClimateMonth(int Month, IReadOnlyDictionary<int, int> WindowsByYear, TemperatureDay[] Days,
    PrecipitationMonth[] Precipitation, WeatherMonth[] Weather)
{
    public int TemperatureWindows => WindowsByYear.Values.Sum();

    public Summary Temperature(TemperatureMeasure measure) => Summary.From(Days.Select(day => day.Get(measure)));

    public Summary MonthlyAboveThreshold(YearRange range, TemperatureMeasure measure, double threshold) =>
        Summary.From(ThresholdByYear(range, measure, threshold)
            .Where(year => year.Valid > 0 && year.Valid == year.Sampled)
            .Select(year => (double)year.Above));

    public ThresholdYear[] ThresholdByYear(YearRange range, TemperatureMeasure measure, double threshold)
    {
        var daysByYear = Days.ToLookup(day => day.Date.Year);
        return Enumerable.Range(range.First, range.Count).Select(year =>
        {
            var above = 0;
            var below = 0;
            var equal = 0;
            foreach (var day in daysByYear[year])
            {
                var relation = CompareToThreshold(day.Get(measure), threshold);
                if (relation > 0) above++;
                else if (relation < 0) below++;
                else equal++;
            }
            return new ThresholdYear(year, above, below, equal, WindowsByYear.GetValueOrDefault(year));
        }).ToArray();
    }

    public static int CompareToThreshold(double value, double threshold)
    {
        // Allow for Float32 rounding when the archive temperature is decoded.
        return Math.Abs(value - threshold) <= 0.00001 ? 0 : value.CompareTo(threshold);
    }

    public Summary PrecipitationStats(PrecipitationMeasure measure) =>
        Summary.From(Precipitation.Select(item => item.Get(measure)).Where(double.IsFinite));

    public double WeatherShare(WeatherType type)
    {
        var valid = Weather.Sum(row => row.Valid);
        return valid > 0 ? 100d * Weather.Sum(row => row.Counts[(int)type]) / valid : double.NaN;
    }

    public Difference TemperatureDifference(ClimateMonth baseline, TemperatureMeasure measure) =>
        Difference.From(Days.Join(baseline.Days, day => day.Date, day => day.Date,
            (left, right) => left.Get(measure) - right.Get(measure)));

    public Difference PrecipitationDifference(ClimateMonth baseline, PrecipitationMeasure measure) =>
        Difference.From(Precipitation.Join(baseline.Precipitation, month => month.Year, month => month.Year,
            (left, right) => left.Get(measure) - right.Get(measure)).Where(double.IsFinite));

    public Difference WeatherDifference(ClimateMonth baseline, WeatherType type)
    {
        // Include only year-months with full weather-code coverage in both cities.
        var paired = Weather.Where(row => row.Valid > 0 && row.Valid == row.Expected)
            .Join(baseline.Weather.Where(row => row.Valid > 0 && row.Valid == row.Expected),
                row => row.Year, row => row.Year, (left, right) => (left, right)).ToArray();
        if (paired.Length == 0) return new(double.NaN, 0);
        var leftShare = 100d * paired.Sum(row => row.left.Counts[(int)type]) / paired.Sum(row => row.left.Valid);
        var rightShare = 100d * paired.Sum(row => row.right.Counts[(int)type]) / paired.Sum(row => row.right.Valid);
        return new(leftShare - rightShare, paired.Length);
    }
}

public readonly record struct ThresholdYear(int Year, int Above, int Below, int Equal, int Sampled)
{
    public int Valid => Above + Below + Equal;
}

public readonly record struct Difference(double Value, int Count)
{
    public static Difference From(IEnumerable<double> values)
    {
        var count = 0;
        var sum = 0d;
        foreach (var value in values)
        {
            sum += value;
            count++;
        }
        return new(count > 0 ? sum / count : double.NaN, count);
    }
}

public sealed record ClimateCity(City City, ClimateMonth[] Months, string Grid);

public static class ClimateAnalysis
{
    public static ClimateCity Calculate(CityHistory history, YearRange range, LocalWindow window,
        CancellationToken cancellationToken = default)
    {
        using var clock = new CityClock(history.City.TimeZone);
        var daily = new Dictionary<DateOnly, DayAccumulator>();
        var monthly = new Dictionary<(int Year, int Month), MonthAccumulator>();
        for (var year = range.First; year <= range.Last; year++)
            for (var month = 1; month <= 12; month++)
                monthly.Add((year, month), new());

        var start = CityHistory.UtcJanuary(range.First) - 2 * 86400;
        var end = CityHistory.UtcJanuary(range.Last + 1) + 2 * 86400;
        long previousTime = long.MinValue;
        DateTime previousLocal = default;
        var grids = new HashSet<(double Latitude, double Longitude, double Elevation)>();
        foreach (var chunk in history.Chunks.Values.OrderBy(chunk => chunk.StartUtc))
        {
            if (chunk.EndUtc <= start || chunk.StartUtc >= end) continue;
            grids.Add((chunk.Latitude, chunk.Longitude, chunk.Elevation));
            for (var index = 0; index < chunk.Hours.Length; index++)
            {
                if (index % 256 == 0) cancellationToken.ThrowIfCancellationRequested();
                var utc = chunk.StartUtc + index * 3600L;
                if (utc < start || utc >= end) continue;
                var local = clock.LocalTime(utc);
                var hour = chunk.Hours[index];
                if (window.AnalysisDate(local) is DateOnly day && day.Year >= range.First && day.Year <= range.Last)
                {
                    if (!daily.TryGetValue(day, out var accumulator))
                        daily.Add(day, accumulator = new());
                    accumulator.Add(hour.Temperature);
                }

                if (monthly.TryGetValue((local.Year, local.Month), out var localMonth))
                {
                    localMonth.ExpectedCodes++;
                    if (hour.Code >= 0) localMonth.Codes[(int)Classify(hour.Code)]++;
                }

                var intervalStart = utc - 3600;
                var localStart = previousTime == intervalStart ? previousLocal : clock.LocalTime(intervalStart);
                var firstKey = (localStart.Year, localStart.Month);
                var lastKey = (local.Year, local.Month);
                if (firstKey == lastKey)
                {
                    if (monthly.TryGetValue(firstKey, out var month)) month.AddPrecipitation(hour, 1);
                }
                else
                {
                    // When a fractional-offset zone crosses local midnight inside an archive interval,
                    // allocate that interval by overlap, assuming an even rate within the hour.
                    var boundary = FindMonthBoundary(clock, intervalStart, utc, firstKey);
                    var fraction = (boundary - intervalStart) / 3600d;
                    if (fraction > 0 && monthly.TryGetValue(firstKey, out var first))
                        first.AddPrecipitation(hour, fraction);
                    if (fraction < 1 && monthly.TryGetValue(lastKey, out var last))
                        last.AddPrecipitation(hour, 1 - fraction);
                }
                previousTime = utc;
                previousLocal = local;
            }
        }

        var daysByMonth = daily.Where(item => item.Value.Valid)
            .Select(item => item.Value.Complete(item.Key)).ToLookup(day => day.Date.Month);
        var windowsByMonth = daily.Keys.ToLookup(date => date.Month);
        var months = Enumerable.Range(1, 12).Select(month =>
        {
            var years = Enumerable.Range(range.First, range.Count).ToArray();
            var windowsByYear = windowsByMonth[month].GroupBy(day => day.Year).ToDictionary(group => group.Key, group => group.Count());
            return new ClimateMonth(month, windowsByYear, daysByMonth[month].OrderBy(day => day.Date).ToArray(),
                years.Select(year => monthly[(year, month)].Precipitation(year)).ToArray(),
                years.Select(year => monthly[(year, month)].Weather(year)).ToArray());
        }).ToArray();
        var grid = $"{grids.Count} reported archive grid locations";
        if (grids.Count == 1)
        {
            var (latitude, longitude, elevation) = grids.Single();
            grid = FormattableString.Invariant($"{latitude:F3}°, {longitude:F3}° · {elevation:F0} m");
        }
        return new ClimateCity(history.City, months, grid);
    }

    private static long FindMonthBoundary(CityClock clock, long start, long end, (int Year, int Month) first)
    {
        while (end - start > 1)
        {
            var middle = start + (end - start) / 2;
            var local = clock.LocalTime(middle);
            if ((local.Year, local.Month) == first) start = middle;
            else end = middle;
        }
        return end;
    }

    public static WeatherType Classify(short code) => code switch
    {
        0 or 1 => WeatherType.Clear,
        2 => WeatherType.PartlyCloudy,
        3 => WeatherType.Overcast,
        45 or 48 => WeatherType.Fog,
        51 or 53 or 55 or 61 or 63 or 65 or 80 or 81 or 82 => WeatherType.Rain,
        56 or 57 or 66 or 67 => WeatherType.FreezingPrecipitation,
        71 or 73 or 75 or 77 or 85 or 86 => WeatherType.Snow,
        95 or 96 or 97 or 99 => WeatherType.Thunderstorm,
        _ => WeatherType.Other
    };

    private sealed class DayAccumulator
    {
        private double minimum = double.PositiveInfinity;
        private double maximum = double.NegativeInfinity;
        private double sum;
        private int count;
        public bool Valid { get; private set; } = true;

        public void Add(float temperature)
        {
            if (!float.IsFinite(temperature))
            {
                Valid = false;
                return;
            }
            minimum = Math.Min(minimum, temperature);
            maximum = Math.Max(maximum, temperature);
            sum += temperature;
            count++;
        }

        public TemperatureDay Complete(DateOnly date) => new(date, minimum, sum / count, maximum);
    }

    private sealed class MonthAccumulator
    {
        private double rain;
        private double snow;
        private double total;
        public int ExpectedCodes { get; set; }
        public int[] Codes { get; } = new int[Enum.GetValues<WeatherType>().Length];

        public void AddPrecipitation(Hour hour, double fraction)
        {
            rain += hour.Rain * fraction;
            snow += hour.Snow * fraction;
            total += hour.Precipitation * fraction;
        }

        public PrecipitationMonth Precipitation(int year) => new(year, rain, snow, total);
        public WeatherMonth Weather(int year) => new(year, Codes, ExpectedCodes);
    }
}

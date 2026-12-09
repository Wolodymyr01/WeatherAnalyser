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
    PrecipitationMonth[] Precipitation, WeatherMonth[] Weather, MonthlyCoverage[]? Coverage = null)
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
        if (value >= TemperatureThreshold.Boundary(threshold, ThresholdDirection.AtOrAbove) &&
            value <= TemperatureThreshold.Boundary(threshold, ThresholdDirection.AtOrBelow)) return 0;
        return value.CompareTo(threshold);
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

public sealed record ClimateCity(City City, ClimateMonth[] Months, string Grid, DatasetIdentity? Dataset = null,
    string? SourceFingerprint = null);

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
        var previousLocal = clock.LocalTime(start - 3600);
        var chunks = history.Chunks.Values.Where(chunk => chunk.EndUtc > start && chunk.StartUtc < end)
            .OrderBy(chunk => chunk.StartUtc).ToArray();
        var datasets = chunks.Select(chunk => chunk.Dataset).Distinct().ToArray();
        if (datasets.Length > 1) throw new InvalidDataException("The selected history contains different archive identities.");
        var chunkIndex = 0;
        for (var utc = start; utc < end; utc += 3600)
        {
            if ((utc - start) % (256 * 3600) == 0) cancellationToken.ThrowIfCancellationRequested();
            while (chunkIndex < chunks.Length && chunks[chunkIndex].EndUtc <= utc) chunkIndex++;
            Hour? hour = null;
            if (chunkIndex < chunks.Length && chunks[chunkIndex].StartUtc <= utc)
            {
                var chunk = chunks[chunkIndex];
                hour = chunk.Hours[(int)((utc - chunk.StartUtc) / 3600)];
            }
            var local = clock.LocalTime(utc);
            if (window.AnalysisDate(local) is DateOnly day && day.Year >= range.First && day.Year <= range.Last)
            {
                if (!daily.TryGetValue(day, out var accumulator))
                    daily.Add(day, accumulator = new());
                accumulator.Add(hour?.Temperature);
                monthly[(day.Year, day.Month)].Temperature.Add(hour.HasValue, hour is { } sample && float.IsFinite(sample.Temperature));
            }

            var firstKey = (previousLocal.Year, previousLocal.Month);
            var lastKey = (local.Year, local.Month);
            if (monthly.TryGetValue(lastKey, out var localMonth)) localMonth.AddWeather(hour);
            if (firstKey == lastKey)
            {
                localMonth?.AddPrecipitation(hour, 1);
            }
            else
            {
                // Prorate intervals that straddle a local month boundary, assuming an even rate.
                var intervalStart = utc - 3600;
                var boundary = FindMonthBoundary(clock, intervalStart, utc, firstKey);
                var fraction = (boundary - intervalStart) / 3600d;
                if (fraction > 0 && monthly.TryGetValue(firstKey, out var first))
                    first.AddPrecipitation(hour, fraction);
                if (fraction < 1) localMonth?.AddPrecipitation(hour, 1 - fraction);
            }
            previousLocal = local;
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
                years.Select(year => monthly[(year, month)].Weather(year)).ToArray(),
                years.Select(year => new MonthlyCoverage(year, monthly[(year, month)].Coverage())).ToArray());
        }).ToArray();
        var dataset = datasets.SingleOrDefault();
        var grid = dataset is null ? "Archive grid unavailable" :
            FormattableString.Invariant($"{dataset.Latitude:F3}°, {dataset.Longitude:F3}° · {dataset.Elevation:F0} m");
        var fingerprint = SourceFingerprint.ForHistory(history, range, includeBoundaryYears: true);
        return new ClimateCity(history.City, months, grid, dataset, fingerprint);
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

        public void Add(float? observation)
        {
            if (observation is not float temperature || !float.IsFinite(temperature))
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
        public Counter Temperature { get; } = new();
        private readonly Counter rainCount = new();
        private readonly Counter snowCount = new();
        private readonly Counter totalCount = new();
        private readonly Counter weatherCount = new();
        private readonly int[] codes = new int[Enum.GetValues<WeatherType>().Length];

        public void AddWeather(Hour? hour)
        {
            var code = hour?.Code ?? -1;
            weatherCount.Add(hour.HasValue, code >= 0);
            if (code >= 0) codes[(int)Classify(code)]++;
        }

        public void AddPrecipitation(Hour? hour, double fraction)
        {
            Accumulate(ref rain, rainCount, hour?.Rain, fraction);
            Accumulate(ref snow, snowCount, hour?.Snow, fraction);
            Accumulate(ref total, totalCount, hour?.Precipitation, fraction);
        }

        private static void Accumulate(ref double sum, Counter counter, float? value, double fraction)
        {
            var valid = value is float amount && float.IsFinite(amount) && amount >= 0;
            counter.Add(value.HasValue, valid);
            if (valid) sum += value!.Value * fraction;
        }

        public ObservationCoverage Coverage() => new(Temperature.Value, totalCount.Value, rainCount.Value,
            snowCount.Value, weatherCount.Value);
        public PrecipitationMonth Precipitation(int year) => new(year, rainCount.Complete(rain),
            snowCount.Complete(snow), totalCount.Complete(total));
        public WeatherMonth Weather(int year) => new(year, codes, weatherCount.Value.Expected);
    }

    private sealed class Counter
    {
        private int expected;
        private int present;
        private int valid;
        public ObservationCount Value => new(expected, present, valid);

        public void Add(bool timestampPresent, bool observationValid)
        {
            expected++;
            if (timestampPresent) present++;
            if (observationValid) valid++;
        }

        public double Complete(double sum) => expected > 0 && expected == valid ? sum : double.NaN;
    }
}

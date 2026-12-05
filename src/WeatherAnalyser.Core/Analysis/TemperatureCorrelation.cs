namespace WeatherAnalyser.Core;

public enum CorrelationScope { FullYear, Season, Month }

public enum CorrelationMethod { Pearson, Spearman }

public readonly record struct LagCorrelation(int LagDays, double Correlation, double Low95, double High95, int Pairs);

public sealed record CityPairCorrelation(int ReferenceCityId, int TargetCityId, LagCorrelation[] Lags,
    LagCorrelation SameDay, LagCorrelation Peak);

public readonly record struct AnomalyPoint(DateOnly ReferenceDate, double ReferenceAnomaly, double TargetAnomaly,
    double ReferenceValue, double TargetValue);

public static class TemperatureCorrelation
{
    public const int DefaultMaxLag = 7;
    public const int MinimumPairs = 30;
    private const int BootstrapSamples = 200;

    public static CityPairCorrelation CalculatePair(ClimateCity reference, ClimateCity target,
        TemperatureMeasure measure, CorrelationScope scope = CorrelationScope.FullYear,
        int month = 7, CorrelationMethod method = CorrelationMethod.Pearson, int maxLag = DefaultMaxLag)
    {
        if (maxLag < 0 || maxLag > 30) throw new ArgumentOutOfRangeException(nameof(maxLag));
        var refSeries = BuildAnomalies(reference, measure);
        var targetSeries = BuildAnomalies(target, measure);
        var allowedMonths = AllowedMonths(scope, month);

        var lags = new LagCorrelation[maxLag * 2 + 1];
        for (var lag = -maxLag; lag <= maxLag; lag++)
        {
            var aligned = Align(refSeries, targetSeries, allowedMonths, lag);
            lags[lag + maxLag] = EvaluateLag(lag, aligned, method);
        }

        var sameDay = lags[maxLag];
        var peak = lags.Where(item => double.IsFinite(item.Correlation))
            .OrderByDescending(item => Math.Abs(item.Correlation))
            .ThenBy(item => Math.Abs(item.LagDays))
            .DefaultIfEmpty(sameDay)
            .First();

        return new(reference.City.Id, target.City.Id, lags, sameDay, peak);
    }

    public static AnomalyPoint[] Scatter(ClimateCity reference, ClimateCity target, TemperatureMeasure measure,
        CorrelationScope scope, int month, int lag)
    {
        var refSeries = BuildAnomalies(reference, measure);
        var targetSeries = BuildAnomalies(target, measure);
        var allowedMonths = AllowedMonths(scope, month);
        return Align(refSeries, targetSeries, allowedMonths, lag);
    }

    public static string SeasonLabel(int month) => month switch
    {
        12 or 1 or 2 => "Winter (Dec–Feb)",
        3 or 4 or 5 => "Spring (Mar–May)",
        6 or 7 or 8 => "Summer (Jun–Aug)",
        _ => "Autumn (Sep–Nov)"
    };

    private static HashSet<int>? AllowedMonths(CorrelationScope scope, int month) => scope switch
    {
        CorrelationScope.FullYear => null,
        CorrelationScope.Month => [Math.Clamp(month, 1, 12)],
        CorrelationScope.Season => Math.Clamp(month, 1, 12) switch
        {
            12 or 1 or 2 => [12, 1, 2],
            3 or 4 or 5 => [3, 4, 5],
            6 or 7 or 8 => [6, 7, 8],
            _ => [9, 10, 11]
        },
        _ => null
    };

    private static Dictionary<DateOnly, (double Anomaly, double Raw)> BuildAnomalies(ClimateCity city, TemperatureMeasure measure)
    {
        var result = new Dictionary<DateOnly, (double Anomaly, double Raw)>();
        foreach (var month in city.Months)
        {
            var segmentMeans = new double[3];
            var segmentCounts = new int[3];
            foreach (var day in month.Days)
            {
                var value = day.Get(measure);
                if (!double.IsFinite(value)) continue;
                var segment = TemperatureProbability.SegmentForDay(day.Date.Day);
                segmentMeans[segment] += value;
                segmentCounts[segment]++;
            }
            for (var s = 0; s < 3; s++)
                segmentMeans[s] = segmentCounts[s] > 0 ? segmentMeans[s] / segmentCounts[s] : double.NaN;

            foreach (var day in month.Days)
            {
                var value = day.Get(measure);
                var segment = TemperatureProbability.SegmentForDay(day.Date.Day);
                if (!double.IsFinite(value) || !double.IsFinite(segmentMeans[segment])) continue;
                result[day.Date] = (value - segmentMeans[segment], value);
            }
        }
        return result;
    }

    private static AnomalyPoint[] Align(Dictionary<DateOnly, (double Anomaly, double Raw)> reference,
        Dictionary<DateOnly, (double Anomaly, double Raw)> target, HashSet<int>? allowedMonths, int lag)
    {
        var pairs = new List<AnomalyPoint>();
        foreach (var (date, refValue) in reference)
        {
            if (allowedMonths is not null && !allowedMonths.Contains(date.Month)) continue;
            var shifted = date.AddDays(lag);
            if (target.TryGetValue(shifted, out var targetValue))
                pairs.Add(new(date, refValue.Anomaly, targetValue.Anomaly, refValue.Raw, targetValue.Raw));
        }
        pairs.Sort((a, b) => a.ReferenceDate.CompareTo(b.ReferenceDate));
        return pairs.ToArray();
    }

    private static LagCorrelation EvaluateLag(int lag, AnomalyPoint[] pairs, CorrelationMethod method)
    {
        if (pairs.Length < MinimumPairs)
            return new(lag, double.NaN, double.NaN, double.NaN, pairs.Length);

        var xs = new double[pairs.Length];
        var ys = new double[pairs.Length];
        for (var i = 0; i < pairs.Length; i++)
        {
            xs[i] = pairs[i].ReferenceAnomaly;
            ys[i] = pairs[i].TargetAnomaly;
        }
        var r = Correlate(xs, ys, method);
        if (!double.IsFinite(r))
            return new(lag, double.NaN, double.NaN, double.NaN, pairs.Length);

        // Year-block bootstrap to account for day-to-day autocorrelation within each year.
        var byYear = pairs.GroupBy(pair => pair.ReferenceDate.Year).Select(group => group.ToArray()).ToArray();
        if (byYear.Length < 3)
            return new(lag, r, double.NaN, double.NaN, pairs.Length);

        var random = new Random(42 + lag * 31);
        var estimates = new List<double>(BootstrapSamples);
        var sampleX = new List<double>(pairs.Length);
        var sampleY = new List<double>(pairs.Length);
        for (var iteration = 0; iteration < BootstrapSamples; iteration++)
        {
            sampleX.Clear();
            sampleY.Clear();
            for (var y = 0; y < byYear.Length; y++)
            {
                var block = byYear[random.Next(byYear.Length)];
                foreach (var point in block)
                {
                    sampleX.Add(point.ReferenceAnomaly);
                    sampleY.Add(point.TargetAnomaly);
                }
            }
            var sampleR = Correlate(sampleX.ToArray(), sampleY.ToArray(), method);
            if (double.IsFinite(sampleR)) estimates.Add(sampleR);
        }
        if (estimates.Count < 20)
            return new(lag, r, double.NaN, double.NaN, pairs.Length);

        estimates.Sort();
        var sorted = estimates.ToArray();
        var low = Math.Clamp(Summary.Quantile(sorted, .025), -1, 1);
        var high = Math.Clamp(Summary.Quantile(sorted, .975), -1, 1);
        return new(lag, Math.Clamp(r, -1, 1), low, high, pairs.Length);
    }

    private static double Correlate(double[] x, double[] y, CorrelationMethod method)
    {
        if (method == CorrelationMethod.Spearman)
        {
            x = Ranks(x);
            y = Ranks(y);
        }
        return Pearson(x, y);
    }

    private static double Pearson(double[] x, double[] y)
    {
        if (x.Length < 2 || x.Length != y.Length) return double.NaN;
        double sumX = 0, sumY = 0;
        for (var i = 0; i < x.Length; i++) { sumX += x[i]; sumY += y[i]; }
        var meanX = sumX / x.Length;
        var meanY = sumY / y.Length;
        double cov = 0, varX = 0, varY = 0;
        for (var i = 0; i < x.Length; i++)
        {
            var dx = x[i] - meanX;
            var dy = y[i] - meanY;
            cov += dx * dy;
            varX += dx * dx;
            varY += dy * dy;
        }
        var denom = Math.Sqrt(varX * varY);
        return denom > 0 ? Math.Clamp(cov / denom, -1, 1) : double.NaN;
    }

    private static double[] Ranks(double[] values)
    {
        var order = Enumerable.Range(0, values.Length).OrderBy(index => values[index]).ToArray();
        var ranks = new double[values.Length];
        var i = 0;
        while (i < order.Length)
        {
            var j = i + 1;
            while (j < order.Length && values[order[j]] == values[order[i]]) j++;
            var averageRank = (i + j - 1) / 2d + 1;
            for (var k = i; k < j; k++) ranks[order[k]] = averageRank;
            i = j;
        }
        return ranks;
    }
}

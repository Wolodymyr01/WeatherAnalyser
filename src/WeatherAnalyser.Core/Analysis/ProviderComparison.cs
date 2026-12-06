namespace WeatherAnalyser.Core;

public sealed record VariableBiasStats(
    int MatchedCount,
    double MeanBias,
    double MeanAbsoluteError,
    double Rmse,
    double? Correlation,
    double P10Diff,
    double MedianDiff,
    double P90Diff);

public sealed record ProviderBiasReport(
    City City,
    DatasetIdentity ReferenceDataset,
    DatasetIdentity CandidateDataset,
    double GridDistanceKm,
    double ElevationDeltaMeters,
    VariableBiasStats HourlyTemperature,
    VariableBiasStats DailyMeanTemperature,
    VariableBiasStats DailyPrecipitation);

/// <summary>
/// Computes paired matched-observation bias diagnostics between two historical archive providers
/// (e.g. ERA5 0.25 deg vs. ERA5-Land 0.1 deg) for the same city without mixing unmatched periods.
/// </summary>
public static class ProviderComparison
{
    public static ProviderBiasReport Compare(CityHistory reference, CityHistory candidate, YearRange range)
    {
        if (reference.City.Id != candidate.City.Id)
            throw new ArgumentException("Provider comparison requires the same city.");

        DatasetIdentity? refDataset = null;
        DatasetIdentity? candDataset = null;
        var hourlyRef = new List<double>();
        var hourlyCand = new List<double>();

        for (var year = range.First; year <= range.Last; year++)
        {
            if (!reference.Chunks.TryGetValue(year, out var rChunk) ||
                !candidate.Chunks.TryGetValue(year, out var cChunk))
                continue;
            refDataset ??= rChunk.Dataset;
            candDataset ??= cChunk.Dataset;

            var overlapStart = Math.Max(rChunk.StartUtc, cChunk.StartUtc);
            var overlapEnd = Math.Min(rChunk.EndUtc, cChunk.EndUtc);
            if (overlapEnd <= overlapStart) continue;

            var count = (int)((overlapEnd - overlapStart) / 3600);
            var rOffset = (int)((overlapStart - rChunk.StartUtc) / 3600);
            var cOffset = (int)((overlapStart - cChunk.StartUtc) / 3600);
            for (var i = 0; i < count; i++)
            {
                var rt = rChunk.Hours[rOffset + i].Temperature;
                var ct = cChunk.Hours[cOffset + i].Temperature;
                if (float.IsFinite(rt) && float.IsFinite(ct))
                {
                    hourlyRef.Add(rt);
                    hourlyCand.Add(ct);
                }
            }
        }

        if (refDataset is null || candDataset is null)
            throw new InvalidDataException("No overlapping cached years were found between the two providers.");

        var allDay = new LocalWindow(default, default, AllDay: true);
        var refClimate = ClimateAnalysis.Calculate(reference, range, allDay);
        var candClimate = ClimateAnalysis.Calculate(candidate, range, allDay);

        var refDailyTemp = refClimate.Months.SelectMany(m => m.Days).ToDictionary(d => d.Date, d => d.Mean);
        var dailyTempRef = new List<double>();
        var dailyTempCand = new List<double>();
        foreach (var day in candClimate.Months.SelectMany(m => m.Days))
        {
            if (refDailyTemp.TryGetValue(day.Date, out var rVal) && double.IsFinite(rVal) && double.IsFinite(day.Mean))
            {
                dailyTempRef.Add(rVal);
                dailyTempCand.Add(day.Mean);
            }
        }

        var firstDate = new DateOnly(range.First, 1, 1);
        var lastDate = new DateOnly(range.Last, 12, 31);
        var refDailyWeather = DailyWeatherSeries.Read(reference, firstDate, lastDate);
        var candDailyWeather = DailyWeatherSeries.Read(candidate, firstDate, lastDate);
        var refPrecip = refDailyWeather.Days
            .Where(d => d.Precipitation is double p && double.IsFinite(p))
            .ToDictionary(d => d.Date, d => d.Precipitation!.Value);
        var dailyPrecipRef = new List<double>();
        var dailyPrecipCand = new List<double>();
        foreach (var day in candDailyWeather.Days)
        {
            if (day.Precipitation is double cp && double.IsFinite(cp) && refPrecip.TryGetValue(day.Date, out var rPrecip))
            {
                dailyPrecipRef.Add(rPrecip);
                dailyPrecipCand.Add(cp);
            }
        }

        var distanceKm = HaversineKm(refDataset.Latitude, refDataset.Longitude, candDataset.Latitude, candDataset.Longitude);
        var elevDelta = candDataset.Elevation - refDataset.Elevation;

        return new ProviderBiasReport(
            reference.City,
            refDataset,
            candDataset,
            distanceKm,
            elevDelta,
            ComputeStats(hourlyRef, hourlyCand),
            ComputeStats(dailyTempRef, dailyTempCand),
            ComputeStats(dailyPrecipRef, dailyPrecipCand));
    }

    public static VariableBiasStats ComputeStats(IReadOnlyList<double> reference, IReadOnlyList<double> candidate)
    {
        var n = Math.Min(reference.Count, candidate.Count);
        if (n == 0)
            return new(0, double.NaN, double.NaN, double.NaN, null, double.NaN, double.NaN, double.NaN);

        var diffs = new double[n];
        double sumDiff = 0, sumAbs = 0, sumSq = 0;
        double sumR = 0, sumC = 0;
        for (var i = 0; i < n; i++)
        {
            var r = reference[i];
            var c = candidate[i];
            var d = c - r;
            diffs[i] = d;
            sumDiff += d;
            sumAbs += Math.Abs(d);
            sumSq += d * d;
            sumR += r;
            sumC += c;
        }

        Array.Sort(diffs);
        var meanR = sumR / n;
        var meanC = sumC / n;
        double cov = 0, varR = 0, varC = 0;
        for (var i = 0; i < n; i++)
        {
            var dr = reference[i] - meanR;
            var dc = candidate[i] - meanC;
            cov += dr * dc;
            varR += dr * dr;
            varC += dc * dc;
        }
        double? corr = n >= 2 && varR > 0 && varC > 0 ? cov / Math.Sqrt(varR * varC) : null;

        return new VariableBiasStats(
            n,
            sumDiff / n,
            sumAbs / n,
            Math.Sqrt(sumSq / n),
            corr,
            Summary.Quantile(diffs, 0.10),
            Summary.Quantile(diffs, 0.50),
            Summary.Quantile(diffs, 0.90));
    }

    public static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double EarthRadiusKm = 6371.0088;
        var dLat = (lat2 - lat1) * Math.PI / 180.0;
        var dLon = (lon2 - lon1) * Math.PI / 180.0;
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(lat1 * Math.PI / 180.0) * Math.Cos(lat2 * Math.PI / 180.0) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * EarthRadiusKm * Math.Asin(Math.Min(1.0, Math.Sqrt(a)));
    }
}

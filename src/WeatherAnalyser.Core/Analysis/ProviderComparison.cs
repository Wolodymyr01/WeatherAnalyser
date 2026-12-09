namespace WeatherAnalyser.Core;

public sealed record PairedBiasInterval(double Low, double High, int Years, int BlockYears, int Draws, int Seed);

public sealed record VariableBiasStats(
    int MatchedCount,
    double MeanBias,
    double MeanAbsoluteError,
    double Rmse,
    double? Correlation,
    double P10Diff,
    double MedianDiff,
    double P90Diff,
    PairedBiasInterval? BiasInterval = null);

public sealed record ProviderBiasReport(
    City City,
    DatasetIdentity ReferenceDataset,
    DatasetIdentity CandidateDataset,
    double GridDistanceKm,
    double ElevationDeltaMeters,
    VariableBiasStats HourlyTemperature,
    VariableBiasStats DailyMeanTemperature,
    VariableBiasStats DailyPrecipitation,
    YearRange Range = default,
    int ExpectedHourlyPairs = 0,
    int ExpectedDailyPairs = 0,
    bool CoverageAdequate = true,
    string InterpretationNote = "Reanalysis model disagreement (not station observation truth).",
    string? ReferenceFingerprint = null,
    string? CandidateFingerprint = null);

/// <summary>
/// Computes paired matched-observation bias diagnostics between two historical archive providers
/// (e.g. ERA5 0.25 deg vs. ERA5-Land 0.1 deg) for the same city without mixing unmatched periods.
/// </summary>
public static class ProviderComparison
{
    public static ProviderBiasReport CompareCached(string cacheRoot, City city, YearRange range, CancellationToken token = default)
    {
        CityHistory Read(ArchiveProviderId provider)
        {
            var cache = new WeatherCache(cacheRoot, provider: provider);
            var chunks = new Dictionary<int, ArchiveChunk>();
            for (var year = range.First - 1; year <= range.Last + 1; year++)
            {
                token.ThrowIfCancellationRequested();
                if (cache.Read(city, year) is { } chunk) chunks.Add(year, chunk);
            }
            return new(city, chunks);
        }

        return Compare(Read(ArchiveProviderId.OpenMeteoEra5), Read(ArchiveProviderId.OpenMeteoEra5Land), range, token);
    }

    public static ProviderBiasReport Compare(CityHistory reference, CityHistory candidate, YearRange range,
        CancellationToken token = default)
    {
        if (reference.City.Id != candidate.City.Id)
            throw new ArgumentException("Provider comparison requires the same city.");

        DatasetIdentity? refDataset = null;
        DatasetIdentity? candDataset = null;
        var hourlyRef = new List<double>();
        var hourlyCand = new List<double>();
        var hourlyYears = new SortedDictionary<int, (int Count, double Sum)>();
        var dailyYears = new SortedDictionary<int, (int Count, double Sum)>();
        var precipitationYears = new SortedDictionary<int, (int Count, double Sum)>();

        for (var year = range.First; year <= range.Last; year++)
        {
            token.ThrowIfCancellationRequested();
            if (!reference.Chunks.TryGetValue(year, out var rChunk) ||
                !candidate.Chunks.TryGetValue(year, out var cChunk))
                continue;
            refDataset ??= rChunk.Dataset;
            candDataset ??= cChunk.Dataset;
            if (rChunk.Dataset != refDataset || cChunk.Dataset != candDataset)
                throw new InvalidDataException("A provider changes grid or dataset within the overlapping period.");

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
                    Accumulate(hourlyYears, year, (double)ct - rt);
                }
            }
        }

        if (refDataset is null || candDataset is null)
            throw new InvalidDataException("No overlapping cached years were found between the two providers.");
        if (reference.Chunks.Any(pair => pair.Value.Dataset != refDataset) ||
            candidate.Chunks.Any(pair => pair.Value.Dataset != candDataset))
            throw new InvalidDataException("A provider changes grid or dataset within the requested period or its boundary data.");

        var allDay = new LocalWindow(default, default, AllDay: true);
        var refClimate = ClimateAnalysis.Calculate(reference, range, allDay, token);
        var candClimate = ClimateAnalysis.Calculate(candidate, range, allDay, token);

        var refDailyTemp = refClimate.Months.SelectMany(m => m.Days).ToDictionary(d => d.Date, d => d.Mean);
        var dailyTempRef = new List<double>();
        var dailyTempCand = new List<double>();
        foreach (var day in candClimate.Months.SelectMany(m => m.Days))
        {
            if (refDailyTemp.TryGetValue(day.Date, out var rVal) && double.IsFinite(rVal) && double.IsFinite(day.Mean))
            {
                dailyTempRef.Add(rVal);
                dailyTempCand.Add(day.Mean);
                Accumulate(dailyYears, day.Date.Year, day.Mean - rVal);
            }
        }

        var firstDate = new DateOnly(range.First, 1, 1);
        var lastDate = new DateOnly(range.Last, 12, 31);
        var refDailyWeather = DailyWeatherSeries.Read(reference, firstDate, lastDate, token);
        var candDailyWeather = DailyWeatherSeries.Read(candidate, firstDate, lastDate, token);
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
                Accumulate(precipitationYears, day.Date.Year, cp - rPrecip);
            }
        }

        var distanceKm = HaversineKm(refDataset.Latitude, refDataset.Longitude, candDataset.Latitude, candDataset.Longitude);
        var elevDelta = candDataset.Elevation - refDataset.Elevation;
        var totalExpectedHours = (int)((CityHistory.UtcJanuary(range.Last + 1) - CityHistory.UtcJanuary(range.First)) / 3600);
        var totalExpectedDays = lastDate.DayNumber - firstDate.DayNumber + 1;
        var hourlyStats = ComputeStats(hourlyRef, hourlyCand) with { BiasInterval = BiasInterval(hourlyYears, token) };
        var dailyTempStats = ComputeStats(dailyTempRef, dailyTempCand) with { BiasInterval = BiasInterval(dailyYears, token) };
        var dailyPrecipStats = ComputeStats(dailyPrecipRef, dailyPrecipCand) with { BiasInterval = BiasInterval(precipitationYears, token) };
        var coverageAdequate = totalExpectedHours > 0 && totalExpectedDays > 0 &&
            (double)hourlyStats.MatchedCount / totalExpectedHours >= 0.80 &&
            (double)dailyTempStats.MatchedCount / totalExpectedDays >= 0.80 &&
            (double)dailyPrecipStats.MatchedCount / totalExpectedDays >= 0.80;
        var note = coverageAdequate
            ? $"Reanalysis model disagreement ({candDataset.Model} minus {refDataset.Model}; not station observation truth)."
            : $"Matched coverage is below 80% for at least one measure. Temperature: {hourlyStats.MatchedCount}/{totalExpectedHours} hours, {dailyTempStats.MatchedCount}/{totalExpectedDays} days. Precipitation: {dailyPrecipStats.MatchedCount}/{totalExpectedDays} days.";

        return new ProviderBiasReport(
            reference.City,
            refDataset,
            candDataset,
            distanceKm,
            elevDelta,
            hourlyStats,
            dailyTempStats,
            dailyPrecipStats,
            range,
            totalExpectedHours,
            totalExpectedDays,
            coverageAdequate,
            note,
            SourceFingerprint.ForHistory(reference, range, includeBoundaryYears: true),
            SourceFingerprint.ForHistory(candidate, range, includeBoundaryYears: true));
    }

    private static void Accumulate(SortedDictionary<int, (int Count, double Sum)> years, int year, double difference)
    {
        var prior = years.GetValueOrDefault(year);
        years[year] = (prior.Count + 1, prior.Sum + difference);
    }

    private static PairedBiasInterval? BiasInterval(SortedDictionary<int, (int Count, double Sum)> byYear, CancellationToken token)
    {
        if (byYear.Count < 8) return null;
        const int seed = 90751;
        const int draws = 1000;
        var block = byYear.Keys.Last() - byYear.Keys.First() + 1 == byYear.Count ? 2 : 1;
        var years = byYear.Values.ToArray();
        var random = new Random(seed);
        var replicates = new double[draws];
        for (var draw = 0; draw < draws; draw++)
        {
            token.ThrowIfCancellationRequested();
            var count = 0;
            var sum = 0d;
            for (var i = 0; i < years.Length; i += block)
            {
                var start = random.Next(years.Length);
                for (var offset = 0; offset < block && i + offset < years.Length; offset++)
                {
                    var year = years[(start + offset) % years.Length];
                    count += year.Count;
                    sum += year.Sum;
                }
            }
            replicates[draw] = sum / count;
        }
        Array.Sort(replicates);
        return new(Summary.Quantile(replicates, .025), Summary.Quantile(replicates, .975), years.Length, block, draws, seed);
    }

    public static ExportTable BuildExportTable(ProviderBiasReport report)
    {
        ExportColumn[] cols =
        [
            new("City"), new("Reference Model"), new("Candidate Model"), new("Variable"), new("Unit"),
            new("Matched Pairs", IsNumeric: true), new("Mean Bias", IsNumeric: true), new("MAE", IsNumeric: true),
            new("RMSE", IsNumeric: true), new("Correlation", IsNumeric: true),
            new("P10 Diff", IsNumeric: true), new("Median Diff", IsNumeric: true), new("P90 Diff", IsNumeric: true),
            new("Grid Distance", "km", true), new("Elevation Delta", "m", true), new("Coverage Adequate"),
            new("Expected Pairs", IsNumeric: true), new("Bias CI Low 95%", IsNumeric: true),
            new("Bias CI High 95%", IsNumeric: true), new("Bootstrap Years", IsNumeric: true),
            new("Block Years", IsNumeric: true), new("Bootstrap Draws", IsNumeric: true), new("Bootstrap Seed", IsNumeric: true)
        ];
        object?[] Row(string variable, string unit, VariableBiasStats s, int expected) =>
        [
            report.City.Location, report.ReferenceDataset.Model, report.CandidateDataset.Model, variable, unit,
            s.MatchedCount, Clean(s.MeanBias), Clean(s.MeanAbsoluteError), Clean(s.Rmse), s.Correlation,
            Clean(s.P10Diff), Clean(s.MedianDiff), Clean(s.P90Diff),
            report.GridDistanceKm, report.ElevationDeltaMeters, report.CoverageAdequate ? "Yes" : "No", expected,
            s.BiasInterval?.Low, s.BiasInterval?.High, s.BiasInterval?.Years, s.BiasInterval?.BlockYears,
            s.BiasInterval?.Draws, s.BiasInterval?.Seed
        ];
        return new ExportTable("Provider Diagnostics", cols,
        [
            Row("Hourly Temperature", "°C", report.HourlyTemperature, report.ExpectedHourlyPairs),
            Row("Daily Mean Temperature", "°C", report.DailyMeanTemperature, report.ExpectedDailyPairs),
            Row("Daily Precipitation", "mm", report.DailyPrecipitation, report.ExpectedDailyPairs)
        ]);
        static double? Clean(double value) => double.IsFinite(value) ? value : null;
    }

    public static AnalysisManifest BuildManifest(ProviderBiasReport report) =>
        AnalysisManifest.ForResult("provider-diagnostics", report.Range, new(default, default, AllDay: true),
            [new(report.City, report.ReferenceDataset, report.ReferenceFingerprint)]) with
        {
            Research = new(ComparedDataset: report.CandidateDataset, ComparedFingerprint: report.CandidateFingerprint)
        };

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

using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WeatherAnalyser;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static readonly City Warsaw = new(756135, "Warsaw", "Mazovia", "Poland", "PL", 52.23, 21.01, "Europe/Warsaw");
    private static readonly City London = new(2643743, "London", "England", "United Kingdom", "GB", 51.51, -.13, "Europe/London");
    private static readonly City Lisbon = new(2267057, "Lisbon", null, "Portugal", "PT", 38.72, -9.14, "Europe/Lisbon");
    private static readonly City Oslo = new(3143244, "Oslo", null, "Norway", "NO", 59.91, 10.75, "Europe/Oslo");
    private static readonly City Kolkata = new(1275004, "Kolkata", null, "India", "IN", 22.56, 88.36, "Asia/Kolkata");

    [STAThread]
    private static void Main(string[] args)
    {
        if (args is ["--restart-cache", var cacheRoot])
        {
            CheckAfterRestart(cacheRoot);
            return;
        }
        if (args is ["--live"])
        {
            CheckLive().GetAwaiter().GetResult();
            return;
        }
        if (args is ["--export-parquet-fixture", var parquetOut])
        {
            ExportParquetInteropFixture(parquetOut);
            return;
        }
        if (args is ["--export-stat-reference", var statOut])
        {
            ExportStatisticalReferenceFixture(statOut);
            return;
        }
        if (args is ["--benchmark"])
        {
            RunRankingBenchmark();
            return;
        }
        LocalTimes();
        CoverageContracts();
        PeriodsAndStatistics();
        FlexiblePeriods();
        ThresholdCounts();
        ProbabilityCounts();
        AdvancedStatistics();
        StatisticalReferenceFixtureChecks();
        ScientificFoundationChecks();
        ClothingAdvisorDomainChecks();
        ClothingAdvisorCatalogChecks();
        ClothingAdvisorPhysicsChecks();
        ClothingAdvisorPhysiologyChecks();
        ClothingAdvisorComfortChecks();
        ClothingAdvisorWeatherChecks();
        ClothingAdvisorFastModelChecks();
        ClothingAdvisorAvailabilityChecks();
        ClothingAdvisorOptimizationChecks();
        CorrelationChecks();
        SearchRelevanceChecks();
        CityLocalizerChecks();
        LocalizationChecks();
        ArchiveContract().GetAwaiter().GetResult();
        OptionalArchiveContract().GetAwaiter().GetResult();
        OptionalCalculations();
        LocalisedText();
        ComfortCoreChecks();
        ExtremeAndTravelChecks();
        var root = Path.Combine(Path.GetTempPath(), "WeatherAnalyser-checks-" + Guid.NewGuid().ToString("N"));
        try
        {
            CacheAndResume(Path.Combine(root, "cache")).GetAwaiter().GetResult();
            VersionedCache(Path.Combine(root, "migration"));
            SavedFormats(Path.Combine(root, "save-formats"));
            ClothingAdvisorAvailabilityProfileChecks(Path.Combine(root, "clothing-availability"));
            ManifestConsistencyChecks(Path.Combine(root, "manifest-consistency"));
            OptionalCacheAndResume(Path.Combine(root, "optional")).GetAwaiter().GetResult();
            ComfortFiles(Path.Combine(root, "comfort-files"));
            GeographicCoreChecks(Path.Combine(root, "geo"));
            ResearchInteropChecks(Path.Combine(root, "interop"));
            ReleaseAutomationChecks(Path.Combine(root, "release-automation"));
            ClimateDiscoveryAndPassportChecks(Path.Combine(root, "discovery"));
            ViewModelAndSessionChecks().GetAwaiter().GetResult();
            RequestLifetime();
            LogFiles(Path.Combine(root, "diagnostics"));
            if (args is ["--ui", var screenshots]) Desktop(Path.Combine(root, "ui"), screenshots);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
        Console.WriteLine("All WeatherAnalyser checks passed.");
    }

    private static void LocalTimes()
    {
        using var clock = new CityClock(Warsaw.TimeZone);
        Equal(new DateTime(2025, 3, 30, 3, 0, 0), clock.LocalTime(Utc(2025, 3, 30, 1)), "Warsaw spring transition");
        Equal(clock.LocalTime(Utc(2025, 10, 26, 0)), clock.LocalTime(Utc(2025, 10, 26, 1)), "Warsaw autumn fold");
        using var historical = new CityClock(Lisbon.TimeZone);
        Equal(13, historical.LocalTime(Utc(1996, 1, 15, 12)).Hour, "Historical Lisbon offset before the 1996 rule change");
        Equal(12, historical.LocalTime(Utc(1997, 1, 15, 12)).Hour, "Historical Lisbon offset after the 1996 rule change");

        var year = new YearRange(2025, 2025);
        var evening = new LocalWindow(new(17, 0), new(19, 0));
        var warsaw = Fixture(Warsaw, year);
        var london = Fixture(London, year);
        var day = new DateOnly(2025, 7, 1);
        var warsawJuly = ClimateAnalysis.Calculate(warsaw, year, evening).Months[6];
        var londonJuly = ClimateAnalysis.Calculate(london, year, evening).Months[6];
        Equal(15d, warsawJuly.Days.Single(row => row.Date == day).Minimum, "17:00 in Warsaw");
        Equal(16d, londonJuly.Days.Single(row => row.Date == day).Minimum, "17:00 in London");
        Equal(-1d, warsawJuly.TemperatureDifference(londonJuly, TemperatureMeasure.Mean).Value, "Local-time comparison");

        var overnight = ClimateAnalysis.Calculate(warsaw, year, new(new(23, 0), new(2, 0)));
        Equal(22d, overnight.Months[6].Days.Single(row => row.Date == day).Mean, "Overnight stays on the start date");
        Equal(15d, overnight.Months[11].Days.Single(row => row.Date == new DateOnly(2025, 12, 31)).Mean,
            "Overnight uses the padded next UTC year");
        var spring = ClimateAnalysis.Calculate(warsaw, year, new(new(1, 0), new(4, 0)));
        Equal(.5, spring.Months[2].Days.Single(row => row.Date == new DateOnly(2025, 3, 30)).Mean, "Skipped spring hour");
        var autumn = ClimateAnalysis.Calculate(warsaw, year, new(new(2, 0), new(3, 0)));
        Equal(.5, autumn.Months[9].Days.Single(row => row.Date == new DateOnly(2025, 10, 26)).Mean, "Both repeated autumn hours");
        var missed = ClimateAnalysis.Calculate(warsaw, year, new(new(2, 0), new(3, 0)));
        Equal(30, missed.Months[2].TemperatureWindows, "Window fully skipped on one spring day");
        Equal("17:00–19:00 local", evening.ToString(), "Window display");

        var missingUtc = Utc(2025, 7, 1, 15);
        var missing = Fixture(Warsaw, year, timestamp => timestamp == missingUtc
            ? Sample(timestamp) with { Temperature = float.NaN, Rain = float.NaN, Code = -1 }
            : Sample(timestamp));
        var badJuly = ClimateAnalysis.Calculate(missing, year, evening).Months[6];
        Equal(30, badJuly.Days.Length, "Reject the whole daily temperature window with a missing reading");
        Equal(0, badJuly.PrecipitationStats(PrecipitationMeasure.Rain).Count, "Reject the incomplete rain month");
        Equal(1, badJuly.PrecipitationStats(PrecipitationMeasure.Snowfall).Count, "Snow coverage stays independent");
        Equal(31 * 24 - 1, badJuly.Weather.Single().Valid, "Weather percentage denominator excludes missing codes");

        var midnight = Utc(2025, 1, 31, 23);
        var amounts = Fixture(Warsaw, year, timestamp => Sample(timestamp) with { Rain = timestamp == midnight ? 10 : 0 });
        var precip = ClimateAnalysis.Calculate(amounts, year, evening);
        Equal(10d, precip.Months[0].Precipitation[0].Rain, "Midnight precipitation belongs to the preceding month");
        Equal(0d, precip.Months[1].Precipitation[0].Rain, "February excludes preceding midnight accumulation");
        var fractional = Fixture(Kolkata, year, timestamp => Sample(timestamp) with { Rain = timestamp == Utc(2025, 1, 31, 19) ? 10 : 0 });
        var fractionalPrecip = ClimateAnalysis.Calculate(fractional, year, evening);
        Equal(5d, fractionalPrecip.Months[0].Precipitation[0].Rain, "Fractional offset assigns half the interval to January");
        Equal(5d, fractionalPrecip.Months[1].Precipitation[0].Rain, "Fractional offset assigns half the interval to February");
    }

    private static void PeriodsAndStatistics()
    {
        Equal(new YearRange(1996, 2025), HistoryLoader.RequestedRange(30, new(2026, 1, 8, 0, 0, 0, TimeSpan.Zero)),
            "Include prior calendar year after the archive and buffer are available");
        Equal(new YearRange(2005, 2024), HistoryLoader.RequestedRange(20, new(2026, 1, 7, 0, 0, 0, TimeSpan.Zero)),
            "Exclude unfinished archive year");
        var shortHistory = Fixture(Warsaw, new(2006, 2025));
        var longHistory = Fixture(London, new(1996, 2025));
        Equal<YearRange?>(new YearRange(2006, 2025), HistoryLoader.CommonRange([shortHistory, longHistory], new(1996, 2025)),
            "30-year request falls back to 20 shared years");
        Equal(29, ClimateAnalysis.Calculate(Fixture(Warsaw, new(2024, 2024)), new(2024, 2024), new(default, default, true))
            .Months[1].Days.Length, "Leap day");
        var summary = Summary.From([1, 2, 3, 4, 5]);
        Equal(3d, summary.Mean, "Mean");
        Equal(Math.Sqrt(2.5), summary.StandardDeviation, "Sample standard deviation");
        Equal(1.4, summary.P10, "Interpolated percentiles");
        Equal(WeatherType.FreezingPrecipitation, ClimateAnalysis.Classify(67), "Freezing rain classification");
        True(NormalPlot.From([-2d, -1, 0, 1, 2]).Correlation > .98, "Symmetric normal Q–Q reference");
        True(double.IsNaN(NormalPlot.From([1d, 1, 1]).Correlation), "Constant samples are not classifiable");
    }

    private static async Task ArchiveContract()
    {
        var start = Utc(2025, 3, 30, 0);
        var body = JsonSerializer.Serialize(new
        {
            latitude = 52.25, longitude = 21, elevation = 113,
            hourly_units = new { temperature_2m = "°C", precipitation = "mm", rain = "mm", snowfall = "cm", weather_code = "wmo code" },
            hourly = new
            {
                time = Enumerable.Range(0, 24).Select(hour => start + hour * 3600),
                temperature_2m = Enumerable.Repeat(7, 24), precipitation = Enumerable.Repeat(2, 24),
                rain = Enumerable.Repeat<double?>(null, 24), snowfall = Enumerable.Repeat(1, 24), weather_code = Enumerable.Repeat(3, 24)
            }
        });
        using var http = new HttpClient(new ArchiveHandler(body, request =>
        {
            True(request.Contains("timezone=GMT") && request.Contains("timeformat=unixtime") && request.Contains("models=era5"),
                "Requests use explicit ERA5 and UTC");
            True(request.Contains("end_date=2025-03-30"), "Exclusive internal end becomes inclusive API day");
        }));
        var client = new OpenMeteoClient(http);
        var chunk = await client.DownloadAsync(Warsaw, start, start + 86400, default);
        Equal(24, chunk.Hours.Length, "Parse hourly response");
        True(float.IsNaN(chunk.Hours[0].Rain), "Preserve null rain values");
        Equal(new ArchiveQuota(597.5, 600, TimeSpan.FromSeconds(60), DateTimeOffset.FromUnixTimeSeconds(1796144331)),
            client.LastArchiveQuota, "Use the server's reported remaining quota when available");
        using var invalid = JsonDocument.Parse(body.Replace("wmo code", "wrong units", StringComparison.Ordinal));
        try
        {
            OpenMeteoClient.ParseArchive(invalid.RootElement, start, start + 86400);
            throw new Exception("Archive with wrong units was accepted.");
        }
        catch (InvalidDataException) { }
    }

    private static void ThresholdCounts()
    {
        var month = new ClimateMonth(7, new Dictionary<int, int> { [2023] = 4, [2025] = 1, [2026] = 2, [2027] = 1 },
            [new(new(2023, 7, 1), 18, 19, 20.1f), new(new(2023, 7, 2), 17, 18, 20),
             new(new(2023, 7, 3), 18, 19.5, 23), new(new(2025, 7, 1), 22, 23, 24),
             new(new(2026, 7, 1), 22, 23, 24), new(new(2026, 7, 2), 23, 24, 25),
             new(new(2027, 7, 1), 17, 18, 19)], [], []);
        var counts = month.ThresholdByYear(new(2023, 2025), TemperatureMeasure.Maximum, 20.1);
        Equal(new ThresholdYear(2023, 1, 1, 1, 4), counts[0], "Threshold bins keep equality and exclude the missing window");
        Equal(new ThresholdYear(2024, 0, 0, 0, 0), counts[1], "Year without observations is represented explicitly");
        Equal(new ThresholdYear(2025, 1, 0, 0, 1), counts[2], "Yearly above count");
        Equal(1, month.ThresholdByYear(new(2023, 2025), TemperatureMeasure.Mean, 20.1).Sum(year => year.Above),
            "Threshold statistic changes the count");
        var monthly = month.MonthlyAboveThreshold(new(2023, 2027), TemperatureMeasure.Maximum, 20.1);
        Equal(3, monthly.Count, "Monthly summary uses complete years and includes a valid zero");
        Equal(1d, monthly.Mean, "Mean of complete monthly counts");
        Equal(0d, monthly.Minimum, "Minimum of complete monthly counts");
        Equal(2d, monthly.Maximum, "Maximum of complete monthly counts");
    }

    private static void ProbabilityCounts()
    {
        var dates = Enumerable.Range(21, 8).Select(day => (Date: new DateOnly(2023, 2, day), Value: 9d + ((day - 21) % 2 == 0 ? -1 : 1)))
            .Concat(Enumerable.Range(21, 9).Select(day => (Date: new DateOnly(2024, 2, day), Value: 11d + ((day - 21) % 3 - 1))))
            .Concat(Enumerable.Range(21, 8).Select(day => (Date: new DateOnly(2025, 2, day), Value: 13d + ((day - 21) % 2 == 0 ? -1 : 1))))
            .Concat(Enumerable.Range(11, 5).Select(day => (Date: new DateOnly(2025, 2, day), Value: 10d + (day - 11))))
            .Concat(Enumerable.Range(1, 10).Select(day => (Date: new DateOnly(2023, 2, day), Value: 5d)))
            .Concat(Enumerable.Range(1, 10).Select(day => (Date: new DateOnly(2024, 2, day), Value: 5d)))
            .Concat(Enumerable.Range(1, 10).Select(day => (Date: new DateOnly(2025, 2, day), Value: 5d)));
        var days = dates.Select(value => new TemperatureDay(value.Date, value.Value, value.Value, value.Value)).ToArray();
        var city = new ClimateCity(Warsaw, Enumerable.Range(1, 12).Select(month =>
            new ClimateMonth(month, new Dictionary<int, int>(), month == 2 ? days : [], [], [])).ToArray(), "");
        var settings = new ProbabilitySettings([11, 17], TemperatureMeasure.Mean, ThresholdDirection.AtOrAbove, Warsaw.Id);
        var results = TemperatureProbability.Calculate(city, new(2023, 2025), settings);
        Equal(72, results.Length, "Two probability series with 36 periods each");
        var atMean = results.Single(item => item.Month == 2 && item.Segment == 2 && item.Threshold == 11);
        Equal(25, atMean.ValidDays, "Daily denominator includes all valid days");
        Equal(3, atMean.CompleteYears, "Both common and leap Februaries count as complete with their actual final day");
        True(Math.Abs(atMean.DayPercent - 50d) < .5, "Normal model gives ~50% near the period mean");
        True(atMean.AllPercent < atMean.DayPercent && atMean.DayPercent < atMean.AnyPercent,
            "All-days <= single-day <= any-day probabilities");
        True(atMean.Correlation > 0, "Positive within-period correlation detected across warmer/cooler years");

        var unobserved = results.Single(item => item.Month == 2 && item.Segment == 2 && item.Threshold == 17);
        True(unobserved.DayPercent > 0 && unobserved.DayPercent < 1,
            "Thresholds above all observed days still have a positive tail probability under the normal model");
        True(unobserved.AnyPercent > unobserved.DayPercent, "At-least-one-day probability exceeds single-day tail probability");

        var partial = results.Single(item => item.Month == 2 && item.Segment == 1 && item.Threshold == 11);
        True(double.IsFinite(partial.DayPercent) && double.IsNaN(partial.AnyPercent) && double.IsNaN(partial.AllPercent),
            "Periods with fewer than minimum complete years support a daily estimate only");

        var constant = results.Single(item => item.Month == 2 && item.Segment == 0 && item.Threshold == 11);
        Equal(0d, constant.DayPercent, "Zero-variance period below threshold gives 0%");
        Equal(0d, constant.AnyPercent, "Zero-variance period below threshold gives 0% any-day");
        Equal(0d, constant.AllPercent, "Zero-variance period below threshold gives 0% all-days");

        var empty = results[0];
        True(double.IsNaN(empty.DayPercent) && double.IsNaN(empty.AnyPercent) && double.IsNaN(empty.AllPercent),
            "Empty periods remain unavailable");

        var colder = TemperatureProbability.Calculate(city, new(2023, 2025), settings with { Direction = ThresholdDirection.AtOrBelow })
            .Single(item => item.Month == 2 && item.Segment == 2 && item.Threshold == 11);
        var combined = atMean.DayPercent + colder.DayPercent;
        True(combined > 100 && combined < 100.001, "Inclusive thresholds share only the probability mass in the rounding band");
    }

    private static void CorrelationChecks()
    {
        var rng = new Random(12345);
        var start = new DateOnly(2022, 1, 1);
        var totalDays = 365 * 3 + 1;
        var baseNoise = new double[totalDays + 4];
        for (var i = 0; i < baseNoise.Length; i++) baseNoise[i] = (rng.NextDouble() * 2 - 1) * 5;

        ClimateCity MakeCity(City city, int lagShift, double offset)
        {
            var byMonth = Enumerable.Range(1, 12).ToDictionary(m => m, _ => new List<TemperatureDay>());
            for (var i = 0; i < totalDays; i++)
            {
                var date = start.AddDays(i);
                var seasonal = 10 + offset + 12 * Math.Cos(2 * Math.PI * (date.DayOfYear - 200) / 365.25);
                var anomaly = baseNoise[i + 2 - lagShift];
                var temp = seasonal + anomaly;
                byMonth[date.Month].Add(new TemperatureDay(date, temp - 2, temp, temp + 2));
            }
            return new ClimateCity(city, Enumerable.Range(1, 12)
                .Select(m => new ClimateMonth(m, new Dictionary<int, int>(), byMonth[m].ToArray(), [], [])).ToArray(), "");
        }

        var cityA = MakeCity(London, 0, 0);
        var cityB = MakeCity(Warsaw, 2, -3);

        var pair = TemperatureCorrelation.CalculatePair(cityA, cityB, TemperatureMeasure.Mean, CorrelationScope.FullYear);
        Equal(15, pair.Lags.Length, "Lag range -7..+7 has 15 points");
        Equal(2, pair.Peak.LagDays, "Detected exact +2 day synoptic lag");
        True(pair.Peak.Correlation > .95, "Deseasonalized anomaly correlation peaks near 1 at true lag");
        True(Math.Abs(pair.SameDay.Correlation) < .25, "Same-day deseasonalized correlation stays low despite shared seasonality");
        True(double.IsFinite(pair.Peak.Low95) && pair.Peak.Low95 <= pair.Peak.Correlation && pair.Peak.Correlation <= pair.Peak.High95,
            "Year-block bootstrap 95% CI brackets peak correlation");

        var reversed = TemperatureCorrelation.CalculatePair(cityB, cityA, TemperatureMeasure.Mean, CorrelationScope.FullYear);
        Equal(-2, reversed.Peak.LagDays, "Reversing city pair negates the peak lag");
        True(Math.Abs(pair.Peak.Correlation - reversed.Peak.Correlation) < .01, "Peak correlation magnitude is symmetric");

        var spearman = TemperatureCorrelation.CalculatePair(cityA, cityB, TemperatureMeasure.Mean,
            CorrelationScope.FullYear, method: CorrelationMethod.Spearman);
        Equal(2, spearman.Peak.LagDays, "Spearman also recovers exact +2 day lag");
        True(spearman.Peak.Correlation > .90, "Spearman correlation is strong at true lag");

        var scatter = TemperatureCorrelation.Scatter(cityA, cityB, TemperatureMeasure.Mean, CorrelationScope.FullYear, 7, 2);
        True(scatter.Length > 1000, "Full-year scatter aligns over 1,000 days across 3 years");
    }

    private static void SearchRelevanceChecks()
    {
        var json = JsonSerializer.Serialize(new
        {
            results = new object[]
            {
                new { id = 1, name = "Madrid", admin1 = "Cundinamarca", country = "Colombia", country_code = "CO", latitude = 4.73, longitude = -74.26, timezone = "America/Bogota", population = 127000, feature_code = "PPL" },
                new { id = 2, name = "Madrid", admin1 = "Cordoba", country = "Argentina", country_code = "AR", latitude = -31.4, longitude = -64.1, timezone = "America/Argentina/Cordoba", population = 1200, feature_code = "PPL" },
                new { id = 3, name = "Madrid", admin1 = "Community of Madrid", country = "Spain", country_code = "ES", latitude = 40.42, longitude = -3.70, timezone = "Europe/Madrid", population = 3255944, feature_code = "PPLC" },
                new { id = 4, name = "Madridanos", admin1 = "Castille and Leon", country = "Spain", country_code = "ES", latitude = 41.48, longitude = -5.60, timezone = "Europe/Madrid", population = 500, feature_code = "PPL" }
            }
        });
        using var doc = JsonDocument.Parse(json);
        var ranked = OpenMeteoClient.ParseSearch(doc.RootElement, "Madrid");
        Equal(4, ranked.Length, "All valid search results are retained");
        Equal("ES", ranked[0].CountryCode, "National capital Madrid, Spain ranks first ahead of minor towns");
        Equal(3, ranked[0].Id, "Exact capital match is #1");
        Equal(1, ranked[1].Id, "Larger population town ranks ahead of smaller village");
        Equal(4, ranked[^1].Id, "Non-exact prefix match ranks below exact name matches");
    }

    private static void ExportParquetInteropFixture(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        ParquetColumn[] columns =
        [
            new("utc_unix_seconds", ParquetPhysicalType.Int64, false, [1735689600L, 1735693200L, 1735696800L, 1735700400L]),
            new("temperature_2m_c", ParquetPhysicalType.Double, true, [12.5d, null, -3.25d, 0.0d]),
            new("precipitation_mm", ParquetPhysicalType.Double, true, [0.0d, 1.5d, null, null]),
            new("weather_code", ParquetPhysicalType.Int32, true, [0, 61, null, 3]),
            new("city_label", ParquetPhysicalType.ByteArray, true, ["Warsaw", "Варшава", null, "Málaga"], IsUtf8: true)
        ];
        var meta = new Dictionary<string, string>
        {
            ["weatheranalyser.test"] = "pyarrow_interop",
            ["weatheranalyser.city"] = "Warsaw, Masovia, Poland"
        };
        ParquetExport.Write(path, columns, meta);
        Console.WriteLine($"Exported Parquet interop fixture -> {path}");
    }

    private static void ManifestConsistencyChecks(string root)
    {
        Directory.CreateDirectory(root);
        var year = new YearRange(2025, 2025);
        var window = new LocalWindow(new TimeOnly(17, 0), new TimeOnly(19, 0));
        var warsawHistory = MakeHistory(Warsaw, year, 10f);
        var londonHistory = MakeHistory(London, year, 12f);
        var climateA = ClimateAnalysis.Calculate(warsawHistory, year, window);
        var climateB = ClimateAnalysis.Calculate(londonHistory, year, window);
        var baseAnalysis = new SavedAnalysis(year, year, window, [climateA, climateB], 0, Warsaw.Id, 20,
            TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 1, 36);
        var validManifest = AnalysisManifest.From(baseAnalysis);
        True(validManifest.Matches(baseAnalysis), "Generated manifest matches its SavedAnalysis");

        // Helper to write a raw SavedFile with a tampered manifest (bypassing AnalysisStore.Save's regeneration)
        void WriteRaw(string filePath, SavedAnalysis tampered)
        {
            using var fs = File.Create(filePath);
            using var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest);
            JsonSerializer.Serialize(gz, new { Version = 3, Analysis = tampered });
        }

        void ExpectInvalid(string filePath, string message)
        {
            var threw = false;
            try { AnalysisStore.Read(filePath); }
            catch (InvalidDataException) { threw = true; }
            True(threw, message);
        }

        // 1. Swapped city order / identities in manifest
        var swappedCities = validManifest with { Cities = [validManifest.Cities[1], validManifest.Cities[0]] };
        True(!swappedCities.Matches(baseAnalysis), "Manifest with swapped city IDs fails cross-check");
        var swappedPath = Path.Combine(root, "swapped-cities.weatheranalysis");
        WriteRaw(swappedPath, baseAnalysis with { Manifest = swappedCities });
        ExpectInvalid(swappedPath, "AnalysisStore.Read rejects manifest with swapped cities");

        // 2. Mismatched period in manifest
        var wrongPeriod = validManifest with { RequestedRange = new YearRange(2020, 2025), AvailableRange = new YearRange(2020, 2025) };
        True(!wrongPeriod.Matches(baseAnalysis), "Manifest with mismatched period fails cross-check");
        var periodPath = Path.Combine(root, "wrong-period.weatheranalysis");
        WriteRaw(periodPath, baseAnalysis with { Manifest = wrongPeriod });
        ExpectInvalid(periodPath, "AnalysisStore.Read rejects manifest with mismatched period");

        // 3. Mismatched dataset identity in manifest
        var altDataset = DatasetIdentity.OpenMeteoEra5Land(52.23, 21.01, 100);
        var wrongDataset = validManifest with { Cities = [validManifest.Cities[0] with { Dataset = altDataset }, validManifest.Cities[1]] };
        True(!wrongDataset.Matches(baseAnalysis), "Manifest with mismatched dataset fails cross-check");
        var datasetPath = Path.Combine(root, "wrong-dataset.weatheranalysis");
        WriteRaw(datasetPath, baseAnalysis with { Manifest = wrongDataset });
        ExpectInvalid(datasetPath, "AnalysisStore.Read rejects manifest with mismatched dataset");
    }

    private static CityHistory MakeHistory(City city, YearRange range, float temp)
    {
        var chunks = new Dictionary<int, ArchiveChunk>();
        for (var y = range.First - 1; y <= range.Last + 1; y++)
        {
            var start = CityHistory.UtcJanuary(y);
            var end = CityHistory.UtcJanuary(y + 1);
            var hours = new Hour[(int)((end - start) / 3600)];
            Array.Fill(hours, new Hour(temp, 0f, 0f, 0f, 0));
            chunks[y] = new ArchiveChunk(start, hours, city.Latitude, city.Longitude, 100);
        }
        return new CityHistory(city, chunks);
    }

    private static void CityLocalizerChecks()
    {
        True(CityLocalizer.SupportedCityCount >= 180, $"Top-200 city table covers at least 180 major cities (got {CityLocalizer.SupportedCityCount})");
        var warsaw = new City(1, "Warsaw", "Masovia", "Poland", "PL", 52.23, 21.01, "Europe/Warsaw");
        var madrid = new City(2, "Madrid", "Madrid", "Spain", "ES", 40.42, -3.70, "Europe/Madrid");
        var minsk = new City(3, "Minsk", "Minsk", "Belarus", "BY", 53.90, 27.56, "Europe/Minsk");
        var munich = new City(4, "Munich", "Bavaria", "Germany", "DE", 48.14, 11.58, "Europe/Berlin");

        Equal("Варшава", CityLocalizer.LocalizeName(warsaw, "uk"), "Warsaw localized in Ukrainian");
        Equal("Warszawa", CityLocalizer.LocalizeName(warsaw, "pl"), "Warsaw localized in Polish");
        Equal("Varsovie", CityLocalizer.LocalizeName(warsaw, "fr"), "Warsaw localized in French");
        Equal("Мадрид", CityLocalizer.LocalizeName(madrid, "uk"), "Madrid localized in Ukrainian");
        Equal("Мадрыд", CityLocalizer.LocalizeName(madrid, "be"), "Madrid localized in Belarusian");
        Equal("Мінск", CityLocalizer.LocalizeName(minsk, "be"), "Minsk localized in Belarusian");
        Equal("Monachium", CityLocalizer.LocalizeName(munich, "pl"), "Munich localized in Polish");
        Equal("Німеччина", CityLocalizer.LocalizeCountry("DE", "Germany", "uk"), "Germany localized in Ukrainian");

        True(CityLocalizer.MatchesQuery(warsaw, "Варшава", null, ""), "Ukrainian query matches Warsaw locally");
        True(CityLocalizer.MatchesQuery(munich, "Monach", null, ""), "Polish prefix matches Munich locally");
        Equal("Warsaw", CityLocalizer.ResolveSearchQuery("Варшава").Query, "Ukrainian Warsaw resolves to canonical English for API");
        Equal("Minsk", CityLocalizer.ResolveSearchQuery("Мінск").Query, "Belarusian Minsk resolves to canonical English for API");
        Equal("Munich", CityLocalizer.ResolveSearchQuery("Monachium").Query, "Polish Munich resolves to canonical English for API");
        Equal("Madrid", CityLocalizer.ResolveSearchQuery("Мадрид").Query, "Ukrainian Madrid resolves to canonical English for API");
    }

    private static void LocalizationChecks()
    {
        Equal(7, Localizer.SupportedLanguages.Length, "Seven languages supported (EN, ES, FR, DE, PL, UK, BE)");
        Localizer.Instance.SetLanguage("en");
        var enGlossary = UiText.Get("HelpGlossEra5Body");
        var researchKeys = new[]
        {
            "ArchiveSource", "ProviderEra5Land", "SubClimateResearch", "ResearchAnalysis",
            "ResearchCalculateOffline", "ResearchModePassport", "ResearchModeAnalogues",
            "ResearchModeDiscovery", "SeasonWinterShort", "ColMeanTemp", "ResearchSeasonalChart"
        };
        var enResearch = researchKeys.ToDictionary(key => key, UiText.Get);
        foreach (var lang in Localizer.SupportedLanguages)
        {
            Localizer.Instance.SetLanguage(lang.Code);
            True(!string.IsNullOrWhiteSpace(UiText.Get("TabTemperature")), $"Temperature tab localized for {lang.Code}");
            True(!string.IsNullOrWhiteSpace(UiText.Get("TabHelp")), $"Help tab localized for {lang.Code}");
            True(!string.IsNullOrWhiteSpace(UiText.Get("HelpHeading")), $"Help heading localized for {lang.Code}");
            True(!string.IsNullOrWhiteSpace(UiText.Get("CorrScopeFullYearDesc")), $"Correlation scope localized for {lang.Code}");
            True(!string.IsNullOrWhiteSpace(UiText.Get("HelpGlossEra5Title")), $"Help glossary localized for {lang.Code}");
            foreach (var key in researchKeys)
            {
                var value = UiText.Get(key);
                True(!string.IsNullOrWhiteSpace(value), $"Research key {key} localized for {lang.Code}");
                if (lang.Code != "en" && !(lang.Code == "de" && key == "SeasonWinterShort"))
                    True(value != enResearch[key], $"Research key {key} translated for {lang.Code}");
            }
            if (lang.Code != "en")
            {
                True(UiText.Get("TabHelp") != "Help", $"Non-English language {lang.Code} loads its satellite assembly");
                True(UiText.Get("CorrScopeFullYearDesc") != "Full year (deseasonalized daily anomalies)", $"Correlation copy translated for {lang.Code}");
                True(UiText.Get("HelpGlossEra5Body") != enGlossary, $"Help glossary translated for {lang.Code}");
            }
        }
        Localizer.Instance.SetLanguage("en");
    }

    private static async Task CacheAndResume(string root)
    {
        var year = new YearRange(2025, 2025);
        var cache = new WeatherCache(root);
        var archive = new FakeArchive { FailAfter = 1 };
        var loader = new HistoryLoader(archive, cache);
        var cold = loader.Prepare([Warsaw], year, []);
        Equal(3, cold.HttpRequests, "Archive estimate counts the full year and both boundary requests");
        True(Math.Abs(cold.EstimatedCalls - (365 / 28d + 2)) < .000001, "Quota estimate uses the pricing calculator's five variables");
        Equal(0, archive.Calls.Count, "Preview performs no network requests");
        var interrupted = await loader.LoadAsync([Warsaw], year, 100, [], null, default);
        Equal<YearRange?>(null, interrupted.Available, "A partial year is withheld");
        Equal(1, interrupted.Errors.Count, "Archive error shown");
        Equal(48, cache.Read(Warsaw, 2026)!.Hours.Length, "Completed chunk remains on disk");
        archive.FailAfter = null;
        archive.Calls.Clear();
        var remaining = loader.Prepare([Warsaw], year, []);
        Equal(2, remaining.HttpRequests, "Omit already completed chunks from the estimate");
        var resumed = await loader.LoadAsync(remaining, 100, null, default);
        Equal<YearRange?>(year, resumed.Available, "Resume works with existing verified coverage");
        Equal(2, archive.Calls.Count, "Resume downloads only missing UTC ranges");
        archive.Calls.Clear();
        var offline = await loader.LoadAsync([Warsaw], year, 100, [], null, default);
        Equal<YearRange?>(year, offline.Available, "Cached year available after fresh loader request");
        Equal(0, archive.Calls.Count, "Warm cache requires no HTTP requests");
        Equal(0d, loader.Prepare([Warsaw], year, []).EstimatedCalls, "Warm cache costs zero quota calls");
        var mixed = loader.Prepare([Warsaw], new(2024, 2025), []);
        Equal<YearRange?>(year, mixed.CachedRange, "Shorter cached period available offline");
        Equal(2, mixed.HttpRequests, "Estimate accounts for extending a short boundary chunk");
        var cacheOnly = await loader.LoadAsync(mixed, 100, null, default, allowDownload: false);
        Equal<YearRange?>(year, cacheOnly.Available, "Cache-only selection uses the available period");
        Equal(0, archive.Calls.Count, "Cache-only selection skips all planned calls");

        var twoCities = await loader.LoadAsync([Warsaw, London], year, 1, [], null, default);
        Equal<YearRange?>(year, twoCities.Available, "Disk limit below selection limit preserves in-memory comparison");
        Equal(London.Id, cache.List().Single().City.Id, "One city retained under one-slot limit");
        True(new CityHistory(London, new[] { 2024, 2025, 2026 }.ToDictionary(key => key, key => cache.Read(London, key)!))
            .CoversYear(2025), "Small cache retains the complete history of its city");
        cache.SetLimit(1);
        Equal(1, new WeatherCache(root).ReadLimit(), "Persist cache settings");
        var damaged = Path.Combine(root, "era5-v2", London.Id.ToString(), "2025.hours.gz");
        File.WriteAllText(damaged, "damaged archive");
        Equal<ArchiveChunk?>(null, cache.Read(London, 2025), "Damaged chunks are ignored");
        archive.Calls.Clear();
        await loader.LoadAsync([London], year, 1, [], null, default);
        Equal(1, archive.Calls.Count, "Only the damaged chunk is replaced");
    }

    private static void Desktop(string root, string screenshots)
    {
        Directory.CreateDirectory(screenshots);
        var uiStopwatch = Stopwatch.StartNew();
        var bindingErrors = new List<string>();
        using var bindingListener = new BindingErrorTraceListener(bindingErrors);
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingListener);
        try
        {
            RunDesktopSmokeScenarios(root, screenshots);
        }
        finally
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(bindingListener);
        }

        True(bindingErrors.Count == 0,
            $"WPF data-binding errors detected during UI smoke run: {string.Join(" | ", bindingErrors.Take(5))}");

        uiStopwatch.Stop();
        var pngFiles = Directory.GetFiles(screenshots, "*.png")
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .Select(p => new { File = Path.GetFileName(p), Bytes = new FileInfo(p).Length })
            .ToArray();
        True(pngFiles.Length >= 8, $"Expected >= 8 UI smoke screenshots, found {pngFiles.Length}");
        var report = new
        {
            AppVersion = ProductVersion.PublicVersion,
            ProductVersion.InformationalVersion,
            ProductVersion.CommitSha,
            RunUtc = DateTimeOffset.UtcNow,
            ElapsedSeconds = Math.Round(uiStopwatch.Elapsed.TotalSeconds, 2),
            BindingErrorCount = bindingErrors.Count,
            ScreenshotCount = pngFiles.Length,
            Screenshots = pngFiles,
            Passed = true
        };
        File.WriteAllText(
            Path.Combine(screenshots, "ui-smoke-report.json"),
            JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }

    private sealed class BindingErrorTraceListener(List<string> errors) : TraceListener
    {
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            var trimmed = message.Trim();
            // Ignore known WPF Aero2 detached-container recycling noise on Horizontal/VerticalContentAlignment.
            if (trimmed.Contains("AncestorType='System.Windows.Controls.ItemsControl'", StringComparison.Ordinal) &&
                (trimmed.Contains("Path=HorizontalContentAlignment", StringComparison.Ordinal) ||
                 trimmed.Contains("Path=VerticalContentAlignment", StringComparison.Ordinal)))
                return;
            lock (errors) errors.Add(trimmed);
        }
    }

    private static void RunDesktopSmokeScenarios(string root, string screenshots)
    {
        var cache = new WeatherCache(root);
        var range = HistoryLoader.RequestedRange(30, DateTimeOffset.UtcNow);
        var fixtureCities = new[] { Warsaw, London, Lisbon, Oslo };
        for (var index = 0; index < fixtureCities.Length; index++)
        {
            var city = fixtureCities[index];
            var cityIndex = index;
            foreach (var (year, chunk) in Fixture(city, range, timestamp => DesktopSample(timestamp, cityIndex)).Chunks)
                cache.Store(city, year, chunk, 100);
        }

        var app = StartTestApplication();
        var archive = new FakeArchive { FailAfter = 0 };
        var window = new MainWindow(root, archive) { Width = 1290, Height = 880, ShowInTaskbar = false };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
        window.Show();
        try
        {
            var tab = FindVisual<TabControl>(window);
            ChooseCachedCitiesFromSearch(window);
            var cities = Control<ListBox>(window, "SelectedCities");
            Equal(4, cities.Items.Count, "Select four cities in the desktop app");
            var search = Control<ListBox>(window, "SearchResults");
            search.ItemsSource = new[] { new MainWindow.CityResult(Kolkata, "Online") };
            search.SelectedIndex = 0;
            Click(window, "AddButton");
            Equal(4, cities.Items.Count, "Block a fifth city");
            Control<TextBox>(window, "CityQuery").Text = "W";
            Control<TextBox>(window, "CityQuery").Text = "";
            var workArea = new Rect(0, 0, 1440, 810);
            True(workArea.Contains(MainWindow.StartupBounds(workArea, new Size(1400, 940))), "Startup rectangle fits a scaled display");

            Control<ComboBox>(window, "MonthPicker").SelectedIndex = 6;
            tab.SelectedIndex = 0;
            Pump(() => Control<Button>(window, "AnalyseButton").IsEnabled);
            True(Control<TextBlock>(window, "ArchiveEstimate").Text.Contains("0 HTTP requests"), "Check zero-cost estimate before analysis");
            Click(window, "AnalyseButton");
            var table = Control<DataGrid>(window, "TemperatureTable");
            Pump(() => table.Items.Count == 4);
            Equal(4, Control<ChartView>(window, "MeanChart").Model!.Series.Count, "All four cities visible in chart");
            Equal(36, Control<ChartView>(window, "MeanChart").Model!.Series[0].Points.Count, "Three temperature points per month");
            window.SelectTemperatureRange(7, 12);
            Equal(6, Control<ChartView>(window, "MinChart").Model!.Series[0].Points.Count, "Zoom propagates to all three charts");
            Click(window, "ResetTemperatureRange");
            Equal(36, Control<ChartView>(window, "MaxChart").Model!.Series[0].Points.Count, "Reset restores all months");
            Control<ComboBox>(window, "TemperatureTableMeasure").SelectedIndex = 2;
            Equal("Daily maximum", NumericCells.Field(table.Items[0], "Measure"), "Table metric applies per city");
            Equal(8, table.Columns.Count, "Temperature statistics table omits Valid / sampled column");
            True(table.CanUserSortColumns && table.Columns[2].CellStyle is not null, "Numerical statistics are sortable and shaded");
            CheckSegmentDifferences(window);
            var oldMean = Control<ChartView>(window, "MeanChart").Model!.Series[0].Points[6].Y;
            Control<TextBox>(window, "StartTime").Text = "23:00";
            Control<TextBox>(window, "EndTime").Text = "02:00";
            Click(window, "WindowButton");
            Pump(() => Control<ChartView>(window, "MeanChart").Model!.Series[0].Points[6].Y != oldMean);
            Snapshot(window, Path.Combine(screenshots, "temperature.png"));
            tab.SelectedItem = Control<TabItem>(window, "RiskTab");
            Control<RadioButton>(window, "RiskThresholdsMode").IsChecked = true;
            Control<TextBox>(window, "ThresholdValue").Text = "17.5";
            Click(window, "ThresholdButton");
            True(Control<TextBlock>(window, "ThresholdTitle").Text.Contains("July"), "Threshold follows the selected month");
            Equal(4, Control<DataGrid>(window, "ThresholdTable").Items.Count, "Threshold pooled comparison includes all cities");
            var monthly = Control<ChartView>(window, "MonthlyThresholdChart").Model!;
            var above = Control<ChartView>(window, "AboveThresholdChart").Model!;
            Equal(12, monthly.Series[0].Points.Count, "Twelve calendar-month points per city");
            Equal("Jan", monthly.Labels![0], "Threshold series starts in January");
            Equal("Dec", monthly.Labels[^1], "Threshold series ends in December");
            Equal(12, Control<DataGrid>(window, "MonthlyThresholdTable").Items.Count, "Monthly table shows 12 chronological calendar months");
            Equal("February 1–28/29", NumericCells.Field(Control<DataGrid>(window, "MonthlyThresholdTable").Items[1], "Month"),
                "Threshold table shows the full date span including leap days");
            for (var index = 0; index < 4; index++)
            {
                var july = monthly.Series[index].Points[6];
                True(Math.Abs(july.Y * range.Count - above.Series[index].Points.Sum(point => point.Y)) < .000001,
                    "Monthly mean reconciles to the pooled histogram for complete fixture years");
                True(july.Low <= july.Y && july.Y <= july.High, "Min/max whiskers bracket the mean");
            }
            Snapshot(window, Path.Combine(screenshots, "threshold-light.png"));
            Click(window, "ThemeButton");
            Equal("Switch to light", Control<Button>(window, "ThemeButton").Content, "Dark mode applied");
            Snapshot(window, Path.Combine(screenshots, "threshold-dark.png"));
            CheckProbabilityDashboard(window, tab, screenshots);
            CheckStatisticsDashboard(window, tab, screenshots);
            CheckAdvancedStatisticsDashboard(window, tab, screenshots, range);
            CheckHelpAndLanguages(window, tab, screenshots);
            window.SetCacheViewOpen(true);
            var observationTable = Control<DataGrid>(window, "ObservationTable");
            Equal(5, observationTable.Items.Count, "Observation coverage matrix lists all 5 variables across cities");
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            observationTable.BringIntoView();
            Snapshot(window, Path.Combine(screenshots, "cache-dark.png"));
            Click(window, "ThemeButton");
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            observationTable.BringIntoView();
            Snapshot(window, Path.Combine(screenshots, "cache-light.png"));
            Click(window, "ThemeButton");
            window.SetCacheViewOpen(false);
            tab.SelectedItem = Control<TabItem>(window, "RankingsTab");
            Click(window, "BulkRunButton");
            var rankingTable = Control<DataGrid>(window, "BulkTable");
            Pump(() => rankingTable.Items.Count == 4);
            Equal(1, NumericCells.Field(rankingTable.Items[0], "Rank"), "Cached rankings assign first place");
            var high = NumericCells.Value(NumericCells.Field(rankingTable.Items[0], "MeanTemp"));
            Control<ComboBox>(window, "BulkDirection").SelectedIndex = 1;
            var low = NumericCells.Value(NumericCells.Field(rankingTable.Items[0], "MeanTemp"));
            True(high > low, "Ranking direction reorders calculated metrics");
            Snapshot(window, Path.Combine(screenshots, "rankings-dark.png"));
            Control<ComboBox>(window, "BulkDirection").SelectedIndex = 0;
            CheckRankingsMapUi(window, screenshots);
            CheckResearchViews(window, screenshots);
            tab.SelectedIndex = 0;
            var originalWidth = window.Width;
            window.Width = window.MinWidth;
            window.UpdateLayout();
            Control<DataGrid>(window, "MeanDifferenceSecondHalf").BringIntoView();
            Snapshot(window, Path.Combine(screenshots, "mean-differences-minimum-width.png"));
            window.Width = originalWidth;
            window.SelectTemperatureRange(4, 12);
            window.UpdateLayout();
            var groups = Control<ListBox>(window, "SearchResults");
            var country = FindVisual<Expander>(groups);
            True(country is { IsExpanded: true }, "City history shows expandable country groups");
            country.IsExpanded = false;
            True(new PreferencesStore(root).Read().CollapsedCountries?.Length == 1, "Save collapsed country state");
            Equal(0, archive.Calls.Count, "Cached desktop comparison and threshold adjustments require no downloads");
            CheckDownloadProgress(Path.Combine(root, "download-check"), screenshots);
            CheckOptionalDownloads(Path.Combine(root, "optional-check"), screenshots);
            CheckComfortDashboard(Path.Combine(root, "comfort-check"), screenshots);
            CheckExtremeTravelDashboard(Path.Combine(root, "extreme-travel"), screenshots);
            CheckProviderSwitch(Path.Combine(root, "provider-switch"), screenshots);
            CheckPeriodAndHandlerRecovery(Path.Combine(root, "handler-check"), screenshots);
        }
        finally
        {
            window.Close();
            app.Shutdown();
            try { app.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); }
            catch (OperationCanceledException) when (app.Dispatcher.HasShutdownStarted) { }
        }
        var savedPath = Path.Combine(root, "last-analysis.weatheranalysis");
        var saved = AnalysisStore.Read(savedPath);
        Equal(4, saved.Cities.Length, "Last analysis stores the complete comparison");
        Equal(4, saved.FirstSegment, "Last analysis stores the chart zoom");
        AnalysisStore.Save(Path.Combine(root, "named.weatheranalysis"), saved with { Month = 1 });
        RunRestartCheck(root);
        Console.WriteLine("Desktop UI, dark mode and a 4-city offline comparison checked across a process restart.");
    }

    private static void CheckResearchViews(MainWindow window, string screenshots)
    {
        var tabs = Control<TabControl>(window, "DashboardTabs");
        tabs.SelectedItem = Control<TabItem>(window, "RankingsTab");
        Control<RadioButton>(window, "ExploreMetricsMode").IsChecked = true;
        var query = Control<TextBox>(window, "BulkFilterText");
        var min = Control<TextBox>(window, "BulkMinFilter");
        query.Text = "Lisbon";
        min.Text = "invalid";
        var snapshot = window.CaptureExportContext();
        Equal(1, snapshot.DisplayedRankingCityIds?.Count, "An invalid edit preserves the last rendered ranking population for export");
        Equal(Lisbon.Id, snapshot.DisplayedRankingCityIds![0], "Ranking export follows the displayed filter");
        Equal("Lisbon", snapshot.Ranking?.Filter.SearchText, "Ranking export records the applied query");
        Click(window, "BulkClearFiltersButton");

        Control<RadioButton>(window, "ClimateResearchMode").IsChecked = true;
        var view = Control<ClimateResearchView>(window, "ResearchView");
        var width = window.Width;
        var theme = Control<Button>(window, "ThemeButton");
        var wasDark = (string)theme.Content == "Switch to light";
        foreach (var (id, minimumRows) in new[] { ("passport", 5), ("stability", 5), ("analogues", 4), ("discovery", 4) })
        {
            view.Open(id);
            Click(view, "ResearchRun");
            Pump(() => Control<DataGrid>(view, "ResearchResults").Items.Count >= minimumRows,
                () => Control<TextBlock>(view, "ResearchStatus").Text);
            var export = window.CaptureExportContext();
            Equal(id, export.ResultManifest?.ManifestKind, "The active research view exports its own manifest");
            True(export.DisplayedTables?.First().Rows.Count >= minimumRows, "The result table is captured for export");
            True(Control<Button>(window, "ExportAnalysisButton").IsEnabled, "An offline research result is exportable");
            if (id == "passport" || id == "discovery")
            {
                if ((string)theme.Content != "Switch to light") Click(window, "ThemeButton");
                Snapshot(window, Path.Combine(screenshots, $"research-{id}-dark.png"));
                if (id == "passport")
                {
                    var langPicker = Control<ComboBox>(window, "LanguagePicker");
                    var prevLang = langPicker.SelectedIndex;
                    langPicker.SelectedItem = Localizer.SupportedLanguages.First(l => l.Code == "uk");
                    Pump(() => true);
                    Snapshot(window, Path.Combine(screenshots, "research-passport-uk-dark.png"));
                    langPicker.SelectedIndex = prevLang;
                    Pump(() => true);
                }
                Click(window, "ThemeButton");
                window.Width = window.MinWidth;
                Snapshot(window, Path.Combine(screenshots, $"research-{id}-light-narrow.png"));
                window.Width = width;
            }
        }
        if (wasDark != ((string)theme.Content == "Switch to light")) Click(window, "ThemeButton");
    }

    private static void CheckProviderSwitch(string root, string screenshots)
    {
        var range = new YearRange(2020, 2024);
        foreach (var provider in ArchiveProviderSpec.All.Select(spec => spec.Id))
        {
            var cache = new WeatherCache(root, provider: provider);
            var temperature = provider == ArchiveProviderId.OpenMeteoEra5 ? 12f : 16f;
            foreach (var (year, chunk) in Fixture(Warsaw, range, _ => new Hour(temperature, 0, 0, 0, 0)).Chunks)
            {
                var identity = DatasetIdentity.ForProvider(provider, chunk.Latitude, chunk.Longitude, chunk.Elevation);
                cache.Store(Warsaw, year, chunk with { Identity = identity }, 100);
            }
        }
        var archive = new FakeArchive { FailAfter = 0 };
        var window = new MainWindow(root, archive) { Width = 1120, Height = 820, ShowInTaskbar = false };
        window.Show();
        try
        {
            var search = Control<ListBox>(window, "SearchResults");
            Pump(() => search.Items.Count == 1);
            search.SelectedIndex = 0;
            Click(window, "AddButton");
            Control<ComboBox>(window, "Period").SelectedIndex = 2;
            Control<TextBox>(window, "FirstYear").Text = "2020";
            Control<TextBox>(window, "LastYear").Text = "2024";
            RaiseApplyYears(window);

            var picker = Control<ComboBox>(window, "ProviderPicker");
            picker.SelectedIndex = 1;
            Pump(() => Control<Button>(window, "AnalyseButton").IsEnabled);
            Click(window, "AnalyseButton");
            Pump(() => Control<TextBlock>(window, "CoverageStatus").Text.StartsWith("ERA5-Land · 2020", StringComparison.Ordinal));
            Equal("ERA5-Land", window.CaptureExportContext().Analysis?.Cities.Single().Dataset?.Model, "Offline desktop export uses the active provider");
            Control<TabControl>(window, "DashboardTabs").SelectedItem = Control<TabItem>(window, "RankingsTab");
            Control<RadioButton>(window, "ClimateResearchMode").IsChecked = true;
            var view = Control<ClimateResearchView>(window, "ResearchView");
            view.Open("provider-diagnostics");
            Click(view, "ResearchRun");
            Pump(() => view.HasResult, () => Control<TextBlock>(view, "ResearchStatus").Text);
            var diagnostic = window.CaptureExportContext();
            Equal(4d, diagnostic.ProviderDiagnostics?.DailyMeanTemperature.MeanBias, "Cached sources stay isolated and yield the paired temperature bias");
            Equal("ERA5-Land", diagnostic.ResultManifest?.Research?.ComparedDataset?.Model, "Diagnostic manifest identifies the candidate grid");
            Snapshot(window, Path.Combine(screenshots, "provider-diagnostics-light.png"));
            Click(window, "ThemeButton");
            Snapshot(window, Path.Combine(screenshots, "provider-diagnostics-dark.png"));

            picker.SelectedIndex = 0;
            Pump(() => Control<Button>(window, "AnalyseButton").IsEnabled);
            True(!view.HasResult, "A provider switch invalidates the visible research result");
            Equal(0, archive.Calls.Count, "Provider switching and diagnostics performed no downloads");
        }
        finally { window.Close(); }
    }

    private static void CheckProbabilityDashboard(MainWindow window, TabControl tabs, string screenshots)
    {
        tabs.SelectedItem = Control<TabItem>(window, "RiskTab");
        Control<RadioButton>(window, "RiskProbabilitiesMode").IsChecked = true;
        Control<ComboBox>(window, "ProbabilityCity").SelectedIndex = 1;
        var values = new[] { "-100", "0", "10", "20", "100" };
        for (var index = 0; index < values.Length; index++)
            Control<TextBox>(window, $"ProbabilityThreshold{index + 1}").Text = values[index];
        Click(window, "ProbabilityApply");
        var day = Control<ChartView>(window, "ProbabilityDayChart");
        var any = Control<ChartView>(window, "ProbabilityAnyChart");
        var all = Control<ChartView>(window, "ProbabilityAllChart");
        foreach (var chart in new[] { day, any, all })
        {
            Equal(5, chart.Model!.Series.Count, "Five thresholds are visualised for each probability");
            Equal(36, chart.Model.Series[0].Points.Count, "A probability point per 10-day segment");
            Equal(100d, chart.Model.Series[0].Points[0].Y, "Low threshold is crossed every time in the fixture");
        }
        var table = Control<DataGrid>(window, "ProbabilityTable");
        Equal(36, table.Items.Count, "The table shows 36 chronological periods for the selected threshold");
        Equal(6, table.Columns.Count, "Probability table omits redundant sample-size and mixed-threshold columns");
        True(table.Columns[1].CellStyle is not null, "Mean column uses the absolute temperature color scale");
        True(table.Columns[3].CellStyle is not null, "Probability metrics have the standard color palette");
        var thresholdToggles = Control<WrapPanel>(window, "ProbabilityTableThresholds").Children.OfType<RadioButton>().ToArray();
        Equal(5, thresholdToggles.Length, "Each threshold has a radio toggle above the table");
        thresholdToggles[0].IsChecked = true;
        True(NumericCells.Value(NumericCells.Field(table.Items[0], "Day")) == 100d, "First threshold (-100 C) starts at 100%");
        thresholdToggles[1].IsChecked = true;
        True(NumericCells.Value(NumericCells.Field(table.Items[0], "Day")) < 50d, "Switching threshold radio updates the table rows");
        Snapshot(window, Path.Combine(screenshots, "probability-charts-dark.png"));
        table.BringIntoView();
        Snapshot(window, Path.Combine(screenshots, "probability-table-dark.png"));
        Control<ComboBox>(window, "ProbabilityDirection").SelectedIndex = 1;
        True(day.Model!.Series[0].Points[0].Y < .001, "Direction control switches to cold threshold crossings");
    }

    private static void CheckStatisticsDashboard(MainWindow window, TabControl tabs, string screenshots)
    {
        tabs.SelectedItem = Control<TabItem>(window, "StatisticsTab");
        Equal(Visibility.Collapsed, Control<FrameworkElement>(window, "ContextBar").Visibility,
            "Full-year correlation hides irrelevant global Month/Baseline bar");
        var lagChart = Control<ChartView>(window, "CorrelationLagChart");
        var summary = Control<TextBlock>(window, "CorrelationSummary");
        Pump(() => lagChart.Model is not null, () => summary.Text);
        Equal(3, lagChart.Model!.Series.Count, "Lag chart shows three comparison cities against reference");
        Equal(15, lagChart.Model.Series[0].Points.Count, "Lag chart covers -7 to +7 days");
        Equal(4, Control<DataGrid>(window, "CorrelationMatrix").Items.Count, "Pairwise matrix includes all four cities");
        True(Control<ChartView>(window, "CorrelationScatterChart").Model!.Series.Count >= 1, "Scatter plot renders aligned anomalies");
        var method = Control<ComboBox>(window, "CorrelationMethodPicker");
        method.SelectedIndex = 1;
        method.SelectedIndex = 0;
        Pump(() => lagChart.Model?.Unit == "r", () => summary.Text);
        True(summary.Text.Contains("Pearson"), "A canceled Spearman request cannot overwrite Pearson");
        method.SelectedIndex = 1;
        Pump(() => lagChart.Model?.Unit == "ρ", () => summary.Text);
        True(summary.Text.Contains("Spearman"), "Method switch publishes a complete Spearman view");
        Snapshot(window, Path.Combine(screenshots, "statistics-spearman-dark.png"));
        method.SelectedIndex = 0;
        Equal("r", lagChart.Model?.Unit, "Switching back reuses the Pearson calculation");
        Snapshot(window, Path.Combine(screenshots, "statistics-correlation-dark.png"));
        Click(window, "ThemeButton");
        Snapshot(window, Path.Combine(screenshots, "statistics-correlation-light.png"));

        Control<RadioButton>(window, "DistributionsModeButton").IsChecked = true;
        Equal(Visibility.Visible, Control<FrameworkElement>(window, "MonthGroup").Visibility,
            "Distributions mode shows contextual Month selector");
        Equal(4, Control<DataGrid>(window, "DistributionTable").Items.Count, "Distribution diagnostics table lists all four cities");
        var histogram = Control<ChartView>(window, "HistogramChart").Model!;
        True(histogram.Series.All(city => city.Points.Count == 32 && Math.Abs(city.Points.Sum(bin => bin.Y) - 100) < 1e-8),
            "Each city uses 32 shared histogram bins with total mass of 100 percent");
        Snapshot(window, Path.Combine(screenshots, "statistics-distributions-light.png"));
        Click(window, "ThemeButton");
        Snapshot(window, Path.Combine(screenshots, "statistics-distributions-dark.png"));
        Control<RadioButton>(window, "CorrelationModeButton").IsChecked = true;
    }

    private static void CheckHelpAndLanguages(MainWindow window, TabControl tabs, string screenshots)
    {
        var versionBadge = Control<Button>(window, "AppVersionBadge");
        Equal($"v{ProductVersion.PublicVersion}", versionBadge.Content?.ToString(), "Header version badge matches ProductVersion.PublicVersion");

        tabs.SelectedItem = Control<TabItem>(window, "HelpTab");
        True(Control<ListBox>(window, "HelpSectionList").Items.Count == 7, "Help tab provides 7 structured sections including What's New & About");
        True(Control<StackPanel>(window, "HelpContentPanel").Children.Count > 0, "Help content cards render");
        Snapshot(window, Path.Combine(screenshots, "help-dark.png"));

        window.OpenWhatsNewSection();
        True(Control<StackPanel>(window, "HelpContentPanel").Children.Count >= 2, "What's New & About renders About card and offline release history");
        Snapshot(window, Path.Combine(screenshots, "help-whats-new-dark.png"));

        // Capture What's New & About in Light theme as well, then restore Dark theme
        var themeButton = Control<Button>(window, "ThemeButton");
        themeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(() => true, () => "");
        Snapshot(window, Path.Combine(screenshots, "help-whats-new-light.png"));
        themeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Pump(() => true, () => "");

        var langPicker = Control<ComboBox>(window, "LanguagePicker");
        langPicker.SelectedIndex = 5; // Ukrainian
        Equal("Довідка", Control<TabItem>(window, "HelpTab").Header, "Live language switch updates tab headers to Ukrainian");
        Control<ListBox>(window, "HelpSectionList").SelectedIndex = 6; // What's New & About in Ukrainian
        Snapshot(window, Path.Combine(screenshots, "help-whats-new-uk-dark.png"));
        Control<ListBox>(window, "HelpSectionList").SelectedIndex = 5; // Glossary & Guides
        Snapshot(window, Path.Combine(screenshots, "help-uk-dark.png"));

        tabs.SelectedItem = Control<TabItem>(window, "StatisticsTab");
        Control<RadioButton>(window, "CorrelationModeButton").IsChecked = true;
        Pump(() => Control<ChartView>(window, "CorrelationLagChart").Model is not null, () => Control<TextBlock>(window, "CorrelationSummary").Text);
        Snapshot(window, Path.Combine(screenshots, "statistics-correlation-uk-dark.png"));

        tabs.SelectedItem = Control<TabItem>(window, "HelpTab");
        Control<ListBox>(window, "HelpSectionList").SelectedIndex = 0;
        langPicker.SelectedIndex = 4; // Polish
        Equal("Pomoc", Control<TabItem>(window, "HelpTab").Header, "Live language switch updates tab headers immediately");
        Snapshot(window, Path.Combine(screenshots, "help-pl-dark.png"));
        langPicker.SelectedIndex = 0; // Restore English
        Equal("Help", Control<TabItem>(window, "HelpTab").Header, "Switching back to English restores labels");
    }

    private static void CheckSegmentDifferences(MainWindow window)
    {
        var first = Control<DataGrid>(window, "MeanDifferenceFirstHalf");
        var second = Control<DataGrid>(window, "MeanDifferenceSecondHalf");
        var baseline = Control<ComboBox>(window, "Baseline");
        var means = Control<ChartView>(window, "MeanChart").Model!.Series;
        Equal(19, first.Columns.Count, "First half includes city plus eighteen periods");
        Equal(19, second.Columns.Count, "Second half includes city plus eighteen periods");
        Equal(4, first.Items.Count, "Differences includes each city");
        Equal(first.Tag, second.Tag, "Shared symmetric color scale");
        Equal(1, first.FrozenColumnCount, "City column remains visible when scrolling");
        MainWindow.SegmentDifference[] ReadRow(int index) =>
            (MainWindow.SegmentDifference[])NumericCells.Field(first.Items[index], "Segments")!;

        var differences = ReadRow(1);
        for (var period = 0; period < 36; period++)
            Equal<double?>(means[1].Points[period].Y - means[0].Points[period].Y, differences[period].Value,
                "Delta uses the exact two plotted city means");
        True(ReadRow(0).All(period => period.Value == 0), "Baseline uses neutral zero");
        baseline.SelectedIndex = 1;
        Equal<double?>(-differences[18].Value, ReadRow(0)[18].Value, "Changing the baseline reverses the pair difference");
        True(ReadRow(1).All(period => period.Value == 0), "New baseline row shows zero");
        baseline.SelectedIndex = 0;
    }

    private static void CheckDownloadProgress(string root, string screenshots)
    {
        var archive = new PausedArchive();
        var window = new MainWindow(root, archive) { Width = 1200, Height = 820, ShowInTaskbar = false };
        window.Show();
        try
        {
            var search = Control<ListBox>(window, "SearchResults");
            search.ItemsSource = new[] { new MainWindow.CityResult(Warsaw, "Online") };
            search.SelectedIndex = 0;
            Click(window, "AddButton");
            Pump(() => Control<Button>(window, "AnalyseButton").IsEnabled);
            Click(window, "AnalyseButton");
            var panel = Control<FrameworkElement>(window, "DownloadProgressPanel");
            var bar = Control<ProgressBar>(window, "DownloadProgressBar");
            Equal(Visibility.Visible, panel.Visibility, "Download bar displayed before the first request");
            Equal(32d, bar.Maximum, "Download bar maximum matches the 30 years and two boundaries");
            Equal(0d, bar.Value, "Download begins at zero completed requests");
            Click(window, "AnalyseButton");
            Pump(() => Control<TextBlock>(window, "Status").Text == UiText.Get("NoCachedComparison"));
            Equal(Visibility.Visible, panel.Visibility, "Checking an empty cache leaves the download running");
            archive.ReleaseFirst();
            Pump(() => bar.Value == 1);
            Snapshot(window, Path.Combine(screenshots, "download-progress.png"));
            Click(window, "CancelButton");
            Pump(() => panel.Visibility == Visibility.Collapsed);
            Equal(1, new WeatherCache(root).List().Count, "Completed request persists after cancellation");
        }
        finally
        {
            window.Close();
        }
    }

    private static void ChooseCachedCitiesFromSearch(MainWindow window)
    {
        var search = Control<ListBox>(window, "SearchResults");
        Pump(() => search.Items.Count == 4 && search.Items.Cast<MainWindow.CityResult>().All(result => result.Source == "Cached"));
        var query = Control<TextBox>(window, "CityQuery");
        query.Text = "War";
        Equal(1, search.Items.Count, "Cached cities can be filtered in search without the network");
        Equal("Cached", ((MainWindow.CityResult)search.Items[0]).Source, "Local city identified as cached");
        query.Text = "";
        var ids = search.Items.Cast<MainWindow.CityResult>().Select(result => result.City.Id).ToArray();
        foreach (var id in ids)
        {
            search.SelectedItem = search.Items.Cast<MainWindow.CityResult>().Single(result => result.City.Id == id);
            Click(window, "AddButton");
        }
    }

    private static void RunRestartCheck(string root)
    {
        var executable = Environment.ProcessPath!;
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        start.ArgumentList.Add("--restart-cache");
        start.ArgumentList.Add(root);
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(35000))
        {
            process.Kill();
            throw new Exception($"Desktop restart check timed out. {errors.GetAwaiter().GetResult()}");
        }
        Console.Write(output.GetAwaiter().GetResult());
        Console.Error.Write(errors.GetAwaiter().GetResult());
        Equal(0, process.ExitCode, "Desktop restart check process");
    }

    private static void CheckAfterRestart(string root)
    {
        StartTestApplication();
        var archive = new FakeArchive { FailAfter = 0 };
        var newWindow = new MainWindow(root, archive) { ShowInTaskbar = false };
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(newWindow.Dispatcher));
        newWindow.Show();
        try
        {
            Equal("Switch to light", Control<Button>(newWindow, "ThemeButton").Content, "Theme preference restored on restart");
            Pump(() => Control<DataGrid>(newWindow, "TemperatureTable").Items.Count == 4);
            Equal(6, Control<ComboBox>(newWindow, "MonthPicker").SelectedIndex, "Restored July automatically at startup");
            Equal(9, Control<ChartView>(newWindow, "MeanChart").Model!.Series[0].Points.Count, "Restore zoom after restart");
            Equal(5, Control<ChartView>(newWindow, "ProbabilityDayChart").Model!.Series.Count, "Restore saved thresholds");
            Equal(1, Control<ComboBox>(newWindow, "ProbabilityDirection").SelectedIndex, "Restore the crossing direction");
            Equal(1, Control<ComboBox>(newWindow, "ProbabilityCity").SelectedIndex, "Restore the probability city");
            newWindow.UpdateLayout();
            var firstCountry = FindVisual<Expander>(Control<ListBox>(newWindow, "SearchResults"));
            True(firstCountry is { IsExpanded: false }, "Country remains collapsed after restart");
            var load = newWindow.LoadAnalysisFileAsync(Path.Combine(root, "named.weatheranalysis"));
            Pump(() => load.IsCompleted);
            load.GetAwaiter().GetResult();
            Equal(1, Control<ComboBox>(newWindow, "MonthPicker").SelectedIndex, "Named analysis opens offline");
            Pump(() => Control<Button>(newWindow, "AnalyseButton").IsEnabled,
                () => Control<TextBlock>(newWindow, "ArchiveEstimate").Text);
            True(Control<TextBlock>(newWindow, "ArchiveEstimate").Text.Contains("0 HTTP requests"), "Persisted coverage costs zero after restart");
            Control<TextBox>(newWindow, "StartTime").Text = "18:00";
            Control<TextBox>(newWindow, "EndTime").Text = "20:00";
            Click(newWindow, "WindowButton");
            Pump(() => Control<TextBlock>(newWindow, "CoverageStatus").Text.Contains("18:00–20:00"));
            CheckShortSavedAnalysis(newWindow, root);
            Equal(0, archive.Calls.Count, "Reopened app calculates from disk without downloads");
        }
        finally
        {
            newWindow.Close();
        }
    }

    private static App StartTestApplication()
    {
        var app = new App(showStartupWindow: false);
        app.InitializeComponent();
        return app;
    }

    private static void Snapshot(Window window, string output)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(output);
        encoder.Save(stream);
    }

    private static void Pump(Func<bool> done, Func<string>? details = null)
    {
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(25);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
        timer.Tick += (_, _) => frame.Continue = !done() && DateTime.UtcNow < deadline;
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
        if (!done()) throw new Exception($"Desktop action timed out. {details?.Invoke()}");
    }

    private static T Control<T>(FrameworkElement window, string name) where T : FrameworkElement => (T)window.FindName(name);
    private static void Click(FrameworkElement window, string name) => Control<Button>(window, name)
        .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static T FindVisual<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) return match;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var result = FindVisual<T>(VisualTreeHelper.GetChild(root, index));
            if (result is not null) return result;
        }
        return null!;
    }

    private static async Task CheckLive()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        var client = new OpenMeteoClient(http);
        foreach (var city in new[] { Warsaw, London, Lisbon })
        {
            var found = (await client.SearchAsync(city.Name, city.CountryCode, default)).Single(result => result.Id == city.Id);
            Equal(city.TimeZone, found.TimeZone, "Live city time zone");
            var start = Utc(2025, 3, 30, 0);
            var chunk = await client.DownloadAsync(found, start, start + 86400, default);
            Equal(24, chunk.Hours.Length, "Live archive sample");
            True(chunk.Hours.All(hour => float.IsFinite(hour.Temperature)), "Live 2 m temperatures");
            Console.WriteLine($"{city.Name}: live geocoding and 24 hours of ERA5 verified.");
            if (city.Id == Warsaw.Id)
                foreach (var group in Enum.GetValues<WeatherGroup>())
                {
                    var optional = await client.DownloadAsync(found, group, start, start + 86400, default);
                    True(optional.MatchesBase(chunk.Dataset), $"Live {group} grid matches the base archive");
                    True(optional.Columns.All(column => column.Any(float.IsFinite)), $"Live {group} observations");
                    Console.WriteLine($"{city.Name}: live {group} fields and grid verified.");
                }
        }
        var landStart = Utc(2025, 3, 30, 0);
        var landArchive = new OpenMeteoArchiveAdapter(client, ArchiveProviderId.OpenMeteoEra5Land);
        var land = await landArchive.DownloadAsync(Warsaw, landStart, landStart + 86400, default);
        Equal(ArchiveProviderId.OpenMeteoEra5Land, land.Dataset.ProviderId, "Live ERA5-Land provider identity");
        Equal(24, land.Hours.Length, "Live ERA5-Land archive sample");
        True(land.Hours.All(hour => float.IsFinite(hour.Temperature)), "Live ERA5-Land 2 m temperatures");
        Console.WriteLine("Warsaw: 24 hours of ERA5-Land verified.");
        var oldYear = HistoryLoader.RequestedRange(30, DateTimeOffset.UtcNow).First;
        var early = await client.DownloadAsync(Warsaw, CityHistory.UtcJanuary(oldYear), CityHistory.UtcJanuary(oldYear + 1), default);
        Equal(DateTime.IsLeapYear(oldYear) ? 8784 : 8760, early.Hours.Length, "Full year at the older end of the 30-year baseline");
        Console.WriteLine($"Warsaw: all {early.Hours.Length:N0} hourly timestamps verified for {oldYear}.");
    }

    private static CityHistory Fixture(City city, YearRange range, Func<long, Hour>? value = null)
    {
        var chunks = new Dictionary<int, ArchiveChunk>();
        for (var year = range.First - 1; year <= range.Last + 1; year++)
        {
            var start = year == range.First - 1 ? CityHistory.UtcJanuary(year + 1) - 2 * 86400 : CityHistory.UtcJanuary(year);
            var end = year == range.Last + 1 ? start + 2 * 86400 : CityHistory.UtcJanuary(year + 1);
            chunks.Add(year, Chunk(city, start, end, value ?? Sample));
        }
        return new(city, chunks);
    }

    private static ArchiveChunk Chunk(City city, long start, long end, Func<long, Hour> value) =>
        new(start, Enumerable.Range(0, (int)((end - start) / 3600)).Select(index => value(start + index * 3600L)).ToArray(),
            city.Latitude, city.Longitude, 12);

    private static Hour Sample(long utc) => new(DateTimeOffset.FromUnixTimeSeconds(utc).Hour, 1, 1, 0, 0);

    private static Hour DesktopSample(long utc, int city)
    {
        var time = DateTimeOffset.FromUnixTimeSeconds(utc);
        var season = Math.Cos(2 * Math.PI * (time.DayOfYear - 195) / 365d);
        var day = Math.Sin(time.DayOfYear * 1.57 + time.Year * 2.12) * 4;
        var temperature = (float)(9 + new[] { 0, 2, 8, -4 }[city] + (9 + city) * season +
            4 * Math.Cos(2 * Math.PI * (time.Hour - 14) / 24) + day);
        var sky = (time.DayOfYear + time.Hour / 4 + time.Year) % (9 + city);
        var precipitation = sky > 6 ? (sky - 6) * .17f : 0;
        var snow = temperature < 0 ? precipitation * .7f : 0;
        var rain = temperature >= 0 ? precipitation : 0;
        var code = (short)(rain > 0 ? 61 : snow > 0 ? 71 : sky == 6 ? 45 : sky >= 4 ? 3 : sky >= 2 ? 2 : 0);
        return new(temperature, precipitation, rain, snow, code);
    }
    private static long Utc(int year, int month, int day, int hour) => new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero)
        .ToUnixTimeSeconds();
    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{label}. Expected {expected}, got {actual}.");
    }
    private static void True(bool value, string label)
    {
        if (!value) throw new Exception(label);
    }

    private sealed class ArchiveHandler(string body, Action<string> assert) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            assert(request.RequestUri!.AbsoluteUri);
            var response = new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            response.Headers.TryAddWithoutValidation("X-RateLimit-Remaining", "597.5");
            response.Headers.TryAddWithoutValidation("X-RateLimit-Limit", "600");
            response.Headers.TryAddWithoutValidation("X-RateLimit-Window", "60");
            response.Headers.TryAddWithoutValidation("X-RateLimit-Reset", "1796144331");
            return Task.FromResult(response);
        }
    }

    private sealed class FakeArchive : IWeatherArchive
    {
        public int? FailAfter { get; set; }
        public List<(int City, long Start, long End)> Calls { get; } = [];
        public Task<ArchiveChunk> DownloadAsync(City city, long start, long end, CancellationToken cancellationToken)
        {
            if (Calls.Count == FailAfter) throw new HttpRequestException("Temporary test failure");
            Calls.Add((city.Id, start, end));
            return Task.FromResult(Chunk(city, start, end, Sample));
        }
    }

    private sealed class PausedArchive : IWeatherArchive
    {
        private readonly TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource next = new();
        private int started;

        public void ReleaseFirst() => first.SetResult();

        public async Task<ArchiveChunk> DownloadAsync(City city, long start, long end, CancellationToken cancellationToken)
        {
            await (Interlocked.Increment(ref started) == 1 ? first.Task : next.Task).WaitAsync(cancellationToken);
            return Chunk(city, start, end, Sample);
        }
    }
}

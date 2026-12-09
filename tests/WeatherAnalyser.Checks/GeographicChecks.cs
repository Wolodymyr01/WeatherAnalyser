using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WeatherAnalyser;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static void GeographicCoreChecks(string root)
    {
        AnalyticalCacheParityAndInvalidation(Path.Combine(root, "analytical"));
        MetricCoverageAndCohortChecks(Path.Combine(root, "cohort-coverage"));
        GeoProjectionAndFilterChecks();
        SpatialGridFeasibilityChecks();
    }

    private static void AnalyticalCacheParityAndInvalidation(string root)
    {
        var cache = new WeatherCache(root);
        var loader = new HistoryLoader(new FakeArchive { FailAfter = 0 }, cache);
        var analytical = new AnalyticalCache(root);
        var engine = new RankingEngine(cache, loader, analytical);

        var range = new YearRange(2024, 2025);
        var window = new LocalWindow(new(17, 0), new(19, 0));
        var overnight = new LocalWindow(new(23, 0), new(2, 0));

        // Populate Warsaw (complete) and Lisbon (incomplete - missing 2024)
        var warsawHistory = Fixture(Warsaw, range, utc => DesktopSample(utc, 0));
        foreach (var (year, chunk) in warsawHistory.Chunks) cache.Store(Warsaw, year, chunk, 100);
        var lisbonHistory = Fixture(Lisbon, new YearRange(2025, 2025), utc => DesktopSample(utc, 2));
        foreach (var (year, chunk) in lisbonHistory.Chunks) cache.Store(Lisbon, year, chunk, 100);

        // 1. Exact parity between uncached ClimateAnalysis and RankingEngine (cold)
        var direct = ClimateAnalysis.Calculate(warsawHistory, range, window);
        var cold = engine.ComputeAllMonths([Warsaw, Lisbon], range, window);
        Equal(2, cold.Length, "RankingEngine returns one entry per requested city");
        True(cold[0].Complete && !cold[0].FromCache, "First run for complete city computes and stores in analytical cache");
        True(!cold[1].Complete, "Incomplete city is reported as incomplete");
        for (var m = 0; m < 12; m++)
        {
            var expected = MonthlyRankingAggregate.From(direct.Months[m]);
            Equal(expected, cold[0].Months![m], $"Cold analytical aggregate matches ClimateAnalysis for month {m + 1}");
        }

        // 2. Warm cache hit returns identical results without recomputation
        var warm = engine.ComputeAllMonths([Warsaw, Lisbon], range, window);
        True(warm[0].Complete && warm[0].FromCache, "Second run hits analytical cache");
        for (var m = 0; m < 12; m++)
            Equal(cold[0].Months![m], warm[0].Months![m], $"Warm analytical aggregate matches cold for month {m + 1}");

        // 3. Different LocalWindow misses cache and computes distinct overnight values
        var overnightResult = engine.ComputeAllMonths([Warsaw], range, overnight);
        True(overnightResult[0].Complete && !overnightResult[0].FromCache, "Different LocalWindow misses analytical cache");
        var directOvernight = ClimateAnalysis.Calculate(warsawHistory, range, overnight);
        Equal(MonthlyRankingAggregate.From(directOvernight.Months[6]), overnightResult[0].Months![6],
            "Overnight analytical aggregate matches ClimateAnalysis");

        // 4. Timezone change invalidates cache key
        var shiftedCity = Warsaw with { TimeZone = "UTC" };
        var shifted = engine.ComputeAllMonths([shiftedCity], range, window);
        True(shifted[0].Complete && !shifted[0].FromCache, "Changed timezone invalidates analytical cache");

        // 5. Corrupt derived file falls back cleanly to recomputation
        var analyticsDir = Path.Combine(root, "analytics-v1", Warsaw.Id.ToString(CultureInfo.InvariantCulture));
        var files = Directory.GetFiles(analyticsDir, "ranking-*.json");
        True(files.Length >= 1, "Analytical cache wrote derived file");
        foreach (var file in files) File.WriteAllText(file, "{corrupt json");
        var recovered = engine.ComputeAllMonths([Warsaw], range, window);
        True(recovered[0].Complete && !recovered[0].FromCache, "Corrupt derived cache recomputes cleanly");
        var recoveredWarm = engine.ComputeAllMonths([Warsaw], range, window);
        True(recoveredWarm[0].Complete && recoveredWarm[0].FromCache, "Recomputed derived cache is stored cleanly");

        // 6. Updating underlying source chunk invalidates fingerprint
        var modified = Chunk(Warsaw, CityHistory.UtcJanuary(2025), CityHistory.UtcJanuary(2026),
            utc => DesktopSample(utc, 0) with { Temperature = 12.5f });
        cache.Store(Warsaw, 2025, modified, 100);
        var invalidated = engine.ComputeAllMonths([Warsaw], range, window);
        True(invalidated[0].Complete && !invalidated[0].FromCache, "Updated source chunk invalidates analytical cache");
        True(Math.Abs(invalidated[0].Months![6].MeanTemp!.Value - 12.5) < 1e-6 ||
             invalidated[0].Months![6].MeanTemp!.Value != cold[0].Months![6].MeanTemp!.Value,
            "Recomputed aggregate reflects updated source chunk");

        // 7. Prune removes evicted cities
        analytical.Prune(new HashSet<int> { Lisbon.Id });
        True(!Directory.Exists(analyticsDir), "Prune deletes analytical cache for evicted cities");
    }

    private static void MetricCoverageAndCohortChecks(string root)
    {
        Directory.CreateDirectory(root);
        var cache = new WeatherCache(root);
        var loader = new HistoryLoader(new FakeArchive { FailAfter = 0 }, cache);
        var analytical = new AnalyticalCache(root);
        var engine = new RankingEngine(cache, loader, analytical);

        // 1. Identical 5-year period with asymmetric missing values + valid zero precipitation
        var range = new YearRange(2021, 2025);
        var window = new LocalWindow(new(17, 0), new(19, 0));

        // Warsaw: 100% valid across 2021-2025, positive rain (1.0 mm/h on July 1)
        var warsawFull = Fixture(Warsaw, range, utc =>
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(utc).UtcDateTime;
            var rain = dt.Month == 7 && dt.Day == 1 && dt.Hour == 12 ? 12.0f : 0.0f;
            return new Hour(20f, rain, rain, 0f, 0);
        });
        foreach (var (y, c) in warsawFull.Chunks) cache.Store(Warsaw, y, c, 100);

        // Lisbon: 100% valid across 2021-2025, VALID ZERO rain (0.0 mm) and snow (0.0 cm)
        var lisbonDry = Fixture(Lisbon, range, _ => new Hour(26f, 0f, 0f, 0f, 0));
        foreach (var (y, c) in lisbonDry.Chunks) cache.Store(Lisbon, y, c, 100);

        // Oslo: complete archive chunks, but July 2023-2025 temperature is NaN (only 2/5 years = 40% < 80%)
        var osloSparseTemp = Fixture(Oslo, range, utc =>
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(utc).UtcDateTime;
            var missing = dt.Month == 7 && dt.Year >= 2023;
            return new Hour(missing ? float.NaN : 15f, 0.5f, 0.5f, 0f, 0);
        });
        foreach (var (y, c) in osloSparseTemp.Chunks) cache.Store(Oslo, y, c, 100);

        // PartialCity: partial archive (missing 2021)
        var partialCity = new City(9000, "PartialCity", null, "Testland", "TL", 40.71, -74.01, "UTC");
        var nyPartial = Fixture(partialCity, new YearRange(2022, 2025), _ => new Hour(22f, 0.2f, 0.2f, 0f, 0));
        foreach (var (y, c) in nyPartial.Chunks) cache.Store(partialCity, y, c, 100);

        var computed = engine.ComputeAllMonths([Warsaw, Lisbon, Oslo, partialCity], range, window);

        // Temperature ranking in July (monthIndex = 6)
        var tempCohort = RankingEngine.EvaluateCohort(computed, 6, RankingMetricKind.MeanTemp, ascending: false);
        Equal(2, tempCohort.CohortSize, "Only Warsaw and Lisbon meet >=80% July temperature coverage");
        Equal(5, tempCohort.MatchedYears, "Comparable temperature cohort shares all 5 years");
        Equal(Lisbon.Id, tempCohort.Cities[0].Source.City.Id, "Lisbon ranks #1 for warmest July mean");
        Equal(1, tempCohort.Cities[0].Rank, "Lisbon rank is 1");
        Equal(Warsaw.Id, tempCohort.Cities[1].Source.City.Id, "Warsaw ranks #2");
        Equal(2, tempCohort.Cities[1].Rank, "Warsaw rank is 2");
        var osloTemp = tempCohort.Cities.Single(c => c.Source.City.Id == Oslo.Id);
        Equal(RankingCoverageStatus.InsufficientCoverage, osloTemp.Coverage.Status, "Oslo is marked InsufficientCoverage for sparse July temp");
        Equal(null, osloTemp.Rank, "Insufficient-coverage city receives no rank");
        Equal(null, osloTemp.MetricValue, "Insufficient-coverage city has null ranked value");
        var nyTemp = tempCohort.Cities.Single(c => c.Source.City.Id == partialCity.Id);
        Equal(RankingCoverageStatus.IncompleteArchive, nyTemp.Coverage.Status, "Partial archive city is marked IncompleteArchive");
        Equal(null, nyTemp.Rank, "Partial archive city receives no rank");

        // Rain ranking in July: Lisbon has valid 0.0 mm and MUST be comparable and ranked (not missing!)
        var rainCohort = RankingEngine.EvaluateCohort(computed, 6, RankingMetricKind.Rain, ascending: true);
        Equal(3, rainCohort.CohortSize, "Warsaw, Lisbon (0 mm), and Oslo all have valid July rain");
        Equal(Lisbon.Id, rainCohort.Cities[0].Source.City.Id, "Dry Lisbon (0.0 mm) ranks #1 ascending for lowest rain");
        Equal(1, rainCohort.Cities[0].Rank, "Valid zero precipitation receives rank 1");
        True(rainCohort.Cities[0].MetricValue.HasValue && Math.Abs(rainCohort.Cities[0].MetricValue!.Value) < 1e-9,
            "Valid zero precipitation is preserved as 0.0, not null");

        // 2. Asymmetric disjoint missingness -> cohort comparability exclusion (4/5 = 80% each, but shared 3/5 = 60% < 80%)
        var cityA = new City(9001, "Alpha", null, "Testland", "TL", 50, 10, "UTC");
        var cityB = new City(9002, "Beta", null, "Testland", "TL", 51, 11, "UTC");
        var histA = Fixture(cityA, range, utc =>
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(utc).UtcDateTime;
            return new Hour(dt.Month == 7 && dt.Year == 2021 ? float.NaN : 20f, 0f, 0f, 0f, 0);
        });
        var histB = Fixture(cityB, range, utc =>
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(utc).UtcDateTime;
            return new Hour(dt.Month == 7 && dt.Year == 2025 ? float.NaN : 25f, 0f, 0f, 0f, 0);
        });
        foreach (var (y, c) in histA.Chunks) cache.Store(cityA, y, c, 100);
        foreach (var (y, c) in histB.Chunks) cache.Store(cityB, y, c, 100);
        var disjointComputed = engine.ComputeAllMonths([cityA, cityB], range, window);
        var disjointCohort = RankingEngine.EvaluateCohort(disjointComputed, 6, RankingMetricKind.MeanTemp, ascending: false);
        Equal(1, disjointCohort.CohortSize, "Disjoint 80%/80% cities with 60% overlap refine to 1 comparable city");
        True(disjointCohort.Cities.Any(c => c.Coverage.Status == RankingCoverageStatus.NonComparable && c.Rank is null),
            "Excluded city is explicitly marked NonComparable with null rank");

        // 3. Zero eligible observations (all NaN / code -1 in complete archive)
        var cityEmpty = new City(9003, "EmptyObs", null, "Testland", "TL", 52, 12, "UTC");
        var histEmpty = Fixture(cityEmpty, new YearRange(2025, 2025), _ => new Hour(float.NaN, float.NaN, float.NaN, float.NaN, -1));
        foreach (var (y, c) in histEmpty.Chunks) cache.Store(cityEmpty, y, c, 100);
        var emptyComputed = engine.ComputeAllMonths([cityEmpty], new YearRange(2025, 2025), window);
        var emptyTemp = RankingEngine.EvaluateCohort(emptyComputed, 6, RankingMetricKind.MeanTemp, ascending: false);
        Equal(0, emptyTemp.CohortSize, "Zero eligible observations produces empty comparable cohort");
        Equal(RankingCoverageStatus.InsufficientCoverage, emptyTemp.Cities[0].Coverage.Status, "All-NaN city is InsufficientCoverage");
        Equal(null, emptyTemp.Cities[0].Rank, "All-NaN city receives no rank");

        // 4. DST transition month check (Europe/Warsaw March 2025 = 743h, October 2025 = 745h)
        var dstComputed = engine.ComputeAllMonths([Warsaw], new YearRange(2025, 2025), new LocalWindow(default, default, AllDay: true));
        Equal(743, dstComputed[0].Months![2].ExpectedWeatherHours, "March DST spring-forward expects 743 local hours in Europe/Warsaw");
        Equal(745, dstComputed[0].Months![9].ExpectedWeatherHours, "October DST autumn-fallback expects 745 local hours in Europe/Warsaw");
        Equal(3, AnalyticalCache.RankingAlgorithmVersion, "Analytical cache version reflects the comparable-month policy");
        Equal(5 * 31, tempCohort.Cities[0].Coverage.MatchedCount, "Temperature ranking reports the common daily population");
        var patchy = computed[0];
        var patchyMonths = patchy.Months!.ToArray();
        var july = patchyMonths[6];
        patchyMonths[6] = july with
        {
            ValidTempDays = july.ValidTempDays - range.Count,
            TempYears = july.TempYears!.Select(year => year with { ValidDays = year.ValidDays - 1 }).ToArray(),
            ValidWeatherHours = july.ValidWeatherHours - range.Count,
            WeatherYears = july.WeatherYears!.Select(year => year with { ValidHours = year.ValidHours - 1 }).ToArray()
        };
        foreach (var metric in new[] { RankingMetricKind.MeanTemp, RankingMetricKind.Clear })
        {
            var bucket = RankingEngine.EvaluateCohort([patchy with { Months = patchyMonths }, computed[1]], 6, metric, false);
            Equal(1, bucket.CohortSize, "Scattered missing observations cannot pass as a complete local monthly population");
            Equal(RankingCoverageStatus.InsufficientCoverage, bucket.Cities.Single(city => city.Source.City.Id == patchy.City.Id).Coverage.Status,
                "A city with no complete months reports insufficient metric coverage");
        }
    }

    private static void GeoProjectionAndFilterChecks()
    {
        // Projection round-trip across hemispheres
        foreach (var (lat, lon) in new[] { (0.0, 0.0), (52.23, 21.01), (-33.86, 151.21), (38.72, -9.14), (59.91, 10.75) })
        {
            var (x, y) = GeoProjection.Project(lat, lon);
            True(x is >= 0 and <= 1 && y is >= 0 and <= 1, "Projected coordinates stay in [0, 1]");
            var (backLat, backLon) = GeoProjection.Unproject(x, y);
            True(Math.Abs(backLat - lat) < 1e-6 && Math.Abs(backLon - lon) < 1e-6, "Projection round-trip preserves lat/lon");
        }
        // Extreme latitude clamping & longitude wrapping
        var (px, py) = GeoProjection.Project(89.5, 190.0);
        True(px is >= 0 and <= 1 && py is >= 0 and <= 1, "Extreme coordinates clamp cleanly");
        var (clampLat, wrapLon) = GeoProjection.Unproject(px, py);
        True(Math.Abs(clampLat - GeoProjection.MaxLatitude) < 1e-6, "Polar latitude clamps to MaxLatitude");
        True(Math.Abs(wrapLon - (-170.0)) < 1e-6, "Longitude wraps past antimeridian");

        // FitBounds
        var emptyFit = GeoProjection.FitBounds([], 800, 500);
        Equal(1.0, emptyFit.Zoom, "Empty bounds returns minimum zoom");
        var singleFit = GeoProjection.FitBounds([(Warsaw.Latitude, Warsaw.Longitude)], 800, 500);
        True(singleFit.Zoom >= 3.5, "Single city zooms in reasonably");
        var multiFit = GeoProjection.FitBounds([(Warsaw.Latitude, Warsaw.Longitude), (Lisbon.Latitude, Lisbon.Longitude)], 800, 500);
        True(multiFit.Zoom is >= 1.0 and <= 12.0, "Multi-city fit stays within valid zoom bounds");

        // RankingFilterSpec
        var spec = new RankingFilterSpec("war", "Poland", true, 15.0, 25.0);
        True(spec.HasActiveFilter, "Active filter detected");
        True(spec.Matches("Warsaw, Mazovia, Poland", "Poland", true, 20.0), "Matching city passes filter");
        True(!spec.Matches("Warsaw, Mazovia, Poland", "Poland", false, 20.0), "Incomplete city excluded by CompleteOnly");
        True(!spec.Matches("Warsaw, Mazovia, Poland", "Poland", true, null), "Missing metric excluded by numeric range");
        True(!spec.Matches("Warsaw, Mazovia, Poland", "Poland", true, 12.0), "Below-min value excluded");
        True(!spec.Matches("London, England, United Kingdom", "United Kingdom", true, 20.0), "Non-matching country excluded");

        // Color mapping parity
        var c1 = NumericCells.MapTemperatureColor(15.0);
        var c2 = NumericCells.MapTemperatureColor(15.0);
        Equal(c1, c2, "Fixed Celsius color mapping is deterministic");
        Equal(NumericCells.MapTemperatureColor(-20.0), NumericCells.MapTemperatureColor(-50.0), "Temperatures below -20C clamp");
        Equal(NumericCells.MapTemperatureColor(42.0), NumericCells.MapTemperatureColor(60.0), "Temperatures above 42C clamp");
    }

    private static void SpatialGridFeasibilityChecks()
    {
        var range = new YearRange(1996, 2025); // 30 years
        var metro = SpatialGridFeasibility.Evaluate("Metro", new(51.25, 53.25, 20.0, 22.0), 0.25, range);
        Equal(9, metro.LatCount, "2 deg box at 0.25 deg has 9 lat steps");
        Equal(9, metro.LonCount, "2 deg box at 0.25 deg has 9 lon steps");
        Equal(81, metro.CellCount, "Metro grid has 81 cells");
        True(metro.EstimatedWeightedCalls > 25000, "30y metro weighted calls reflect Open-Meteo formula");
        Equal(GridFeasibilityTier.QuotaConstrained, metro.Tier, "30y 81-cell metro is quota-constrained");

        var withOptional = SpatialGridFeasibility.Evaluate("Metro + Optional", new(51.25, 53.25, 20.0, 22.0), 0.25, range,
            Enum.GetValues<WeatherGroup>());
        True(withOptional.EstimatedWeightedCalls > metro.EstimatedWeightedCalls * 2.5,
            "Adding all optional groups more than doubles weighted API calls");

        var scenarios = SpatialGridFeasibility.StandardScenarios(range);
        Equal(5, scenarios.Length, "Standard feasibility scenarios cover 5 representative regions");
        Equal(GridFeasibilityTier.InfeasibleOnFreeApi, scenarios[^1].Tier, "Continental Europe 0.25 deg is infeasible on free API");

        var centers = SpatialGridFeasibility.SampleGridCenters(new(50.1, 50.4, 19.9, 20.2), 0.25);
        True(centers.Length == 9, "Snapped 0.5x0.5 deg grid yields 3x3 centers");

        // Small practical scenario: 1x1 deg (25 cells) for 1 year
        var small = SpatialGridFeasibility.Evaluate("Small 1y", new(51.5, 52.5, 20.5, 21.5), 0.25, new(2025, 2025));
        Equal(25, small.CellCount, "1x1 deg at 0.25 deg has 25 cells");
        Equal(GridFeasibilityTier.Practical, small.Tier, "Small 1y grid is practical");
    }

    private static void RunRankingBenchmark()
    {
        var root = Path.Combine(Path.GetTempPath(), "WeatherAnalyser-bench-" + Guid.NewGuid().ToString("N"));
        try
        {
            Console.WriteLine("WeatherAnalyser Ranking Benchmark (#24)");
            Console.WriteLine("----------------------------------------");
            var range = new YearRange(2016, 2025); // 10-year synthetic benchmark (scales linearly to 20/30y)
            var window = new LocalWindow(new(17, 0), new(19, 0));
            foreach (var cityCount in new[] { 10, 50, 100 })
            {
                var subRoot = Path.Combine(root, $"n{cityCount}");
                var cache = new WeatherCache(subRoot);
                var loader = new HistoryLoader(new FakeArchive { FailAfter = 0 }, cache);
                var analytical = new AnalyticalCache(subRoot);
                var engine = new RankingEngine(cache, loader, analytical);

                var cities = Enumerable.Range(0, cityCount).Select(i => new City(
                    10000 + i, $"City{i:000}", null, i % 2 == 0 ? "Poland" : "Portugal", i % 2 == 0 ? "PL" : "PT",
                    38 + (i % 20) * 1.1, -9 + (i / 5) * 2.0, i % 2 == 0 ? "Europe/Warsaw" : "Europe/Lisbon")).ToArray();

                // Build one template chunk per year to keep setup fast, store per city
                var templates = new Dictionary<int, ArchiveChunk>();
                for (var year = range.First - 1; year <= range.Last + 1; year++)
                {
                    var start = year == range.First - 1 ? CityHistory.UtcJanuary(year + 1) - 2 * 86400 : CityHistory.UtcJanuary(year);
                    var end = year == range.Last + 1 ? start + 2 * 86400 : CityHistory.UtcJanuary(year + 1);
                    templates[year] = Chunk(cities[0], start, end, utc => DesktopSample(utc, 0));
                }
                foreach (var city in cities)
                    foreach (var (year, template) in templates)
                        cache.Store(city, year, template, 100);

                var sw = Stopwatch.StartNew();
                engine.ComputeAllMonths(cities, range, window, useAnalyticalCache: false);
                var uncachedMs = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                var cold = engine.ComputeAllMonths(cities, range, window, useAnalyticalCache: true);
                var coldMs = sw.Elapsed.TotalMilliseconds;

                sw.Restart();
                var warm = engine.ComputeAllMonths(cities, range, window, useAnalyticalCache: true);
                var warmMs = sw.Elapsed.TotalMilliseconds;

                True(cold.All(c => c.Complete && !c.FromCache), "Cold run computes all cities");
                True(warm.All(c => c.Complete && c.FromCache), "Warm run hits analytical cache for all cities");

                var diskKiB = analytical.DiskBytes() / 1024.0;
                var speedup = warmMs > 0 ? uncachedMs / warmMs : 0;
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{cityCount,3} cities ({range.Count}y): uncached={uncachedMs,7:0.0} ms | cold+store={coldMs,7:0.0} ms | warm={warmMs,6:0.0} ms ({speedup,5:0.0}x faster) | analytics-v1={diskKiB,5:0.0} KiB"));
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    private static void CheckRankingsMapUi(MainWindow window, string screenshots)
    {
        var tabs = Control<TabControl>(window, "DashboardTabs");
        var rankingsTab = Control<TabItem>(window, "RankingsTab");
        tabs.SelectedItem = rankingsTab;
        window.UpdateLayout();

        Click(window, "BulkRunButton");
        Pump(() => Control<DataGrid>(window, "BulkTable").Items.Count == 4 &&
                   Control<Button>(window, "BulkRunButton").IsEnabled,
            () => Control<TextBlock>(window, "BulkStatus").Text);

        var table = Control<DataGrid>(window, "BulkTable");
        Equal(4, table.Items.Count, "Rankings table shows all 4 cached cities");

        // Linked selection: select first row in table and verify selected bar updates
        table.SelectedIndex = 0;
        window.UpdateLayout();
        var selectedBar = Control<TextBlock>(window, "BulkSelectedInfo");
        True(selectedBar.Text.Contains("ERA5 grid"), "Selected city bar displays ERA5 grid provenance");

        // Capture Dark theme Split view (window enters RankingsTab in Dark theme)
        Snapshot(window, Path.Combine(screenshots, "rankings-map-dark.png"));

        // Switch to Light theme and capture
        Click(window, "ThemeButton");
        window.UpdateLayout();
        Snapshot(window, Path.Combine(screenshots, "rankings-map-light.png"));

        // Filter check: search "War" -> 1 city; invalid min -> inline error; clear -> 4 cities
        Control<TextBox>(window, "BulkFilterText").Text = "War";
        Equal(1, table.Items.Count, "Text filter narrows linked rankings and map");
        Control<TextBox>(window, "BulkMinFilter").Text = "abc";
        Equal(Visibility.Visible, Control<TextBlock>(window, "BulkFilterError").Visibility,
            "Invalid numeric filter shows inline validation error");
        Click(window, "BulkClearFiltersButton");
        Equal(Visibility.Collapsed, Control<TextBlock>(window, "BulkFilterError").Visibility,
            "Clear filters removes validation error");
        Equal(4, table.Items.Count, "Clear filters restores all cached cities");

        // Month switch updates immediately from cached 12-month aggregates without running async job
        var previousCaption = Control<TextBlock>(window, "BulkStatus").Text;
        Control<ComboBox>(window, "MonthPicker").SelectedIndex = 0; // January
        True(Control<TextBlock>(window, "BulkStatus").Text.Contains("January") &&
             Control<TextBlock>(window, "BulkStatus").Text != previousCaption,
            "Changing month updates Rankings and Map immediately from 12-month aggregates");
        Control<ComboBox>(window, "MonthPicker").SelectedIndex = 6; // Restore July

        // Constrained width stacked split layout snapshot (Light theme)
        var prevWidth = window.Width;
        window.Width = 780;
        window.UpdateLayout();
        Snapshot(window, Path.Combine(screenshots, "rankings-map-narrow.png"));
        window.Width = prevWidth;
        window.UpdateLayout();

        // Restore Dark theme for subsequent restart check
        Click(window, "ThemeButton");
        window.UpdateLayout();

        // Render isolated #26 spatial grid feasibility prototype PNG
        RenderSpatialGridPrototype(Path.Combine(screenshots, "grid-prototype.png"));
    }

    private static void RenderSpatialGridPrototype(string outputPath)
    {
        const int width = 760;
        const int height = 460;
        var box = new GeoBoundingBox(48.0, 56.0, 12.0, 26.0);
        var cells = SpatialGridFeasibility.SampleGridCenters(box, 0.25);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(231, 240, 248)), null, new Rect(0, 0, width, height));
            var minX = GeoProjection.Project(box.MaxLat, box.MinLon).X;
            var maxX = GeoProjection.Project(box.MaxLat, box.MaxLon).X;
            var minY = GeoProjection.Project(box.MaxLat, box.MinLon).Y;
            var maxY = GeoProjection.Project(box.MinLat, box.MinLon).Y;

            const double pad = 34;
            var plotW = width - pad * 2;
            var plotH = height - pad * 2 - 24;
            double MapX(double nx) => pad + (nx - minX) / (maxX - minX) * plotW;
            double MapY(double ny) => pad + (ny - minY) / (maxY - minY) * plotH;

            foreach (var (lat, lon) in cells)
            {
                var isSea = lat > 54.4 && lon is >= 14.0 and <= 20.5;
                var isMissing = Math.Abs(lat - 50.0) < 0.01 && Math.Abs(lon - 19.0) < 0.01;
                var (x0, y0) = GeoProjection.Project(lat + 0.125, lon - 0.125);
                var (x1, y1) = GeoProjection.Project(lat - 0.125, lon + 0.125);
                var rect = new Rect(MapX(x0), MapY(y0), Math.Max(1, MapX(x1) - MapX(x0)), Math.Max(1, MapY(y1) - MapY(y0)));

                if (isSea) continue;
                if (isMissing)
                {
                    dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                        new Pen(Brushes.Gray, 0.4), rect);
                    continue;
                }
                // Synthetic elevation/latitude July mean temperature gradient
                var mountain = lat < 49.6 ? -4.5 : 0;
                var temp = 22.0 - (lat - 48.0) * 0.75 + mountain + Math.Sin(lon * 0.4) * 0.8;
                var color = NumericCells.MapTemperatureColor(temp);
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(205, color.R, color.G, color.B)),
                    new Pen(new SolidColorBrush(Color.FromArgb(45, 30, 41, 59)), 0.35), rect);
            }

            var title = new FormattedText("Prototype (#26): Synthetic 0.25° ERA5 Discrete Grid (Central Europe — Sea & Missing Masked)",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12, Brushes.Black, 1.0);
            dc.DrawText(title, new Point(pad, 10));
            var footer = new FormattedText("Diagnostic prototype only (not production UI) · Discrete 0.25° cells (~28×17 km) · No sparse-city interpolation",
                CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10, Brushes.DimGray, 1.0);
            dc.DrawText(footer, new Point(pad, height - 22));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(outputPath);
        encoder.Save(stream);
    }
}

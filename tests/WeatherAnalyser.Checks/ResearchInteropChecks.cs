using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static void ResearchInteropChecks(string root)
    {
        Directory.CreateDirectory(root);
        ManifestAndBoundedDecompressionChecks(Path.Combine(root, "manifests"));
        ProductVersionConsistencyChecks(Path.Combine(root, "versioning"));
        VersionedManifestAndSourceIdentityChecks(Path.Combine(root, "manifest-v2"));
        TabularAndSvgExportChecks(Path.Combine(root, "exports"));
        RankingExportProvenanceChecks(Path.Combine(root, "ranking-provenance"));
        UnifiedExportPipelineChecks(Path.Combine(root, "export-pipeline"));
        StabilityAndProviderDiagnosticsChecks(Path.Combine(root, "stability-provider"));
        ParquetAndCliChecks(Path.Combine(root, "parquet-cli"));
        AlternativeProviderAndBiasChecks(Path.Combine(root, "providers"));
    }

    private static void ManifestAndBoundedDecompressionChecks(string root)
    {
        Directory.CreateDirectory(root);
        var range = new YearRange(2025, 2025);
        var window = new LocalWindow(new(17, 0), new(19, 0));
        var climate = ClimateAnalysis.Calculate(Fixture(Warsaw, range), range, window);
        var saved = new SavedAnalysis(range, range, window, [climate], 6, Warsaw.Id, 20,
            TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 0, 35);

        // Save v3 with embedded manifest and round-trip
        var v3Path = Path.Combine(root, "v3.weatheranalysis");
        AnalysisStore.Save(v3Path, saved);
        var loaded = AnalysisStore.Read(v3Path);
        True(loaded.Manifest is not null && loaded.Manifest.IsValid(), "Saved v3 analysis embeds a valid manifest");
        Equal(1, loaded.Manifest!.Cities.Length, "Manifest records all cities");
        Equal(Warsaw.Id, loaded.Manifest.Cities[0].CityId, "Manifest records city identity");
        Equal("ERA5", loaded.Manifest.Cities[0].Dataset?.Model, "Manifest records dataset model");

        // Standalone JSON manifest round-trip
        var jsonPath = Path.Combine(root, "analysis.manifest.json");
        loaded.Manifest.SaveJson(jsonPath);
        var loadedManifest = AnalysisManifest.ReadJson(jsonPath);
        Equal(loaded.Manifest.AppVersion, loadedManifest.AppVersion, "Manifest JSON round-trips app version");
        Equal(loaded.Manifest.Cities[0].ValidTemperatureDays, loadedManifest.Cities[0].ValidTemperatureDays,
            "Manifest JSON round-trips coverage counts");

        // BoundedReadStream rejects gzip bomb / oversized decompressed payload
        var bombPath = Path.Combine(root, "bomb.weatheranalysis");
        using (var fs = File.Create(bombPath))
        using (var gz = new GZipStream(fs, CompressionLevel.SmallestSize))
        {
            var payload = Encoding.UTF8.GetBytes("{\"Version\":3,\"Padding\":\"" + new string('A', 65536) + "\"}");
            gz.Write(payload);
        }
        var rejected = false;
        try { AnalysisStore.Read(bombPath, maxDecompressedBytes: 8192); }
        catch (InvalidDataException) { rejected = true; }
        True(rejected, "AnalysisStore.Read rejects payloads exceeding maxDecompressedBytes");
    }

    private static void TabularAndSvgExportChecks(string root)
    {
        Directory.CreateDirectory(root);
        var range = new YearRange(2025, 2025);
        var window = new LocalWindow(new(17, 0), new(19, 0));
        var climate = ClimateAnalysis.Calculate(Fixture(Warsaw, range), range, window);
        var saved = new SavedAnalysis(range, range, window, [climate], 6, Warsaw.Id, 20,
            TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 0, 35);
        var manifest = AnalysisManifest.From(saved);

        // Table with an explicit missing value (null/NaN) to verify missingness != 0
        var customTable = new ExportTable("Monthly Summary",
        [
            new("City"),
            new("Mean", "°C", true),
            new("Rain", "mm", true)
        ],
        [
            ["Warsaw, Mazovia, Poland", 18.25, null],
            ["Lisbon, Portugal", double.NaN, 0.0]
        ]);

        // CSV round-trip
        var csvPath = Path.Combine(root, "summary.csv");
        TabularExport.WriteCsv(csvPath, customTable, manifest);
        var (headers, rows) = TabularExport.ReadCsv(csvPath);
        Equal("Mean (°C)", headers[1], "CSV header includes unit");
        Equal("Warsaw, Mazovia, Poland", rows[0][0], "CSV preserves quoted city name with commas");
        Equal("18.25", rows[0][1], "CSV preserves numeric value");
        Equal("", rows[0][2], "CSV emits missing null as empty string, not 0");
        Equal("", rows[1][1], "CSV emits NaN as empty string, not 0");
        Equal("0", rows[1][2], "CSV preserves valid zero precipitation");

        // XLSX round-trip
        var xlsxPath = Path.Combine(root, "summary.xlsx");
        TabularExport.WriteXlsx(xlsxPath, [customTable], manifest);
        var sheets = TabularExport.ReadXlsx(xlsxPath);
        True(sheets.ContainsKey("Monthly Summary") && sheets.ContainsKey("Metadata"),
            "XLSX contains data sheet and Metadata sheet");
        var dataRows = sheets["Monthly Summary"];
        Equal("Mean (°C)", dataRows[0][1], "XLSX header includes unit");
        Equal("18.25", dataRows[1][1], "XLSX preserves numeric cell");
        Equal(null, dataRows[1][2], "XLSX omits missing null cell rather than writing 0");
        Equal(null, dataRows[2][1], "XLSX omits NaN cell rather than writing 0");
        Equal("0", dataRows[2][2], "XLSX preserves valid zero cell");

        // SVG export well-formedness & missing-value line break
        var svg = SvgChartExport.RenderLineChart(
            "Daily Mean Temperature",
            "2025 · 17:00–19:00 local",
            "°C",
            [new SvgSeries("Warsaw", "#006DAB", [(1, 2.0), (2, double.NaN), (3, 14.5), (4, 19.0)])],
            [(1, "Jan"), (4, "Apr")]);
        var svgPath = Path.Combine(root, "chart.svg");
        SvgChartExport.SaveSvg(svgPath, svg);
        var doc = XDocument.Parse(File.ReadAllText(svgPath));
        Equal("svg", doc.Root?.Name.LocalName, "SVG export produces valid XML root");
        var pathData = doc.Descendants().First(e => e.Name.LocalName == "path").Attribute("d")!.Value;
        True(pathData.Split('M', StringSplitOptions.RemoveEmptyEntries).Length == 2,
            "SVG breaks line path across missing NaN observation");
    }

    private static void ParquetAndCliChecks(string root)
    {
        Directory.CreateDirectory(root);
        var cacheDir = Path.Combine(root, "cache");
        var cache = new WeatherCache(cacheDir);
        var range = new YearRange(2025, 2025);
        var missingUtc = Utc(2025, 7, 1, 15);
        var history = Fixture(Warsaw, range, utc => utc == missingUtc
            ? Sample(utc) with { Temperature = float.NaN, Code = -1 }
            : Sample(utc));
        foreach (var (year, chunk) in history.Chunks) cache.Store(Warsaw, year, chunk, 100);

        // Parquet round-trip with native nulls & metadata
        var parquetPath = Path.Combine(root, "warsaw.parquet");
        ParquetExport.WriteHourlyHistory(parquetPath, history, range);
        var read = ParquetExport.Read(parquetPath);
        Equal(8760L, read.RowCount, "Parquet exports all 8,760 hourly rows for 2025");
        Equal("WeatherAnalyser", read.CreatedBy, "Parquet records created_by");
        Equal("ERA5", read.Metadata["weatheranalyser.model"], "Parquet embeds dataset model metadata");
        var missingIndex = (int)((missingUtc - CityHistory.UtcJanuary(2025)) / 3600);
        Equal(null, read.Columns["temperature_2m_c"][missingIndex], "Parquet preserves NaN temperature as native null");
        Equal(null, read.Columns["weather_code"][missingIndex], "Parquet preserves missing weather code as native null");
        True(read.Columns["temperature_2m_c"][0] is double, "Parquet preserves finite temperature as double");

        // Mixed-type Parquet round-trip (UTF8 string + Int32 + Double with nulls)
        var mixedPath = Path.Combine(root, "mixed.parquet");
        ParquetExport.Write(mixedPath,
        [
            new ParquetColumn("city", ParquetPhysicalType.ByteArray, false, ["Warsaw", "Lisbon"], IsUtf8: true),
            new ParquetColumn("rank", ParquetPhysicalType.Int32, true, [1, null]),
            new ParquetColumn("temp", ParquetPhysicalType.Double, true, [null, 24.5])
        ]);
        var mixed = ParquetExport.Read(mixedPath);
        Equal("Warsaw", mixed.Columns["city"][0], "Parquet round-trips UTF-8 strings");
        Equal(null, mixed.Columns["rank"][1], "Parquet round-trips nullable Int32");
        Equal(24.5, mixed.Columns["temp"][1], "Parquet round-trips nullable Double");

        // Headless CLI integration test (if built alongside Checks)
        var cliDll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "WeatherAnalyser.Cli", "bin", "Debug", "net10.0", "weatheranalyser-cli.dll"));
        if (File.Exists(cliDll))
        {
            var outDir = Path.Combine(root, "cli-out");
            var psi = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(cliDll);
            psi.ArgumentList.Add("analyse");
            psi.ArgumentList.Add("--cities");
            psi.ArgumentList.Add(Warsaw.Id.ToString());
            psi.ArgumentList.Add("--years");
            psi.ArgumentList.Add("2025-2025");
            psi.ArgumentList.Add("--window");
            psi.ArgumentList.Add("17:00-19:00");
            psi.ArgumentList.Add("--out");
            psi.ArgumentList.Add(outDir);
            psi.ArgumentList.Add("--cache");
            psi.ArgumentList.Add(cacheDir);
            using var proc = Process.Start(psi)!;
            var stderr = proc.StandardError.ReadToEnd();
            True(proc.WaitForExit(15000) && proc.ExitCode == 0, $"CLI analyse succeeded. {stderr}");
            True(File.Exists(Path.Combine(outDir, "manifest.json")), "CLI wrote manifest.json");
            True(File.Exists(Path.Combine(outDir, "monthly-summary.csv")), "CLI wrote monthly-summary.csv");
            True(File.Exists(Path.Combine(outDir, "monthly-summary.xlsx")), "CLI wrote monthly-summary.xlsx");
            True(File.Exists(Path.Combine(outDir, $"city-{Warsaw.Id}.parquet")), "CLI wrote hourly Parquet");
        }
    }

    private static void AlternativeProviderAndBiasChecks(string root)
    {
        Directory.CreateDirectory(root);

        // 1. ParseArchive for ERA5-Land validates 0.1 deg identity and rejects all-null sea cells
        var start = Utc(2025, 7, 1, 0);
        var end = start + 24 * 3600L;
        var times = Enumerable.Range(0, 24).Select(i => start + i * 3600L).ToArray();
        var validJson = JsonSerializer.Serialize(new
        {
            latitude = 52.2,
            longitude = 21.0,
            elevation = 112.0,
            hourly_units = new { temperature_2m = "°C", precipitation = "mm", rain = "mm", snowfall = "cm", weather_code = "wmo code" },
            hourly = new
            {
                time = times,
                temperature_2m = Enumerable.Range(0, 24).Select(i => 15.0 + i * 0.5).ToArray(),
                precipitation = Enumerable.Repeat(0.0, 24).ToArray(),
                rain = Enumerable.Repeat(0.0, 24).ToArray(),
                snowfall = Enumerable.Repeat(0.0, 24).ToArray(),
                weather_code = Enumerable.Repeat(0, 24).ToArray()
            }
        });
        using (var doc = JsonDocument.Parse(validJson))
        {
            var chunk = OpenMeteoClient.ParseArchive(doc.RootElement, start, end, ArchiveProviderId.OpenMeteoEra5Land);
            Equal("ERA5-Land", chunk.Dataset.Model, "ERA5-Land parser records model identity");
            Equal(0.1, chunk.Dataset.ResolutionDegrees, "ERA5-Land parser records 0.1 deg resolution");
        }

        var seaMaskedJson = JsonSerializer.Serialize(new
        {
            latitude = 52.2,
            longitude = 21.0,
            elevation = 0.0,
            hourly_units = new { temperature_2m = "°C", precipitation = "mm", rain = "mm", snowfall = "cm", weather_code = "wmo code" },
            hourly = new
            {
                time = times,
                temperature_2m = Enumerable.Repeat<double?>(null, 24).ToArray(),
                precipitation = Enumerable.Repeat<double?>(null, 24).ToArray(),
                rain = Enumerable.Repeat<double?>(null, 24).ToArray(),
                snowfall = Enumerable.Repeat<double?>(null, 24).ToArray(),
                weather_code = Enumerable.Repeat<int?>(null, 24).ToArray()
            }
        });
        var seaRejected = false;
        using (var doc = JsonDocument.Parse(seaMaskedJson))
        {
            try { OpenMeteoClient.ParseArchive(doc.RootElement, start, end, ArchiveProviderId.OpenMeteoEra5Land); }
            catch (InvalidDataException) { seaRejected = true; }
        }
        True(seaRejected, "ERA5-Land parser rejects all-null sea-masked responses");
        Equal(1950, ArchiveProviderSpec.Era5Land.ArchiveStartYear,
            "ERA5-Land archive start year is 1950");
        Equal(1951, OpenMeteoArchiveAdapter.FirstSupportedYear(ArchiveProviderId.OpenMeteoEra5Land),
            "ERA5-Land enforces 1951 earliest complete local-time analysis year (needs 1950 UTC boundary)");

        // 2. Provider-isolated caches (era5-v2 vs era5-land-v1) never mix
        var era5Cache = new WeatherCache(root, provider: ArchiveProviderId.OpenMeteoEra5);
        var landCache = new WeatherCache(root, provider: ArchiveProviderId.OpenMeteoEra5Land);
        var range = new YearRange(2025, 2025);
        var era5History = Fixture(Warsaw, range, utc => DesktopSample(utc, 0));

        var landIdentity = DatasetIdentity.OpenMeteoEra5Land(52.2, 21.0, 212.0);
        var missingHour = Utc(2025, 7, 1, 12);
        var landChunks = era5History.Chunks.ToDictionary(
            pair => pair.Key,
            pair => new ArchiveChunk(
                pair.Value.StartUtc,
                pair.Value.Hours.Select((h, idx) =>
                    pair.Value.StartUtc + idx * 3600L == missingHour
                        ? h with { Temperature = float.NaN }
                        : h with { Temperature = h.Temperature + 1.5f }).ToArray(),
                landIdentity.Latitude, landIdentity.Longitude, landIdentity.Elevation, landIdentity));
        var landHistory = new CityHistory(Warsaw, landChunks);

        foreach (var (y, c) in era5History.Chunks) era5Cache.Store(Warsaw, y, c, 100);
        foreach (var (y, c) in landHistory.Chunks) landCache.Store(Warsaw, y, c, 100);

        Equal("ERA5", era5Cache.Read(Warsaw, 2025)!.Dataset.Model, "ERA5 cache returns ERA5 chunk");
        Equal("ERA5-Land", landCache.Read(Warsaw, 2025)!.Dataset.Model, "ERA5-Land cache returns ERA5-Land chunk");

        var wrongStoreRejected = false;
        try { era5Cache.Store(Warsaw, 2025, landChunks[2025], 100); }
        catch (InvalidDataException) { wrongStoreRejected = true; }
        True(wrongStoreRejected, "Storing ERA5-Land chunk into ERA5 cache is rejected");

        // Mixing providers inside one CityHistory fails CoversYear
        var mixedHistory = new CityHistory(Warsaw, new Dictionary<int, ArchiveChunk>
        {
            [2024] = era5History.Chunks[2024],
            [2025] = landHistory.Chunks[2025],
            [2026] = era5History.Chunks[2026]
        });
        True(!mixedHistory.CoversYear(2025), "CityHistory.CoversYear rejects mixed ERA5 and ERA5-Land chunks");

        // 3. Matched-observation bias comparison
        var bias = ProviderComparison.Compare(era5History, landHistory, range);
        Equal(8759, bias.HourlyTemperature.MatchedCount, "Bias comparison excludes the missing hour");
        True(Math.Abs(bias.HourlyTemperature.MeanBias - 1.5) < 1e-4, "Hourly temperature mean bias equals +1.5 C");
        True(Math.Abs(bias.HourlyTemperature.MeanAbsoluteError - 1.5) < 1e-4, "Hourly temperature MAE equals 1.5 C");
        True(Math.Abs(bias.HourlyTemperature.Rmse - 1.5) < 1e-4, "Hourly temperature RMSE equals 1.5 C");
        True(bias.HourlyTemperature.Correlation > 0.9999, "Hourly temperature correlation is ~1.0");
        Equal(200.0, bias.ElevationDeltaMeters, "Elevation delta reflects 212m - 12m = +200m");
        True(bias.GridDistanceKm > 0 && bias.GridDistanceKm < 10, "Haversine grid distance is physically accurate");

        // 4. CMIP6 climate projection identity is strictly separate from historical DatasetIdentity
        var cmip6 = new ClimateProjectionIdentity("Open-Meteo", "EC_Earth3P_HR", "ssp245", 52.23, 21.01, 0.25, "temperature_2m_mean:°C");
        Equal("ssp245", cmip6.ExperimentScenario, "CMIP6 scenario provenance is stored in a dedicated projection contract");

        // 5. #50 Provider hardening: start-year bounds, session isolation, download mismatch, analytical cache & optional groups
        var landLoader = new HistoryLoader(new FakeArchive { FailAfter = 0 }, landCache);
        var tooEarlyRejected = false;
        try { landLoader.Prepare([Warsaw], new YearRange(1950, 1955), []); }
        catch (ArgumentOutOfRangeException) { tooEarlyRejected = true; }
        True(tooEarlyRejected, "ERA5-Land HistoryLoader rejects 1950 (requires 1951+ for UTC boundary coverage)");

        // Session with ERA5 chunks does not leak into ERA5-Land HistoryLoader
        var isolatedRoot = Path.Combine(root, "session-isolation");
        var freshLandCache = new WeatherCache(isolatedRoot, provider: ArchiveProviderId.OpenMeteoEra5Land);
        var freshLandLoader = new HistoryLoader(new FakeArchive { FailAfter = 0 }, freshLandCache);
        var planWithEra5Session = freshLandLoader.Prepare([Warsaw], range, [era5History]);
        Equal(null, planWithEra5Session.CachedRange, "ERA5 in-memory session chunks never leak into ERA5-Land loader");

        // Download returning wrong provider is rejected with ArchiveDataMismatch
        var mismatchLoader = new HistoryLoader(new FakeArchive(), freshLandCache);
        var mismatchPlan = mismatchLoader.Prepare([Warsaw], range, []);
        var mismatchResult = mismatchLoader.LoadAsync(mismatchPlan, 10, null, CancellationToken.None).GetAwaiter().GetResult();
        True(mismatchResult.Errors.Any(e => e.Reason == HistoryFailureReason.ArchiveDataMismatch),
            "Downloading ERA5 chunk into ERA5-Land loader fails with ArchiveDataMismatch");
        Equal(0, freshLandCache.List().Count, "Mismatched provider chunk is never stored in target cache");

        // AnalyticalCache keeps ERA5 and ERA5-Land aggregates isolated on disk for the same city, range, and window
        var sharedAnalytical = new AnalyticalCache(root);
        var era5Engine = new RankingEngine(era5Cache, new HistoryLoader(new FakeArchive { FailAfter = 0 }, era5Cache), sharedAnalytical);
        var landEngine = new RankingEngine(landCache, landLoader, sharedAnalytical);
        var rankWindow = new LocalWindow(new(17, 0), new(19, 0));
        var era5Cold = era5Engine.ComputeAllMonths([Warsaw], range, rankWindow);
        var landCold = landEngine.ComputeAllMonths([Warsaw], range, rankWindow);
        True(era5Cold[0].Complete && !era5Cold[0].FromCache, "ERA5 cold ranking computes and caches");
        True(landCold[0].Complete && !landCold[0].FromCache, "ERA5-Land cold ranking computes and caches without colliding with ERA5");
        var era5Warm = era5Engine.ComputeAllMonths([Warsaw], range, rankWindow);
        var landWarm = landEngine.ComputeAllMonths([Warsaw], range, rankWindow);
        True(era5Warm[0].FromCache && landWarm[0].FromCache,
            "Both ERA5 and ERA5-Land hit AnalyticalCache simultaneously for the same city, range, and window");
        True(Math.Abs((landWarm[0].Months![6].MeanTemp!.Value - era5Warm[0].Months![6].MeanTemp!.Value) - 1.5) < 1e-4,
            "AnalyticalCache preserves distinct ERA5 vs ERA5-Land metric values (+1.5 C offset)");

        // OptionalWeatherLoader & adapter refuse unsupported optional groups on ERA5-Land without silent fallback
        var landOptLoader = new OptionalWeatherLoader(null, landCache);
        var landPlan = landLoader.Prepare([Warsaw], range, []);
        var optPlan = landOptLoader.Prepare(landPlan, [WeatherGroup.HumidityAndWind, WeatherGroup.SolarAndCloud], CancellationToken.None);
        Equal(0, optPlan.Requests.Count, "ERA5-Land plans zero optional requests for unsupported optional groups");
        Equal(null, landCache.ReadOptional(Warsaw, 2025, WeatherGroup.SolarAndCloud),
            "ERA5-Land cache returns null for unsupported optional group");

        using var dummyHttp = new System.Net.Http.HttpClient();
        var landAdapter = new OpenMeteoArchiveAdapter(new OpenMeteoClient(dummyHttp), ArchiveProviderId.OpenMeteoEra5Land);
        var optRejected = false;
        try { landAdapter.DownloadAsync(Warsaw, WeatherGroup.SolarAndCloud, start, end, CancellationToken.None).GetAwaiter().GetResult(); }
        catch (NotSupportedException) { optRejected = true; }
        True(optRejected, "OpenMeteoArchiveAdapter rejects unsupported optional groups for ERA5-Land");

        // Cancellation cleanly stops ERA5-Land LoadAsync
        using var cancelCts = new CancellationTokenSource();
        cancelCts.Cancel();
        var cancelledResult = mismatchLoader.LoadAsync(mismatchPlan, 10, null, cancelCts.Token).GetAwaiter().GetResult();
        True(cancelledResult.Cancelled, "Cancelled ERA5-Land LoadAsync reports Cancelled = true");

        // 6. #51 Preferences persistence + CLI --provider era5-land end-to-end & invalid provider error
        var prefStore = new PreferencesStore(Path.Combine(root, "prefs"));
        prefStore.Save(new UserPreferences(true, [Warsaw], Provider: ArchiveProviderSpec.ToCliKey(ArchiveProviderId.OpenMeteoEra5Land)));
        var loadedPref = prefStore.Read();
        True(ArchiveProviderSpec.TryParse(loadedPref.Provider, out var parsedPref) && parsedPref == ArchiveProviderId.OpenMeteoEra5Land,
            "PreferencesStore round-trips selected archive provider");

        var cliDll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "WeatherAnalyser.Cli", "bin", "Debug", "net10.0", "weatheranalyser-cli.dll"));
        if (File.Exists(cliDll))
        {
            var landOutDir = Path.Combine(root, "cli-era5-land-out");
            var psi = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(cliDll);
            psi.ArgumentList.Add("analyse");
            psi.ArgumentList.Add("--cities");
            psi.ArgumentList.Add(Warsaw.Id.ToString());
            psi.ArgumentList.Add("--years");
            psi.ArgumentList.Add("2025-2025");
            psi.ArgumentList.Add("--window");
            psi.ArgumentList.Add("17:00-19:00");
            psi.ArgumentList.Add("--provider");
            psi.ArgumentList.Add("era5-land");
            psi.ArgumentList.Add("--out");
            psi.ArgumentList.Add(landOutDir);
            psi.ArgumentList.Add("--cache");
            psi.ArgumentList.Add(root);
            using var proc = Process.Start(psi)!;
            var stderr = proc.StandardError.ReadToEnd();
            True(proc.WaitForExit(15000) && proc.ExitCode == 0, $"CLI analyse --provider era5-land succeeded. {stderr}");
            var cliManifest = AnalysisManifest.ReadJson(Path.Combine(landOutDir, "manifest.json"));
            Equal("ERA5-Land", cliManifest.Cities[0].Dataset?.Model, "CLI --provider era5-land manifest records ERA5-Land");
            var cliParquet = ParquetExport.Read(Path.Combine(landOutDir, $"city-{Warsaw.Id}.parquet"));
            Equal("ERA5-Land", cliParquet.Metadata["weatheranalyser.model"], "CLI --provider era5-land Parquet records ERA5-Land");

            // Invalid provider fails with exit code 1 and actionable message
            var badPsi = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            badPsi.ArgumentList.Add(cliDll);
            badPsi.ArgumentList.Add("cache");
            badPsi.ArgumentList.Add("list");
            badPsi.ArgumentList.Add("--provider");
            badPsi.ArgumentList.Add("unsupported-source");
            badPsi.ArgumentList.Add("--cache");
            badPsi.ArgumentList.Add(root);
            using var badProc = Process.Start(badPsi)!;
            var badErr = badProc.StandardError.ReadToEnd();
            True(badProc.WaitForExit(15000) && badProc.ExitCode == 1, "CLI rejects unsupported --provider with exit code 1");
            True(badErr.Contains("era5-land", StringComparison.OrdinalIgnoreCase), "CLI invalid provider error lists supported providers");
        }
    }

    private static void RankingExportProvenanceChecks(string root)
    {
        Directory.CreateDirectory(root);
        var cacheDir = Path.Combine(root, "cache");
        var cache = new WeatherCache(cacheDir);
        var loader = new HistoryLoader(new FakeArchive { FailAfter = 0 }, cache);
        var engine = new RankingEngine(cache, loader);

        // Deliberately divergent comparison (Warsaw, 2024, 17:00-19:00) vs ranking (Lisbon + Oslo, 2025, AllDay, July)
        var comparisonRange = new YearRange(2024, 2024);
        var comparisonWindow = new LocalWindow(new(17, 0), new(19, 0));
        var warsawComparison = ClimateAnalysis.Calculate(Fixture(Warsaw, comparisonRange), comparisonRange, comparisonWindow);
        var unrelatedComparison = new SavedAnalysis(comparisonRange, comparisonRange, comparisonWindow, [warsawComparison],
            0, Warsaw.Id, 20, TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 0, 35);
        var unrelatedManifest = AnalysisManifest.From(unrelatedComparison);

        var rankingRange = new YearRange(2025, 2025);
        var rankingWindow = new LocalWindow(default, default, AllDay: true);
        var lisbonHistory = Fixture(Lisbon, rankingRange, utc => DesktopSample(utc, 2));
        foreach (var (year, chunk) in lisbonHistory.Chunks) cache.Store(Lisbon, year, chunk, 100);
        // Oslo has only 2024 cached -> incomplete for 2025 ranking
        var osloPartial = Fixture(Oslo, new YearRange(2024, 2024), utc => DesktopSample(utc, 1));
        foreach (var (year, chunk) in osloPartial.Chunks) cache.Store(Oslo, year, chunk, 100);

        var computed = engine.ComputeAllMonths([Lisbon, Oslo], rankingRange, rankingWindow);
        var filter = new RankingFilterSpec(null, "Portugal", CompleteOnly: false, MinMetricValue: 10.0, MaxMetricValue: null);
        var snapshot = new RankingSnapshot(
            rankingRange,
            rankingWindow,
            MonthIndex: 6, // July
            SortMetric: "MeanTemp",
            SortAscending: false,
            Filter: filter,
            IsStale: false,
            Cities: computed.ToArray(),
            ComputedUtc: new DateTimeOffset(2026, 7, 1, 12, 0, 0, TimeSpan.Zero));

        // Mutate original array after snapshot capture to verify snapshot isolation
        computed[0] = new BulkRankingCity(Warsaw, false, null, null, FromCache: false);
        Equal(Lisbon.Id, snapshot.Cities[0].City.Id, "RankingSnapshot isolates captured cities from later mutation");

        // 1. Standalone ranking manifest round-trip (works with no comparison / offline rankings alone)
        var manifestPath = Path.Combine(root, "rankings.manifest.json");
        TabularExport.ExportRankingSnapshot(manifestPath, snapshot);
        var readManifest = RankingManifest.ReadJson(manifestPath);
        True(readManifest.IsValid(), "RankingManifest round-trips as valid");
        True(readManifest.Matches(snapshot), "RankingManifest matches captured RankingSnapshot");
        Equal(RankingManifest.Kind, readManifest.ManifestKind, "RankingManifest identifies kind as ranking");
        Equal(rankingRange, readManifest.Range, "RankingManifest records ranking period, not comparison period");
        Equal(rankingWindow, readManifest.Window, "RankingManifest records ranking window, not comparison window");
        Equal(7, readManifest.Month, "RankingManifest records 1-based ranking month (July = 7)");
        Equal(2, readManifest.Cities.Length, "RankingManifest records exact ranking cities");
        Equal(Lisbon.Id, readManifest.Cities[0].CityId, "RankingManifest first city is Lisbon");
        Equal(Oslo.Id, readManifest.Cities[1].CityId, "RankingManifest second city is Oslo");
        True(readManifest.Cities[0].Complete && !readManifest.Cities[1].Complete, "RankingManifest preserves completeness per city");
        True(!string.IsNullOrWhiteSpace(readManifest.Cities[0].SourceFingerprint), "RankingManifest records source fingerprint");
        True(readManifest.Cities.All(c => c.CityId != unrelatedManifest.Cities[0].CityId), "RankingManifest never leaks unrelated comparison city");

        // 2. CSV export provenance matches emitted rows exactly
        var csvPath = Path.Combine(root, "rankings.csv");
        TabularExport.ExportRankingSnapshot(csvPath, snapshot);
        var csvText = File.ReadAllText(csvPath, Encoding.UTF8);
        True(csvText.Contains("# Period: 2025-2025 | Window: All local hours | Month: 7", StringComparison.Ordinal),
            "Ranking CSV header records exact ranking period, window, and month");
        True(csvText.Contains("Lisbon", StringComparison.Ordinal) && csvText.Contains("Oslo", StringComparison.Ordinal),
            "Ranking CSV header records ranking cities");
        True(!csvText.Contains("Warsaw", StringComparison.Ordinal) && !csvText.Contains("2024-2024", StringComparison.Ordinal),
            "Ranking CSV header never leaks unrelated comparison metadata");
        var (_, csvRows) = TabularExport.ReadCsv(csvPath);
        Equal(readManifest.Cities.Length, csvRows.Count, "Ranking CSV row count matches RankingManifest cities");
        Equal(Lisbon.Location, csvRows[0][0], "Ranking CSV row 0 matches manifest city 0");
        Equal(Oslo.Location, csvRows[1][0], "Ranking CSV row 1 matches manifest city 1");

        // 3. XLSX export Metadata sheet matches emitted rows exactly
        var xlsxPath = Path.Combine(root, "rankings.xlsx");
        TabularExport.ExportRankingSnapshot(xlsxPath, snapshot);
        var sheets = TabularExport.ReadXlsx(xlsxPath);
        True(sheets.ContainsKey("Rankings") && sheets.ContainsKey("Metadata"), "Ranking XLSX has Rankings and Metadata sheets");
        var metaMap = sheets["Metadata"].Skip(1).ToDictionary(r => r[0] ?? "", r => r[1] ?? "", StringComparer.Ordinal);
        Equal("ranking", metaMap["Manifest Kind"], "XLSX Metadata identifies ranking manifest");
        Equal("2025-2025", metaMap["Period"], "XLSX Metadata period matches ranking snapshot");
        Equal("All local hours", metaMap["Local Window"], "XLSX Metadata window matches ranking snapshot");
        Equal("7", metaMap["Month"], "XLSX Metadata month matches ranking snapshot");
        Equal("No", metaMap["Stale Settings"], "XLSX Metadata records fresh settings");
        True(metaMap.ContainsKey($"City: {Lisbon.Location}") && metaMap.ContainsKey($"City: {Oslo.Location}"),
            "XLSX Metadata lists exact ranking cities");
        True(!metaMap.ContainsKey($"City: {Warsaw.Location}"), "XLSX Metadata never includes unrelated comparison city");
        Equal(readManifest.Cities.Length, sheets["Rankings"].Count - 1, "XLSX Rankings row count matches manifest");

        // 4. Stale snapshot flag is preserved in manifest & XLSX
        var staleSnapshot = snapshot with { IsStale = true };
        var staleXlsx = Path.Combine(root, "rankings-stale.xlsx");
        TabularExport.ExportRankingSnapshot(staleXlsx, staleSnapshot);
        var staleMeta = TabularExport.ReadXlsx(staleXlsx)["Metadata"].Skip(1)
            .ToDictionary(r => r[0] ?? "", r => r[1] ?? "", StringComparer.Ordinal);
        Equal("Yes", staleMeta["Stale Settings"], "Stale ranking snapshot is disclosed in exported metadata");

        // 5. Cancellation aborts export without writing a partial target file
        var cancelledPath = Path.Combine(root, "rankings-cancelled.xlsx");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = false;
        try { TabularExport.ExportRankingSnapshot(cancelledPath, snapshot, cts.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        True(cancelled, "Cancelled ranking export throws OperationCanceledException");
        True(!File.Exists(cancelledPath), "Cancelled ranking export leaves no partial output file");
    }

    private static void ProductVersionConsistencyChecks(string root)
    {
        Directory.CreateDirectory(root);
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var propsPath = Path.Combine(repoRoot, "Directory.Build.props");
        var wxsPath = Path.Combine(repoRoot, "packaging", "Package.wxs");

        var propsDoc = XDocument.Load(propsPath);
        var propsMajor = int.Parse(propsDoc.Descendants("ProductMajorVersion").First().Value.Trim(), System.Globalization.CultureInfo.InvariantCulture);
        var defaultPublic = $"{propsMajor}.0.0";
        var defaultMsi = $"{propsMajor + 1}.0.0";

        // 1. Core, WPF, and Directory.Build.props share one SemVer source of truth
        Equal(defaultPublic, ProductVersion.PublicVersion, "Core ProductVersion matches Directory.Build.props default");
        Equal(defaultPublic, ProductVersion.ReadPublicVersion(typeof(WeatherAnalyser.MainWindow).Assembly),
            "WPF assembly version matches Directory.Build.props default");
        True(!ProductVersion.PublicVersion.Contains("1.5.0", StringComparison.Ordinal),
            "Public product version no longer uses legacy dev 1.5.0");

        // 2. Monotonic MSI ProductVersion mapping upgrades cleanly over legacy dev 1.5.0
        Equal(defaultMsi, ProductVersion.MsiProductVersion, "Computed MSI version matches Directory.Build.props default");
        True(Version.Parse(ProductVersion.MsiProductVersion) > ProductVersion.LegacyDevMsiVersion,
            "MSI ProductVersion is strictly greater than legacy dev MSI 1.5.0");
        Equal("2.0.0", ProductVersion.ComputeMsiVersion("1.0.0"), "1.0.0 maps to MSI 2.0.0");
        Equal("2.0.0", ProductVersion.ComputeMsiVersion("1.0.0-rc.1+sha.abcdef1"), "Prerelease/build metadata strips cleanly for MSI version");
        Equal("2.0.1", ProductVersion.ComputeMsiVersion("1.0.1"), "1.0.1 maps to MSI 2.0.1");
        Equal("2.1.0", ProductVersion.ComputeMsiVersion("1.1.0"), "1.1.0 maps to MSI 2.1.0");
        Equal("3.0.0", ProductVersion.ComputeMsiVersion("2.0.0"), "2.0.0 maps to MSI 3.0.0");
        var wxsText = File.ReadAllText(wxsPath);
        True(wxsText.Contains("$(var.MsiProductVersion)", StringComparison.Ordinal) && !wxsText.Contains("\"1.5.0\"", StringComparison.Ordinal),
            "Package.wxs uses centralized MsiProductVersion instead of hard-coded 1.5.0");

        // 3. About summary & manifests emit centralized version
        var about = WeatherAnalyser.MainWindow.FormatAboutVersionSummary();
        True(about.Contains(ProductVersion.InformationalVersion, StringComparison.Ordinal),
            "About summary displays centralized InformationalVersion");
        True(about.Contains(ProductVersion.AssemblyVersion, StringComparison.Ordinal),
            "About summary displays AssemblyVersion");

        var range = new YearRange(2025, 2025);
        var window = new LocalWindow(new(17, 0), new(19, 0));
        var climate = ClimateAnalysis.Calculate(Fixture(Warsaw, range), range, window);
        var saved = new SavedAnalysis(range, range, window, [climate], 6, Warsaw.Id, 20,
            TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 0, 35);
        Equal(ProductVersion.PublicVersion, AnalysisManifest.From(saved).AppVersion,
            "AnalysisManifest defaults AppVersion to ProductVersion.PublicVersion");

        // 4. Desktop structured logs include AppVersion property
        var logDir = Path.Combine(root, "logs");
        using (var factory = WeatherAnalyser.DesktopLogging.Create(logDir))
        {
            var log = factory.CreateLogger("VersionCheck");
            Microsoft.Extensions.Logging.LoggerExtensions.LogInformation(log, "Version smoke entry");
        }
        var logFiles = Directory.GetFiles(logDir, "weather-*.jsonl");
        True(logFiles.Length >= 1, "DesktopLogging wrote structured JSONL file");
        var logContent = File.ReadAllText(logFiles[0]);
        True(logContent.Contains($"\"AppVersion\":\"{ProductVersion.InformationalVersion}\"", StringComparison.Ordinal),
            "Structured log entries include centralized AppVersion");

        // 5. CLI --version matches ProductVersion.InformationalVersion
        var cliDll = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "src", "WeatherAnalyser.Cli", "bin", "Debug", "net10.0", "weatheranalyser-cli.dll"));
        if (File.Exists(cliDll))
        {
            var psi = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(cliDll);
            psi.ArgumentList.Add("--version");
            using var proc = Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEnd().Trim();
            True(proc.WaitForExit(15000) && proc.ExitCode == 0, "CLI --version exits cleanly");
            Equal($"weatheranalyser-cli {ProductVersion.InformationalVersion}", stdout,
                "CLI --version matches centralized ProductVersion.InformationalVersion");
        }
    }

    private static void VersionedManifestAndSourceIdentityChecks(string root)
    {
        Directory.CreateDirectory(root);
        var range = new YearRange(2025, 2025);
        var window = new LocalWindow(new(17, 0), new(19, 0));
        var history = Fixture(Warsaw, range);
        var climate = ClimateAnalysis.Calculate(history, range, window);
        var saved = new SavedAnalysis(range, range, window, [climate], 6, Warsaw.Id, 20,
            TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 0, 35);

        // 1. Typed result-specific manifests (comparison, extremes, travel, comfort) + independent algorithm versions
        var comparison = AnalysisManifest.From(saved);
        Equal(AnalysisManifest.CurrentSchemaVersion, comparison.SchemaVersion, "Manifest uses current schema v2");
        Equal("comparison", comparison.ManifestKind, "Comparison manifest records kind");
        Equal(CalendarSemantics.Default, comparison.Calendar, "Manifest records explicit UTC/local calendar semantics");
        True(comparison.Algorithms.ExtremeValue >= 1 && comparison.Algorithms.Travel >= 1,
            "AlgorithmVersions tracks independent ExtremeValue and Travel versions");
        True(!string.IsNullOrWhiteSpace(comparison.Cities[0].SourceFingerprint),
            "Comparison manifest records content-based source fingerprint");

        var extremes = AnalysisManifest.ForExtremes(saved, heatwaveThresholdC: 30.0, heatwaveMinDays: 3);
        Equal("extremes", extremes.ManifestKind, "Extremes manifest records kind");
        Equal(30.0, extremes.Extremes?.HeatwaveThresholdC, "Extremes manifest records heatwave threshold");
        Equal(3, extremes.Extremes?.HeatwaveMinDays, "Extremes manifest records heatwave duration");

        var profile = new ComfortProfile(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            "Warm Evening",
            window,
            ComfortWindowMode.EveryHour,
            100,
            [new ComfortLevel(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Ideal",
                [new ComfortClause([new ComfortRule(ComfortVariable.Temperature, 18, 26)])])]);
        var travelSettings = new TravelSettings(7, new(2025, 6, 1), new(2025, 6, 15), 1, 5);
        var travelResult = new TravelResult(range, travelSettings, []);
        var travel = AnalysisManifest.ForTravel(saved, travelResult, profile);
        Equal("travel", travel.ManifestKind, "Travel manifest records kind");
        Equal(7, travel.Travel?.Settings.Length, "Travel manifest records trip length");
        Equal(profile.Name, travel.Travel?.ProfileName, "Travel manifest records comfort profile name");

        var comfortResult = new ComfortResult(profile, range, []);
        var comfort = AnalysisManifest.ForComfort(saved, comfortResult);
        Equal("comfort", comfort.ManifestKind, "Comfort manifest records kind");
        Equal(profile.Levels.Length, comfort.Comfort?.LevelCount, "Comfort manifest records profile level count");

        // Parameter change invalidates Matches against original SavedAnalysis
        var shiftedThreshold = comparison with { Threshold = 25.0 };
        True(!shiftedThreshold.Matches(saved), "Changed manifest threshold no longer matches original SavedAnalysis");

        // 2. Deterministic content-based fingerprints: invariant to file timestamp, sensitive to 1-hour mutation
        var cacheA = new WeatherCache(Path.Combine(root, "cacheA"));
        var cacheB = new WeatherCache(Path.Combine(root, "cacheB"));
        foreach (var (y, c) in history.Chunks)
        {
            cacheA.Store(Warsaw, y, c, 100);
            cacheB.Store(Warsaw, y, c, 100);
        }
        // Shift LastWriteTimeUtc on cacheB files to prove fingerprint ignores filesystem timestamps
        foreach (var file in Directory.GetFiles(Path.Combine(root, "cacheB"), "*.hours.gz", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        True(cacheA.TryInspectCompleteRange(Warsaw, range, out _, out var fpA), "cacheA inspects complete range");
        True(cacheB.TryInspectCompleteRange(Warsaw, range, out _, out var fpB), "cacheB inspects complete range");
        Equal(fpA, fpB, "Content-based cache fingerprint is identical across different directories and mtimes");

        var fpHistoryOriginal = SourceFingerprint.ForHistory(history, range);
        var mutatedHistory = Fixture(Warsaw, range, utc => utc == Utc(2025, 7, 1, 12)
            ? Sample(utc) with { Temperature = 41.25f } : Sample(utc));
        var fpHistoryMutated = SourceFingerprint.ForHistory(mutatedHistory, range);
        True(fpHistoryOriginal != fpHistoryMutated, "Mutating a single hourly observation changes SourceFingerprint");

        foreach (var (y, c) in mutatedHistory.Chunks) cacheB.Store(Warsaw, y, c, 100);
        True(cacheB.TryInspectCompleteRange(Warsaw, range, out _, out var fpBMutated), "cacheB inspects mutated range");
        True(fpA != fpBMutated, "Mutating a cached chunk changes WeatherCache content fingerprint");

        // 3. Legacy v1 manifest loads cleanly without fabricating v2 fields
        var legacyV1Path = Path.Combine(root, "legacy-v1.manifest.json");
        File.WriteAllText(legacyV1Path, """
            {
              "SchemaVersion": 1,
              "AppVersion": "1.5.0",
              "CreatedUtc": "2026-01-01T00:00:00Z",
              "Algorithms": { "Climate": 1, "Trends": 1, "Probability": 1, "Optional": 1, "Comfort": 1, "Extremes": 1, "Ranking": 1 },
              "RequestedRange": { "First": 2025, "Last": 2025 },
              "AvailableRange": { "First": 2025, "Last": 2025 },
              "Window": { "Start": "17:00:00", "End": "19:00:00", "AllDay": false },
              "CustomPeriod": false,
              "Month": 6,
              "BaselineId": 756135,
              "Threshold": 20,
              "Cities": [
                {
                  "CityId": 756135,
                  "Location": "Warsaw, Mazovia, Poland",
                  "CountryCode": "PL",
                  "Latitude": 52.23,
                  "Longitude": 21.01,
                  "TimeZone": "Europe/Warsaw",
                  "Dataset": null,
                  "ValidTemperatureDays": 365,
                  "ExpectedTemperatureDays": 365,
                  "ValidRainMonths": 12,
                  "ValidSnowMonths": 12,
                  "ValidWeatherHours": 8760
                }
              ],
              "OptionalGroups": [],
              "IncludesComfort": false
            }
            """);
        var loadedV1 = AnalysisManifest.ReadJson(legacyV1Path);
        Equal(1, loadedV1.SchemaVersion, "Legacy v1 manifest loads with SchemaVersion = 1");
        Equal(null, loadedV1.ManifestKind, "Legacy v1 manifest does not fabricate ManifestKind");
        Equal(null, loadedV1.Calendar, "Legacy v1 manifest does not fabricate CalendarSemantics");
        Equal(null, loadedV1.Cities[0].SourceFingerprint, "Legacy v1 manifest does not fabricate SourceFingerprint");

        // 4. Unsupported future schema versions are explicitly reported
        var futureManifestPath = Path.Combine(root, "future.manifest.json");
        File.WriteAllText(futureManifestPath, File.ReadAllText(legacyV1Path).Replace("\"SchemaVersion\": 1", "\"SchemaVersion\": 99"));
        string? futureError = null;
        try { AnalysisManifest.ReadJson(futureManifestPath); }
        catch (InvalidDataException ex) { futureError = ex.Message; }
        True(futureError is not null && futureError.Contains("Unsupported future", StringComparison.Ordinal) && futureError.Contains("99", StringComparison.Ordinal),
            "Future analysis manifest schema reports explicit version diagnostic");

        var futureSavedPath = Path.Combine(root, "future.weatheranalysis");
        using (var fs = File.Create(futureSavedPath))
        using (var gz = new GZipStream(fs, CompressionLevel.Fastest))
        {
            var payload = Encoding.UTF8.GetBytes("{\"Version\":99,\"Analysis\":null}");
            gz.Write(payload);
        }
        string? futureSavedError = null;
        try { AnalysisStore.Read(futureSavedPath); }
        catch (InvalidDataException ex) { futureSavedError = ex.Message; }
        True(futureSavedError is not null && futureSavedError.Contains("Unsupported future", StringComparison.Ordinal) && futureSavedError.Contains("99", StringComparison.Ordinal),
            "Future .weatheranalysis file reports explicit version diagnostic");

        // 5. Parquet rejects mixed dataset identities (including partial exports) and aligns metadata with row population
        var era5Chunk2024 = Chunk(Warsaw, CityHistory.UtcJanuary(2024), CityHistory.UtcJanuary(2025), Sample);
        var landIdentity = DatasetIdentity.OpenMeteoEra5Land(52.2, 21.0, 110);
        var landChunk2025 = new ArchiveChunk(CityHistory.UtcJanuary(2025),
            Chunk(Warsaw, CityHistory.UtcJanuary(2025), CityHistory.UtcJanuary(2026), Sample).Hours,
            landIdentity.Latitude, landIdentity.Longitude, landIdentity.Elevation, landIdentity);
        var mixedHistory = new CityHistory(Warsaw, new Dictionary<int, ArchiveChunk>
        {
            [2024] = era5Chunk2024,
            [2025] = landChunk2025
        });

        var mixedFullPath = Path.Combine(root, "mixed-full.parquet");
        var mixedFullRejected = false;
        try { ParquetExport.WriteHourlyHistory(mixedFullPath, mixedHistory, new YearRange(2024, 2025)); }
        catch (InvalidDataException) { mixedFullRejected = true; }
        True(mixedFullRejected && !File.Exists(mixedFullPath), "Parquet export rejects mixed dataset identities on full range");

        var mixedPartialPath = Path.Combine(root, "mixed-partial.parquet");
        var mixedPartialRejected = false;
        try { ParquetExport.WriteHourlyHistory(mixedPartialPath, mixedHistory, new YearRange(2023, 2025)); }
        catch (InvalidDataException) { mixedPartialRejected = true; }
        True(mixedPartialRejected && !File.Exists(mixedPartialPath), "Parquet export rejects mixed dataset identities on partial range");

        // Valid single-identity partial export embeds exact row population & content fingerprint
        var singlePartial = new CityHistory(Warsaw, new Dictionary<int, ArchiveChunk>
        {
            [2025] = Chunk(Warsaw, CityHistory.UtcJanuary(2025), CityHistory.UtcJanuary(2026), utc =>
                utc == Utc(2025, 7, 1, 12) ? Sample(utc) with { Temperature = float.NaN } : Sample(utc))
        });
        var partialPath = Path.Combine(root, "partial-valid.parquet");
        ParquetExport.WriteHourlyHistory(partialPath, singlePartial, new YearRange(2024, 2025));
        var partialRead = ParquetExport.Read(partialPath);
        Equal(8760L, partialRead.RowCount, "Partial Parquet emits exact present-year row count");
        Equal("8760", partialRead.Metadata["weatheranalyser.row_count"], "Parquet metadata row_count matches emitted rows");
        Equal("8759", partialRead.Metadata["weatheranalyser.valid_temperature_rows"], "Parquet metadata valid_temperature_rows matches non-null rows");
        Equal(ProductVersion.PublicVersion, partialRead.Metadata["weatheranalyser.app_version"], "Parquet metadata embeds centralized app_version");
        Equal(SourceFingerprint.ForHistory(singlePartial, new YearRange(2024, 2025)),
            partialRead.Metadata["weatheranalyser.source_fingerprint"],
            "Parquet metadata embeds deterministic content source_fingerprint");
    }

    private static void UnifiedExportPipelineChecks(string root)
    {
        Directory.CreateDirectory(root);
        var range = new YearRange(2025, 2025);
        var window = new LocalWindow(new(17, 0), new(19, 0));
        var warsawHist = Fixture(Warsaw, range, _ => new Hour(20.25f, 0f, 0f, 0f, 0));
        var lisbonHist = Fixture(Lisbon, range, _ => new Hour(27.5f, 0f, 0f, 0f, 0));
        var warsawClimate = ClimateAnalysis.Calculate(warsawHist, range, window);
        var lisbonClimate = ClimateAnalysis.Calculate(lisbonHist, range, window);

        // 1. Export current view (Rankings): filtered to Poland, sorted ascending, exact subset of visible columns
        var warsawBulk = new BulkRankingCity(Warsaw, true, warsawClimate.Months.Select(MonthlyRankingAggregate.From).ToArray(),
            warsawClimate.Dataset, FromCache: false, "fp-w");
        var lisbonBulk = new BulkRankingCity(Lisbon, true, lisbonClimate.Months.Select(MonthlyRankingAggregate.From).ToArray(),
            lisbonClimate.Dataset, FromCache: false, "fp-l");
        var filteredSnap = new RankingSnapshot(
            range, window, MonthIndex: 6, SortMetric: "MeanTemp", SortAscending: true,
            Filter: new RankingFilterSpec(null, "Poland", CompleteOnly: true, null, null),
            IsStale: false, Cities: [lisbonBulk, warsawBulk], ComputedUtc: DateTimeOffset.UtcNow);
        var rankCtx = new ExportContext("rankings", Ranking: filteredSnap,
            VisibleColumns: ["Rank", "City", "MeanTemp", "Rain", "Coverage"]);

        var rankCsv = Path.Combine(root, "rank-view.csv");
        ExportPipeline.Default.Execute(rankCsv, ExportScope.CurrentView, ExportFormat.Csv, rankCtx);
        var (headers, rows) = TabularExport.ReadCsv(rankCsv);
        Equal(5, headers.Length, "Current-view CSV emits exact visible columns");
        Equal("Mean (°C)", headers[2], "Current-view CSV preserves metric unit");
        Equal(1, rows.Count, "Current-view CSV emits only filtered country rows (Poland)");
        Equal(Warsaw.Location, rows[0][1], "Filtered row is Warsaw");
        Equal("20.25", rows[0][2], "Current-view CSV preserves raw numeric precision");
        Equal("0", rows[0][3], "Current-view CSV preserves valid zero precipitation");
        var currentManifestPath = Path.Combine(root, "rank-current.manifest.json");
        ExportPipeline.Default.Execute(currentManifestPath, ExportScope.CurrentView, ExportFormat.ManifestJson, rankCtx);
        Equal(Warsaw.Id, RankingManifest.ReadJson(currentManifestPath).Cities.Single().CityId,
            "Current-view manifest lists only the emitted city");
        var fullManifestPath = Path.Combine(root, "rank-full.manifest.json");
        ExportPipeline.Default.Execute(fullManifestPath, ExportScope.FullDataset, ExportFormat.ManifestJson, rankCtx);
        Equal(2, RankingManifest.ReadJson(fullManifestPath).Cities.Length, "Full-dataset manifest retains both cities");
        var emptyManifestPath = Path.Combine(root, "rank-empty.manifest.json");
        ExportPipeline.Default.Execute(emptyManifestPath, ExportScope.CurrentView, ExportFormat.ManifestJson,
            rankCtx with { DisplayedRankingCityIds = [] });
        Equal(0, RankingManifest.ReadJson(emptyManifestPath).Cities.Length, "An empty applied filter has an empty manifest population");

        var rankParquet = Path.Combine(root, "rank-view.parquet");
        ExportPipeline.Default.Execute(rankParquet, ExportScope.CurrentView, ExportFormat.Parquet, rankCtx);
        var pq = ParquetExport.Read(rankParquet);
        Equal(1L, pq.RowCount, "Current-view Parquet emits exact filtered row count");
        Equal(20.25, (double)pq.Columns["Mean (°C)"][0]!, "Current-view Parquet preserves raw double precision");
        Equal(0.0, (double)pq.Columns["Rain (mm)"][0]!, "Current-view Parquet preserves valid 0.0 rain");

        // 2. Research Package (.zip) across comparison + travel + comfort + hourly Parquet
        var saved = new SavedAnalysis(range, range, window, [warsawClimate, lisbonClimate], 6, Warsaw.Id, 20,
            TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 0, 35);
        var travelSettings = new TravelSettings(7, new(2000, 6, 1), new(2000, 6, 1), 1, 5);
        var travelResult = new TravelResult(range, travelSettings,
            [new TravelCandidate(Warsaw.Id, new(2000, 6, 1), 1, 1, 1, 100.0, null, null)]);
        var profile = new ComfortProfile(
            Guid.Parse("11111111-1111-1111-1111-111111111111"), "Evening", window, ComfortWindowMode.EveryHour, 100,
            [new ComfortLevel(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Good",
                [new ComfortClause([new ComfortRule(ComfortVariable.Temperature, 18, 28)])])]);
        var comfortResult = new ComfortResult(profile, range,
            [new ComfortCity(Warsaw.Id, [new ComfortDay(new(2025, 7, 1), 1, 2, 2)], warsawClimate.Dataset)]);

        var pkgCtx = new ExportContext("temperature", Analysis: saved, Histories: [warsawHist, lisbonHist],
            Travel: travelResult, Comfort: comfortResult);
        var pkgPath = Path.Combine(root, "research-package.zip");
        ExportPipeline.Default.Execute(pkgPath, ExportScope.ResearchPackage, ExportFormat.ResearchPackageZip, pkgCtx);
        using (var zip = ZipFile.OpenRead(pkgPath))
        {
            var names = zip.Entries.Select(e => e.FullName).ToHashSet(StringComparer.Ordinal);
            True(names.Contains("manifest.json"), "Research package contains manifest.json");
            True(names.Contains("workbook.xlsx"), "Research package contains workbook.xlsx");
            True(names.Contains("tables/monthly-summary.csv"), "Research package contains monthly-summary CSV");
            True(names.Contains("tables/travel-planner.csv"), "Research package contains travel-planner CSV");
            True(names.Contains("tables/comfort-daily.csv"), "Research package contains comfort-daily CSV");
            True(names.Contains($"data/city-{Warsaw.Id}.parquet"), "Research package contains Warsaw hourly Parquet");
            True(names.Contains($"data/city-{Lisbon.Id}.parquet"), "Research package contains Lisbon hourly Parquet");
        }

        // 3. Extensible IAnalyticalViewExporter contract for future discovery modules (#58-#61)
        var customPipeline = ExportPipeline.CreateDefault();
        customPipeline.Register(new CustomTestExporter());
        var customCsv = Path.Combine(root, "custom-module.csv");
        customPipeline.Execute(customCsv, ExportScope.CurrentView, ExportFormat.Csv,
            new ExportContext("custom-test", Analysis: saved));
        var (_, customRows) = TabularExport.ReadCsv(customCsv);
        Equal(1, customRows.Count, "Custom registered IAnalyticalViewExporter integrates cleanly");
        Equal("42.5", customRows[0][1], "Custom exporter preserves numeric precision");

        // 4. Cancellation leaves no partial file
        var cancelZip = Path.Combine(root, "cancelled-package.zip");
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var cancelled = false;
        try { ExportPipeline.Default.Execute(cancelZip, ExportScope.ResearchPackage, ExportFormat.ResearchPackageZip, pkgCtx, cts.Token); }
        catch (OperationCanceledException) { cancelled = true; }
        True(cancelled && !File.Exists(cancelZip), "Cancelled research package export leaves no partial file");
    }

    private sealed class CustomTestExporter : IAnalyticalViewExporter
    {
        public string ViewId => "custom-test";
        public string DisplayName => "Custom Test";
        public bool CanExport(ExportContext context, ExportScope scope) => true;
        public ExportTable[] BuildCurrentView(ExportContext context) =>
            [new ExportTable("Custom", [new("Label"), new("Score", "pts", true)], [["Alpha", 42.5]])];
        public ExportTable[] BuildFullDataset(ExportContext context) => BuildCurrentView(context);
    }

    private static void StabilityAndProviderDiagnosticsChecks(string root)
    {
        Directory.CreateDirectory(root);

        // 1. #58 ClimateStability: flat, alternating, trending, and missing-gap series
        var range5 = new YearRange(2021, 2025);
        var flatCity = SyntheticAllMonthCity(Warsaw, range5, (_, _, _) => 15.0);
        var flatSummary = ClimateStability.Calculate(flatCity, range5);
        Equal(0.0, flatSummary.Annual.InterannualSdC, "Flat series has 0 interannual SD");
        Equal(0.0, flatSummary.Annual.MeanAbsDayChangeC, "Flat series has 0 mean |ΔT|");
        Equal(0.0, flatSummary.Annual.AbruptChangeRatePercent, "Flat series has 0% abrupt changes");
        Equal(0, flatSummary.Annual.UncertainSpells, "Complete flat series has 0 uncertain spells");

        var altCity = SyntheticAllMonthCity(Warsaw, range5, (_, _, d) => d % 2 == 0 ? 10.0 : 20.0);
        var altSummary = ClimateStability.Calculate(altCity, range5);
        True(altSummary.Annual.MeanAbsDayChangeC is > 9.0, "Alternating 10/20 C series has mean |ΔT| ~ 10 C/day");
        True(altSummary.Annual.AbruptChangeRatePercent is > 95.0, "Alternating 10 C steps exceed 5 C abrupt threshold");

        // Missing-day gap breaks spells and increments UncertainSpells without bridging across missing day
        var gapRange = new YearRange(2023, 2025);
        var baseDays = SyntheticAllMonthCity(Warsaw, gapRange, (_, _, _) => 18.0);
        var julyWithGap = baseDays.Months[6] with
        {
            Days = baseDays.Months[6].Days.Where(d => d.Date != new DateOnly(2024, 7, 15)).ToArray()
        };
        var gapMonths = baseDays.Months.ToArray();
        gapMonths[6] = julyWithGap;
        var gapCity = baseDays with { Months = gapMonths };
        var gapSummary = ClimateStability.Calculate(gapCity, gapRange);
        var summerGap = gapSummary.Seasons.Single(s => s.Season == ClimateSeason.Summer);
        True(summerGap.UncertainSpells >= 1, "Missing day gap explicitly flags uncertain spells rather than bridging");
        Equal(2, summerGap.EligibleYears, "Missing day in 2024 summer excludes 2024 from complete eligible years");

        // Stability export handler integrates cleanly into ExportPipeline
        var stabCsv = Path.Combine(root, "stability.csv");
        ExportPipeline.Default.Execute(stabCsv, ExportScope.CurrentView, ExportFormat.Csv,
            new ExportContext("stability", Stability: [flatSummary]));
        var (stabHeaders, stabRows) = TabularExport.ReadCsv(stabCsv);
        Equal(5, stabRows.Count, "Stability export emits all 5 seasons (Annual + 4 seasons)");
        Equal("Interannual SD (°C)", stabHeaders[6], "Stability export preserves units");

        // 2. #52 Matched-provider diagnostics export & coverage adequacy
        var range1 = new YearRange(2025, 2025);
        var era5Hist = Fixture(Warsaw, range1, utc => DesktopSample(utc, 0));
        var landId = DatasetIdentity.OpenMeteoEra5Land(52.2, 21.0, 212.0);
        var landChunks = era5Hist.Chunks.ToDictionary(kv => kv.Key, kv => new ArchiveChunk(
            kv.Value.StartUtc,
            kv.Value.Hours.Select(h => h with { Temperature = h.Temperature + 1.5f }).ToArray(),
            landId.Latitude, landId.Longitude, landId.Elevation, landId));
        var landHist = new CityHistory(Warsaw, landChunks);
        var report = ProviderComparison.Compare(era5Hist, landHist, range1);
        True(report.CoverageAdequate, "Full matched year reports CoverageAdequate = true");
        True(report.InterpretationNote.Contains("not station observation truth", StringComparison.OrdinalIgnoreCase),
            "Provider diagnostic report explicitly distinguishes reanalysis disagreement from observation truth");

        var diagCsv = Path.Combine(root, "provider-diagnostics.csv");
        ExportPipeline.Default.Execute(diagCsv, ExportScope.CurrentView, ExportFormat.Csv,
            new ExportContext("provider-diagnostics", ProviderDiagnostics: report));
        var (_, diagRows) = TabularExport.ReadCsv(diagCsv);
        Equal(3, diagRows.Count, "Provider diagnostics export emits hourly temp, daily temp, and daily precip rows");
    }
}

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
        TabularAndSvgExportChecks(Path.Combine(root, "exports"));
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
        Equal(1950, OpenMeteoArchiveAdapter.FirstSupportedYear(ArchiveProviderId.OpenMeteoEra5Land),
            "ERA5-Land enforces 1950 earliest supported year");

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
    }
}

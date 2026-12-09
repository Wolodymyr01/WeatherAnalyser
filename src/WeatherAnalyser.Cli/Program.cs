using System.Globalization;
using System.Text.Json;
using WeatherAnalyser.Core;

namespace WeatherAnalyser.Cli;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }
        if (args[0] is "-v" or "--version" or "version")
        {
            Console.WriteLine($"weatheranalyser-cli {ProductVersion.InformationalVersion}");
            return 0;
        }

        try
        {
            var cacheDir = ReadOption(args, "--cache")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WeatherAnalyser");
            var provider = ParseProvider(ReadOption(args, "--provider"));
            return args[0].ToLowerInvariant() switch
            {
                "cache" when args.Length >= 2 && args[1].Equals("list", StringComparison.OrdinalIgnoreCase) => ListCache(cacheDir, provider),
                "analyse" => RunAnalyse(args, cacheDir, provider),
                "export-package" => RunExportPackage(args, cacheDir, provider),
                "compare-providers" => RunCompareProviders(args, cacheDir),
                "rank" => RunRank(args, cacheDir, provider),
                "export-parquet" => RunExportParquet(args, cacheDir, provider),
                _ => Fail($"Unknown command '{args[0]}'. Run with --help for usage.")
            };
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidDataException or IOException)
        {
            return Fail(exception.Message);
        }
    }

    private static int ListCache(string cacheDir, ArchiveProviderId provider)
    {
        var spec = ArchiveProviderSpec.For(provider);
        var cache = new WeatherCache(cacheDir, provider: provider);
        var cities = cache.List();
        Console.WriteLine($"Cached cities ({cities.Count}) for {spec.Model} in {cacheDir}:");
        foreach (var item in cities)
        {
            var from = item.FromUtc?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";
            var to = item.ToUtc?.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "—";
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {item.City.Id,8}  {item.City.Location,-36}  {from}..{to}  {item.Bytes / 1048576.0,6:0.00} MiB"));
        }
        return 0;
    }

    private static int RunAnalyse(string[] args, string cacheDir, ArchiveProviderId provider)
    {
        var idsRaw = RequireOption(args, "--cities");
        var years = ParseYears(RequireOption(args, "--years"));
        var window = ParseWindow(ReadOption(args, "--window") ?? "all");
        var outDir = RequireOption(args, "--out");
        Directory.CreateDirectory(outDir);

        var ids = idsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.Parse(s, CultureInfo.InvariantCulture)).Distinct().ToArray();
        if (ids.Length is < 1 or > 4) throw new ArgumentException("Specify 1 to 4 comma-separated city IDs.");

        var cache = new WeatherCache(cacheDir, provider: provider);
        var cachedMap = cache.List().ToDictionary(c => c.City.Id, c => c.City);
        var cities = ids.Select(id => cachedMap.TryGetValue(id, out var c)
            ? c : throw new InvalidDataException($"City ID {id} is not present in the local cache.")).ToArray();

        var loader = new HistoryLoader(new OfflineOnlyArchive(), cache);
        var plan = loader.Prepare(cities, years, []);
        if (plan.CachedRange is not { } available)
            throw new InvalidDataException($"No shared complete cached years available within {years}.");

        var climate = plan.Cached.Select(h => ClimateAnalysis.Calculate(h, available, window)).ToArray();
        var saved = new SavedAnalysis(years, available, window, climate, 0, climate[0].City.Id, 20,
            TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 0, 35);
        var manifest = AnalysisManifest.From(saved);

        manifest.SaveJson(Path.Combine(outDir, "manifest.json"));
        var table = TabularExport.BuildMonthlySummaryTable(climate, available, window);
        TabularExport.WriteCsv(Path.Combine(outDir, "monthly-summary.csv"), table, manifest);
        TabularExport.WriteXlsx(Path.Combine(outDir, "monthly-summary.xlsx"), [table], manifest);
        foreach (var history in plan.Cached)
            ParquetExport.WriteHourlyHistory(Path.Combine(outDir, $"city-{history.City.Id}.parquet"), history, available);

        Console.WriteLine($"Analysed {climate.Length} cities for {available} ({window}) -> {outDir}");
        return 0;
    }

    private static int RunExportPackage(string[] args, string cacheDir, ArchiveProviderId provider)
    {
        var idsRaw = RequireOption(args, "--cities");
        var years = ParseYears(RequireOption(args, "--years"));
        var window = ParseWindow(ReadOption(args, "--window") ?? "all");
        var outPath = RequireOption(args, "--out");

        var ids = idsRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.Parse(s, CultureInfo.InvariantCulture)).Distinct().ToArray();
        if (ids.Length is < 1 or > 4) throw new ArgumentException("Specify 1 to 4 comma-separated city IDs.");

        var cache = new WeatherCache(cacheDir, provider: provider);
        var cachedMap = cache.List().ToDictionary(c => c.City.Id, c => c.City);
        var cities = ids.Select(id => cachedMap.TryGetValue(id, out var c)
            ? c : throw new InvalidDataException($"City ID {id} is not present in the local cache.")).ToArray();

        var loader = new HistoryLoader(new OfflineOnlyArchive(), cache);
        var plan = loader.Prepare(cities, years, []);
        if (plan.CachedRange is not { } available)
            throw new InvalidDataException($"No shared complete cached years available within {years}.");

        var climate = plan.Cached.Select(h => ClimateAnalysis.Calculate(h, available, window)).ToArray();
        var saved = new SavedAnalysis(years, available, window, climate, 0, climate[0].City.Id, 20,
            TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 0, 35);
        var context = new ExportContext("temperature", Analysis: saved, Histories: plan.Cached);
        ExportPipeline.Default.Execute(outPath, ExportScope.ResearchPackage, ExportFormat.ResearchPackageZip, context);

        Console.WriteLine($"Exported research package for {climate.Length} cities ({available}, {window}) -> {outPath}");
        return 0;
    }

    private static int RunCompareProviders(string[] args, string cacheDir)
    {
        var cityId = int.Parse(RequireOption(args, "--city"), CultureInfo.InvariantCulture);
        var years = ParseYears(RequireOption(args, "--years"));
        var outPath = RequireOption(args, "--out");

        var era5Cache = new WeatherCache(cacheDir, provider: ArchiveProviderId.OpenMeteoEra5);
        var landCache = new WeatherCache(cacheDir, provider: ArchiveProviderId.OpenMeteoEra5Land);
        var city = era5Cache.List().FirstOrDefault(c => c.City.Id == cityId)?.City
            ?? landCache.List().FirstOrDefault(c => c.City.Id == cityId)?.City
            ?? throw new InvalidDataException($"City ID {cityId} is not present in either ERA5 or ERA5-Land cache.");

        var report = ProviderComparison.CompareCached(cacheDir, city, years);
        var format = Path.GetExtension(outPath).ToLowerInvariant() switch
        {
            ".xlsx" => ExportFormat.Xlsx,
            ".zip" => ExportFormat.ResearchPackageZip,
            ".json" => ExportFormat.ManifestJson,
            _ => ExportFormat.Csv
        };
        ExportPipeline.Default.Execute(outPath, ExportScope.CurrentView, format,
            new ExportContext("provider-diagnostics", ProviderDiagnostics: report, ResultManifest: ProviderComparison.BuildManifest(report)));

        Console.WriteLine($"Compared ERA5 vs ERA5-Land for {city.Location} ({years}, adequate={report.CoverageAdequate}) -> {outPath}");
        return 0;
    }

    private static int RunRank(string[] args, string cacheDir, ArchiveProviderId provider)
    {
        var years = ParseYears(RequireOption(args, "--years"));
        var window = ParseWindow(ReadOption(args, "--window") ?? "all");
        var month = int.Parse(ReadOption(args, "--month") ?? "7", CultureInfo.InvariantCulture);
        if (month is < 1 or > 12) throw new ArgumentException("--month must be 1..12.");
        var outPath = RequireOption(args, "--out");

        var cache = new WeatherCache(cacheDir, provider: provider);
        var cities = cache.List().Select(c => c.City).ToArray();
        var loader = new HistoryLoader(new OfflineOnlyArchive(), cache);
        var engine = new RankingEngine(cache, loader);
        var results = engine.ComputeAllMonths(cities, years, window);
        var snapshot = new RankingSnapshot(
            years,
            window,
            month - 1,
            "MeanTemp",
            SortAscending: false,
            new RankingFilterSpec(null, null, false, null, null),
            IsStale: false,
            results,
            DateTimeOffset.UtcNow);
        var format = outPath.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase) ? ExportFormat.Xlsx : ExportFormat.Csv;
        ExportPipeline.Default.Execute(outPath, ExportScope.FullDataset, format, new ExportContext("rankings", Ranking: snapshot));

        Console.WriteLine($"Ranked {results.Length} cached cities for month {month} ({years}) -> {outPath}");
        return 0;
    }

    private static int RunExportParquet(string[] args, string cacheDir, ArchiveProviderId provider)
    {
        var cityId = int.Parse(RequireOption(args, "--city"), CultureInfo.InvariantCulture);
        var years = ParseYears(RequireOption(args, "--years"));
        var outPath = RequireOption(args, "--out");
        var allowPartial = HasFlag(args, "--allow-partial");

        var cache = new WeatherCache(cacheDir, provider: provider);
        var city = cache.List().FirstOrDefault(c => c.City.Id == cityId)?.City
            ?? throw new InvalidDataException($"City ID {cityId} is not present in the local cache.");
        var loader = new HistoryLoader(new OfflineOnlyArchive(), cache);
        var plan = loader.Prepare([city], years, []);
        var history = plan.Cached.Single();
        var missingYears = Enumerable.Range(years.First, years.Count)
            .Where(year => !history.Chunks.ContainsKey(year))
            .ToArray();
        var complete = plan.CachedRange == years && missingYears.Length == 0;
        if (!complete && !allowPartial)
        {
            var detail = missingYears.Length > 0
                ? $"Missing cached years: {string.Join(", ", missingYears)}."
                : $"Cached range ({plan.CachedRange?.ToString() ?? "none"}) does not fully cover {years}.";
            throw new InvalidDataException(
                $"Incomplete cached coverage for {city.Location} ({years}). {detail} Pass --allow-partial to export available cached years with explicit coverage metadata.");
        }
        if (missingYears.Length == years.Count)
            throw new InvalidDataException($"No cached years available for {city.Location} within {years}.");

        var presentCount = years.Count - missingYears.Length;
        var extraMeta = new Dictionary<string, string>
        {
            ["weatheranalyser.partial_export"] = (!complete).ToString().ToLowerInvariant(),
            ["weatheranalyser.coverage_ratio"] = string.Create(CultureInfo.InvariantCulture, $"{(double)presentCount / years.Count:0.####}")
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        ParquetExport.WriteHourlyHistory(outPath, history, years, extraMeta);
        var suffix = complete ? "" : $" [PARTIAL: {presentCount}/{years.Count} years; missing {string.Join(",", missingYears)}]";
        Console.WriteLine($"Exported Parquet for {city.Location} ({years}){suffix} -> {outPath}");
        return 0;
    }

    private static ArchiveProviderId ParseProvider(string? text)
    {
        if (ArchiveProviderSpec.TryParse(text, out var id)) return id;
        throw new ArgumentException($"Unsupported --provider '{text}'. Supported providers: era5, era5-land.");
    }

    private static YearRange ParseYears(string text)
    {
        var parts = text.Split('-', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !int.TryParse(parts[0], CultureInfo.InvariantCulture, out var first) ||
            !int.TryParse(parts[1], CultureInfo.InvariantCulture, out var last) || last < first)
            throw new ArgumentException("Invalid --years format. Use FIRST-LAST (e.g. 2006-2025).");
        return new YearRange(first, last);
    }

    private static LocalWindow ParseWindow(string text)
    {
        if (text.Equals("all", StringComparison.OrdinalIgnoreCase))
            return new LocalWindow(default, default, AllDay: true);
        var parts = text.Split('-', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !TimeOnly.TryParseExact(parts[0], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !TimeOnly.TryParseExact(parts[1], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
            throw new ArgumentException("Invalid --window format. Use HH:mm-HH:mm or all.");
        return new LocalWindow(start, end);
    }

    private static string? ReadOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        return null;
    }

    private static bool HasFlag(string[] args, string name) =>
        args.Any(arg => arg.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static string RequireOption(string[] args, string name) =>
        ReadOption(args, name) ?? throw new ArgumentException($"Missing required option {name}.");

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"Error: {message}");
        return 1;
    }

    private static void PrintUsage()
    {
        Console.WriteLine($"""
            WeatherAnalyser Headless CLI {ProductVersion.PublicVersion} (offline research & export)

            Commands:
              --version
              cache list [--provider <era5|era5-land>] [--cache <dir>]
              analyse --cities <id1,id2> --years <first-last> [--window <HH:mm-HH:mm|all>] --out <dir> [--provider <era5|era5-land>] [--cache <dir>]
              export-package --cities <id1,id2> --years <first-last> [--window <HH:mm-HH:mm|all>] --out <file.zip> [--provider <era5|era5-land>] [--cache <dir>]
              compare-providers --city <id> --years <first-last> --out <file.csv|file.xlsx|file.zip|file.manifest.json> [--cache <dir>]
              rank --years <first-last> [--window <HH:mm-HH:mm|all>] [--month <1-12>] --out <file.csv|file.xlsx> [--provider <era5|era5-land>] [--cache <dir>]
              export-parquet --city <id> --years <first-last> --out <file.parquet> [--allow-partial] [--provider <era5|era5-land>] [--cache <dir>]
            """);
    }

    private sealed class OfflineOnlyArchive : IWeatherArchive
    {
        public Task<ArchiveChunk> DownloadAsync(City city, long start, long end, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("CLI operates strictly offline on cached archives.");
    }
}

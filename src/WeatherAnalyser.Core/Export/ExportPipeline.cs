using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace WeatherAnalyser.Core;

public enum ExportScope
{
    CurrentView,
    FullDataset,
    ResearchPackage
}

public enum ExportFormat
{
    Csv,
    Xlsx,
    Parquet,
    ManifestJson,
    ResearchPackageZip
}

/// <summary>
/// Immutable snapshot of analytical state captured before export execution (Issue #56).
/// Contains only Core domain types so desktop WPF, headless CLI, and tests share one typed pipeline.
/// </summary>
public sealed record ExportContext(
    string ActiveViewId,
    SavedAnalysis? Analysis = null,
    RankingSnapshot? Ranking = null,
    IReadOnlyList<CityHistory>? Histories = null,
    IReadOnlyList<CityTrend>? Trends = null,
    IReadOnlyList<EmpiricalPeriod>? Empirical = null,
    BacktestResult? Backtest = null,
    IReadOnlyDictionary<int, ExtremeSummary>? Extremes = null,
    TravelResult? Travel = null,
    ComfortResult? Comfort = null,
    IReadOnlyList<CityStabilitySummary>? Stability = null,
    ProviderBiasReport? ProviderDiagnostics = null,
    ClimateAnalogueResult? Analogues = null,
    IReadOnlyList<CityClimatePassport>? Passports = null,
    ClimateDiscoveryResult? Discovery = null,
    IReadOnlyList<string>? VisibleColumns = null,
    IReadOnlyDictionary<int, string>? CityNames = null,
    IReadOnlyList<int>? DisplayedRankingCityIds = null,
    AnalysisManifest? ResultManifest = null,
    IReadOnlyList<ExportTable>? DisplayedTables = null)
{
    public IReadOnlyDictionary<int, string> ResolveCityNames()
    {
        var map = new Dictionary<int, string>();
        if (CityNames is not null)
            foreach (var (k, v) in CityNames) map[k] = v;
        if (Analysis is not null)
            foreach (var c in Analysis.Cities) map.TryAdd(c.City.Id, c.City.Location);
        if (Ranking is not null)
            foreach (var c in Ranking.Cities) map.TryAdd(c.City.Id, c.City.Location);
        if (Histories is not null)
            foreach (var h in Histories) map.TryAdd(h.City.Id, h.City.Location);
        return map;
    }
}

/// <summary>
/// Reusable export handler contract for analytical views.
/// Subsequent feature modules (#58-#61) implement this interface and register with <see cref="ExportPipeline"/>.
/// </summary>
public interface IAnalyticalViewExporter
{
    string ViewId { get; }
    string DisplayName { get; }
    bool CanExport(ExportContext context, ExportScope scope);
    ExportTable[] BuildCurrentView(ExportContext context);
    ExportTable[] BuildFullDataset(ExportContext context);
}

public sealed class ExportPipeline
{
    private readonly List<IAnalyticalViewExporter> exporters = [];

    public static ExportPipeline Default { get; } = CreateDefault();

    public static ExportPipeline CreateDefault()
    {
        var pipeline = new ExportPipeline();
        pipeline.Register(new MonthlySummaryViewExporter());
        pipeline.Register(new RankingsViewExporter());
        pipeline.Register(new TrendsViewExporter());
        pipeline.Register(new ProbabilitiesViewExporter());
        pipeline.Register(new ExtremesViewExporter());
        pipeline.Register(new ComfortViewExporter());
        pipeline.Register(new TravelViewExporter());
        pipeline.Register(new OptionalWeatherViewExporter());
        pipeline.Register(new StabilityViewExporter());
        pipeline.Register(new ProviderDiagnosticsViewExporter());
        pipeline.Register(new ClimateAnaloguesViewExporter());
        pipeline.Register(new ClimatePassportViewExporter());
        pipeline.Register(new ClimateDiscoveryViewExporter());
        return pipeline;
    }

    public void Register(IAnalyticalViewExporter exporter)
    {
        if (exporters.Any(e => string.Equals(e.ViewId, exporter.ViewId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"An exporter for view '{exporter.ViewId}' is already registered.");
        exporters.Add(exporter);
    }

    public IAnalyticalViewExporter? FindExporter(string viewId) =>
        exporters.FirstOrDefault(e => string.Equals(e.ViewId, viewId, StringComparison.OrdinalIgnoreCase));

    public void Execute(
        string targetPath,
        ExportScope scope,
        ExportFormat format,
        ExportContext context,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var dir = Path.GetDirectoryName(Path.GetFullPath(targetPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        var isRankingContext = string.Equals(context.ActiveViewId, "rankings", StringComparison.OrdinalIgnoreCase)
            && context.Ranking is not null;
        var currentView = scope == ExportScope.CurrentView && format != ExportFormat.ResearchPackageZip;
        RankingManifest? rankingManifest = null;
        if (isRankingContext)
        {
            var cohort = RankingsViewExporter.Evaluate(context.Ranking!);
            var rows = currentView ? RankingsViewExporter.CurrentRows(context, cohort) : cohort.Cities;
            var snapshot = context.Ranking! with { Cities = rows.Select(row => row.Source).ToArray() };
            if (!currentView) snapshot = snapshot with { Filter = new(null, null, false, null, null) };
            rankingManifest = RankingManifest.From(snapshot, cohort: cohort);
        }
        var analysisManifest = isRankingContext ? null : context.ResultManifest ??
            (context.Analysis is { } analysis ? AnalysisManifest.From(analysis) : null);

        if (format == ExportFormat.ManifestJson)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rankingManifest is not null) { rankingManifest.SaveJson(targetPath); return; }
            if (analysisManifest is not null) { analysisManifest.SaveJson(targetPath); return; }
            throw new InvalidOperationException("No analysis or ranking snapshot is available to export a manifest.");
        }

        if (scope == ExportScope.ResearchPackage || format == ExportFormat.ResearchPackageZip)
        {
            WriteResearchPackageZip(targetPath, context, analysisManifest, rankingManifest, cancellationToken);
            return;
        }

        var tables = ResolveTables(scope, context, cancellationToken);
        if (tables.Length == 0)
            throw new InvalidOperationException($"No exportable data available for view '{context.ActiveViewId}' ({scope}).");

        cancellationToken.ThrowIfCancellationRequested();
        switch (format)
        {
            case ExportFormat.Csv:
                if (rankingManifest is not null) TabularExport.WriteCsv(targetPath, tables[0], rankingManifest);
                else TabularExport.WriteCsv(targetPath, tables[0], analysisManifest);
                break;

            case ExportFormat.Xlsx:
                if (rankingManifest is not null) TabularExport.WriteXlsx(targetPath, tables, rankingManifest);
                else TabularExport.WriteXlsx(targetPath, tables, analysisManifest);
                break;

            case ExportFormat.Parquet:
                WriteTableAsParquet(targetPath, tables[0], analysisManifest, rankingManifest);
                break;

            default:
                throw new NotSupportedException($"Unsupported export format '{format}'.");
        }
    }

    private ExportTable[] ResolveTables(ExportScope scope, ExportContext context, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (scope == ExportScope.CurrentView)
        {
            if (context.DisplayedTables is { Count: > 0 } tables) return tables.ToArray();
            var exporter = FindExporter(context.ActiveViewId);
            return exporter is not null && exporter.CanExport(context, scope)
                ? exporter.BuildCurrentView(context)
                : [];
        }

        // FullDataset: collect active domain first, then all other populated analytical domains
        var list = new List<ExportTable>();
        var active = FindExporter(context.ActiveViewId);
        if (active is not null && active.CanExport(context, ExportScope.FullDataset))
            list.AddRange(active.BuildFullDataset(context));
        else if (context.DisplayedTables is { Count: > 0 } displayed)
            list.AddRange(displayed);

        // Do not mix unrelated comparison tables into a standalone ranking export
        if (context.Ranking is not null || context.ResultManifest is not null)
            return list.ToArray();

        foreach (var exporter in exporters)
        {
            token.ThrowIfCancellationRequested();
            if (ReferenceEquals(exporter, active)) continue;
            if (string.Equals(exporter.ViewId, "rankings", StringComparison.OrdinalIgnoreCase)) continue;
            if (exporter.CanExport(context, ExportScope.FullDataset))
                list.AddRange(exporter.BuildFullDataset(context));
        }
        return list.ToArray();
    }

    private void WriteResearchPackageZip(
        string targetPath,
        ExportContext context,
        AnalysisManifest? analysisManifest,
        RankingManifest? rankingManifest,
        CancellationToken cancellationToken)
    {
        var tables = ResolveTables(ExportScope.FullDataset, context, cancellationToken);
        if (tables.Length == 0 && (context.Histories is null || context.Histories.Count == 0))
            throw new InvalidOperationException("No analytical results or datasets are available for a research package.");

        var tempDir = Path.Combine(Path.GetTempPath(), "wa-pkg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (rankingManifest is not null)
                rankingManifest.SaveJson(Path.Combine(tempDir, "manifest.json"));
            else if (analysisManifest is not null)
                analysisManifest.SaveJson(Path.Combine(tempDir, "manifest.json"));

            if (tables.Length > 0)
            {
                var tablesDir = Path.Combine(tempDir, "tables");
                Directory.CreateDirectory(tablesDir);
                var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var table in tables)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var safe = SanitizeFileName(table.SheetName);
                    var unique = safe;
                    for (var suffix = 2; !usedNames.Add(unique); suffix++) unique = $"{safe}-{suffix}";
                    var csvPath = Path.Combine(tablesDir, $"{unique}.csv");
                    if (rankingManifest is not null) TabularExport.WriteCsv(csvPath, table, rankingManifest);
                    else TabularExport.WriteCsv(csvPath, table, analysisManifest);
                }

                var xlsxPath = Path.Combine(tempDir, "workbook.xlsx");
                if (rankingManifest is not null) TabularExport.WriteXlsx(xlsxPath, tables, rankingManifest);
                else TabularExport.WriteXlsx(xlsxPath, tables, analysisManifest);
            }

            if (context.Histories is { Count: > 0 } histories && context.Analysis is { } analysis)
            {
                var dataDir = Path.Combine(tempDir, "data");
                Directory.CreateDirectory(dataDir);
                foreach (var history in histories)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!analysis.Cities.Any(city => city.City.Id == history.City.Id)) continue;
                    ParquetExport.WriteHourlyHistory(
                        Path.Combine(dataDir, $"city-{history.City.Id}.parquet"),
                        history,
                        analysis.Available);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            WeatherCache.WriteAtomically(targetPath, stream =>
            {
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
                foreach (var file in Directory.GetFiles(tempDir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var rel = Path.GetRelativePath(tempDir, file).Replace('\\', '/');
                    var entry = zip.CreateEntry(rel, CompressionLevel.Fastest);
                    using var entryStream = entry.Open();
                    using var fs = File.OpenRead(file);
                    fs.CopyTo(entryStream);
                }
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                try { Directory.Delete(tempDir, recursive: true); }
                catch (IOException) { }
            }
        }
    }

    private static void WriteTableAsParquet(
        string path,
        ExportTable table,
        AnalysisManifest? analysisManifest,
        RankingManifest? rankingManifest)
    {
        var rowCount = table.Rows.Count;
        var columns = new List<ParquetColumn>(table.Columns.Count);
        for (var c = 0; c < table.Columns.Count; c++)
        {
            var col = table.Columns[c];
            var values = new object?[rowCount];
            var allInt = col.IsNumeric;
            for (var r = 0; r < rowCount; r++)
            {
                var raw = c < table.Rows[r].Length ? table.Rows[r][c] : null;
                if (raw is double d && !double.IsFinite(d)) raw = null;
                if (raw is float f && !float.IsFinite(f)) raw = null;
                values[r] = raw;
                if (raw is not null and not int) allInt = false;
            }

            if (col.IsNumeric && allInt)
                columns.Add(new ParquetColumn(col.FullHeader, ParquetPhysicalType.Int32, true, values));
            else if (col.IsNumeric)
                columns.Add(new ParquetColumn(col.FullHeader, ParquetPhysicalType.Double, true,
                    values.Select(v => v is null ? null : (object?)Convert.ToDouble(v, CultureInfo.InvariantCulture)).ToArray()));
            else
                columns.Add(new ParquetColumn(col.FullHeader, ParquetPhysicalType.ByteArray, true,
                    values.Select(v => v is null ? null : (object?)(Convert.ToString(v, CultureInfo.InvariantCulture) ?? "")).ToArray(),
                    IsUtf8: true));
        }

        var meta = new Dictionary<string, string>
        {
            ["weatheranalyser.app_version"] = ProductVersion.PublicVersion,
            ["weatheranalyser.table"] = table.SheetName,
            ["weatheranalyser.row_count"] = rowCount.ToString(CultureInfo.InvariantCulture)
        };
        if (rankingManifest is not null)
        {
            meta["weatheranalyser.manifest_kind"] = rankingManifest.ManifestKind;
            meta["weatheranalyser.period"] = $"{rankingManifest.Range.First}-{rankingManifest.Range.Last}";
            meta["weatheranalyser.month"] = rankingManifest.Month.ToString(CultureInfo.InvariantCulture);
            meta["weatheranalyser.sort_metric"] = rankingManifest.SortMetric;
            meta["weatheranalyser.manifest_json"] = JsonSerializer.Serialize(rankingManifest);
        }
        else if (analysisManifest is not null)
        {
            meta["weatheranalyser.manifest_kind"] = analysisManifest.ManifestKind ?? "comparison";
            meta["weatheranalyser.period"] = $"{analysisManifest.AvailableRange.First}-{analysisManifest.AvailableRange.Last}";
            meta["weatheranalyser.manifest_json"] = JsonSerializer.Serialize(analysisManifest);
        }
        ParquetExport.Write(path, columns, meta);
    }

    private static string SanitizeFileName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '-' or '_' ? char.ToLowerInvariant(ch) : '-');
        var cleaned = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(cleaned) ? "table" : cleaned;
    }
}

internal sealed class MonthlySummaryViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "temperature";
    public string DisplayName => "Monthly Summary";
    public bool CanExport(ExportContext context, ExportScope scope) => context.Analysis is { Cities.Length: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context) =>
        [TabularExport.BuildMonthlySummaryTable(context.Analysis!.Cities, context.Analysis.Available, context.Analysis.Window)];

    public ExportTable[] BuildFullDataset(ExportContext context) => BuildCurrentView(context);
}

internal sealed class RankingsViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "rankings";
    public string DisplayName => "Rankings";
    public bool CanExport(ExportContext context, ExportScope scope) => context.Ranking is { Cities.Length: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        return BuildTable(CurrentRows(context), context.VisibleColumns, "Rankings (Current View)");
    }

    internal static RankingEvaluatedCity[] CurrentRows(ExportContext context, RankingCohortResult? evaluated = null)
    {
        var cohort = evaluated ?? Evaluate(context.Ranking!);
        if (context.DisplayedRankingCityIds is { } displayed)
        {
            var byId = cohort.Cities.ToDictionary(row => row.Source.City.Id);
            return displayed.Select(id => byId[id]).ToArray();
        }
        var filter = context.Ranking!.Filter;
        return cohort.Cities.Where(c => filter.Matches(c.Source.City.Location, c.Source.City.Country,
            c.Coverage.IsComparable, c.MetricValue)).ToArray();
    }

    private static ExportTable[] BuildTable(RankingEvaluatedCity[] cities, IReadOnlyList<string>? visibleColumns, string name)
    {
        var allCols = new (string Key, ExportColumn Col, Func<RankingEvaluatedCity, object?> Get)[]
        {
            ("Rank", new("Rank", IsNumeric: true), c => c.Rank),
            ("City", new("City"), c => c.Source.City.Location),
            ("Country", new("Country"), c => c.Source.City.Country),
            ("Latitude", new("Latitude", "°", true), c => c.Source.City.Latitude),
            ("Longitude", new("Longitude", "°", true), c => c.Source.City.Longitude),
            ("MinTemp", new("Min", "°C", true), c => c.MinTemp),
            ("MeanTemp", new("Mean", "°C", true), c => c.MeanTemp),
            ("MaxTemp", new("Max", "°C", true), c => c.MaxTemp),
            ("TempSpread", new("Mean SD", "°C", true), c => c.TempSpread),
            ("Rain", new("Rain", "mm", true), c => c.Rain),
            ("Snow", new("Snowfall", "cm", true), c => c.Snow),
            ("Clear", new("Clear", "%", true), c => c.Clear),
            ("Coverage", new("Coverage"), c => c.Coverage.Status.ToString()),
            ("ValidCount", new("Valid Observations", IsNumeric: true), c => c.Coverage.ValidCount),
            ("ExpectedCount", new("Expected Observations", IsNumeric: true), c => c.Coverage.ExpectedCount),
            ("MatchedCount", new("Observations Used", IsNumeric: true), c => c.Coverage.MatchedCount),
            ("MatchedYears", new("Shared Years", IsNumeric: true), c => c.Coverage.MatchedYears)
        };

        var activeCols = visibleColumns is { Count: > 0 } vis
            ? vis.SelectMany(key => allCols.Where(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase))).ToArray()
            : allCols;
        if (activeCols.Length == 0) activeCols = allCols;

        var rows = cities.Select(c => activeCols.Select(col => col.Get(c)).ToArray()).ToArray();
        return [new ExportTable(name, activeCols.Select(c => c.Col).ToArray(), rows)];
    }

    public ExportTable[] BuildFullDataset(ExportContext context) =>
        BuildTable(Evaluate(context.Ranking!).Cities, null, "Rankings");

    internal static RankingCohortResult Evaluate(RankingSnapshot snapshot) =>
        RankingEngine.EvaluateCohort(snapshot.Cities, snapshot.MonthIndex, ParseMetric(snapshot.SortMetric), snapshot.SortAscending);

    private static RankingMetricKind ParseMetric(string field) => field switch
    {
        "MinTemp" => RankingMetricKind.MinTemp,
        "MaxTemp" => RankingMetricKind.MaxTemp,
        "TempSpread" => RankingMetricKind.TempSpread,
        "Rain" => RankingMetricKind.Rain,
        "Snow" => RankingMetricKind.Snow,
        "Clear" => RankingMetricKind.Clear,
        _ => RankingMetricKind.MeanTemp
    };
}

internal sealed class TrendsViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "trends";
    public string DisplayName => "Climate Trends";
    public bool CanExport(ExportContext context, ExportScope scope) => context.Trends is { Count: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        ExportColumn[] cols =
        [
            new("City"), new("Year", IsNumeric: true), new("Temperature", "°C", true),
            new("Anomaly", "°C", true), new("Rolling Mean", "°C", true),
            new("Valid Days", "days", true), new("Expected Days", "days", true)
        ];
        var rows = new List<object?[]>();
        foreach (var city in context.Trends!)
            foreach (var p in city.Series)
                rows.Add([city.City.Location, p.Year, p.Temperature, p.Anomaly, p.RollingTemperature, p.ValidDays, p.ExpectedDays]);
        return [new ExportTable("Climate Trends", cols, rows)];
    }

    public ExportTable[] BuildFullDataset(ExportContext context) => BuildCurrentView(context);
}

internal sealed class ProbabilitiesViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "probabilities";
    public string DisplayName => "Probabilities";
    public bool CanExport(ExportContext context, ExportScope scope) =>
        context.Empirical is { Count: > 0 } || context.Backtest is { Comparisons.Length: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        var tables = new List<ExportTable>();
        if (context.Empirical is { Count: > 0 } emp)
        {
            ExportColumn[] cols =
            [
                new("Month", IsNumeric: true), new("Segment", IsNumeric: true), new("Threshold", "°C", true),
                new("Day Observed", "%", true), new("Day CI Low", "%", true), new("Day CI High", "%", true),
                new("AnyDay Observed", "%", true), new("EveryDay Observed", "%", true),
                new("Block Years", "years", true)
            ];
            var rows = emp.Select(e => new object?[]
            {
                e.Month, e.Segment + 1, e.Threshold, e.Day.Percent, e.Day.Low95, e.Day.High95,
                e.Any.Percent, e.All.Percent, e.BlockYears
            }).ToArray();
            tables.Add(new ExportTable("Empirical Probabilities", cols, rows));
        }
        if (context.Backtest is { Comparisons.Length: > 0 } bt)
        {
            ExportColumn[] cols =
            [
                new("Event"), new("Model"), new("Outcomes", IsNumeric: true), new("Years", IsNumeric: true),
                new("Brier", IsNumeric: true), new("Normal Brier", IsNumeric: true),
                new("LogLoss", IsNumeric: true), new("Normal LogLoss", IsNumeric: true),
                new("Better Years vs Normal", IsNumeric: true), new("Matched Empirical Brier", IsNumeric: true),
                new("Matched Empirical Log Loss", IsNumeric: true), new("Better Years vs Empirical", IsNumeric: true),
                new("Brier Difference Low 95%", IsNumeric: true), new("Brier Difference High 95%", IsNumeric: true),
                new("Log Loss Difference Low 95%", IsNumeric: true), new("Log Loss Difference High 95%", IsNumeric: true)
            ];
            var rows = bt.Comparisons.Select(c => new object?[]
            {
                c.Event.ToString(), c.Model.ToString(), c.Candidate.Count, c.Years.Length,
                c.Candidate.Brier, c.Normal.Brier, c.Candidate.LogLoss, c.Normal.LogLoss, c.BetterYears,
                c.MatchedEmpirical?.Brier, c.MatchedEmpirical?.LogLoss, c.BetterEmpiricalYears,
                c.EmpiricalDifference?.BrierLow, c.EmpiricalDifference?.BrierHigh,
                c.EmpiricalDifference?.LogLossLow, c.EmpiricalDifference?.LogLossHigh
            }).ToArray();
            tables.Add(new ExportTable("Probability Backtest", cols, rows));
        }
        return tables.ToArray();
    }

    public ExportTable[] BuildFullDataset(ExportContext context) => BuildCurrentView(context);
}

internal sealed class ExtremesViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "extremes";
    public string DisplayName => "Extreme Weather";
    public bool CanExport(ExportContext context, ExportScope scope) => context.Extremes is { Count: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        ExportColumn[] cols =
        [
            new("City"), new("Year", IsNumeric: true), new("TXx", "°C", true), new("TNn", "°C", true),
            new("Rx1day", "mm", true), new("Rx5day", "mm", true),
            new("Longest Dry Spell", "days", true), new("Longest Wet Spell", "days", true),
            new("Heatwave Days", "days", true)
        ];
        var names = context.ResolveCityNames();
        var rows = new List<object?[]>();
        foreach (var (cityId, ex) in context.Extremes!)
        {
            var label = names.GetValueOrDefault(cityId, cityId.ToString(CultureInfo.InvariantCulture));
            foreach (var y in ex.Years)
                rows.Add([label, y.Year, y.Get(ExtremeMetric.TXx), y.Get(ExtremeMetric.TNn),
                    y.Get(ExtremeMetric.Rx1day), y.Get(ExtremeMetric.Rx5day),
                    y.Get(ExtremeMetric.CDD), y.Get(ExtremeMetric.CWD), y.Get(ExtremeMetric.HeatwaveDays)]);
        }
        return [new ExportTable("Extremes", cols, rows)];
    }

    public ExportTable[] BuildFullDataset(ExportContext context) => BuildCurrentView(context);
}

internal sealed class ComfortViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "comfort";
    public string DisplayName => "Comfort";
    public bool CanExport(ExportContext context, ExportScope scope) =>
        (context.Comfort ?? context.Analysis?.Comfort) is { Cities.Length: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        var comfort = context.Comfort ?? context.Analysis!.Comfort!;
        var names = context.ResolveCityNames();
        ExportColumn[] cols =
        [
            new("City"), new("Date"), new("Level Number", IsNumeric: true),
            new("Valid Hours", "hours", true), new("Expected Hours", "hours", true)
        ];
        var rows = new List<object?[]>();
        foreach (var city in comfort.Cities)
        {
            var label = names.GetValueOrDefault(city.CityId, city.CityId.ToString(CultureInfo.InvariantCulture));
            foreach (var d in city.Days)
                rows.Add([label, d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d.LevelNumber, d.ValidHours, d.ExpectedHours]);
        }
        return [new ExportTable("Comfort Daily", cols, rows)];
    }

    public ExportTable[] BuildFullDataset(ExportContext context) => BuildCurrentView(context);
}

internal sealed class TravelViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "travel";
    public string DisplayName => "Travel Planner";
    public bool CanExport(ExportContext context, ExportScope scope) => context.Travel is { Candidates.Length: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        var travel = context.Travel!;
        var names = context.ResolveCityNames();
        ExportColumn[] cols =
        [
            new("City"), new("Start"), new("Success Share", "%", true),
            new("Successes", IsNumeric: true), new("Matched Years", "years", true),
            new("Eligible Years", "years", true), new("CI Low 95%", "%", true), new("CI High 95%", "%", true)
        ];
        var rows = travel.Candidates.Select(c => new object?[]
        {
            names.GetValueOrDefault(c.CityId, c.CityId.ToString(CultureInfo.InvariantCulture)),
            c.Start.ToString("MM-dd", CultureInfo.InvariantCulture),
            c.Percent, c.Successes, c.Matched, c.Eligible, c.Low, c.High
        }).ToArray();
        var tables = new List<ExportTable> { new("Travel Planner", cols, rows) };
        if (travel.ShortlistComparisons is { Length: > 0 } pairs)
            tables.Add(TabularExport.BuildTravelPairwiseTable(pairs, names));
        return tables.ToArray();
    }

    public ExportTable[] BuildFullDataset(ExportContext context)
    {
        var tables = BuildCurrentView(context);
        if (context.Travel?.YearlyOutcomes is not { Count: > 0 } outcomes) return tables;
        var names = context.ResolveCityNames();
        return
        [
            .. tables,
            new("Eligible travel years",
                [new("City"), new("Start"), new("Start year", IsNumeric: true), new("Qualified")],
                outcomes.OrderBy(item => item.Key.Start).ThenBy(item => item.Key.CityId).SelectMany(item =>
                    item.Value.OrderBy(year => year.Key).Select(year => new object?[]
                    {
                        names.GetValueOrDefault(item.Key.CityId, item.Key.CityId.ToString(CultureInfo.InvariantCulture)),
                        item.Key.Start.ToString("MM-dd", CultureInfo.InvariantCulture), year.Key, year.Value
                    })).ToArray())
        ];
    }
}

internal sealed class OptionalWeatherViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "optional";
    public string DisplayName => "Optional Weather";
    public bool CanExport(ExportContext context, ExportScope scope) => context.Analysis?.Optional is { Length: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        var names = context.ResolveCityNames();
        ExportColumn[] cols =
        [
            new("Group"), new("Metric"), new("City"), new("Month", IsNumeric: true),
            new("Value", IsNumeric: true), new("Comparable Days", "days", true),
            new("Eligible Days", "days", true), new("Valid Observations", IsNumeric: true),
            new("Expected Observations", IsNumeric: true)
        ];
        var rows = new List<object?[]>();
        foreach (var group in context.Analysis!.Optional!)
            foreach (var s in group.Series)
            {
                var label = names.GetValueOrDefault(s.CityId, s.CityId.ToString(CultureInfo.InvariantCulture));
                foreach (var m in s.Months)
                    rows.Add([group.Group.ToString(), s.Metric.ToString(), label, m.Month, m.Value,
                        m.ComparableDays, m.EligibleDays, m.Observations.Valid, m.Observations.Expected]);
            }
        return [new ExportTable("Optional Weather", cols, rows)];
    }

    public ExportTable[] BuildFullDataset(ExportContext context) => BuildCurrentView(context);
}

internal sealed class StabilityViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "stability";
    public string DisplayName => "Climate Stability";
    public bool CanExport(ExportContext context, ExportScope scope) => context.Stability is { Count: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        ExportColumn[] cols =
        [
            new("City"), new("Season"), new("Eligible Years", "years", true), new("Expected Years", "years", true),
            new("Valid Days", "days", true), new("Consecutive Pairs", IsNumeric: true),
            new("Interannual SD", "°C", true), new("Mean |ΔT|", "°C/day", true),
            new("Median |ΔT|", "°C/day", true), new("P90 |ΔT|", "°C/day", true),
            new("Abrupt Change Share", "%", true), new("Mean Stable Spell", "days", true),
            new("Max Stable Spell", "days", true), new("Uncertain Spells", IsNumeric: true),
            new("Large Anomaly Share", "%", true), new("Expected Days", "days", true), new("Matched Days", "days", true)
        ];
        var rows = new List<object?[]>();
        foreach (var city in context.Stability!)
            foreach (var s in city.Seasons)
                rows.Add([city.City.Location, s.Season.ToString(), s.EligibleYears, s.ExpectedYears,
                    s.ValidDays, s.ConsecutivePairs, s.InterannualSdC, s.MeanAbsDayChangeC,
                    s.MedianAbsDayChangeC, s.P90AbsDayChangeC, s.AbruptChangeRatePercent,
                    s.MeanStableSpellDays, s.MaxStableSpellDays, s.UncertainSpells, s.LargeAnomalyRatePercent, s.ExpectedDays, s.MatchedDays]);
        return [new ExportTable("Climate Stability", cols, rows)];
    }

    public ExportTable[] BuildFullDataset(ExportContext context) => BuildCurrentView(context);
}

internal sealed class ProviderDiagnosticsViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "provider-diagnostics";
    public string DisplayName => "Provider Diagnostics";
    public bool CanExport(ExportContext context, ExportScope scope) => context.ProviderDiagnostics is not null;
    public ExportTable[] BuildCurrentView(ExportContext context) => [ProviderComparison.BuildExportTable(context.ProviderDiagnostics!)];
    public ExportTable[] BuildFullDataset(ExportContext context) => BuildCurrentView(context);
}

internal sealed class ClimateAnaloguesViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "analogues";
    public string DisplayName => "Climate Analogues";
    public bool CanExport(ExportContext context, ExportScope scope) => context.Analogues is { Matches.Length: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        var res = context.Analogues!;
        ExportColumn[] cols =
        [
            new("Rank", IsNumeric: true), new("City"), new("Reference City"), new("Season"),
            new("Distance", IsNumeric: true), new("Comparable"), new("Status")
        ];
        var rows = res.Matches.Select(m => new object?[]
        {
            m.Rank, m.City.Location, res.ReferenceCity.Location, res.Season.ToString(),
            m.Distance, m.IsComparable ? "Yes" : "No", m.StatusReason
        }).ToArray();
        return [new ExportTable("Climate Analogues", cols, rows)];
    }

    public ExportTable[] BuildFullDataset(ExportContext context) =>
    [
        .. BuildCurrentView(context),
        new("Distance contributions", [new("City"), new("Feature"), new("Unit"), new("Reference value", IsNumeric: true),
            new("Candidate value", IsNumeric: true), new("Difference", IsNumeric: true), new("Contribution share", "%", true)],
            context.Analogues!.Matches.SelectMany(match => match.Contributions.Select(item => new object?[]
            {
                match.City.Location, item.Feature.ToString(), item.Unit, item.ReferenceValue, item.CandidateValue,
                item.Delta, item.ContributionSharePercent
            })).ToArray())
    ];
}

internal sealed class ClimatePassportViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "passport";
    public string DisplayName => "Climate Passport";
    public bool CanExport(ExportContext context, ExportScope scope) => context.Passports is { Count: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        ExportColumn[] cols =
        [
            new("City"), new("Season"), new("Min Temp", "°C", true), new("Mean Temp", "°C", true),
            new("Max Temp", "°C", true), new("Rain", "mm", true), new("Snowfall", "cm", true),
            new("Clear Sky", "%", true), new("Humidity", "%", true), new("Sunshine", "hours/day", true),
            new("Trend", "°C/decade", true),
            new("Interannual SD", "°C", true), new("Mean |ΔT|", "°C/day", true),
            new("Comfort days", "days", true), new("Matched comfort days", "days", true)
        ];
        var rows = new List<object?[]>();
        foreach (var p in context.Passports!)
            foreach (var s in p.Seasons)
                rows.Add([p.City.Location, s.Season.ToString(), s.MinTempC, s.MeanTempC, s.MaxTempC,
                    s.TotalRainMm, s.TotalSnowCm, s.ClearSkyPercent, s.HumidityPercent, s.SunshineHoursPerDay, s.TrendPerDecadeC,
                    s.InterannualSdC, s.MeanAbsDayChangeC, s.ComfortDays, s.MatchedComfortDays]);
        return [new ExportTable("Climate Passport", cols, rows)];
    }

    public ExportTable[] BuildFullDataset(ExportContext context) =>
    [
        .. BuildCurrentView(context),
        new("Passport context", [new("City"), new("Provenance"), new("Record high", "°C", true),
            new("Record low", "°C", true), new("Heaviest daily precipitation", "mm", true)],
            context.Passports!.Select(item => new object?[] { item.City.Location, item.ProvenanceNote, item.RecordHighTXxC,
                item.RecordLowTNnC, item.MaxOneDayPrecipMm }).ToArray())
    ];
}

internal sealed class ClimateDiscoveryViewExporter : IAnalyticalViewExporter
{
    public string ViewId => "discovery";
    public string DisplayName => "Climate Discovery";
    public bool CanExport(ExportContext context, ExportScope scope) => context.Discovery is { Candidates.Length: > 0 };

    public ExportTable[] BuildCurrentView(ExportContext context)
    {
        var res = context.Discovery!;
        ExportColumn[] cols =
        [
            new("Rank", IsNumeric: true), new("City"), new("Score", "0-100", true),
            new("Pareto Optimal"), new("Passed Constraints"), new("Status")
        ];
        var rows = res.Candidates.Select(c => new object?[]
        {
            c.Rank, c.City.Location, c.WeightedScore,
            c.IsParetoOptimal ? "Yes" : "No", c.PassedConstraints ? "Yes" : "No", c.StatusReason
        }).ToArray();
        return [new ExportTable("Climate Discovery", cols, rows)];
    }

    public ExportTable[] BuildFullDataset(ExportContext context) =>
    [
        .. BuildCurrentView(context),
        new("Criterion scores", [new("City"), new("Criterion"), new("Value", IsNumeric: true),
            new("Score", "0–100", true)], context.Discovery!.Candidates.SelectMany(candidate =>
                candidate.RawValues.Select(row => new object?[]
                {
                    candidate.City.Location, row.Key.ToString(), row.Value,
                    candidate.NormalizedScores.TryGetValue(row.Key, out var score) ? score : null
                })).ToArray())
    ];
}

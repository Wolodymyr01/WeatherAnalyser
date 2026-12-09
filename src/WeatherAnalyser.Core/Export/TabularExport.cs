using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace WeatherAnalyser.Core;

public sealed record ExportColumn(string Header, string? Unit = null, bool IsNumeric = false)
{
    public string FullHeader => string.IsNullOrWhiteSpace(Unit) ? Header : $"{Header} ({Unit})";
}

public sealed record ExportTable(string SheetName, IReadOnlyList<ExportColumn> Columns, IReadOnlyList<object?[]> Rows);

public static class TabularExport
{
    private static readonly Encoding Utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public static ExportTable BuildMonthlySummaryTable(IReadOnlyList<ClimateCity> cities, YearRange range, LocalWindow window)
    {
        ExportColumn[] columns =
        [
            new("City"),
            new("Country"),
            new("Month", IsNumeric: true),
            new("Daily Min Mean", "°C", true),
            new("Daily Mean", "°C", true),
            new("Daily Max Mean", "°C", true),
            new("Daily Mean SD", "°C", true),
            new("Rain Mean", "mm", true),
            new("Snowfall Mean", "cm", true),
            new("Clear Sky Share", "%", true),
            new("Valid Temp Days", "days", true),
            new("Expected Temp Days", "days", true)
        ];

        var rows = new List<object?[]>();
        foreach (var city in cities)
        {
            foreach (var month in city.Months)
            {
                var agg = MonthlyRankingAggregate.From(month);
                rows.Add(
                [
                    city.City.Location,
                    city.City.Country,
                    agg.Month,
                    agg.MinTemp,
                    agg.MeanTemp,
                    agg.MaxTemp,
                    agg.TempSpread,
                    agg.Rain,
                    agg.Snow,
                    agg.Clear,
                    agg.ValidTempDays,
                    agg.ExpectedTempDays
                ]);
            }
        }
        return new ExportTable("Monthly Summary", columns, rows);
    }

    public static ExportTable BuildRankingTable(RankingSnapshot snapshot) =>
        BuildRankingTable(snapshot.Cities, snapshot.MonthIndex);

    public static ExportTable BuildRankingTable(IReadOnlyList<BulkRankingCity> cities, int monthIndex)
    {
        ExportColumn[] columns =
        [
            new("City"),
            new("Country"),
            new("Latitude", "°", true),
            new("Longitude", "°", true),
            new("Coverage"),
            new("Min", "°C", true),
            new("Mean", "°C", true),
            new("Max", "°C", true),
            new("Mean SD", "°C", true),
            new("Rain", "mm", true),
            new("Snowfall", "cm", true),
            new("Clear", "%", true)
        ];

        var rows = new List<object?[]>();
        foreach (var item in cities)
        {
            var m = item.Complete && item.Months is not null && (uint)monthIndex < (uint)item.Months.Length
                ? item.Months[monthIndex] : null;
            rows.Add(
            [
                item.City.Location,
                item.City.Country,
                item.City.Latitude,
                item.City.Longitude,
                item.Complete ? "Complete" : "Incomplete period",
                m?.MinTemp,
                m?.MeanTemp,
                m?.MaxTemp,
                m?.TempSpread,
                m?.Rain,
                m?.Snow,
                m?.Clear
            ]);
        }
        return new ExportTable("Rankings", columns, rows);
    }

    public static ExportTable BuildTravelPairwiseTable(
        IReadOnlyList<TravelPairwiseComparison> comparisons,
        IReadOnlyDictionary<int, string> cityNames)
    {
        ExportColumn[] columns =
        [
            new("Reference City"),
            new("Reference Start"),
            new("Candidate City"),
            new("Candidate Start"),
            new("Shared Years", "years", true),
            new("Reference Eligible", "years", true),
            new("Candidate Eligible", "years", true),
            new("Reference Share", "%", true),
            new("Candidate Share", "%", true),
            new("Difference", "pp", true),
            new("CI Low 95%", "pp", true),
            new("CI High 95%", "pp", true),
            new("Block Years", "years", true),
            new("Bootstrap Seed", IsNumeric: true),
            new("Bootstrap Draws", IsNumeric: true),
            new("Assessment")
        ];

        var rows = comparisons.Select(c => new object?[]
        {
            cityNames.GetValueOrDefault(c.ReferenceCityId, c.ReferenceCityId.ToString(CultureInfo.InvariantCulture)),
            c.ReferenceStart.ToString("MM-dd", CultureInfo.InvariantCulture),
            cityNames.GetValueOrDefault(c.CandidateCityId, c.CandidateCityId.ToString(CultureInfo.InvariantCulture)),
            c.CandidateStart.ToString("MM-dd", CultureInfo.InvariantCulture),
            c.SharedYears,
            c.ReferenceEligibleYears,
            c.CandidateEligibleYears,
            c.ReferencePercent,
            c.CandidatePercent,
            c.DifferencePercent,
            c.Low95,
            c.High95,
            c.BlockYears,
            c.BootstrapSeed,
            c.BootstrapDraws,
            c.Status.ToString()
        }).ToArray();

        return new ExportTable("Travel Pairwise", columns, rows);
    }

    public static void WriteCsv(string path, ExportTable table, AnalysisManifest? manifest = null)
    {
        WeatherCache.WriteAtomically(path, stream =>
        {
            using var writer = new StreamWriter(stream, Utf8Bom, leaveOpen: true);
            WriteCsvTo(writer, table, manifest);
        });
    }

    public static void WriteCsv(string path, ExportTable table, RankingManifest? manifest)
    {
        WeatherCache.WriteAtomically(path, stream =>
        {
            using var writer = new StreamWriter(stream, Utf8Bom, leaveOpen: true);
            WriteCsvTo(writer, table, manifest);
        });
    }

    public static void WriteCsvTo(TextWriter writer, ExportTable table, AnalysisManifest? manifest = null)
    {
        if (manifest is not null)
        {
            writer.WriteLine($"# WeatherAnalyser Export | Schema v{manifest.SchemaVersion} | App {manifest.AppVersion} | Created {manifest.CreatedUtc:O}");
            writer.WriteLine($"# Period: {manifest.AvailableRange.First}-{manifest.AvailableRange.Last} | Window: {manifest.Window}");
            foreach (var city in manifest.Cities)
            {
                var ds = city.Dataset is { } d
                    ? $"{d.Provider}/{d.Model} ({d.ResolutionDegrees:0.##} deg, {d.Latitude:0.00},{d.Longitude:0.00}, {d.Elevation:0}m)"
                    : "Unknown dataset";
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"# City: {city.Location} | Dataset: {ds} | ValidTempDays: {city.ValidTemperatureDays}/{city.ExpectedTemperatureDays}"));
            }
        }

        WriteCsvRows(writer, table);
    }

    public static void WriteCsvTo(TextWriter writer, ExportTable table, RankingManifest? manifest)
    {
        if (manifest is not null)
        {
            var direction = manifest.SortAscending ? "Ascending" : "Descending";
            writer.WriteLine($"# WeatherAnalyser Ranking Export | Schema v{manifest.SchemaVersion} | App {manifest.AppVersion} | Created {manifest.CreatedUtc:O}");
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"# Period: {manifest.Range.First}-{manifest.Range.Last} | Window: {manifest.Window} | Month: {manifest.Month} | Sort: {manifest.SortMetric} ({direction}) | Stale: {(manifest.Stale ? "true" : "false")}"));
            if (manifest.Filter is { HasActiveFilter: true } filter)
            {
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"# Filter: Search={filter.SearchText ?? ""} | Country={filter.Country ?? ""} | CompleteOnly={filter.CompleteOnly} | Min={filter.MinMetricValue?.ToString("G", CultureInfo.InvariantCulture) ?? ""} | Max={filter.MaxMetricValue?.ToString("G", CultureInfo.InvariantCulture) ?? ""}"));
            }
            foreach (var city in manifest.Cities)
            {
                var ds = city.Dataset is { } d
                    ? $"{d.Provider}/{d.Model} ({d.ResolutionDegrees:0.##} deg, {d.Latitude:0.00},{d.Longitude:0.00}, {d.Elevation:0}m)"
                    : "Unknown dataset";
                writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"# City: {city.Location} | Complete: {(city.Complete ? "true" : "false")} | Dataset: {ds} | ValidTempDays: {city.ValidTemperatureDays}/{city.ExpectedTemperatureDays}"));
            }
        }

        WriteCsvRows(writer, table);
    }

    private static void WriteCsvRows(TextWriter writer, ExportTable table)
    {
        writer.WriteLine(string.Join(',', table.Columns.Select(c => EscapeCsv(c.FullHeader))));
        foreach (var row in table.Rows)
        {
            var fields = new string[table.Columns.Count];
            for (var i = 0; i < table.Columns.Count; i++)
            {
                var value = i < row.Length ? row[i] : null;
                fields[i] = FormatCsvCell(value);
            }
            writer.WriteLine(string.Join(',', fields));
        }
    }

    public static (string[] Headers, List<string[]> Rows) ReadCsv(string path)
    {
        var lines = File.ReadAllLines(path, Encoding.UTF8)
            .Where(line => !line.StartsWith('#') && !string.IsNullOrEmpty(line))
            .ToArray();
        if (lines.Length == 0) return ([], []);
        var headers = ParseCsvLine(lines[0]);
        var rows = lines.Skip(1).Select(ParseCsvLine).ToList();
        return (headers, rows);
    }

    public static void WriteXlsx(string path, IReadOnlyList<ExportTable> tables, AnalysisManifest? manifest = null)
    {
        if (tables.Count == 0) throw new ArgumentException("At least one table is required.", nameof(tables));
        var allSheets = new List<ExportTable>(tables);
        if (manifest is not null) allSheets.Add(BuildMetadataSheet(manifest));
        WriteXlsxSheets(path, allSheets);
    }

    public static void WriteXlsx(string path, IReadOnlyList<ExportTable> tables, RankingManifest? manifest)
    {
        if (tables.Count == 0) throw new ArgumentException("At least one table is required.", nameof(tables));
        var allSheets = new List<ExportTable>(tables);
        if (manifest is not null) allSheets.Add(BuildRankingMetadataSheet(manifest));
        WriteXlsxSheets(path, allSheets);
    }

    public static void ExportRankingSnapshot(string path, RankingSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var manifest = RankingManifest.From(snapshot);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (path.EndsWith(".manifest.json", StringComparison.OrdinalIgnoreCase) || ext == ".json")
        {
            cancellationToken.ThrowIfCancellationRequested();
            manifest.SaveJson(path);
            return;
        }
        var table = BuildRankingTable(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        if (ext == ".xlsx") WriteXlsx(path, [table], manifest);
        else WriteCsv(path, table, manifest);
    }

    private static void WriteXlsxSheets(string path, IReadOnlyList<ExportTable> allSheets)
    {
        WeatherCache.WriteAtomically(path, stream =>
        {
            using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            WriteZipXml(archive, "[Content_Types].xml", BuildContentTypesXml(allSheets.Count));
            WriteZipXml(archive, "_rels/.rels", BuildRootRelsXml());
            WriteZipXml(archive, "xl/workbook.xml", BuildWorkbookXml(allSheets));
            WriteZipXml(archive, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(allSheets.Count));
            WriteZipXml(archive, "xl/styles.xml", BuildStylesXml());
            for (var i = 0; i < allSheets.Count; i++)
                WriteZipXml(archive, $"xl/worksheets/sheet{i + 1}.xml", BuildWorksheetXml(allSheets[i]));
        });
    }

    public static Dictionary<string, List<string?[]>> ReadXlsx(string path)
    {
        using var stream = File.OpenRead(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var wbEntry = archive.GetEntry("xl/workbook.xml") ?? throw new InvalidDataException("Missing xl/workbook.xml.");
        XNamespace mainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XDocument wbDoc;
        using (var s = wbEntry.Open()) wbDoc = XDocument.Load(s);

        var sheetNames = wbDoc.Descendants(mainNs + "sheet")
            .Select(el => el.Attribute("name")?.Value ?? "Sheet")
            .ToArray();

        var result = new Dictionary<string, List<string?[]>>(StringComparer.Ordinal);
        for (var i = 0; i < sheetNames.Length; i++)
        {
            var entry = archive.GetEntry($"xl/worksheets/sheet{i + 1}.xml")
                ?? throw new InvalidDataException($"Missing worksheet {i + 1}.");
            XDocument wsDoc;
            using (var s = entry.Open()) wsDoc = XDocument.Load(s);
            var rows = new List<string?[]>();
            var minCols = 0;
            foreach (var rowEl in wsDoc.Descendants(mainNs + "row"))
            {
                var cells = new Dictionary<int, string?>();
                var maxCol = -1;
                foreach (var cellEl in rowEl.Elements(mainNs + "c"))
                {
                    var reference = cellEl.Attribute("r")?.Value ?? "";
                    var colIdx = ColumnIndexFromReference(reference);
                    if (colIdx > maxCol) maxCol = colIdx;
                    var type = cellEl.Attribute("t")?.Value;
                    string? val = type == "inlineStr"
                        ? cellEl.Element(mainNs + "is")?.Element(mainNs + "t")?.Value
                        : cellEl.Element(mainNs + "v")?.Value;
                    cells[colIdx] = val;
                }
                var width = Math.Max(minCols, maxCol + 1);
                if (rows.Count == 0) minCols = width;
                var arr = new string?[width];
                foreach (var (col, val) in cells) arr[col] = val;
                rows.Add(arr);
            }
            result[sheetNames[i]] = rows;
        }
        return result;
    }

    private static ExportTable BuildMetadataSheet(AnalysisManifest manifest)
    {
        var rows = new List<object?[]>
        {
            new object?[] { "Manifest Schema", manifest.SchemaVersion },
            new object?[] { "App Version", manifest.AppVersion },
            new object?[] { "Created UTC", manifest.CreatedUtc.ToString("O", CultureInfo.InvariantCulture) },
            new object?[] { "Requested Period", $"{manifest.RequestedRange.First}-{manifest.RequestedRange.Last}" },
            new object?[] { "Available Period", $"{manifest.AvailableRange.First}-{manifest.AvailableRange.Last}" },
            new object?[] { "Local Window", manifest.Window.ToString() },
            new object?[] { "Algorithms", $"Climate=v{manifest.Algorithms.Climate}; Trends=v{manifest.Algorithms.Trends}; Probability=v{manifest.Algorithms.Probability}; Ranking=v{manifest.Algorithms.Ranking}" },
            new object?[] { "Optional Groups", manifest.OptionalGroups.Length == 0 ? "None" : string.Join(", ", manifest.OptionalGroups) }
        };
        foreach (var city in manifest.Cities)
        {
            var ds = city.Dataset is { } d
                ? $"{d.Provider} {d.Model} ({d.ResolutionDegrees:0.##} deg, {d.Latitude:0.00}, {d.Longitude:0.00}, {d.Elevation:0} m)"
                : "Unavailable";
            rows.Add([$"City: {city.Location}", $"{ds} | Valid temp days: {city.ValidTemperatureDays}/{city.ExpectedTemperatureDays}"]);
        }
        return new ExportTable("Metadata", [new("Field"), new("Value")], rows);
    }

    private static ExportTable BuildRankingMetadataSheet(RankingManifest manifest)
    {
        var direction = manifest.SortAscending ? "Ascending" : "Descending";
        var rows = new List<object?[]>
        {
            new object?[] { "Manifest Kind", manifest.ManifestKind },
            new object?[] { "Manifest Schema", manifest.SchemaVersion },
            new object?[] { "App Version", manifest.AppVersion },
            new object?[] { "Created UTC", manifest.CreatedUtc.ToString("O", CultureInfo.InvariantCulture) },
            new object?[] { "Period", $"{manifest.Range.First}-{manifest.Range.Last}" },
            new object?[] { "Local Window", manifest.Window.ToString() },
            new object?[] { "Month", manifest.Month },
            new object?[] { "Sort Metric", manifest.SortMetric },
            new object?[] { "Sort Direction", direction },
            new object?[] { "Stale Settings", manifest.Stale ? "Yes" : "No" },
            new object?[] { "Algorithms", $"Climate=v{manifest.Algorithms.Climate}; Ranking=v{manifest.Algorithms.Ranking}" }
        };
        if (manifest.Filter is { HasActiveFilter: true } filter)
        {
            rows.Add(["Filter", string.Create(CultureInfo.InvariantCulture,
                $"Search={filter.SearchText ?? ""}; Country={filter.Country ?? ""}; CompleteOnly={filter.CompleteOnly}; Min={filter.MinMetricValue?.ToString("G", CultureInfo.InvariantCulture) ?? ""}; Max={filter.MaxMetricValue?.ToString("G", CultureInfo.InvariantCulture) ?? ""}")]);
        }
        foreach (var city in manifest.Cities)
        {
            var ds = city.Dataset is { } d
                ? $"{d.Provider} {d.Model} ({d.ResolutionDegrees:0.##} deg, {d.Latitude:0.00}, {d.Longitude:0.00}, {d.Elevation:0} m)"
                : "Unavailable";
            var status = city.Complete ? "Complete" : "Incomplete period";
            rows.Add([$"City: {city.Location}", $"{status} | {ds} | Valid temp days: {city.ValidTemperatureDays}/{city.ExpectedTemperatureDays}"]);
        }
        return new ExportTable("Metadata", [new("Field"), new("Value")], rows);
    }

    private static string FormatCsvCell(object? value) => value switch
    {
        null => "",
        double d => double.IsFinite(d) ? d.ToString("G15", CultureInfo.InvariantCulture) : "",
        float f => float.IsFinite(f) ? f.ToString("G7", CultureInfo.InvariantCulture) : "",
        int i => i.ToString(CultureInfo.InvariantCulture),
        long l => l.ToString(CultureInfo.InvariantCulture),
        _ => EscapeCsv(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "")
    };

    private static string EscapeCsv(string text) =>
        text.IndexOfAny([',', '"', '\r', '\n']) >= 0
            ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""
            : text;

    private static string[] ParseCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (inQuotes)
            {
                if (ch == '"' && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                else if (ch == '"') inQuotes = false;
                else current.Append(ch);
            }
            else if (ch == '"') inQuotes = true;
            else if (ch == ',') { fields.Add(current.ToString()); current.Clear(); }
            else current.Append(ch);
        }
        fields.Add(current.ToString());
        return fields.ToArray();
    }

    private static void WriteZipXml(ZipArchive archive, string entryPath, string xml)
    {
        var entry = archive.CreateEntry(entryPath, CompressionLevel.Fastest);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(xml);
    }

    private static string BuildContentTypesXml(int sheetCount)
    {
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.Append("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">""");
        sb.Append("""<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>""");
        sb.Append("""<Default Extension="xml" ContentType="application/xml"/>""");
        sb.Append("""<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>""");
        sb.Append("""<Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>""");
        for (var i = 1; i <= sheetCount; i++)
            sb.Append($"""<Override PartName="/xl/worksheets/sheet{i}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>""");
        sb.Append("</Types>");
        return sb.ToString();
    }

    private static string BuildRootRelsXml() =>
        """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""";

    private static string BuildWorkbookXml(IReadOnlyList<ExportTable> sheets)
    {
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets>""");
        for (var i = 0; i < sheets.Count; i++)
        {
            var safeName = SanitizeSheetName(sheets[i].SheetName, i + 1);
            sb.Append($"""<sheet name="{EscapeXml(safeName)}" sheetId="{i + 1}" r:id="rId{i + 1}"/>""");
        }
        sb.Append("</sheets></workbook>");
        return sb.ToString();
    }

    private static string BuildWorkbookRelsXml(int sheetCount)
    {
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
        for (var i = 1; i <= sheetCount; i++)
            sb.Append($"""<Relationship Id="rId{i}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet{i}.xml"/>""");
        sb.Append($"""<Relationship Id="rId{sheetCount + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>""");
        sb.Append("</Relationships>");
        return sb.ToString();
    }

    private static string BuildStylesXml() =>
        """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/></cellXfs></styleSheet>""";

    private static string BuildWorksheetXml(ExportTable table)
    {
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");
        // Header row (row 1, bold style s="1")
        sb.Append("""<row r="1">""");
        for (var c = 0; c < table.Columns.Count; c++)
        {
            var colRef = ColumnName(c) + "1";
            sb.Append($"""<c r="{colRef}" t="inlineStr" s="1"><is><t>{EscapeXml(table.Columns[c].FullHeader)}</t></is></c>""");
        }
        sb.Append("</row>");

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var rowNum = r + 2;
            sb.Append($"""<row r="{rowNum}">""");
            var row = table.Rows[r];
            for (var c = 0; c < table.Columns.Count; c++)
            {
                var value = c < row.Length ? row[c] : null;
                if (value is null) continue;
                var colRef = ColumnName(c) + rowNum.ToString(CultureInfo.InvariantCulture);
                if (value is double d)
                {
                    if (!double.IsFinite(d)) continue;
                    sb.Append($"""<c r="{colRef}" t="n"><v>{d.ToString("G15", CultureInfo.InvariantCulture)}</v></c>""");
                }
                else if (value is float f)
                {
                    if (!float.IsFinite(f)) continue;
                    sb.Append($"""<c r="{colRef}" t="n"><v>{f.ToString("G7", CultureInfo.InvariantCulture)}</v></c>""");
                }
                else if (value is int i)
                {
                    sb.Append($"""<c r="{colRef}" t="n"><v>{i.ToString(CultureInfo.InvariantCulture)}</v></c>""");
                }
                else if (value is long l)
                {
                    sb.Append($"""<c r="{colRef}" t="n"><v>{l.ToString(CultureInfo.InvariantCulture)}</v></c>""");
                }
                else
                {
                    var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
                    sb.Append($"""<c r="{colRef}" t="inlineStr"><is><t>{EscapeXml(text)}</t></is></c>""");
                }
            }
            sb.Append("</row>");
        }
        sb.Append("</sheetData></worksheet>");
        return sb.ToString();
    }

    private static string SanitizeSheetName(string name, int fallbackIndex)
    {
        var cleaned = new string(name.Where(ch => !":\\/?*[]".Contains(ch)).ToArray()).Trim();
        if (string.IsNullOrEmpty(cleaned)) cleaned = $"Sheet{fallbackIndex}";
        return cleaned.Length > 31 ? cleaned[..31] : cleaned;
    }

    private static string ColumnName(int zeroBased)
    {
        var sb = new StringBuilder();
        var n = zeroBased + 1;
        while (n > 0)
        {
            n--;
            sb.Insert(0, (char)('A' + (n % 26)));
            n /= 26;
        }
        return sb.ToString();
    }

    private static int ColumnIndexFromReference(string reference)
    {
        var index = 0;
        foreach (var ch in reference)
        {
            if (ch is < 'A' or > 'Z') break;
            index = index * 26 + (ch - 'A' + 1);
        }
        return Math.Max(0, index - 1);
    }

    private static string EscapeXml(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&apos;", StringComparison.Ordinal);
}

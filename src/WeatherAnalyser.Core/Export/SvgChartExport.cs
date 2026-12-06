using System.Globalization;
using System.Text;

namespace WeatherAnalyser.Core;

public sealed record SvgSeries(string Name, string ColorHex, IReadOnlyList<(double X, double Y)> Points);

public static class SvgChartExport
{
    public static string RenderLineChart(
        string title,
        string subtitle,
        string yUnit,
        IReadOnlyList<SvgSeries> series,
        IReadOnlyList<(double X, string Label)>? xTicks = null,
        int width = 900,
        int height = 460)
    {
        const double left = 64, right = 24, top = 56, bottom = 54;
        var plotW = Math.Max(100, width - left - right);
        var plotH = Math.Max(100, height - top - bottom);

        var finitePoints = series.SelectMany(s => s.Points)
            .Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y))
            .ToArray();
        var minX = finitePoints.Length > 0 ? finitePoints.Min(p => p.X) : 0;
        var maxX = finitePoints.Length > 0 ? finitePoints.Max(p => p.X) : 1;
        var minY = finitePoints.Length > 0 ? finitePoints.Min(p => p.Y) : 0;
        var maxY = finitePoints.Length > 0 ? finitePoints.Max(p => p.Y) : 1;
        if (Math.Abs(maxX - minX) < 1e-9) { maxX = minX + 1; }
        if (Math.Abs(maxY - minY) < 1e-9) { minY -= 1; maxY += 1; }
        var padY = (maxY - minY) * 0.08;
        minY -= padY;
        maxY += padY;

        double MapX(double x) => left + (x - minX) / (maxX - minX) * plotW;
        double MapY(double y) => top + (maxY - y) / (maxY - minY) * plotH;

        var sb = new StringBuilder(4096);
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"""<svg xmlns="http://www.w3.org/2000/svg" width="{width}" height="{height}" viewBox="0 0 {width} {height}">"""));
        sb.AppendLine("""<rect width="100%" height="100%" fill="#FFFFFF"/>""");
        sb.AppendLine($"""<text x="{left}" y="24" font-family="Segoe UI, Arial, sans-serif" font-size="16" font-weight="600" fill="#0F172A">{Escape(title)}</text>""");
        if (!string.IsNullOrWhiteSpace(subtitle))
            sb.AppendLine($"""<text x="{left}" y="42" font-family="Segoe UI, Arial, sans-serif" font-size="11.5" fill="#475569">{Escape(subtitle)}</text>""");

        // Horizontal gridlines & Y ticks
        const int ySteps = 5;
        for (var i = 0; i <= ySteps; i++)
        {
            var value = minY + (maxY - minY) * i / ySteps;
            var y = MapY(value);
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"""<line x1="{left:0.##}" y1="{y:0.##}" x2="{left + plotW:0.##}" y2="{y:0.##}" stroke="#E2E8F0" stroke-width="1"/>"""));
            var label = string.IsNullOrWhiteSpace(yUnit)
                ? value.ToString("0.#", CultureInfo.InvariantCulture)
                : $"{value.ToString("0.#", CultureInfo.InvariantCulture)} {yUnit}";
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"""<text x="{left - 8:0.##}" y="{y + 4:0.##}" text-anchor="end" font-family="Segoe UI, Arial, sans-serif" font-size="11" fill="#475569">{Escape(label)}</text>"""));
        }

        // Plot border
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"""<rect x="{left:0.##}" y="{top:0.##}" width="{plotW:0.##}" height="{plotH:0.##}" fill="none" stroke="#CBD5E1" stroke-width="1"/>"""));

        // X ticks
        if (xTicks is not null)
        {
            foreach (var (xVal, label) in xTicks)
            {
                if (xVal < minX || xVal > maxX) continue;
                var sx = MapX(xVal);
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"""<text x="{sx:0.##}" y="{top + plotH + 18:0.##}" text-anchor="middle" font-family="Segoe UI, Arial, sans-serif" font-size="11" fill="#475569">{Escape(label)}</text>"""));
            }
        }

        // Series paths (break lines at non-finite / missing observations)
        foreach (var item in series)
        {
            var path = new StringBuilder();
            var drawing = false;
            foreach (var (x, y) in item.Points)
            {
                if (!double.IsFinite(x) || !double.IsFinite(y))
                {
                    drawing = false;
                    continue;
                }
                path.Append(drawing ? " L " : "M ");
                path.Append(string.Create(CultureInfo.InvariantCulture, $"{MapX(x):0.##} {MapY(y):0.##}"));
                drawing = true;
            }
            if (path.Length > 0)
            {
                sb.AppendLine($"""<path d="{path}" fill="none" stroke="{Escape(item.ColorHex)}" stroke-width="2" stroke-linejoin="round" stroke-linecap="round"/>""");
            }
        }

        // Legend along bottom
        var lx = left;
        var ly = height - 14;
        foreach (var item in series)
        {
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"""<line x1="{lx:0.##}" y1="{ly - 4:0.##}" x2="{lx + 16:0.##}" y2="{ly - 4:0.##}" stroke="{Escape(item.ColorHex)}" stroke-width="2.5"/>"""));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"""<text x="{lx + 21:0.##}" y="{ly:0.##}" font-family="Segoe UI, Arial, sans-serif" font-size="11" fill="#0F172A">{Escape(item.Name)}</text>"""));
            lx += 36 + item.Name.Length * 6.8;
            if (lx > width - 100) break;
        }

        sb.AppendLine("</svg>");
        return sb.ToString();
    }

    public static void SaveSvg(string path, string svgContent) =>
        WeatherCache.WriteAtomically(path, stream =>
        {
            using var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true);
            writer.Write(svgContent);
        });

    private static string Escape(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal);
}

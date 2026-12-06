using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal static class VisualExport
{
    internal static void SaveElementAsPng(FrameworkElement element, string path, double dpi = 192)
    {
        var width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth * dpi / 96.0));
        var height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight * dpi / 96.0));
        var bitmap = new RenderTargetBitmap(width, height, dpi, dpi, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                encoder.Save(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    internal static void SaveChartAsSvg(ChartView chart, string path, string title, string subtitle,
        IReadOnlyList<string>? seriesNames = null)
    {
        var model = chart.Model ?? throw new InvalidOperationException("No chart data is currently displayed.");
        var series = model.Series.Select((s, index) =>
        {
            var color = s.Color is SolidColorBrush scb
                ? $"#{scb.Color.R:X2}{scb.Color.G:X2}{scb.Color.B:X2}"
                : "#006DAB";
            var name = seriesNames is not null && index < seriesNames.Count
                ? seriesNames[index]
                : $"Series {index + 1}";
            return new SvgSeries(name, color, s.Points.Select(p => (p.X, p.Y)).ToArray());
        }).ToArray();
        var svg = SvgChartExport.RenderLineChart(title, subtitle, model.Unit ?? "", series, model.Ticks);
        SvgChartExport.SaveSvg(path, svg);
    }
}

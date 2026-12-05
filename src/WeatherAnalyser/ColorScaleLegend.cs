using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WeatherAnalyser;

public enum ScaleLegendKind { Celsius, Delta, Correlation }

public sealed class ColorScaleLegend : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(ScaleLegendKind), typeof(ColorScaleLegend),
        new FrameworkPropertyMetadata(ScaleLegendKind.Celsius, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MagnitudeProperty = DependencyProperty.Register(
        nameof(Magnitude), typeof(double), typeof(ColorScaleLegend),
        new FrameworkPropertyMetadata(10d, FrameworkPropertyMetadataOptions.AffectsRender));

    public ScaleLegendKind Kind
    {
        get => (ScaleLegendKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public double Magnitude
    {
        get => (double)GetValue(MagnitudeProperty);
        set => SetValue(MagnitudeProperty, value);
    }

    public ColorScaleLegend()
    {
        Height = 28;
        MinWidth = 220;
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (ActualWidth < 80) return;

        var surface = (FindResource("Surface") as SolidColorBrush)?.Color ?? Colors.White;
        var dark = surface.R < 100;
        var border = new Pen((Brush)FindResource("Border"), 1);
        var muted = (Brush)FindResource("Muted");
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        const double pad = 12;
        var bar = new Rect(pad, 2, ActualWidth - pad * 2, 10);
        LinearGradientBrush gradient;
        (double Position, string Label)[] ticks;

        if (Kind == ScaleLegendKind.Celsius)
        {
            var stops = NumericCells.TemperatureGradientStops;
            var min = stops[0].Celsius;
            var max = stops[^1].Celsius;
            var strength = dark ? .52 : .42;
            var collection = new GradientStopCollection(stops.Select(stop =>
                new GradientStop(Blend(surface, stop.Color, strength), (stop.Celsius - min) / (max - min))));
            gradient = new LinearGradientBrush(collection, new Point(0, 0), new Point(1, 0));
            ticks = [
                (0, "-20°"), ((0 - min) / (max - min), "0°"), ((15 - min) / (max - min), "15°"),
                ((28 - min) / (max - min), "28°"), (1, "42°C")
            ];
        }
        else if (Kind == ScaleLegendKind.Delta)
        {
            var strength = dark ? .48 : .38;
            var cool = Blend(surface, Color.FromRgb(51, 142, 194), strength);
            var warm = Blend(surface, Color.FromRgb(224, 141, 57), strength);
            gradient = new LinearGradientBrush(
                [new(cool, 0), new(surface, .5), new(warm, 1)], new Point(0, 0), new Point(1, 0));
            var limit = double.IsFinite(Magnitude) && Magnitude > 0 ? Magnitude : 0;
            var label = limit > 0 ? limit.ToString("0.0", CultureInfo.CurrentCulture) : "—";
            ticks = [(0, $"-{label} °C"), (.5, "0"), (1, $"+{label} °C")];
        }
        else
        {
            var strength = dark ? .48 : .38;
            var cool = Blend(surface, Color.FromRgb(51, 142, 194), strength);
            var warm = Blend(surface, Color.FromRgb(224, 141, 57), strength);
            gradient = new LinearGradientBrush(
                [new(cool, 0), new(surface, .5), new(warm, 1)], new Point(0, 0), new Point(1, 0));
            ticks = [(0, "-1.0"), (.5, "0.0"), (1, "+1.0")];
        }

        dc.DrawRoundedRectangle(gradient, border, bar, 3, 3);
        foreach (var (position, text) in ticks)
        {
            var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10.5, muted, dpi);
            var x = bar.Left + position * bar.Width - formatted.Width / 2;
            x = Math.Clamp(x, 0, ActualWidth - formatted.Width);
            dc.DrawText(formatted, new Point(x, bar.Bottom + 2));
        }
    }

    private static Color Blend(Color a, Color b, double weight) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * weight), (byte)(a.G + (b.G - a.G) * weight),
            (byte)(a.B + (b.B - a.B) * weight));
}

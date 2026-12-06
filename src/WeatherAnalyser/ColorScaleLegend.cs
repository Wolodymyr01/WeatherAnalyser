using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace WeatherAnalyser;

public enum ScaleLegendKind { Celsius, Delta, Correlation, Percent, NonNegative }

public sealed class ColorScaleLegend : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(ScaleLegendKind), typeof(ColorScaleLegend),
        new FrameworkPropertyMetadata(ScaleLegendKind.Celsius, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MagnitudeProperty = DependencyProperty.Register(
        nameof(Magnitude), typeof(double), typeof(ColorScaleLegend),
        new FrameworkPropertyMetadata(10d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(ColorScaleLegend),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ShowMissingProperty = DependencyProperty.Register(
        nameof(ShowMissing), typeof(bool), typeof(ColorScaleLegend),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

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

    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    public bool ShowMissing
    {
        get => (bool)GetValue(ShowMissingProperty);
        set => SetValue(ShowMissingProperty, value);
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
        var missingReserve = ShowMissing ? 58d : 0d;
        var barWidth = Math.Max(40, ActualWidth - pad * 2 - missingReserve);
        var bar = new Rect(pad, 2, barWidth, 10);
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
        else if (Kind == ScaleLegendKind.Percent)
        {
            var strength = dark ? .56 : .48;
            var cool = Blend(surface, Color.FromRgb(51, 142, 194), strength);
            var warm = Blend(surface, Color.FromRgb(224, 141, 57), strength);
            gradient = new LinearGradientBrush(
                [new(cool, 0), new(Blend(cool, warm, .5), .5), new(warm, 1)], new Point(0, 0), new Point(1, 0));
            ticks = [(0, "0%"), (.5, "50%"), (1, "100%")];
        }
        else if (Kind == ScaleLegendKind.NonNegative)
        {
            var strength = dark ? .56 : .48;
            var cool = Blend(surface, Color.FromRgb(51, 142, 194), strength);
            var warm = Blend(surface, Color.FromRgb(224, 141, 57), strength);
            gradient = new LinearGradientBrush(
                [new(cool, 0), new(Blend(cool, warm, .5), .5), new(warm, 1)], new Point(0, 0), new Point(1, 0));
            var limit = double.IsFinite(Magnitude) && Magnitude > 0 ? Magnitude : 0;
            var suffix = string.IsNullOrWhiteSpace(Unit) ? "" : $" {Unit}";
            var mid = limit > 0 ? (limit / 2).ToString("0.#", CultureInfo.CurrentCulture) : "—";
            var maxText = limit > 0 ? limit.ToString("0.#", CultureInfo.CurrentCulture) + suffix : "—";
            ticks = [(0, "0"), (.5, mid), (1, maxText)];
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
            x = Math.Clamp(x, 0, Math.Max(0, bar.Right - formatted.Width + 6));
            dc.DrawText(formatted, new Point(x, bar.Bottom + 2));
        }

        if (ShowMissing)
        {
            var cx = bar.Right + 16;
            var cy = bar.Top + bar.Height / 2;
            var missingPen = new Pen(muted, 1.5) { DashStyle = DashStyles.Dot };
            dc.DrawEllipse(Brushes.Transparent, missingPen, new Point(cx, cy), 4.5, 4.5);
            var label = new FormattedText("Missing", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 10, muted, dpi);
            dc.DrawText(label, new Point(cx - label.Width / 2, bar.Bottom + 2));
        }
    }

    private static Color Blend(Color a, Color b, double weight) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * weight), (byte)(a.G + (b.G - a.G) * weight),
            (byte)(a.B + (b.B - a.B) * weight));
}

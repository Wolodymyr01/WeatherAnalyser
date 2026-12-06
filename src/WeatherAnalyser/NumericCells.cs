using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace WeatherAnalyser;

internal static class NumericCells
{
    private static readonly ConditionalWeakTable<object, Dictionary<string, (double Low, double High)>> Ranges = new();
    private static readonly Color Cool = Color.FromRgb(51, 142, 194);
    private static readonly Color Warm = Color.FromRgb(224, 141, 57);
    private static readonly (double Celsius, Color Color)[] TemperatureStops =
    [
        (-20, Color.FromRgb(139, 68, 200)),  // violet
        (-10, Color.FromRgb(30, 64, 175)),   // dark blue
        (0,   Color.FromRgb(37, 99, 235)),   // blue
        (8,   Color.FromRgb(56, 189, 248)),  // light blue
        (15,  Color.FromRgb(34, 197, 94)),   // green
        (22,  Color.FromRgb(234, 179, 8)),   // yellow
        (28,  Color.FromRgb(249, 115, 22)),  // orange
        (34,  Color.FromRgb(220, 38, 38)),   // red
        (42,  Color.FromRgb(136, 19, 55))    // dark red
    ];

    internal static (double Celsius, Color Color)[] TemperatureGradientStops => TemperatureStops;

    internal static Color MapTemperatureColor(double celsius) => TemperatureColor(celsius);

    internal static Color MapRelativeColor(double value, double min, double max)
    {
        if (!double.IsFinite(value) || !(max > min)) return Cool;
        var relative = Math.Clamp((value - min) / (max - min), 0, 1);
        return Blend(Cool, Warm, relative);
    }

    public static void Attach(DataGridColumn column, string field) =>
        SetHeatBackground(column, new HeatConverter(field), new Binding("."), nameof(ItemsControl.ItemsSource));

    public static void AttachBounded(DataGridColumn column, string field, double min, double max) =>
        SetHeatBackground(column, new BoundedHeatConverter(field, min, max), new Binding("."), nameof(ItemsControl.ItemsSource));

    public static void AttachBoundedPath(DataGridColumn column, string path, double min, double max) =>
        SetHeatBackground(column, new BoundedPathHeatConverter(min, max), new Binding(path), nameof(ItemsControl.ItemsSource));

    public static void AttachCorrelationPath(DataGridColumn column, string path) =>
        SetHeatBackground(column, new CorrelationPathHeatConverter(), new Binding(path), nameof(ItemsControl.ItemsSource));

    public static void AttachTemperature(DataGridColumn column, string field) =>
        SetHeatBackground(column, new TemperatureHeatConverter(field), new Binding("."), nameof(ItemsControl.ItemsSource));

    public static void AttachTemperaturePath(DataGridColumn column, string path) =>
        SetHeatBackground(column, new TemperatureHeatConverter(null), new Binding(path), nameof(ItemsControl.ItemsSource));

    public static void AttachDifference(DataGridColumn column, string path) =>
        SetHeatBackground(column, new DifferenceHeatConverter(), new Binding(path), nameof(FrameworkElement.Tag));

    private static void SetHeatBackground(DataGridColumn column, IMultiValueConverter converter, Binding value,
        string gridProperty)
    {
        var binding = new MultiBinding { Converter = converter, Mode = BindingMode.OneWay };
        var grid = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DataGrid), 1);
        binding.Bindings.Add(value);
        binding.Bindings.Add(new Binding(gridProperty) { RelativeSource = grid });
        binding.Bindings.Add(new Binding(nameof(Control.Background)) { RelativeSource = grid });
        var style = new Style(typeof(DataGridCell));
        style.Setters.Add(new Setter(Control.BackgroundProperty, binding));
        column.CellStyle = style;
    }

    public static object? Field(object? row, string name) => row is null || row == DependencyProperty.UnsetValue
        ? null : TypeDescriptor.GetProperties(row).Find(name, false)?.GetValue(row);

    public static double Value(object? raw)
    {
        if (raw is double number) return number;
        if (raw is int integer) return integer;
        if (raw is not string text) return double.NaN;
        var first = text.Split('(', 2)[0].Trim();
        var less = first.StartsWith('<');
        var more = first.StartsWith('>');
        first = first.TrimStart('<', '>', '≥', '≤').TrimEnd('%').Trim();
        if (!double.TryParse(first, NumberStyles.Number, CultureInfo.CurrentCulture, out var value)) return double.NaN;
        return less ? value - .05 : more ? value + .05 : value;
    }

    private sealed class HeatConverter(string field) : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            double value = Value(Field(values[0], field));
            if (!double.IsFinite(value) || values[1] is not IEnumerable rows || values[2] is not SolidColorBrush surface)
                return Brushes.Transparent;
            var ranges = Ranges.GetOrCreateValue(rows);
            if (!ranges.TryGetValue(field, out var range))
            {
                var numbers = rows.Cast<object>().Select(item => Value(Field(item, field))).Where(double.IsFinite).ToArray();
                ranges[field] = range = numbers.Length == 0 ? (value, value) : (numbers.Min(), numbers.Max());
            }
            if (!(range.High > range.Low)) return Brushes.Transparent;

            var relative = Math.Clamp((value - range.Low) / (range.High - range.Low), 0, 1);
            var accent = Blend(Cool, Warm, relative);
            var strength = .13 + .15 * Math.Abs(relative * 2 - 1);
            return HeatBrush(surface.Color, accent, strength + (surface.Color.R < 100 ? .09 : 0));
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();

    }

    private sealed class BoundedHeatConverter(string field, double min, double max) : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            double value = Value(Field(values[0], field));
            if (!double.IsFinite(value) || !(max > min) || values[2] is not SolidColorBrush surface)
                return Brushes.Transparent;
            var relative = Math.Clamp((value - min) / (max - min), 0, 1);
            var accent = Blend(Cool, Warm, relative);
            var strength = .13 + .15 * Math.Abs(relative * 2 - 1);
            return HeatBrush(surface.Color, accent, strength + (surface.Color.R < 100 ? .09 : 0));
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private sealed class BoundedPathHeatConverter(double min, double max) : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            double value = Value(values[0]);
            if (!double.IsFinite(value) || !(max > min) || values[2] is not SolidColorBrush surface)
                return Brushes.Transparent;
            var relative = Math.Clamp((value - min) / (max - min), 0, 1);
            var accent = Blend(Cool, Warm, relative);
            var strength = .13 + .15 * Math.Abs(relative * 2 - 1);
            return HeatBrush(surface.Color, accent, strength + (surface.Color.R < 100 ? .09 : 0));
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private sealed class CorrelationPathHeatConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            double value = Value(values[0]);
            if (!double.IsFinite(value) || value == 0 || values[2] is not SolidColorBrush surface)
                return Brushes.Transparent;
            var strength = (surface.Color.R < 100 ? .42 : .34) * Math.Clamp(Math.Abs(value), 0, 1);
            return HeatBrush(surface.Color, value < 0 ? Cool : Warm, strength);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private sealed class TemperatureHeatConverter(string? field) : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            double value = Value(field is null ? values[0] : Field(values[0], field));
            if (!double.IsFinite(value) || values[2] is not SolidColorBrush surface)
                return Brushes.Transparent;
            var accent = TemperatureColor(value);
            var strength = surface.Color.R < 100 ? .38 : .28;
            return HeatBrush(surface.Color, accent, strength);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private static Color TemperatureColor(double celsius)
    {
        if (celsius <= TemperatureStops[0].Celsius) return TemperatureStops[0].Color;
        for (var index = 1; index < TemperatureStops.Length; index++)
        {
            var high = TemperatureStops[index];
            if (celsius <= high.Celsius)
            {
                var low = TemperatureStops[index - 1];
                var weight = (celsius - low.Celsius) / (high.Celsius - low.Celsius);
                return Blend(low.Color, high.Color, weight);
            }
        }
        return TemperatureStops[^1].Color;
    }

    private sealed class DifferenceHeatConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values[0] is not double difference || !double.IsFinite(difference) || difference == 0 ||
                values[1] is not double limit || limit <= 0 || values[2] is not SolidColorBrush surface)
                return Brushes.Transparent;

            var strength = (surface.Color.R < 100 ? .42 : .34) * Math.Clamp(Math.Abs(difference) / limit, 0, 1);
            return HeatBrush(surface.Color, difference < 0 ? Cool : Warm, strength);
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private static SolidColorBrush HeatBrush(Color surface, Color accent, double strength)
    {
        var brush = new SolidColorBrush(Blend(surface, accent, strength));
        brush.Freeze();
        return brush;
    }

    private static Color Blend(Color a, Color b, double weight) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * weight), (byte)(a.G + (b.G - a.G) * weight),
            (byte)(a.B + (b.B - a.B) * weight));

    public sealed class RowComparer(string field, ListSortDirection direction, bool numeric) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            var left = Field(x, field);
            var right = Field(y, field);
            var sign = direction == ListSortDirection.Ascending ? 1 : -1;
            if (!numeric) return sign * StringComparer.CurrentCultureIgnoreCase.Compare(left as string, right as string);
            var a = Value(left);
            var b = Value(right);
            if (!double.IsFinite(a)) return double.IsFinite(b) ? 1 : 0;
            if (!double.IsFinite(b)) return -1;
            return sign * a.CompareTo(b);
        }
    }
}

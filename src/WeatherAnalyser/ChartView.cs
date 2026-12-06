using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace WeatherAnalyser;

public enum ChartKind { Line, Points, Box, Stack, Histogram, Bars }

public sealed record ChartPoint(double X, double Y, string Tooltip, double Low = double.NaN,
    double High = double.NaN, double BoxLow = double.NaN, double BoxHigh = double.NaN);

public sealed record ChartSeries(Brush Color, int Style, ChartKind Kind, IReadOnlyList<ChartPoint> Points,
    bool Reference = false, int? HighlightGroup = null);

public sealed record ChartModel(double XMin, double XMax, double YMin, double YMax,
    IReadOnlyList<ChartSeries> Series, string? Unit = null, string[]? Labels = null,
    int Highlight = 0, bool SelectMonth = false, string? XTitle = null, int YIntervals = 4,
    double? VerticalGuide = null, (double X, string Label)[]? Ticks = null, int PointsPerMonth = 1,
    double? HorizontalGuide = null, bool Zoomable = false);

public sealed class ChartView : FrameworkElement
{
    private readonly List<(Rect Bounds, string Text)> hits = [];
    private readonly System.Windows.Controls.ToolTip hover = new() { StaysOpen = true };
    private ChartModel? model;
    private Rect plot;
    private double? dragOrigin;
    private double dragPosition;
    private double? hoverX;
    private int? highlightedSeriesIndex;

    public event Action<int>? MonthSelected;
    public event Action<double, double>? RangeSelected;
    public event Action<double?>? HoverXChanged;

    public double? HoverX
    {
        get => hoverX;
        set
        {
            if (hoverX == value) return;
            hoverX = value;
            InvalidateVisual();
        }
    }

    public int? HighlightedSeriesIndex
    {
        get => highlightedSeriesIndex;
        set
        {
            if (highlightedSeriesIndex == value) return;
            highlightedSeriesIndex = value;
            InvalidateVisual();
        }
    }

    public ChartModel? Model
    {
        get => model;
        set
        {
            model = value;
            hover.IsOpen = false;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        hits.Clear();
        plot = Rect.Empty;
        var surface = (Brush)FindResource("Surface");
        dc.DrawRectangle(surface, null, new Rect(RenderSize));
        if (ActualWidth < 140 || ActualHeight < 60) return;
        if (model is null || model.Series.All(series => series.Points.All(point => !double.IsFinite(point.Y))))
        {
            DrawText(dc, UiText.Get("NoChartData"), new Point(ActualWidth / 2, ActualHeight / 2), 12, centered: true);
            return;
        }

        var m = model;
        var topMargin = m.Unit is null ? 16 : 26;
        plot = new Rect(52, topMargin, ActualWidth - 68, ActualHeight - topMargin - (m.XTitle is null ? 27 : 44));
        double X(double value) => plot.Left + (value - m.XMin) / (m.XMax - m.XMin) * plot.Width;
        double Y(double value) => plot.Bottom - (value - m.YMin) / (m.YMax - m.YMin) * plot.Height;
        var gridPen = new Pen((Brush)FindResource("ChartGrid"), 1);
        if (m.Highlight > 0)
        {
            double left = Math.Max(plot.Left, X((m.Highlight - 1) * m.PointsPerMonth + .55));
            double right = Math.Min(plot.Right, X(m.Highlight * m.PointsPerMonth + .45));
            if (right > left) dc.DrawRectangle((Brush)FindResource("ChartSelection"), null,
                new Rect(left, plot.Top, right - left, plot.Height));
        }
        for (var index = 0; index <= m.YIntervals; index++)
        {
            var value = m.YMin + (m.YMax - m.YMin) * index / m.YIntervals;
            var y = Y(value);
            dc.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            DrawText(dc, value.ToString("0.#", CultureInfo.CurrentCulture), new Point(plot.Left - 8, y), 11, right: true);
        }
        if (m.Unit is not null) DrawText(dc, m.Unit, new Point(7, 8), 11);
        if (m.Ticks is { Length: > 0 } ticks)
        {
            for (var index = 0; index < ticks.Length; index++)
            {
                var (position, label) = ticks[index];
                DrawText(dc, label, new Point(X(position), plot.Bottom + 14), 11, centered: true,
                    maxWidth: Math.Max(24, plot.Width / ticks.Length - 3));
            }
        }
        else if (m.Labels is { } labels)
        {
            for (var index = 0; index < labels.Length; index++)
                DrawText(dc, labels[index], new Point(X(index + 1), plot.Bottom + 14), 11, centered: true,
                    maxWidth: Math.Max(24, plot.Width / labels.Length - 3));
        }
        else
        {
            for (var index = 0; index <= 4; index++)
            {
                var value = m.XMin + (m.XMax - m.XMin) * index / 4;
                DrawText(dc, value.ToString("0.#", CultureInfo.CurrentCulture),
                    new Point(X(value), plot.Bottom + 13), 11, centered: true);
            }
        }
        if (m.XTitle is not null)
            DrawText(dc, m.XTitle, new Point(plot.Left + plot.Width / 2, plot.Bottom + 32), 11, centered: true);

        dc.PushClip(new RectangleGeometry(plot));
        if (m.VerticalGuide is double guide && guide >= m.XMin && guide <= m.XMax)
            dc.DrawLine(CreatePen((Brush)FindResource("Muted"), 1, 1), new Point(X(guide), plot.Top), new Point(X(guide), plot.Bottom));
        if (m.HorizontalGuide is double hGuide && hGuide >= m.YMin && hGuide <= m.YMax)
            dc.DrawLine(CreatePen((Brush)FindResource("Muted"), 1, 1), new Point(plot.Left, Y(hGuide)), new Point(plot.Right, Y(hGuide)));
        if (hoverX is double hx && hx >= m.XMin && hx <= m.XMax)
            dc.DrawLine(new Pen(WithOpacity((Brush)FindResource("Focus"), .55), 1), new Point(X(hx), plot.Top), new Point(X(hx), plot.Bottom));
        var stacked = new Dictionary<double, double>();
        for (var seriesIndex = 0; seriesIndex < m.Series.Count; seriesIndex++)
        {
            var series = m.Series[seriesIndex];
            var dimmed = highlightedSeriesIndex is int focusIndex && !series.Reference && (series.HighlightGroup ?? seriesIndex) != focusIndex;
            var seriesColor = dimmed ? WithOpacity(series.Color, .20) : series.Color;
            var pen = CreatePen(seriesColor, series.Style, series.Reference ? 1.15 : dimmed ? 1.5 : 2);
            var rangePen = new Pen(WithOpacity(seriesColor, dimmed ? .15 : .40), 1.2);
            var barFill = series.Kind == ChartKind.Bars ? WithOpacity(seriesColor, .55) : null;
            Point? previous = null;
            foreach (var entry in series.Points)
            {
                if (!double.IsFinite(entry.Y))
                {
                    previous = null;
                    continue;
                }
                var current = new Point(X(entry.X), Y(entry.Y));
                switch (series.Kind)
                {
                    case ChartKind.Stack:
                    {
                        if (entry.Y <= 0) continue;
                        var bottom = stacked.GetValueOrDefault(entry.X);
                        var top = bottom + entry.Y;
                        stacked[entry.X] = top;
                        var width = Math.Min(112, plot.Width / Math.Max(1, m.Labels?.Length ?? 1) * .55);
                        var rectangle = new Rect(current.X - width / 2, Y(top), width, Y(bottom) - Y(top));
                        dc.DrawRectangle(seriesColor, new Pen(surface, .6), rectangle);
                        AddHit(rectangle, entry.Tooltip);
                        break;
                    }
                    case ChartKind.Box:
                    {
                        var width = Math.Min(74, plot.Width / Math.Max(1, m.Labels?.Length ?? 1) * .38);
                        DrawWhiskers(dc, pen, current.X, Y(entry.Low), Y(entry.High), width / 3);
                        var box = new Rect(current.X - width / 2, Y(entry.BoxHigh), width,
                            Math.Max(1, Y(entry.BoxLow) - Y(entry.BoxHigh)));
                        dc.DrawRectangle(WithOpacity(seriesColor, .15), pen, box);
                        dc.DrawLine(pen, new Point(box.Left, current.Y), new Point(box.Right, current.Y));
                        AddHit(new Rect(box.Left, Y(entry.High) - 3, width, Math.Max(7, Y(entry.Low) - Y(entry.High) + 6)), entry.Tooltip);
                        break;
                    }
                    case ChartKind.Histogram:
                    {
                        var left = X(entry.Low);
                        var right = X(entry.High);
                        if (previous is Point last)
                            dc.DrawLine(pen, new Point(left, last.Y), new Point(left, current.Y));
                        dc.DrawLine(pen, new Point(left, current.Y), new Point(right, current.Y));
                        AddHit(new Rect(left, current.Y - 4, right - left, 8), entry.Tooltip);
                        previous = current;
                        break;
                    }
                    case ChartKind.Bars:
                    {
                        if (entry.Y <= 0) continue;
                        var rectangle = new Rect(X(entry.Low), current.Y, X(entry.High) - X(entry.Low), plot.Bottom - current.Y);
                        dc.DrawRectangle(barFill, new Pen(seriesColor, .8), rectangle);
                        AddHit(rectangle, entry.Tooltip);
                        break;
                    }
                    default:
                        if (series.Kind == ChartKind.Line && previous is Point prior)
                            dc.DrawLine(pen, prior, current);
                        if (double.IsFinite(entry.Low) && double.IsFinite(entry.High))
                            DrawWhiskers(dc, rangePen, current.X, Y(entry.Low), Y(entry.High), 3);
                        if (!series.Reference)
                        {
                            if (series.Kind == ChartKind.Line)
                                DrawMarker(dc, current, seriesColor, series.Style);
                            else dc.DrawEllipse(WithOpacity(seriesColor, dimmed ? .18 : .55), null, current, 2.45, 2.45);
                            AddHit(new Rect(current.X - 5, current.Y - 5, 10, 10), entry.Tooltip);
                        }
                        previous = current;
                        break;
                }
            }
        }
        if (dragOrigin is double origin)
        {
            var start = Math.Min(origin, dragPosition);
            dc.DrawRectangle(WithOpacity((Brush)FindResource("Focus"), .23), new Pen((Brush)FindResource("Focus"), 1),
                new Rect(start, plot.Top, Math.Abs(origin - dragPosition), plot.Height));
        }
        dc.Pop();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var position = e.GetPosition(this);
        if (dragOrigin is not null && !plot.IsEmpty)
        {
            dragPosition = Math.Clamp(position.X, plot.Left, plot.Right);
            InvalidateVisual();
            return;
        }
        Cursor = plot.Contains(position) ? model switch
        {
            { Zoomable: true } => Cursors.Cross,
            { SelectMonth: true, PointsPerMonth: > 1 } => Cursors.Cross,
            { SelectMonth: true } => Cursors.Hand,
            _ => Cursors.Arrow
        } : Cursors.Arrow;
        if (!plot.Contains(position))
        {
            hover.IsOpen = false;
            if (hoverX is not null)
            {
                hoverX = null;
                InvalidateVisual();
                HoverXChanged?.Invoke(null);
            }
            return;
        }
        if (model is { } activeModel && activeModel.Series.Any(s => s.Kind == ChartKind.Line))
        {
            var nextX = XValue(position.X, activeModel);
            hoverX = nextX;
            InvalidateVisual();
            HoverXChanged?.Invoke(nextX);
        }
        // A city may share the same chart position with another city. Show every overlapping point.
        var descriptions = hits.Where(hit => hit.Bounds.Contains(position)).Select(hit => hit.Text)
            .Distinct().Take(8).ToArray();
        var text = string.Join("\n", descriptions);
        if (text == (hover.Content as string) && hover.IsOpen) return;
        hover.Content = text;
        hover.PlacementTarget = this;
        hover.Placement = System.Windows.Controls.Primitives.PlacementMode.Relative;
        hover.HorizontalOffset = Math.Min(position.X + 11, ActualWidth - 180);
        hover.VerticalOffset = position.Y + 12;
        hover.IsOpen = descriptions.Length > 0;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        hover.IsOpen = false;
        if (hoverX is not null)
        {
            hoverX = null;
            InvalidateVisual();
            HoverXChanged?.Invoke(null);
        }
        base.OnMouseLeave(e);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        var position = e.GetPosition(this);
        if (model is not { } axis || (!axis.SelectMonth && !axis.Zoomable) || plot.IsEmpty || position.X < plot.Left || position.X > plot.Right ||
            position.Y < plot.Top || position.Y > plot.Bottom + 23) return;
        if ((axis.Zoomable || axis.PointsPerMonth > 1) && plot.Contains(position) && CaptureMouse())
        {
            dragOrigin = dragPosition = position.X;
            hover.IsOpen = false;
            e.Handled = true;
            return;
        }
        if (axis.SelectMonth) SelectMonth(XValue(position.X, axis), axis.PointsPerMonth);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (dragOrigin is not double origin || model is not { } axis || plot.IsEmpty) return;
        var end = Math.Clamp(e.GetPosition(this).X, plot.Left, plot.Right);
        dragOrigin = null;
        ReleaseMouseCapture();
        InvalidateVisual();
        if (Math.Abs(end - origin) >= SystemParameters.MinimumHorizontalDragDistance)
            RangeSelected?.Invoke(XValue(Math.Min(origin, end), axis), XValue(Math.Max(origin, end), axis));
        else if (axis.SelectMonth)
            SelectMonth(XValue(origin, axis), axis.PointsPerMonth);
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        dragOrigin = null;
        InvalidateVisual();
        base.OnLostMouseCapture(e);
    }

    private double XValue(double pixel, ChartModel axis) =>
        axis.XMin + (pixel - plot.Left) / plot.Width * (axis.XMax - axis.XMin);

    private void SelectMonth(double x, int pointsPerMonth)
    {
        var month = Math.Clamp((int)Math.Floor((x - .5) / pointsPerMonth) + 1, 1, 12);
        if (month is >= 1 and <= 12) MonthSelected?.Invoke(month);
    }

    private void AddHit(Rect bounds, string text)
    {
        if (!string.IsNullOrEmpty(text)) hits.Add((bounds, text));
    }

    public static Pen CreatePen(Brush brush, int style, double width = 2)
    {
        var pen = new Pen(brush, width);
        pen.DashStyle = style switch { 1 => DashStyles.Dash, 2 => new DashStyle([1d, 2d], 0), 3 => DashStyles.DashDot, _ => DashStyles.Solid };
        return pen;
    }

    public static Brush FrozenBrush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    private static Brush WithOpacity(Brush brush, double opacity)
    {
        var faded = brush.Clone();
        faded.Opacity = opacity;
        return faded;
    }

    private static void DrawWhiskers(DrawingContext dc, Pen pen, double x, double lowY, double highY, double cap)
    {
        dc.DrawLine(pen, new Point(x, lowY), new Point(x, highY));
        dc.DrawLine(pen, new Point(x - cap, lowY), new Point(x + cap, lowY));
        dc.DrawLine(pen, new Point(x - cap, highY), new Point(x + cap, highY));
    }

    private static void DrawMarker(DrawingContext dc, Point center, Brush brush, int style)
    {
        const double radius = 3.8;
        if (style == 0) dc.DrawEllipse(brush, null, center, radius, radius);
        else if (style == 1) dc.DrawRectangle(brush, null,
            new Rect(center.X - radius, center.Y - radius, radius * 2, radius * 2));
        else
        {
            var geometry = new StreamGeometry();
            using (var context = geometry.Open())
            {
                context.BeginFigure(new Point(center.X, center.Y - radius - 1), true, true);
                context.LineTo(new Point(center.X + radius + 1, style == 2 ? center.Y + radius : center.Y), true, false);
                if (style == 3) context.LineTo(new Point(center.X, center.Y + radius + 1), true, false);
                context.LineTo(new Point(center.X - radius - 1, style == 2 ? center.Y + radius : center.Y), true, false);
            }
            dc.DrawGeometry(brush, null, geometry);
        }
    }

    private void DrawText(DrawingContext dc, string text, Point p, double size, bool centered = false,
        bool right = false, double? maxWidth = null)
    {
        var label = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), size, (Brush)FindResource("Muted"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        if (maxWidth is double width)
        {
            label.MaxTextWidth = width;
            label.MaxLineCount = 1;
            label.Trimming = TextTrimming.CharacterEllipsis;
        }
        var left = right ? p.X - label.Width : centered ? p.X - label.Width / 2 : p.X;
        dc.DrawText(label, new Point(left, p.Y - label.Height / 2));
    }
}

using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal sealed record MapCityPoint(
    int CityId,
    string Name,
    string Location,
    string Country,
    double Latitude,
    double Longitude,
    double? Value,
    int? Rank,
    bool IsComplete,
    bool IsInComparison,
    double? GridLatitude,
    double? GridLongitude,
    double? Elevation,
    string? DatasetLabel = null,
    string? CoverageDetail = null);

internal sealed class CachedCityMapView : FrameworkElement
{
    private const double MinZoom = 1.0;
    private const double MaxZoom = 24.0;
    private const double HitRadius = 11.0;

    private readonly StreamGeometry landGeometry;
    private MapCityPoint[] points = [];
    private string metricField = nameof(RankingRow.MeanTemp);
    private string metricLabel = "Daily mean (°C)";
    private string metricUnit = "°C";
    private string contextCaption = "";
    private string datasetAttribution = WorldMapData.DefaultDatasetAttribution;
    private double scaleMin;
    private double scaleMax = 1;
    private int? selectedCityId;
    private int? hoveredCityId;

    private double centerX = 0.52;
    private double centerY = 0.34;
    private double zoom = 1.4;
    private bool dragging;
    private Point dragStart;
    private double dragStartCenterX;
    private double dragStartCenterY;
    private bool movedDuringDrag;

    public event Action<int>? CitySelected;

    public CachedCityMapView()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        landGeometry = BuildLandGeometry();
        ToolTipService.SetInitialShowDelay(this, 120);
        ToolTipService.SetShowDuration(this, 15000);
    }

    internal void SetData(
        IReadOnlyList<MapCityPoint> items,
        string field,
        string label,
        string unit,
        double min,
        double max,
        string caption,
        int? selectedId,
        bool autoFit = false,
        string? datasetSummary = null)
    {
        points = items.ToArray();
        metricField = field;
        metricLabel = label;
        metricUnit = unit;
        scaleMin = min;
        scaleMax = max;
        contextCaption = caption;
        datasetAttribution = string.IsNullOrWhiteSpace(datasetSummary)
            ? WorldMapData.DefaultDatasetAttribution
            : datasetSummary;
        selectedCityId = selectedId;
        if (autoFit && points.Length > 0) FitToCities(invalidate: false);
        InvalidateVisual();
    }

    internal void SetSelectedCity(int? cityId)
    {
        if (selectedCityId == cityId) return;
        selectedCityId = cityId;
        InvalidateVisual();
    }

    internal void ZoomIn() => SetZoom(zoom * 1.45, new Point(ActualWidth / 2, ActualHeight / 2));
    internal void ZoomOut() => SetZoom(zoom / 1.45, new Point(ActualWidth / 2, ActualHeight / 2));

    internal void ResetView()
    {
        centerX = 0.5;
        centerY = 0.5;
        zoom = 1.0;
        InvalidateVisual();
    }

    internal void FitToCities(bool invalidate = true)
    {
        if (points.Length == 0)
        {
            centerX = 0.52;
            centerY = 0.34;
            zoom = 1.4;
        }
        else
        {
            var fit = GeoProjection.FitBounds(
                points.Select(p => (p.Latitude, p.Longitude)),
                Math.Max(ActualWidth, 400),
                Math.Max(ActualHeight, 260),
                MinZoom,
                12.0);
            centerX = fit.CenterX;
            centerY = fit.CenterY;
            zoom = fit.Zoom;
        }
        if (invalidate) InvalidateVisual();
    }

    internal void CenterOnCity(int cityId)
    {
        var match = points.FirstOrDefault(p => p.CityId == cityId);
        if (match is null) return;
        var (nx, ny) = GeoProjection.Project(match.Latitude, match.Longitude);
        centerX = nx;
        centerY = ny;
        zoom = Math.Max(zoom, 4.0);
        InvalidateVisual();
    }

    private (double Scale, double OriginX, double OriginY) ViewportTransform()
    {
        var w = Math.Max(1, ActualWidth);
        var h = Math.Max(1, ActualHeight);
        // Base world rectangle has aspect 1.55:1 (Mercator clamped ±82°).
        var baseScale = Math.Max(w, h * 1.45);
        var scale = baseScale * zoom;
        var originX = w / 2.0 - centerX * scale;
        var originY = h / 2.0 - centerY * scale / 1.45;
        return (scale, originX, originY);
    }

    private Point ToScreen(double normX, double normY, (double Scale, double OriginX, double OriginY) vp) =>
        new(vp.OriginX + normX * vp.Scale, vp.OriginY + normY * vp.Scale / 1.45);

    private (double NormX, double NormY) FromScreen(Point screen, (double Scale, double OriginX, double OriginY) vp) =>
        ((screen.X - vp.OriginX) / vp.Scale, (screen.Y - vp.OriginY) * 1.45 / vp.Scale);

    private void SetZoom(double targetZoom, Point anchor)
    {
        var nextZoom = Math.Clamp(targetZoom, MinZoom, MaxZoom);
        if (Math.Abs(nextZoom - zoom) < 1e-4) return;
        var before = ViewportTransform();
        var (nx, ny) = FromScreen(anchor, before);
        zoom = nextZoom;
        var w = Math.Max(1, ActualWidth);
        var h = Math.Max(1, ActualHeight);
        var baseScale = Math.Max(w, h * 1.45);
        var scale = baseScale * zoom;
        centerX = Math.Clamp(nx - (anchor.X - w / 2.0) / scale, 0.0, 1.0);
        centerY = Math.Clamp(ny - (anchor.Y - h / 2.0) * 1.45 / scale, 0.0, 1.0);
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var factor = e.Delta > 0 ? 1.25 : 1.0 / 1.25;
        SetZoom(zoom * factor, e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        dragStart = e.GetPosition(this);
        dragStartCenterX = centerX;
        dragStartCenterY = centerY;
        movedDuringDrag = false;
        dragging = true;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var pos = e.GetPosition(this);
        if (dragging)
        {
            var dx = pos.X - dragStart.X;
            var dy = pos.Y - dragStart.Y;
            if (Math.Abs(dx) > 3 || Math.Abs(dy) > 3) movedDuringDrag = true;
            if (movedDuringDrag)
            {
                var vp = ViewportTransform();
                centerX = Math.Clamp(dragStartCenterX - dx / vp.Scale, 0.0, 1.0);
                centerY = Math.Clamp(dragStartCenterY - dy * 1.45 / vp.Scale, 0.0, 1.0);
                InvalidateVisual();
            }
            return;
        }

        UpdateHover(pos);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!dragging) return;
        dragging = false;
        ReleaseMouseCapture();
        if (!movedDuringDrag)
        {
            var hit = HitTestCity(e.GetPosition(this));
            if (hit is not null)
            {
                selectedCityId = hit.CityId;
                InvalidateVisual();
                CitySelected?.Invoke(hit.CityId);
            }
        }
        e.Handled = true;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (hoveredCityId is not null)
        {
            hoveredCityId = null;
            ToolTip = null;
            InvalidateVisual();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var panStep = 0.08 / zoom;
        switch (e.Key)
        {
            case Key.OemPlus or Key.Add:
                ZoomIn();
                e.Handled = true;
                break;
            case Key.OemMinus or Key.Subtract:
                ZoomOut();
                e.Handled = true;
                break;
            case Key.Left:
                centerX = Math.Clamp(centerX - panStep, 0, 1);
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Right:
                centerX = Math.Clamp(centerX + panStep, 0, 1);
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Up:
                centerY = Math.Clamp(centerY - panStep, 0, 1);
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Down:
                centerY = Math.Clamp(centerY + panStep, 0, 1);
                InvalidateVisual();
                e.Handled = true;
                break;
            case Key.Home or Key.D0:
                FitToCities();
                e.Handled = true;
                break;
        }
    }

    private void UpdateHover(Point pos)
    {
        var nearby = HitTestNearby(pos);
        var top = nearby.FirstOrDefault();
        var nextId = top?.CityId;
        if (nextId != hoveredCityId)
        {
            hoveredCityId = nextId;
            InvalidateVisual();
        }
        ToolTip = top is null ? null : BuildTooltip(top, nearby);
    }

    private MapCityPoint? HitTestCity(Point pos) => HitTestNearby(pos).FirstOrDefault();

    private List<MapCityPoint> HitTestNearby(Point pos)
    {
        var vp = ViewportTransform();
        var matches = new List<(MapCityPoint Point, double DistSq)>();
        foreach (var item in points)
        {
            var (nx, ny) = GeoProjection.Project(item.Latitude, item.Longitude);
            var screen = ToScreen(nx, ny, vp);
            var dx = screen.X - pos.X;
            var dy = screen.Y - pos.Y;
            var d2 = dx * dx + dy * dy;
            if (d2 <= HitRadius * HitRadius) matches.Add((item, d2));
        }
        return matches
            .OrderByDescending(m => m.Point.CityId == selectedCityId)
            .ThenBy(m => m.DistSq)
            .Select(m => m.Point)
            .ToList();
    }

    private string BuildTooltip(MapCityPoint point, List<MapCityPoint> nearby)
    {
        var lines = new List<string> { point.Location };
        if (point.IsComplete && point.Value.HasValue)
        {
            var rankText = point.Rank.HasValue ? $" (Rank #{point.Rank.Value})" : "";
            var suffix = string.IsNullOrWhiteSpace(metricUnit) ? "" : $" {metricUnit}";
            lines.Add($"{metricLabel}: {point.Value.Value.ToString("0.00", CultureInfo.CurrentCulture)}{suffix}{rankText}");
            if (!string.IsNullOrWhiteSpace(point.CoverageDetail))
                lines.Add(point.CoverageDetail);
        }
        else
        {
            var reason = !string.IsNullOrWhiteSpace(point.CoverageDetail)
                ? point.CoverageDetail
                : (point.IsComplete ? "no valid value" : "incomplete period");
            lines.Add($"{metricLabel}: Unranked ({reason})");
        }
        if (!string.IsNullOrWhiteSpace(contextCaption)) lines.Add(contextCaption);
        lines.Add(string.Create(CultureInfo.CurrentCulture,
            $"City coordinates: {point.Latitude:0.00}°, {point.Longitude:0.00}°"));
        if (point.GridLatitude.HasValue && point.GridLongitude.HasValue)
        {
            var elev = point.Elevation.HasValue
                ? string.Create(CultureInfo.CurrentCulture, $", {point.Elevation.Value:0} m")
                : "";
            var sourceLabel = string.IsNullOrWhiteSpace(point.DatasetLabel) ? "Meteorological grid" : $"{point.DatasetLabel} grid";
            lines.Add(string.Create(CultureInfo.CurrentCulture,
                $"{sourceLabel}: {point.GridLatitude.Value:0.00}°, {point.GridLongitude.Value:0.00}°{elev}"));
        }
        if (point.IsInComparison) lines.Add("Currently in active comparison");
        if (nearby.Count > 1)
            lines.Add($"Also nearby ({nearby.Count - 1}): {string.Join(", ", nearby.Skip(1).Take(3).Select(p => p.Name))}");
        return string.Join(Environment.NewLine, lines);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var w = ActualWidth;
        var h = ActualHeight;
        if (w < 20 || h < 20) return;

        var surfaceColor = (TryFindResource("Surface") as SolidColorBrush)?.Color ?? Colors.White;
        var borderColor = (TryFindResource("Border") as SolidColorBrush)?.Color ?? Colors.Gray;
        var textBrush = (TryFindResource("Ink") as Brush) ?? Brushes.Black;
        var mutedBrush = (TryFindResource("Muted") as Brush) ?? Brushes.Gray;
        var accentColor = (TryFindResource("Accent") as SolidColorBrush)?.Color ?? Color.FromRgb(0, 109, 171);
        var dark = surfaceColor.R < 100;
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        // Ocean & land colors harmonized with Light/Dark theme
        var oceanColor = dark
            ? Color.FromRgb(22, 30, 42)
            : Color.FromRgb(231, 240, 248);
        var landColor = dark
            ? Color.FromRgb(46, 54, 66)
            : Color.FromRgb(246, 245, 240);
        var coastColor = dark
            ? Color.FromRgb(82, 95, 114)
            : Color.FromRgb(178, 190, 202);
        var gridColor = dark
            ? Color.FromArgb(40, 148, 163, 184)
            : Color.FromArgb(55, 100, 116, 139);

        var oceanBrush = new SolidColorBrush(oceanColor);
        var landBrush = new SolidColorBrush(landColor);
        var coastPen = new Pen(new SolidColorBrush(coastColor), 0.9);
        var gridPen = new Pen(new SolidColorBrush(gridColor), 0.7);
        var framePen = new Pen(new SolidColorBrush(borderColor), 1.0);

        dc.DrawRoundedRectangle(oceanBrush, framePen, new Rect(0.5, 0.5, w - 1, h - 1), 4, 4);

        var vp = ViewportTransform();
        dc.PushClip(new RectangleGeometry(new Rect(1, 1, Math.Max(0, w - 2), Math.Max(0, h - 2))));

        // Graticule (every 30 deg, or 15 deg when zoomed in)
        var step = zoom >= 3.5 ? 15 : 30;
        for (var lon = -180; lon <= 180; lon += step)
        {
            var (nx, _) = GeoProjection.Project(0, lon);
            var sx = vp.OriginX + nx * vp.Scale;
            if (sx >= 0 && sx <= w)
                dc.DrawLine(gridPen, new Point(sx, 0), new Point(sx, h));
        }
        for (var lat = -60; lat <= 75; lat += step)
        {
            var (_, ny) = GeoProjection.Project(lat, 0);
            var sy = vp.OriginY + ny * vp.Scale / 1.45;
            if (sy >= 0 && sy <= h)
                dc.DrawLine(gridPen, new Point(0, sy), new Point(w, sy));
        }

        // Landmass polygons transformed to viewport
        var matrix = new Matrix(vp.Scale, 0, 0, vp.Scale / 1.45, vp.OriginX, vp.OriginY);
        var transform = new MatrixTransform(matrix);
        dc.PushTransform(transform);
        var scaledCoastPen = new Pen(new SolidColorBrush(coastColor), Math.Max(0.75 / vp.Scale, 0.0005));
        dc.DrawGeometry(landBrush, scaledCoastPen, landGeometry);
        dc.Pop();

        // City points (draw incomplete first, then complete, then hovered, then selected on top)
        var ordered = points
            .OrderBy(p => p.IsComplete ? 1 : 0)
            .ThenBy(p => p.CityId == hoveredCityId ? 1 : 0)
            .ThenBy(p => p.CityId == selectedCityId ? 1 : 0)
            .ToArray();

        var labelBoxes = new List<Rect>();
        var showAllLabels = ordered.Length <= 14 || zoom >= 3.2;

        foreach (var city in ordered)
        {
            var (nx, ny) = GeoProjection.Project(city.Latitude, city.Longitude);
            var pt = ToScreen(nx, ny, vp);
            if (pt.X < -20 || pt.X > w + 20 || pt.Y < -20 || pt.Y > h + 20) continue;

            var isSelected = city.CityId == selectedCityId;
            var isHovered = city.CityId == hoveredCityId;
            var radius = isSelected ? 7.5 : isHovered ? 6.8 : 5.6;

            if (city.IsInComparison)
            {
                var haloPen = new Pen(new SolidColorBrush(accentColor), 1.8);
                dc.DrawEllipse(Brushes.Transparent, haloPen, pt, radius + 3.5, radius + 3.5);
            }

            if (city.IsComplete && city.Value.HasValue && double.IsFinite(city.Value.Value))
            {
                var fill = MarkerColor(city.Value.Value);
                var strokeColor = isSelected
                    ? (dark ? Colors.White : Colors.Black)
                    : (dark ? Color.FromRgb(235, 240, 248) : Color.FromRgb(30, 41, 59));
                var strokePen = new Pen(new SolidColorBrush(strokeColor), isSelected ? 2.4 : 1.3);
                dc.DrawEllipse(new SolidColorBrush(fill), strokePen, pt, radius, radius);
            }
            else
            {
                var missingPen = new Pen(mutedBrush, isSelected ? 2.2 : 1.5) { DashStyle = DashStyles.Dot };
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(140, surfaceColor.R, surfaceColor.G, surfaceColor.B)),
                    missingPen, pt, radius, radius);
            }

            if (isSelected)
            {
                var ringPen = new Pen(new SolidColorBrush(accentColor), 2.0);
                dc.DrawEllipse(Brushes.Transparent, ringPen, pt, radius + 5.5, radius + 5.5);
            }

            if (isSelected || isHovered || showAllLabels)
            {
                var text = isSelected && city.Value.HasValue
                    ? $"{city.Name} ({city.Value.Value.ToString("0.0", CultureInfo.CurrentCulture)}{(string.IsNullOrEmpty(metricUnit) ? "" : " " + metricUnit)})"
                    : city.Name;
                var formatted = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal,
                        isSelected ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
                    isSelected ? 11.5 : 10.5, textBrush, dpi);
                var box = new Rect(pt.X + radius + 5, pt.Y - formatted.Height / 2 - 1, formatted.Width + 6, formatted.Height + 2);
                if (box.Right > w - 6)
                    box.X = pt.X - radius - 5 - box.Width;

                var overlaps = !isSelected && !isHovered && labelBoxes.Any(existing => existing.IntersectsWith(box));
                if (!overlaps && box.Left >= 2 && box.Top >= 2 && box.Bottom <= h - 22)
                {
                    labelBoxes.Add(box);
                    var pillColor = Color.FromArgb(dark ? (byte)205 : (byte)220, surfaceColor.R, surfaceColor.G, surfaceColor.B);
                    dc.DrawRoundedRectangle(new SolidColorBrush(pillColor), isSelected ? new Pen(new SolidColorBrush(accentColor), 1) : null, box, 3, 3);
                    dc.DrawText(formatted, new Point(box.Left + 3, box.Top + 1));
                }
            }
        }

        // Empty state hint
        if (points.Length == 0)
        {
            var empty = new FormattedText("Run a ranking to plot cached cities on the map.",
                CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 12.5, mutedBrush, dpi);
            var box = new Rect((w - empty.Width) / 2 - 12, (h - empty.Height) / 2 - 8, empty.Width + 24, empty.Height + 16);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(225, surfaceColor.R, surfaceColor.G, surfaceColor.B)),
                framePen, box, 5, 5);
            dc.DrawText(empty, new Point(box.Left + 12, box.Top + 8));
        }

        // Attribution footer (bottom-right)
        var attributionText = WorldMapData.BuildAttribution(datasetAttribution);
        var attribution = new FormattedText(attributionText, CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), 9.5, mutedBrush, dpi);
        var attrBox = new Rect(Math.Max(6, w - attribution.Width - 14), h - attribution.Height - 8,
            Math.Min(w - 12, attribution.Width + 10), attribution.Height + 4);
        dc.DrawRoundedRectangle(
            new SolidColorBrush(Color.FromArgb(dark ? (byte)200 : (byte)215, surfaceColor.R, surfaceColor.G, surfaceColor.B)),
            null, attrBox, 3, 3);
        dc.DrawText(attribution, new Point(attrBox.Left + 5, attrBox.Top + 2));

        dc.Pop();
    }

    private Color MarkerColor(double value)
    {
        if (metricField is nameof(RankingRow.MinTemp) or nameof(RankingRow.MeanTemp) or nameof(RankingRow.MaxTemp))
            return NumericCells.MapTemperatureColor(value);
        if (metricField == nameof(RankingRow.Clear))
            return NumericCells.MapRelativeColor(value, 0, 100);
        return NumericCells.MapRelativeColor(value, scaleMin, scaleMax);
    }

    private static StreamGeometry BuildLandGeometry()
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            foreach (var polygon in WorldMapData.LandPolygons)
            {
                if (polygon.Length < 3) continue;
                var (x0, y0) = GeoProjection.Project(polygon[0].Lat, polygon[0].Lon);
                ctx.BeginFigure(new Point(x0, y0), isFilled: true, isClosed: true);
                for (var i = 1; i < polygon.Length; i++)
                {
                    var (xi, yi) = GeoProjection.Project(polygon[i].Lat, polygon[i].Lon);
                    ctx.LineTo(new Point(xi, yi), isStroked: true, isSmoothJoin: false);
                }
            }
        }
        geometry.Freeze();
        return geometry;
    }
}

namespace WeatherAnalyser.Core;

public static class GeoProjection
{
    public const double MaxLatitude = 82.0;

    /// <summary>
    /// Projects WGS84 latitude/longitude to normalized Web Mercator coordinates in [0, 1] x [0, 1].
    /// </summary>
    public static (double X, double Y) Project(double latitude, double longitude)
    {
        var clampedLat = Math.Clamp(double.IsFinite(latitude) ? latitude : 0, -MaxLatitude, MaxLatitude);
        var wrappedLon = NormalizeLongitude(double.IsFinite(longitude) ? longitude : 0);
        var x = (wrappedLon + 180.0) / 360.0;
        var latRad = clampedLat * Math.PI / 180.0;
        var mercator = Math.Log(Math.Tan(Math.PI / 4.0 + latRad / 2.0));
        var maxMercator = Math.Log(Math.Tan(Math.PI / 4.0 + MaxLatitude * Math.PI / 360.0));
        var y = 0.5 - mercator / (2.0 * maxMercator);
        return (Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1));
    }

    public static (double Latitude, double Longitude) Unproject(double x, double y)
    {
        var lon = Math.Clamp(x, 0, 1) * 360.0 - 180.0;
        var maxMercator = Math.Log(Math.Tan(Math.PI / 4.0 + MaxLatitude * Math.PI / 360.0));
        var mercator = (0.5 - Math.Clamp(y, 0, 1)) * (2.0 * maxMercator);
        var lat = (2.0 * Math.Atan(Math.Exp(mercator)) - Math.PI / 2.0) * 180.0 / Math.PI;
        return (Math.Clamp(lat, -MaxLatitude, MaxLatitude), lon);
    }

    public static double NormalizeLongitude(double longitude)
    {
        var normalized = ((longitude + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
        return normalized == -180.0 && longitude > 0 ? 180.0 : normalized;
    }

    /// <summary>
    /// Computes normalized center (X, Y) and zoom factor to frame a set of coordinates with padding.
    /// </summary>
    public static (double CenterX, double CenterY, double Zoom) FitBounds(
        IEnumerable<(double Latitude, double Longitude)> points,
        double viewportWidth,
        double viewportHeight,
        double minZoom = 1.0,
        double maxZoom = 16.0)
    {
        var projected = points.Select(p => Project(p.Latitude, p.Longitude)).ToArray();
        if (projected.Length == 0) return (0.5, 0.5, minZoom);
        if (projected.Length == 1) return (projected[0].X, projected[0].Y, Math.Clamp(4.0, minZoom, maxZoom));

        var minX = projected.Min(p => p.X);
        var maxX = projected.Max(p => p.X);
        var minY = projected.Min(p => p.Y);
        var maxY = projected.Max(p => p.Y);
        var spanX = Math.Max(0.03, (maxX - minX) * 1.45);
        var spanY = Math.Max(0.03, (maxY - minY) * 1.65);
        var aspect = viewportWidth > 1 && viewportHeight > 1 ? viewportWidth / viewportHeight : 1.5;
        var zoomX = 1.0 / spanX;
        var zoomY = (1.0 / spanY) * Math.Min(1.0, aspect / 1.45);
        var zoom = Math.Clamp(Math.Min(zoomX, zoomY), minZoom, maxZoom);
        // Slightly bias center downward so bottom attribution bar never crowds southern markers.
        var centerY = Math.Clamp((minY + maxY) / 2.0 + spanY * 0.04, 0.0, 1.0);
        return ((minX + maxX) / 2.0, centerY, zoom);
    }
}

public sealed record RankingFilterSpec(
    string? SearchText,
    string? Country,
    bool CompleteOnly,
    double? MinMetricValue,
    double? MaxMetricValue)
{
    public bool HasActiveFilter =>
        !string.IsNullOrWhiteSpace(SearchText) ||
        !string.IsNullOrWhiteSpace(Country) ||
        CompleteOnly ||
        MinMetricValue.HasValue ||
        MaxMetricValue.HasValue;

    public bool Matches(string cityLocation, string country, bool isComplete, double? metricValue)
    {
        if (CompleteOnly && !isComplete) return false;
        if (!string.IsNullOrWhiteSpace(Country) &&
            !string.Equals(country, Country, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(SearchText) &&
            !cityLocation.Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        if (MinMetricValue.HasValue || MaxMetricValue.HasValue)
        {
            if (!metricValue.HasValue || !double.IsFinite(metricValue.Value)) return false;
            if (MinMetricValue.HasValue && metricValue.Value < MinMetricValue.Value) return false;
            if (MaxMetricValue.HasValue && metricValue.Value > MaxMetricValue.Value) return false;
        }
        return true;
    }
}

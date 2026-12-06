namespace WeatherAnalyser.Core;

public readonly record struct GeoBoundingBox(double MinLat, double MaxLat, double MinLon, double MaxLon)
{
    public bool IsValid =>
        double.IsFinite(MinLat) && double.IsFinite(MaxLat) &&
        double.IsFinite(MinLon) && double.IsFinite(MaxLon) &&
        MinLat is >= -90 and <= 90 && MaxLat is >= -90 and <= 90 &&
        MinLon is >= -180 and <= 180 && MaxLon is >= -180 and <= 180 &&
        MinLat <= MaxLat && MinLon <= MaxLon;

    public double MidLatitude => (MinLat + MaxLat) / 2.0;
}

public enum GridFeasibilityTier
{
    Practical,
    QuotaConstrained,
    InfeasibleOnFreeApi
}

public sealed record GridFeasibilityEstimate(
    string Name,
    GeoBoundingBox SnappedBounds,
    double StepDegrees,
    int LatCount,
    int LonCount,
    int CellCount,
    double ApproxSpacingNorthSouthKm,
    double ApproxSpacingEastWestKm,
    int Years,
    int BaseFieldCount,
    int OptionalFieldCount,
    int HttpRequests,
    double EstimatedWeightedCalls,
    double FreeDayShare,
    double FreeMonthShare,
    double MinHoursAtFreeHourLimit,
    double MinDaysAtFreeDayLimit,
    double EstimatedRawHourlyMiB,
    double EstimatedDerivedMonthlyMiB,
    GridFeasibilityTier Tier);

public static class SpatialGridFeasibility
{
    public const double Era5ResolutionDegrees = 0.25;
    private const int BaseFieldCount = 5;
    private const double BaseRawMiBPerCellYear = 0.20;
    private const double OptionalGroupRawMiBPerCellYear = 0.12;
    private const double DerivedMonthlyMiBPerCell = 0.0025;
    private const double KmPerDegreeLatitude = 111.32;

    public static GeoBoundingBox SnapToEra5Grid(GeoBoundingBox box, double stepDegrees = Era5ResolutionDegrees)
    {
        if (!box.IsValid) throw new ArgumentOutOfRangeException(nameof(box));
        ValidateStep(stepDegrees);
        var minLat = Math.Clamp(Math.Floor(box.MinLat / stepDegrees) * stepDegrees, -90, 90);
        var maxLat = Math.Clamp(Math.Ceiling(box.MaxLat / stepDegrees) * stepDegrees, -90, 90);
        var minLon = Math.Clamp(Math.Floor(box.MinLon / stepDegrees) * stepDegrees, -180, 180);
        var maxLon = Math.Clamp(Math.Ceiling(box.MaxLon / stepDegrees) * stepDegrees, -180, 180);
        return new GeoBoundingBox(minLat, maxLat, minLon, maxLon);
    }

    public static (double Latitude, double Longitude)[] SampleGridCenters(GeoBoundingBox box, double stepDegrees = Era5ResolutionDegrees)
    {
        var snapped = SnapToEra5Grid(box, stepDegrees);
        var latCount = CountSteps(snapped.MinLat, snapped.MaxLat, stepDegrees);
        var lonCount = CountSteps(snapped.MinLon, snapped.MaxLon, stepDegrees);
        var points = new (double Latitude, double Longitude)[checked(latCount * lonCount)];
        var index = 0;
        for (var i = 0; i < latCount; i++)
        {
            var lat = Math.Round(snapped.MinLat + i * stepDegrees, 4);
            for (var j = 0; j < lonCount; j++)
            {
                var lon = Math.Round(snapped.MinLon + j * stepDegrees, 4);
                points[index++] = (lat, lon);
            }
        }
        return points;
    }

    public static GridFeasibilityEstimate Evaluate(
        string name,
        GeoBoundingBox box,
        double stepDegrees,
        YearRange range,
        IReadOnlyList<WeatherGroup>? optionalGroups = null)
    {
        if (!box.IsValid) throw new ArgumentOutOfRangeException(nameof(box));
        ValidateStep(stepDegrees);
        if (range.First < HistoryLoader.FirstSupportedYear || range.Last > HistoryLoader.LastCacheableYear || range.Last < range.First)
            throw new ArgumentOutOfRangeException(nameof(range));

        var snapped = SnapToEra5Grid(box, stepDegrees);
        var latCount = CountSteps(snapped.MinLat, snapped.MaxLat, stepDegrees);
        var lonCount = CountSteps(snapped.MinLon, snapped.MaxLon, stepDegrees);
        var cellCount = checked(latCount * lonCount);

        var groups = optionalGroups?.Distinct().ToArray() ?? [];
        var optionalFields = groups.Sum(group => OptionalWeather.Fields(group).Count);

        // Compute exact per-cell weighted calls using OpenMeteoClient.EstimateArchiveCalls across range + 2 boundary slices.
        double callsPerCell = 0;
        var requestsPerCell = 0;
        for (var year = range.First - 1; year <= range.Last + 1; year++)
        {
            var (start, end) = HistoryLoader.RequestedUtcRange(range, year);
            callsPerCell += OpenMeteoClient.EstimateArchiveCalls(start, end, BaseFieldCount);
            requestsPerCell++;
            foreach (var group in groups)
            {
                var fieldCount = OptionalWeather.Fields(group).Count;
                callsPerCell += OpenMeteoClient.EstimateArchiveCalls(start, end, fieldCount);
                requestsPerCell++;
            }
        }

        var totalCalls = callsPerCell * cellCount;
        var totalRequests = checked(requestsPerCell * cellCount);
        var freeDayShare = totalCalls / OpenMeteoClient.FreeCallsPerDay;
        var freeMonthShare = totalCalls / OpenMeteoClient.FreeCallsPerMonth;
        var minHours = totalCalls / OpenMeteoClient.FreeCallsPerHour;
        var minDays = totalCalls / OpenMeteoClient.FreeCallsPerDay;

        var rawMiB = cellCount * range.Count * (BaseRawMiBPerCellYear + groups.Length * OptionalGroupRawMiBPerCellYear);
        var derivedMiB = cellCount * DerivedMonthlyMiBPerCell * (1 + groups.Length * 0.5);

        var spacingNsKm = stepDegrees * KmPerDegreeLatitude;
        var spacingEwKm = spacingNsKm * Math.Max(0.05, Math.Cos(snapped.MidLatitude * Math.PI / 180.0));

        var tier = freeDayShare <= 0.5 && cellCount <= 100
            ? GridFeasibilityTier.Practical
            : freeMonthShare <= 0.5
                ? GridFeasibilityTier.QuotaConstrained
                : GridFeasibilityTier.InfeasibleOnFreeApi;

        return new GridFeasibilityEstimate(
            name,
            snapped,
            stepDegrees,
            latCount,
            lonCount,
            cellCount,
            spacingNsKm,
            spacingEwKm,
            range.Count,
            BaseFieldCount,
            optionalFields,
            totalRequests,
            totalCalls,
            freeDayShare,
            freeMonthShare,
            minHours,
            minDays,
            rawMiB,
            derivedMiB,
            tier);
    }

    public static GridFeasibilityEstimate[] StandardScenarios(YearRange range, IReadOnlyList<WeatherGroup>? optionalGroups = null) =>
    [
        Evaluate("Metro / local (2° × 2°, 0.25°)", new(51.25, 53.25, 20.0, 22.0), 0.25, range, optionalGroups),
        Evaluate("Country — Poland (6° × 10°, 0.25°)", new(49.0, 55.0, 14.0, 24.0), 0.25, range, optionalGroups),
        Evaluate("Country — Poland coarse (6° × 10°, 1.0°)", new(49.0, 55.0, 14.0, 24.0), 1.0, range, optionalGroups),
        Evaluate("Central/Western Europe (15° × 20°, 0.25°)", new(42.0, 57.0, -2.0, 18.0), 0.25, range, optionalGroups),
        Evaluate("Continental Europe (35° × 45°, 0.25°)", new(36.0, 71.0, -10.0, 35.0), 0.25, range, optionalGroups)
    ];

    private static void ValidateStep(double stepDegrees)
    {
        if (!double.IsFinite(stepDegrees) || stepDegrees < Era5ResolutionDegrees || stepDegrees > 10.0)
            throw new ArgumentOutOfRangeException(nameof(stepDegrees), "Grid step must be between 0.25° and 10°.");
        var multiple = stepDegrees / Era5ResolutionDegrees;
        if (Math.Abs(multiple - Math.Round(multiple)) > 1e-6)
            throw new ArgumentOutOfRangeException(nameof(stepDegrees), "Grid step must be a multiple of ERA5 0.25° resolution.");
    }

    private static int CountSteps(double min, double max, double step) =>
        (int)Math.Round((max - min) / step) + 1;
}

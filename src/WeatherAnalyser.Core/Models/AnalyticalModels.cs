namespace WeatherAnalyser.Core;

public enum RankingMetricKind
{
    MinTemp,
    MeanTemp,
    MaxTemp,
    TempSpread,
    Rain,
    Snow,
    Clear
}

public enum RankingCoverageStatus
{
    Comparable,
    InsufficientCoverage,
    NonComparable,
    IncompleteArchive
}

public readonly record struct MetricCoverageSummary(
    RankingCoverageStatus Status,
    int ValidCount,
    int ExpectedCount,
    int MatchedYears,
    int ExpectedYears,
    string UnitLabel,
    string? ExclusionReason = null,
    int MatchedCount = 0)
{
    public bool IsComparable => Status == RankingCoverageStatus.Comparable;
    public double Ratio => ExpectedCount > 0 ? (double)ValidCount / ExpectedCount : 0d;
}

public sealed record TempYearBucket(
    int Year,
    int ValidDays,
    int ExpectedDays,
    double SumMin,
    double Mean,
    double M2,
    double SumMax);

public sealed record PrecipYearBucket(int Year, double? Rain, double? Snow);

public sealed record WeatherYearBucket(int Year, int ClearHours, int ValidHours, int ExpectedHours);

public sealed record RankingAggregateKey(
    int CityId,
    string TimeZone,
    DatasetIdentity Dataset,
    YearRange Range,
    LocalWindow Window,
    int AlgorithmVersion,
    string SourceFingerprint);

public sealed record MonthlyRankingAggregate(
    int Month,
    double? MinTemp,
    double? MeanTemp,
    double? MaxTemp,
    double? TempSpread,
    double? Rain,
    double? Snow,
    double? Clear,
    int ValidTempDays,
    int ExpectedTempDays,
    int ValidRainMonths,
    int ValidSnowMonths,
    int ValidWeatherHours,
    int ExpectedRainMonths = 0,
    int ExpectedSnowMonths = 0,
    int ExpectedWeatherHours = 0,
    TempYearBucket[]? TempYears = null,
    PrecipYearBucket[]? PrecipYears = null,
    WeatherYearBucket[]? WeatherYears = null)
{
    public static MonthlyRankingAggregate From(ClimateMonth month)
    {
        var min = month.Temperature(TemperatureMeasure.Minimum);
        var mean = month.Temperature(TemperatureMeasure.Mean);
        var max = month.Temperature(TemperatureMeasure.Maximum);
        var rain = month.PrecipitationStats(PrecipitationMeasure.Rain);
        var snow = month.PrecipitationStats(PrecipitationMeasure.Snowfall);
        static double? Publish(double value) => double.IsFinite(value) ? value : null;

        var daysByYear = month.Days.ToLookup(day => day.Date.Year);
        var allYears = month.Precipitation.Select(p => p.Year)
            .Concat(month.Weather.Select(w => w.Year))
            .Concat(month.WindowsByYear.Keys)
            .Distinct()
            .Order()
            .ToArray();

        var tempYears = allYears.Select(year =>
        {
            var days = daysByYear[year].ToArray();
            var expected = month.WindowsByYear.GetValueOrDefault(year);
            if (days.Length == 0)
                return new TempYearBucket(year, 0, expected, 0, 0, 0, 0);
            var sumMin = 0d;
            var sumMax = 0d;
            var wMean = 0d;
            var m2 = 0d;
            for (var i = 0; i < days.Length; i++)
            {
                sumMin += days[i].Minimum;
                sumMax += days[i].Maximum;
                var delta = days[i].Mean - wMean;
                wMean += delta / (i + 1);
                m2 += delta * (days[i].Mean - wMean);
            }
            return new TempYearBucket(year, days.Length, expected, sumMin, wMean, m2, sumMax);
        }).ToArray();

        var precipYears = month.Precipitation
            .OrderBy(p => p.Year)
            .Select(p => new PrecipYearBucket(p.Year, Publish(p.Rain), Publish(p.Snowfall)))
            .ToArray();

        var weatherYears = month.Weather
            .OrderBy(w => w.Year)
            .Select(w => new WeatherYearBucket(w.Year, w.Counts[(int)WeatherType.Clear], w.Valid, w.Expected))
            .ToArray();

        return new(
            month.Month,
            Publish(min.Mean),
            Publish(mean.Mean),
            Publish(max.Mean),
            Publish(mean.StandardDeviation),
            Publish(rain.Mean),
            Publish(snow.Mean),
            Publish(month.WeatherShare(WeatherType.Clear)),
            mean.Count,
            month.TemperatureWindows,
            rain.Count,
            snow.Count,
            month.Weather.Sum(row => row.Valid),
            month.Precipitation.Length,
            month.Precipitation.Length,
            month.Weather.Sum(row => row.Expected),
            tempYears,
            precipYears,
            weatherYears);
    }

    public bool Equals(MonthlyRankingAggregate? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return Month == other.Month &&
            MinTemp == other.MinTemp && MeanTemp == other.MeanTemp && MaxTemp == other.MaxTemp &&
            TempSpread == other.TempSpread && Rain == other.Rain && Snow == other.Snow && Clear == other.Clear &&
            ValidTempDays == other.ValidTempDays && ExpectedTempDays == other.ExpectedTempDays &&
            ValidRainMonths == other.ValidRainMonths && ValidSnowMonths == other.ValidSnowMonths &&
            ValidWeatherHours == other.ValidWeatherHours &&
            ExpectedRainMonths == other.ExpectedRainMonths && ExpectedSnowMonths == other.ExpectedSnowMonths &&
            ExpectedWeatherHours == other.ExpectedWeatherHours &&
            SequenceEquals(TempYears, other.TempYears) &&
            SequenceEquals(PrecipYears, other.PrecipYears) &&
            SequenceEquals(WeatherYears, other.WeatherYears);
    }

    public override int GetHashCode() =>
        HashCode.Combine(Month, MinTemp, MeanTemp, MaxTemp, Rain, Snow, Clear, ValidTempDays);

    private static bool SequenceEquals<T>(T[]? left, T[]? right) =>
        ReferenceEquals(left, right) || (left is not null && right is not null && left.SequenceEqual(right));
}

public sealed record CityRankingAggregate(RankingAggregateKey Key, MonthlyRankingAggregate[] Months)
{
    public static CityRankingAggregate From(ClimateCity climate, RankingAggregateKey key) =>
        new(key, climate.Months.Select(MonthlyRankingAggregate.From).ToArray());

    public bool IsValidFor(RankingAggregateKey expected)
    {
        if (Key != expected || Months is null || Months.Length != 12) return false;
        for (var i = 0; i < 12; i++)
        {
            var m = Months[i];
            if (m is null || m.Month != i + 1) return false;
            if (!IsFiniteOrNull(m.MinTemp) || !IsFiniteOrNull(m.MeanTemp) || !IsFiniteOrNull(m.MaxTemp) ||
                !IsFiniteOrNull(m.TempSpread) || !IsFiniteOrNull(m.Rain) || !IsFiniteOrNull(m.Snow) ||
                !IsFiniteOrNull(m.Clear))
                return false;
            if (m.ValidTempDays < 0 || m.ExpectedTempDays < m.ValidTempDays ||
                m.ValidRainMonths < 0 || m.ExpectedRainMonths < m.ValidRainMonths ||
                m.ValidSnowMonths < 0 || m.ExpectedSnowMonths < m.ValidSnowMonths ||
                m.ValidWeatherHours < 0 || m.ExpectedWeatherHours < m.ValidWeatherHours)
                return false;
            if (m.TempYears is null || m.PrecipYears is null || m.WeatherYears is null)
                return false;
            if (m.TempYears.Length != expected.Range.Count ||
                m.PrecipYears.Length != expected.Range.Count ||
                m.WeatherYears.Length != expected.Range.Count)
                return false;
        }
        return true;
    }

    private static bool IsFiniteOrNull(double? value) => !value.HasValue || double.IsFinite(value.Value);
}

public sealed record BulkRankingCity(
    City City,
    bool Complete,
    MonthlyRankingAggregate[]? Months,
    DatasetIdentity? Dataset,
    bool FromCache,
    string? SourceFingerprint = null);

public sealed record RankingEvaluatedCity(
    BulkRankingCity Source,
    int? Rank,
    double? MetricValue,
    MetricCoverageSummary Coverage,
    double? MinTemp,
    double? MeanTemp,
    double? MaxTemp,
    double? TempSpread,
    double? Rain,
    double? Snow,
    double? Clear);

public sealed record RankingCohortResult(
    RankingMetricKind Metric,
    bool Ascending,
    int MonthIndex,
    int CohortSize,
    int MatchedYears,
    int ExpectedYears,
    RankingEvaluatedCity[] Cities,
    int[]? AlignedYears = null);

public sealed record RankingSnapshot(
    YearRange Range,
    LocalWindow Window,
    int MonthIndex,
    string SortMetric,
    bool SortAscending,
    RankingFilterSpec Filter,
    bool IsStale,
    BulkRankingCity[] Cities,
    DateTimeOffset ComputedUtc)
{
    public int Month => MonthIndex + 1;
}

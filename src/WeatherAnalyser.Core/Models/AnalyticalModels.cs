namespace WeatherAnalyser.Core;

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
    int ValidWeatherHours)
{
    public static MonthlyRankingAggregate From(ClimateMonth month)
    {
        var min = month.Temperature(TemperatureMeasure.Minimum);
        var mean = month.Temperature(TemperatureMeasure.Mean);
        var max = month.Temperature(TemperatureMeasure.Maximum);
        var rain = month.PrecipitationStats(PrecipitationMeasure.Rain);
        var snow = month.PrecipitationStats(PrecipitationMeasure.Snowfall);
        static double? Publish(double value) => double.IsFinite(value) ? value : null;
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
            month.Weather.Sum(row => row.Valid));
    }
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
            if (m.ValidTempDays < 0 || m.ExpectedTempDays < 0 || m.ValidRainMonths < 0 ||
                m.ValidSnowMonths < 0 || m.ValidWeatherHours < 0)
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
    bool FromCache);

namespace WeatherAnalyser.Core;

internal static class ClimateSeasonSamples
{
    internal static int[] Months(ClimateSeason season) => season switch
    {
        ClimateSeason.Winter => [12, 1, 2],
        ClimateSeason.Spring => [3, 4, 5],
        ClimateSeason.Summer => [6, 7, 8],
        ClimateSeason.Autumn => [9, 10, 11],
        _ => [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12]
    };

    internal static int MinimumYears(YearRange range, ClimateSeason season) =>
        Math.Max(1, (int)Math.Ceiling((range.Count - (season == ClimateSeason.Winter ? 1 : 0)) * RankingEngine.MinimumCoverageRatio));

    internal static Dictionary<int, double> Values(BulkRankingCity city, YearRange range, ClimateSeason season,
        RankingMetricKind metric, bool monthlyPrecipitation = false)
    {
        if (!city.Complete || city.Months is not { Length: 12 } months) return [];
        var seasonMonths = Months(season);
        var yearly = seasonMonths.Select(month =>
        {
            var m = months[month - 1];
            var temperature = (m.TempYears ?? []).ToDictionary(bucket => bucket.Year);
            var precipitation = (m.PrecipYears ?? []).ToDictionary(bucket => bucket.Year);
            var weather = (m.WeatherYears ?? []).ToDictionary(bucket => bucket.Year);
            return (Month: month, Temperature: temperature, Precipitation: precipitation, Weather: weather);
        }).ToArray();

        var result = new Dictionary<int, double>();
        for (var year = range.First + (season == ClimateSeason.Winter ? 1 : 0); year <= range.Last; year++)
        {
            var observed = new List<(int Count, double Sum, double SumSquares)>(seasonMonths.Length);
            foreach (var m in yearly)
            {
                var calendarYear = year - (season == ClimateSeason.Winter && m.Month == 12 ? 1 : 0);
                switch (metric)
                {
                    case RankingMetricKind.Rain or RankingMetricKind.Snow:
                        if (m.Precipitation.TryGetValue(calendarYear, out var precipitation) &&
                            (metric == RankingMetricKind.Rain ? precipitation.Rain : precipitation.Snow) is double amount &&
                            double.IsFinite(amount))
                            observed.Add((1, amount, 0));
                        break;
                    case RankingMetricKind.Clear:
                        if (m.Weather.TryGetValue(calendarYear, out var weather) && weather.ExpectedHours > 0 &&
                            weather.ValidHours == weather.ExpectedHours)
                            observed.Add((weather.ValidHours, weather.ClearHours * 100d, 0));
                        break;
                    default:
                        if (m.Temperature.TryGetValue(calendarYear, out var temp) &&
                            temp.ValidDays == DateTime.DaysInMonth(calendarYear, m.Month))
                            observed.Add((temp.ValidDays, metric switch
                            {
                                RankingMetricKind.MinTemp => temp.SumMin,
                                RankingMetricKind.MaxTemp => temp.SumMax,
                                _ => temp.Mean * temp.ValidDays
                            }, temp.M2 + temp.ValidDays * temp.Mean * temp.Mean));
                        break;
                }
            }
            if (observed.Count != seasonMonths.Length) continue;
            var count = observed.Sum(row => row.Count);
            var sum = observed.Sum(row => row.Sum);
            result[year] = metric switch
            {
                RankingMetricKind.Rain or RankingMetricKind.Snow => monthlyPrecipitation ? sum / count : sum,
                RankingMetricKind.TempSpread => Math.Sqrt(Math.Max(0, (observed.Sum(row => row.SumSquares) - sum * sum / count) / (count - 1))),
                _ => sum / count
            };
        }
        return result;
    }

    internal static int[] SharedYears(IEnumerable<IEnumerable<int>> populations)
    {
        HashSet<int>? shared = null;
        foreach (var years in populations)
        {
            if (shared is null) shared = years.ToHashSet();
            else shared.IntersectWith(years);
        }
        return shared?.Order().ToArray() ?? [];
    }

    internal static Dictionary<int, double>? OptionalValues(IReadOnlyList<OptionalAnalysis>? source, int cityId,
        WeatherMetric metric, YearRange range, ClimateSeason season)
    {
        var series = source?.SelectMany(group => group.Series).FirstOrDefault(item => item.CityId == cityId && item.Metric == metric);
        if (series is null) return null;
        var seasonMonths = Months(season);
        if (seasonMonths.Any(month => series.Months[month - 1].Years is null)) return null;
        var yearly = seasonMonths.Select(month =>
            (Month: month, ByYear: series.Months[month - 1].Years!.ToDictionary(item => item.Year))).ToArray();
        var result = new Dictionary<int, double>();
        for (var year = range.First + (season == ClimateSeason.Winter ? 1 : 0); year <= range.Last; year++)
        {
            var total = 0d;
            var count = 0;
            var complete = true;
            foreach (var m in yearly)
            {
                var calendarYear = year - (season == ClimateSeason.Winter && m.Month == 12 ? 1 : 0);
                var expected = DateTime.DaysInMonth(calendarYear, m.Month);
                if (!m.ByYear.TryGetValue(calendarYear, out var bucket) || bucket.ComparableDays != expected || !double.IsFinite(bucket.Value))
                {
                    complete = false;
                    break;
                }
                total += bucket.Value * expected;
                count += expected;
            }
            if (complete && count > 0) result[year] = total / count;
        }
        return result;
    }

    internal static double? OptionalValue(IReadOnlyList<OptionalAnalysis>? source, int cityId, WeatherMetric metric,
        YearRange range, ClimateSeason season, IReadOnlyList<int>? matchedYears = null)
    {
        if (OptionalValues(source, cityId, metric, range, season) is { } byYear)
        {
            if (matchedYears is { Count: > 0 })
                return matchedYears.All(byYear.ContainsKey) ? matchedYears.Average(year => byYear[year]) : null;
            var expectedSeasons = range.Count - (season == ClimateSeason.Winter ? 1 : 0);
            return byYear.Count == expectedSeasons && expectedSeasons > 0 ? byYear.Values.Average() : null;
        }
        if (season == ClimateSeason.Winter) return null;
        var series = source?.SelectMany(group => group.Series).FirstOrDefault(item => item.CityId == cityId && item.Metric == metric);
        if (series is null) return null;
        if (matchedYears is { Count: > 0 } && matchedYears.Count != range.Count) return null;
        var total = 0d;
        var count = 0;
        foreach (var month in Months(season))
        {
            var expected = Enumerable.Range(range.First, range.Count).Sum(year => DateTime.DaysInMonth(year, month));
            var value = series.Months[month - 1];
            if (value.ComparableDays != expected || value.Value is not double observed || !double.IsFinite(observed)) return null;
            total += observed * expected;
            count += expected;
        }
        return count == 0 ? null : total / count;
    }
}

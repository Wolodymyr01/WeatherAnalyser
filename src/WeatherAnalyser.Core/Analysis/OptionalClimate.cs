namespace WeatherAnalyser.Core;

public static class OptionalClimate
{
    public static OptionalAnalysis Calculate(WeatherGroup group, IReadOnlyList<CityHistory> histories, YearRange range,
        Func<CityHistory, int, OptionalChunk?> read, CancellationToken token = default)
    {
        var fields = OptionalWeather.Fields(group);
        var firstDate = new DateOnly(range.First, 1, 1);
        var endDate = new DateOnly(range.Last + 1, 1, 1);
        var dayCount = endDate.DayNumber - firstDate.DayNumber;
        var initial = histories.Select(city => FindFirst(city, range, read, token)).ToArray();
        if (initial.All(item => item.Chunk is null)) return new(group, []);
        var cities = histories.Select((city, index) =>
            ReadDays(city, range, firstDate, dayCount, fields, initial[index], read, token)).ToArray();
        var series = new List<OptionalMetricSeries>();
        for (var field = 0; field < fields.Count; field++)
        {
            token.ThrowIfCancellationRequested();
            if (!cities.Any(city => city[field].Any(day => day.Valid > 0))) continue;
            var months = histories.Select(_ => new OptionalMonth[12]).ToArray();
            for (var month = 1; month <= 12; month++)
            {
                var totals = new MonthTotal[cities.Length];
                var yearTotals = Enumerable.Range(0, cities.Length).Select(_ => new List<OptionalYearMonth>()).ToArray();
                for (var year = range.First; year <= range.Last; year++)
                {
                    var first = new DateOnly(year, month, 1).DayNumber - firstDate.DayNumber;
                    for (var day = first; day < first + DateTime.DaysInMonth(year, month); day++)
                        for (var city = 0; city < cities.Length; city++)
                            totals[city].AddCoverage(cities[city][field][day]);
                }

                var compared = Enumerable.Range(0, cities.Length).Where(city => totals[city].Eligible > 0).ToArray();
                for (var year = range.First; year <= range.Last; year++)
                {
                    var first = new DateOnly(year, month, 1).DayNumber - firstDate.DayNumber;
                    var yearSum = new double[cities.Length];
                    var yearDays = new int[cities.Length];
                    for (var day = first; day < first + DateTime.DaysInMonth(year, month); day++)
                    {
                        if (!compared.All(city => cities[city][field][day].Complete)) continue;
                        foreach (var city in compared)
                        {
                            var val = cities[city][field][day].Value(fields[field].Meaning);
                            totals[city].AddValue(val);
                            yearSum[city] += val;
                            yearDays[city]++;
                        }
                    }
                    foreach (var city in compared)
                    {
                        if (yearDays[city] > 0)
                            yearTotals[city].Add(new(year, month, yearSum[city] / yearDays[city], yearDays[city]));
                    }
                }
                for (var city = 0; city < cities.Length; city++)
                    months[city][month - 1] = totals[city].MakeMonth(month, yearTotals[city].Count > 0 ? yearTotals[city].ToArray() : null);
            }
            for (var city = 0; city < cities.Length; city++)
                series.Add(new(histories[city].City.Id, fields[field].Metric, months[city]));
        }
        return new(group, series.ToArray());
    }

    private static (int Year, OptionalChunk? Chunk) FindFirst(CityHistory history, YearRange range,
        Func<CityHistory, int, OptionalChunk?> read, CancellationToken token)
    {
        for (var year = range.First - 1; year <= range.Last + 1; year++)
        {
            token.ThrowIfCancellationRequested();
            if (read(history, year) is { } chunk) return (year, chunk);
        }
        return (range.Last + 2, null);
    }

    private static DayTotal[][] ReadDays(CityHistory history, YearRange range, DateOnly first, int dayCount,
        IReadOnlyList<WeatherField> fields, (int Year, OptionalChunk? Chunk) initial,
        Func<CityHistory, int, OptionalChunk?> read, CancellationToken token)
    {
        var days = new DayTotal[fields.Count][];
        using var clock = new CityClock(history.City.TimeZone);
        for (var field = 0; field < days.Length; field++) days[field] = new DayTotal[dayCount];
        for (var year = range.First - 1; year <= range.Last + 1; year++)
        {
            token.ThrowIfCancellationRequested();
            var chunk = year == initial.Year ? initial.Chunk : year < initial.Year ? null : read(history, year);
            var (start, end) = HistoryLoader.RequestedUtcRange(range, year);
            var previous = clock.LocalTime(start - 3600);
            for (var utc = start; utc < end; utc += 3600)
            {
                if (utc % 86400 == 0) token.ThrowIfCancellationRequested();
                var current = clock.LocalTime(utc);
                var final = clock.LocalTime(utc - 1);
                var previousDay = DateOnly.FromDateTime(previous).DayNumber - first.DayNumber;
                var finalDay = DateOnly.FromDateTime(final).DayNumber - first.DayNumber;
                var currentDay = DateOnly.FromDateTime(current).DayNumber - first.DayNumber;
                var split = previousDay != finalDay ? clock.SecondsBeforeLocalDayEnds(utc - 3600, previous.Date) : 3600;
                var present = chunk is not null && utc >= chunk.StartUtc && utc < chunk.EndUtc;
                for (var field = 0; field < fields.Count; field++)
                {
                    var column = days[field];
                    var definition = fields[field];
                    var value = present ? chunk!.Columns[field][(utc - chunk.StartUtc) / 3600] : float.NaN;
                    void Add(int day, int seconds)
                    {
                        if ((uint)day < (uint)dayCount)
                            column[day].Add(present, definition.IsValid(value), value, seconds, definition.Meaning);
                    }
                    if (definition.Meaning is HourlyMeaning.Instant or HourlyMeaning.DailyPeak) Add(currentDay, 3600);
                    else
                    {
                        Add(previousDay, split);
                        if (split < 3600) Add(finalDay, 3600 - split);
                    }
                }
                previous = current;
            }
        }
        return days;
    }

    private struct DayTotal
    {
        internal int Expected;
        internal int Present;
        internal int Valid;
        private double total;

        internal readonly bool Complete => Expected > 0 && Valid == Expected;

        internal void Add(bool present, bool valid, float value, int seconds, HourlyMeaning meaning)
        {
            Expected++;
            if (present) Present++;
            if (!valid) return;
            Valid++;
            total = meaning switch
            {
                HourlyMeaning.DailyPeak => Math.Max(total, value),
                HourlyMeaning.PrecedingMeanPower => total + value * (seconds / 1_000_000d),
                HourlyMeaning.PrecedingDuration => total + value * (seconds / (3600d * 3600)),
                _ => total + value
            };
        }

        internal readonly double Value(HourlyMeaning meaning) => meaning == HourlyMeaning.Instant ? total / Valid : total;
    }

    private struct MonthTotal
    {
        internal int Eligible;
        private int comparable;
        private int expected;
        private int present;
        private int valid;
        private double sum;

        internal void AddCoverage(DayTotal day)
        {
            expected += day.Expected;
            present += day.Present;
            valid += day.Valid;
            if (day.Complete) Eligible++;
        }

        internal void AddValue(double value)
        {
            comparable++;
            sum += value;
        }

        internal readonly OptionalMonth MakeMonth(int month, OptionalYearMonth[]? years = null) =>
            new(month, comparable > 0 ? sum / comparable : null, comparable, Eligible, new(expected, present, valid), years);
    }
}

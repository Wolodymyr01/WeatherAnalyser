namespace WeatherAnalyser.Core;

public sealed record WeatherDay(DateOnly Date, double? Minimum, double? Maximum, double? Precipitation,
    ObservationCount TemperatureCoverage, ObservationCount PrecipitationCoverage);

public sealed record DailyWeather(City City, DatasetIdentity? Dataset, WeatherDay[] Days);

public static class DailyWeatherSeries
{
    public static DailyWeather Read(CityHistory history, DateOnly first, DateOnly last, CancellationToken token = default)
    {
        var days = new Accumulator[last.DayNumber - first.DayNumber + 1];
        using var clock = new CityClock(history.City.TimeZone);
        var start = ToUtc(first.AddDays(-2));
        var end = ToUtc(last.AddDays(3));
        var chunks = history.Chunks.Values.Where(chunk => chunk.StartUtc < end && chunk.EndUtc > start)
            .OrderBy(chunk => chunk.StartUtc).ToArray();
        var identities = chunks.Select(chunk => chunk.Dataset).Distinct().ToArray();
        if (identities.Length > 1 || identities.Any(identity => !identity.IsSupported))
            throw new InvalidDataException("Daily weather requires a compatible archive identity.");
        var chunkIndex = 0;
        var previous = clock.LocalTime(start - 3600);
        for (var utc = start; utc < end; utc += 3600)
        {
            if (utc % 86400 == 0) token.ThrowIfCancellationRequested();
            while (chunkIndex < chunks.Length && chunks[chunkIndex].EndUtc <= utc) chunkIndex++;
            var chunk = chunkIndex < chunks.Length ? chunks[chunkIndex] : null;
            Hour? hour = chunk is not null && chunk.StartUtc <= utc ? chunk.Hours[(utc - chunk.StartUtc) / 3600] : null;
            var local = clock.LocalTime(utc);
            var priorDay = Index(previous);
            var currentDay = Index(local);
            if ((uint)currentDay < (uint)days.Length) days[currentDay].AddTemperature(hour);
            var finalDay = Index(clock.LocalTime(utc - 1));
            if (priorDay == finalDay) AddPrecipitation(priorDay, hour, 1);
            else
            {
                var elapsed = clock.SecondsBeforeLocalDayEnds(utc - 3600, previous.Date);
                AddPrecipitation(priorDay, hour, elapsed / 3600d);
                AddPrecipitation(finalDay, hour, 1 - elapsed / 3600d);
            }
            previous = local;
        }
        return new(history.City, identities.SingleOrDefault(),
            days.Select((day, i) => day.Complete(first.AddDays(i))).ToArray());

        int Index(DateTime local) => DateOnly.FromDateTime(local).DayNumber - first.DayNumber;
        void AddPrecipitation(int index, Hour? hour, double fraction)
        {
            if ((uint)index < (uint)days.Length && fraction > 0) days[index].AddPrecipitation(hour, fraction);
        }
    }

    private static long ToUtc(DateOnly date) => new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();

    private struct Accumulator
    {
        private int temperatureExpected, temperaturePresent, temperatureValid;
        private int precipitationExpected, precipitationPresent, precipitationValid;
        private double min, max, total;

        internal void AddTemperature(Hour? hour)
        {
            temperatureExpected++;
            if (hour is not { } reading) return;
            temperaturePresent++;
            if (!float.IsFinite(reading.Temperature)) return;
            min = temperatureValid == 0 ? reading.Temperature : Math.Min(min, reading.Temperature);
            max = temperatureValid == 0 ? reading.Temperature : Math.Max(max, reading.Temperature);
            temperatureValid++;
        }

        internal void AddPrecipitation(Hour? hour, double fraction)
        {
            precipitationExpected++;
            if (hour is not { } reading) return;
            precipitationPresent++;
            if (!float.IsFinite(reading.Precipitation) || reading.Precipitation < 0) return;
            total += reading.Precipitation * fraction;
            precipitationValid++;
        }

        internal readonly WeatherDay Complete(DateOnly date)
        {
            var temperature = temperatureExpected > 0 && temperatureValid == temperatureExpected;
            var precipitation = precipitationExpected > 0 && precipitationValid == precipitationExpected;
            return new(date, temperature ? min : null, temperature ? max : null, precipitation ? Math.Round(total, 6) : null,
                new(temperatureExpected, temperaturePresent, temperatureValid),
                new(precipitationExpected, precipitationPresent, precipitationValid));
        }
    }
}

public enum ExtremeMetric { TXx, TNn, FrostDays, TropicalNights, CDD, CWD, Rx1day, Rx5day, HeatwaveDays }
public enum ExtremeEventKind { Dry, Wet, Heatwave }
public sealed record ExtremeEvent(ExtremeEventKind Kind, DateOnly Start, DateOnly End, bool StartUncertain, bool EndUncertain)
{
    public int Days => End.DayNumber - Start.DayNumber + 1;
}

public sealed record ExtremeAnnual(int Year, double?[] Values, int TemperatureDays, int PrecipitationDays,
    int RollingPrecipitationDays, int ExpectedDays)
{
    public double? Get(ExtremeMetric metric) => Values[(int)metric];
}

public sealed record ExtremeSummary(ExtremeAnnual[] Years, ExtremeEvent[] Events);

public static class ClimateExtremes
{
    public static ExtremeSummary Calculate(DailyWeather weather, YearRange range, double heatThreshold, int heatDays,
        CancellationToken token = default)
    {
        if (!double.IsFinite(heatThreshold) || heatDays < 2)
            throw new ArgumentOutOfRangeException(nameof(heatDays));
        var days = weather.Days;
        var events = Runs(days, ExtremeEventKind.Dry, day => day.Precipitation is double value ? value < 1 : null, 1, token)
            .Concat(Runs(days, ExtremeEventKind.Wet, day => day.Precipitation is double value ? value >= 1 : null, 1, token))
            .Concat(Runs(days, ExtremeEventKind.Heatwave, day => day.Maximum is double value ? value > heatThreshold : null, heatDays, token))
            .Where(item => item.Start.Year <= range.Last && item.End.Year >= range.First)
            .OrderBy(item => item.Start).ThenBy(item => item.Kind).ToArray();
        var rolling = new double?[days.Length];
        var window = 0d;
        var valid = 0;
        for (var index = 0; index < days.Length; index++)
        {
            if (index % 366 == 0) token.ThrowIfCancellationRequested();
            if (days[index].Precipitation is double next) { window += next; valid++; }
            if (index >= 5 && days[index - 5].Precipitation is double old) { window -= old; valid--; }
            if (valid == 5) rolling[index] = Math.Max(0, window);
        }
        var years = new List<ExtremeAnnual>();
        var byYear = days.Select((day, i) => (day, i)).ToLookup(item => item.day.Date.Year);
        for (var year = range.First; year <= range.Last; year++)
        {
            token.ThrowIfCancellationRequested();
            var first = new DateOnly(year, 1, 1);
            var last = new DateOnly(year, 12, 31);
            var expected = last.DayNumber - first.DayNumber + 1;
            var series = byYear[year].ToArray();
            var temperature = series.Count(item => item.day.Maximum.HasValue && item.day.Minimum.HasValue);
            var precipitation = series.Count(item => item.day.Precipitation.HasValue);
            var rollingCount = series.Count(item => rolling[item.i].HasValue);
            var values = new double?[Enum.GetValues<ExtremeMetric>().Length];
            var fragments = events.Where(item => item.Start <= last && item.End >= first)
                .Select(item => (item.Kind, Days: Math.Min(last.DayNumber, item.End.DayNumber) -
                    Math.Max(first.DayNumber, item.Start.DayNumber) + 1)).ToArray();
            if (temperature == expected)
            {
                values[(int)ExtremeMetric.TXx] = series.Max(item => item.day.Maximum);
                values[(int)ExtremeMetric.TNn] = series.Min(item => item.day.Minimum);
                values[(int)ExtremeMetric.FrostDays] = series.Count(item => item.day.Minimum < 0);
                values[(int)ExtremeMetric.TropicalNights] = series.Count(item => item.day.Minimum > 20);
                values[(int)ExtremeMetric.HeatwaveDays] = fragments.Where(item => item.Kind == ExtremeEventKind.Heatwave).Sum(item => item.Days);
            }
            if (precipitation == expected)
            {
                values[(int)ExtremeMetric.CDD] = fragments.Where(item => item.Kind == ExtremeEventKind.Dry).Select(item => item.Days).DefaultIfEmpty().Max();
                values[(int)ExtremeMetric.CWD] = fragments.Where(item => item.Kind == ExtremeEventKind.Wet).Select(item => item.Days).DefaultIfEmpty().Max();
                values[(int)ExtremeMetric.Rx1day] = series.Max(item => item.day.Precipitation);
            }
            if (rollingCount == expected) values[(int)ExtremeMetric.Rx5day] = series.Max(item => rolling[item.i]);
            years.Add(new(year, values, temperature, precipitation, rollingCount, expected));
        }
        return new(years.ToArray(), events);
    }

    private static IEnumerable<ExtremeEvent> Runs(WeatherDay[] days, ExtremeEventKind kind,
        Func<WeatherDay, bool?> qualifies, int minimum, CancellationToken token)
    {
        var first = -1;
        var startsUncertain = false;
        bool? prior = null;
        for (var index = 0; index <= days.Length; index++)
        {
            if (index % 366 == 0) token.ThrowIfCancellationRequested();
            var match = index < days.Length ? qualifies(days[index]) : null;
            if (match == true && first < 0)
            {
                first = index;
                startsUncertain = prior is null;
            }
            if (match != true && first >= 0)
            {
                if (index - first >= minimum)
                    yield return new(kind, days[first].Date, days[index - 1].Date, startsUncertain, match is null);
                first = -1;
            }
            prior = match;
        }
    }
}

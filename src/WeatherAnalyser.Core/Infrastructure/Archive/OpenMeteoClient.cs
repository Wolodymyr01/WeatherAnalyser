using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace WeatherAnalyser.Core;

public interface IWeatherArchive
{
    Task<ArchiveChunk> DownloadAsync(City city, long start, long end, CancellationToken cancellationToken);
}

public interface IOptionalWeatherArchive
{
    Task<OptionalChunk> DownloadAsync(City city, WeatherGroup group, long start, long end, CancellationToken cancellationToken);
}

public sealed record ArchiveQuota(double Remaining, double Limit, TimeSpan Window, DateTimeOffset ResetsUtc);

public sealed class OpenMeteoClient(HttpClient http) : IWeatherArchive, IOptionalWeatherArchive
{
    private static readonly string[] Fields = ["temperature_2m", "precipitation", "rain", "snowfall", "weather_code"];
    private static readonly string[] Units = ["°C", "mm", "mm", "cm", "wmo code"];
    private readonly Queue<(long Timestamp, double Weight)> recentArchiveCalls = new();
    private volatile ArchiveQuota? archiveQuota;
    public ArchiveQuota? LastArchiveQuota => archiveQuota;

    public const int FreeCallsPerMinute = 600;
    public const int FreeCallsPerHour = 5000;
    public const int FreeCallsPerDay = 10000;
    public const int FreeCallsPerMonth = 300000;

    // The public pricing calculator weights one location and one model by duration and variable count.
    public static double EstimateArchiveCalls(long start, long end) =>
        EstimateArchiveCalls(start, end, Fields.Length);

    public static double EstimateArchiveCalls(long start, long end, int fieldCount)
    {
        var days = (DateTimeOffset.FromUnixTimeSeconds(end - 1).Date -
            DateTimeOffset.FromUnixTimeSeconds(start).Date).Days + 1;
        return Math.Max(1, fieldCount / 10d * Math.Max(1, days / 14d));
    }

    public async Task<City[]> SearchAsync(string query, string? countryCode, CancellationToken cancellationToken)
    {
        var uri = $"https://geocoding-api.open-meteo.com/v1/search?name={Uri.EscapeDataString(query)}&count=30&language=en";
        if (!string.IsNullOrEmpty(countryCode)) uri += $"&countryCode={Uri.EscapeDataString(countryCode)}";
        using var document = await GetAsync(uri, cancellationToken);
        if (!document.RootElement.TryGetProperty("results", out var results)) return [];

        return results.EnumerateArray()
            .Where(item => item.TryGetProperty("timezone", out _) && item.TryGetProperty("country_code", out _))
            .Select(item => new City(item.GetProperty("id").GetInt32(), String(item, "name")!, String(item, "admin1"),
                String(item, "country") ?? String(item, "country_code")!, String(item, "country_code")!,
                item.GetProperty("latitude").GetDouble(), item.GetProperty("longitude").GetDouble(), String(item, "timezone")!))
            .Where(city => !string.IsNullOrWhiteSpace(city.TimeZone))
            .OrderByDescending(city => city.TimeZone.StartsWith("Europe/", StringComparison.Ordinal) || city.CountryCode == "CY")
            .ToArray();
    }

    public async Task<ArchiveChunk> DownloadAsync(City city, long start, long end, CancellationToken cancellationToken)
    {
        var uri = ArchiveUrl(city, start, end, Fields);
        var weight = EstimateArchiveCalls(start, end);
        using var document = await GetAsync(uri, cancellationToken, weight);
        return ParseArchive(document.RootElement, start, end);
    }

    public async Task<OptionalChunk> DownloadAsync(City city, WeatherGroup group, long start, long end,
        CancellationToken cancellationToken)
    {
        var fields = OptionalWeather.Fields(group);
        var uri = ArchiveUrl(city, start, end, fields.Select(field => field.ProviderField)) + "&wind_speed_unit=kmh";
        using var document = await GetAsync(uri, cancellationToken, EstimateArchiveCalls(start, end, fields.Count));
        return ParseOptionalArchive(document.RootElement, group, start, end);
    }

    private static string ArchiveUrl(City city, long start, long end, IEnumerable<string> fields)
    {
        var firstDate = DateTimeOffset.FromUnixTimeSeconds(start);
        var lastDate = DateTimeOffset.FromUnixTimeSeconds(end - 1);
        return FormattableString.Invariant(
            $"https://archive-api.open-meteo.com/v1/archive?latitude={city.Latitude}&longitude={city.Longitude}&start_date={firstDate:yyyy-MM-dd}&end_date={lastDate:yyyy-MM-dd}&models=era5&timezone=GMT&timeformat=unixtime&temperature_unit=celsius&precipitation_unit=mm&cell_selection=land")
            + "&hourly=" + string.Join(',', fields);
    }

    public static OptionalChunk ParseOptionalArchive(JsonElement root, WeatherGroup group, long start, long end)
    {
        try
        {
            var hourly = root.GetProperty("hourly");
            var units = root.GetProperty("hourly_units");
            var count = checked((int)((end - start) / 3600));
            var timestamps = hourly.GetProperty("time");
            if (count <= 0 || (end - start) % 3600 != 0 || timestamps.GetArrayLength() != count)
                throw new InvalidDataException("Open-Meteo returned incomplete hourly coverage.");
            var index = 0;
            foreach (var time in timestamps.EnumerateArray())
                if (time.GetInt64() != start + index++ * 3600L)
                    throw new InvalidDataException("Open-Meteo returned an unexpected hourly timestamp.");

            var columns = OptionalWeather.Fields(group).Select(field =>
            {
                var name = field.ProviderField;
                var data = hourly.GetProperty(name);
                if (!string.Equals(String(units, name), field.SourceUnit, StringComparison.OrdinalIgnoreCase) ||
                    data.GetArrayLength() != count)
                    throw new InvalidDataException($"Open-Meteo returned unexpected units or coverage for {name}.");
                return data.EnumerateArray().Select(value =>
                {
                    if (value.ValueKind == JsonValueKind.Null) return float.NaN;
                    var number = value.GetSingle();
                    return field.IsValid(number) ? number : float.NaN;
                }).ToArray();
            }).ToArray();
            var baseline = DatasetIdentity.OpenMeteoEra5(root.GetProperty("latitude").GetDouble(),
                root.GetProperty("longitude").GetDouble(), root.GetProperty("elevation").GetDouble());
            if (!baseline.IsSupported) throw new InvalidDataException("Open-Meteo returned invalid grid metadata.");
            return new(group, OptionalWeather.Identity(group, baseline.Latitude, baseline.Longitude, baseline.Elevation), start, columns);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        {
            throw new InvalidDataException("Open-Meteo returned an unexpected optional archive response.", exception);
        }
    }

    public static ArchiveChunk ParseArchive(JsonElement root, long start, long end)
    {
        try
        {
            var hourly = root.GetProperty("hourly");
            var units = root.GetProperty("hourly_units");
            var time = hourly.GetProperty("time").EnumerateArray();
            var columns = Fields.Select(field => hourly.GetProperty(field).EnumerateArray()).ToArray();
            var count = checked((int)((end - start) / 3600));
            if (count <= 0 || (end - start) % 3600 != 0 || hourly.GetProperty("time").GetArrayLength() != count)
                throw new InvalidDataException("Open-Meteo returned incomplete hourly coverage.");

            for (var field = 0; field < Fields.Length; field++)
            {
                if (!string.Equals(String(units, Fields[field]), Units[field], StringComparison.OrdinalIgnoreCase) ||
                    hourly.GetProperty(Fields[field]).GetArrayLength() != count)
                    throw new InvalidDataException($"Open-Meteo returned unexpected units or coverage for {Fields[field]}.");
            }

            var hours = new Hour[count];
            for (var index = 0; index < count; index++)
            {
                time.MoveNext();
                if (time.Current.GetInt64() != start + index * 3600L)
                    throw new InvalidDataException("Open-Meteo returned an unexpected hourly timestamp.");
                for (var field = 0; field < columns.Length; field++) columns[field].MoveNext();
                hours[index] = new Hour(Number(columns[0].Current), Number(columns[1].Current, true),
                    Number(columns[2].Current, true), Number(columns[3].Current, true),
                    columns[4].Current.ValueKind == JsonValueKind.Null ? (short)-1 : columns[4].Current.GetInt16());
            }
            var identity = DatasetIdentity.OpenMeteoEra5(root.GetProperty("latitude").GetDouble(),
                root.GetProperty("longitude").GetDouble(), root.GetProperty("elevation").GetDouble());
            if (!identity.IsSupported) throw new InvalidDataException("Open-Meteo returned invalid grid metadata.");
            return new ArchiveChunk(start, hours, identity.Latitude, identity.Longitude, identity.Elevation, identity);
        }
        catch (Exception exception) when (exception is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Open-Meteo returned an unexpected archive response.", exception);
        }
    }

    private static float Number(JsonElement item, bool nonnegative = false)
    {
        if (item.ValueKind == JsonValueKind.Null) return float.NaN;
        var number = item.GetSingle();
        if (!float.IsFinite(number) || nonnegative && number < 0)
            throw new InvalidDataException("Open-Meteo returned an invalid hourly measurement.");
        return number;
    }

    private static string? String(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) ? value.GetString() : null;

    private async Task<JsonDocument> GetAsync(string uri, CancellationToken cancellationToken, double archiveWeight = 0)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                if (archiveWeight > 0) await ReserveArchiveBudgetAsync(archiveWeight, cancellationToken);
                using var response = await http.GetAsync(uri, cancellationToken);
                if (archiveWeight > 0 && ReadQuota(response.Headers) is { } reported) archiveQuota = reported;
                var retry = response.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout ||
                    (int)response.StatusCode >= 500;
                if (retry && attempt < 2)
                {
                    var retryAfter = response.Headers.RetryAfter;
                    var delay = retryAfter?.Delta ?? retryAfter?.Date - DateTimeOffset.UtcNow ??
                        TimeSpan.FromSeconds(Math.Pow(2, attempt + 1));
                    if (delay > TimeSpan.FromSeconds(30))
                        throw new InvalidOperationException("Open-Meteo requested a longer retry interval. Try again later.");
                    if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException($"Open-Meteo returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");

                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            }
            catch (Exception exception) when (attempt < 2 && !cancellationToken.IsCancellationRequested &&
                (exception is HttpRequestException or TaskCanceledException))
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt + 1), cancellationToken);
            }
        }
    }

    private static ArchiveQuota? ReadQuota(HttpResponseHeaders headers)
    {
        static string? Value(HttpResponseHeaders source, string key) =>
            source.TryGetValues("X-RateLimit-" + key, out var values) ? values.FirstOrDefault() : null;

        if (!double.TryParse(Value(headers, "Remaining"), NumberStyles.Float, CultureInfo.InvariantCulture, out var remaining) ||
            !double.TryParse(Value(headers, "Limit"), NumberStyles.Float, CultureInfo.InvariantCulture, out var limit) ||
            !int.TryParse(Value(headers, "Window"), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ||
            !long.TryParse(Value(headers, "Reset"), NumberStyles.None, CultureInfo.InvariantCulture, out var reset) ||
            !double.IsFinite(remaining) || !double.IsFinite(limit) || remaining < 0 || limit <= 0 ||
            remaining > limit || seconds <= 0 || reset > 253402300799)
            return null;

        return new(remaining, limit, TimeSpan.FromSeconds(seconds), DateTimeOffset.FromUnixTimeSeconds(reset));
    }

    private async Task ReserveArchiveBudgetAsync(double weight, CancellationToken cancellationToken)
    {
        // Small single-location requests cost one call; every additional 14 days is weighted by the provider.
        // Leave headroom under the public 600-call minute limit for other clients on the same connection.
        var minute = TimeSpan.FromMinutes(1);
        while (true)
        {
            long first;
            lock (recentArchiveCalls)
            {
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                while (recentArchiveCalls.TryPeek(out var oldest) &&
                    System.Diagnostics.Stopwatch.GetElapsedTime(oldest.Timestamp, now) >= minute)
                    recentArchiveCalls.Dequeue();
                if (recentArchiveCalls.Sum(item => item.Weight) + weight <= FreeCallsPerMinute - 100 || recentArchiveCalls.Count == 0)
                {
                    recentArchiveCalls.Enqueue((now, weight));
                    return;
                }
                first = recentArchiveCalls.Peek().Timestamp;
            }
            var delay = minute - System.Diagnostics.Stopwatch.GetElapsedTime(first);
            if (delay > TimeSpan.Zero) await Task.Delay(delay, cancellationToken);
        }
    }
}

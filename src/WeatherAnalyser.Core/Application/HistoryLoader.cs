namespace WeatherAnalyser.Core;

public sealed record HistoryResult(IReadOnlyList<CityHistory> Histories, YearRange Requested, YearRange? Available,
    IReadOnlyList<HistoryFailure> Errors, bool Cancelled);

public enum HistoryFailureReason { ArchiveDataMismatch, ArchiveCacheError, ArchiveRequestError }
public sealed record HistoryFailure(City City, HistoryFailureReason Reason);

public readonly record struct DownloadProgress(int CompletedRequests, int PlannedRequests, string CityName, int Year);

public sealed class HistoryPlan
{
    internal HistoryPlan(YearRange requested, CityHistory[] cached, ArchiveWork[] work)
    {
        Requested = requested;
        Cached = cached;
        Work = work;
        HttpRequests = work.Sum(item => item.Ranges.Length);
        EstimatedCalls = work.SelectMany(item => item.Ranges).Sum(range => OpenMeteoClient.EstimateArchiveCalls(range.Start, range.End));
        CachedRange = HistoryLoader.CommonRange(cached, requested);
    }

    public YearRange Requested { get; }
    public YearRange? CachedRange { get; }
    public int HttpRequests { get; }
    public double EstimatedCalls { get; }
    public IReadOnlyList<CityHistory> Cached { get; }
    internal ArchiveWork[] Work { get; }
}

internal sealed record ArchiveWork(City City, int Year, bool MemoryOnly, (long Start, long End)[] Ranges);

public sealed class HistoryLoader(IWeatherArchive archive, WeatherCache cache, Action<int, Exception>? reportFailure = null)
{
    private const int Day = 86400;

    public const int FirstSupportedYear = 1941;
    public const int LastCacheableYear = 2198;

    public ArchiveProviderId Provider => cache.Provider;
    public ArchiveProviderSpec ProviderSpec => ArchiveProviderSpec.For(cache.Provider);

    public static int LatestSupportedYear(DateTimeOffset now) =>
        Math.Min(LastCacheableYear, now.UtcDateTime.AddDays(-7).Year - 1);

    public static YearRange RequestedRange(int years, DateTimeOffset now)
    {
        if (years is not (20 or 30)) throw new ArgumentOutOfRangeException(nameof(years));
        // Five days of archive lag plus two UTC boundary days.
        var last = LatestSupportedYear(now);
        return new YearRange(last - years + 1, last);
    }

    public static YearRange? CommonRange(IReadOnlyList<CityHistory> histories, YearRange requested)
    {
        if (histories.Count == 0) return null;
        YearRange? best = null;
        for (var end = requested.Last; end >= requested.First; end--)
        {
            if (!histories.All(history => history.CoversYear(end))) continue;
            var start = end;
            while (start > requested.First && histories.All(history => history.CoversYear(start - 1))) start--;
            var range = new YearRange(start, end);
            if (best is null || range.Count > best.Value.Count) best = range;
            end = start;
        }
        return best;
    }

    public HistoryPlan Prepare(IReadOnlyList<City> cities, YearRange requested, IReadOnlyList<CityHistory> session,
        CancellationToken cancellationToken = default)
    {
        var firstYear = ProviderSpec.FirstSupportedAnalysisYear;
        if (requested.First < firstYear || requested.Last > LastCacheableYear || requested.Last < requested.First)
            throw new ArgumentOutOfRangeException(nameof(requested),
                $"{ProviderSpec.Model} requires years from {firstYear} through {LastCacheableYear}.");
        var histories = new List<CityHistory>();
        var work = new List<ArchiveWork>();
        foreach (var city in cities)
        {
            var previous = session.FirstOrDefault(history => history.City.Id == city.Id);
            var chunks = previous is null ? new Dictionary<int, ArchiveChunk>() : previous.Chunks
                .Where(pair => pair.Key >= requested.First - 1 && pair.Key <= requested.Last + 1 &&
                               pair.Value.Dataset.ProviderId == cache.Provider)
                .ToDictionary(pair => pair.Key, pair => pair.Value);
            for (var year = requested.Last + 1; year >= requested.First - 1; year--)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var disk = cache.Read(city, year);
                var memory = chunks.GetValueOrDefault(year);
                if (disk is not null && (memory is null || disk.Hours.Length >= memory.Hours.Length)) chunks[year] = disk;

                var existing = chunks.GetValueOrDefault(year);
                var memoryOnly = existing is not null && !ReferenceEquals(existing, disk);
                var (start, end) = RequestedUtcRange(requested, year);
                var ranges = MissingRanges(existing?.StartUtc, existing?.EndUtc, start, end).ToArray();
                if (memoryOnly || ranges.Length > 0) work.Add(new(city, year, memoryOnly, ranges));
            }
            histories.Add(new CityHistory(city, chunks));
        }
        // Newest first across all selected cities preserves a common recent period if the download stops.
        return new HistoryPlan(requested, histories.ToArray(), work.OrderByDescending(item => item.Year).ToArray());
    }

    public Task<HistoryResult> LoadAsync(IReadOnlyList<City> cities, YearRange requested, int limit,
        IReadOnlyList<CityHistory> session, IProgress<DownloadProgress>? progress, CancellationToken cancellationToken) =>
        LoadAsync(Prepare(cities, requested, session), limit, progress, cancellationToken);

    public async Task<HistoryResult> LoadAsync(HistoryPlan plan, int limit, IProgress<DownloadProgress>? progress,
        CancellationToken cancellationToken, bool allowDownload = true)
    {
        var data = plan.Cached.ToDictionary(history => history.City.Id, history => new Dictionary<int, ArchiveChunk>(history.Chunks));
        var histories = plan.Cached.Select(history => new CityHistory(history.City, data[history.City.Id])).ToArray();
        var errors = new List<HistoryFailure>();
        var failedCities = new HashSet<int>();
        var completed = 0;
        // With a small disk limit the other active histories stay available to the comparison in memory.
        var retained = histories.TakeLast(limit).Select(history => history.City.Id).ToHashSet();
        foreach (var cityId in retained) cache.Touch(cityId);

        foreach (var item in plan.Work)
        {
            if (cancellationToken.IsCancellationRequested) break;
            var city = item.City;
            if (failedCities.Contains(city.Id)) continue;
            var chunks = data[city.Id];
            var existing = chunks.GetValueOrDefault(item.Year);
            try
            {
                if (allowDownload && item.Ranges.Length > 0)
                {
                    foreach (var (start, end) in item.Ranges)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        progress?.Report(new(completed, plan.HttpRequests, city.Name, item.Year));
                        var downloaded = await archive.DownloadAsync(city, start, end, cancellationToken);
                        if (downloaded.Dataset.ProviderId != cache.Provider)
                            throw new InvalidDataException(
                                $"Downloaded {downloaded.Dataset.Model} chunk does not match active provider {ProviderSpec.Model}.");
                        if (chunks.Values.Any(chunk => chunk.Dataset != downloaded.Dataset))
                            throw new InvalidDataException("The archive identity changed between downloads.");
                        existing = Merge(existing, downloaded);
                        chunks[item.Year] = existing;
                        if (retained.Contains(city.Id)) cache.Store(city, item.Year, existing, limit);
                        completed++;
                        progress?.Report(new(completed, plan.HttpRequests, city.Name, item.Year));
                    }
                }
                else if (item.MemoryOnly && existing is not null && retained.Contains(city.Id))
                    cache.Store(city, item.Year, existing, limit);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or
                InvalidOperationException or OperationCanceledException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                failedCities.Add(city.Id);
                reportFailure?.Invoke(item.Year, exception);
                var reason = exception switch
                {
                    InvalidDataException => HistoryFailureReason.ArchiveDataMismatch,
                    UnauthorizedAccessException or IOException => HistoryFailureReason.ArchiveCacheError,
                    _ => HistoryFailureReason.ArchiveRequestError
                };
                errors.Add(new(city, reason));
            }
        }
        return new HistoryResult(histories, plan.Requested, CommonRange(histories, plan.Requested), errors,
            cancellationToken.IsCancellationRequested);
    }

    internal static (long Start, long End) RequestedUtcRange(YearRange requested, int year)
    {
        var start = year == requested.First - 1
            ? CityHistory.UtcJanuary(year + 1) - 2 * Day : CityHistory.UtcJanuary(year);
        var end = year == requested.Last + 1 ? start + 2 * Day : CityHistory.UtcJanuary(year + 1);
        return (start, end);
    }

    internal static IEnumerable<(long Start, long End)> MissingRanges(long? existingStart, long? existingEnd, long start, long end)
    {
        if (existingStart is not long first || existingEnd is not long last || first >= end || last <= start)
        {
            yield return (start, end);
            yield break;
        }
        if (first > start) yield return (start, first);
        if (last < end) yield return (last, end);
    }

    private static ArchiveChunk Merge(ArchiveChunk? existing, ArchiveChunk downloaded)
    {
        if (existing?.EndUtc == downloaded.StartUtc) return Combine(existing, downloaded);
        if (existing?.StartUtc == downloaded.EndUtc) return Combine(downloaded, existing);
        return downloaded;
    }

    private static ArchiveChunk Combine(ArchiveChunk earlier, ArchiveChunk later)
    {
        if (earlier.EndUtc != later.StartUtc || earlier.Dataset != later.Dataset)
            throw new InvalidDataException("The archive grid changed between downloads.");
        return earlier with { Hours = [.. earlier.Hours, .. later.Hours] };
    }
}

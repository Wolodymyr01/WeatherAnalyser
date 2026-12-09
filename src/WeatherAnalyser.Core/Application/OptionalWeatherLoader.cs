namespace WeatherAnalyser.Core;

public sealed record OptionalDownload(City City, WeatherGroup Group, int Year, long Start, long End);
public sealed record OptionalDownloadProgress(OptionalDownload Work, int Completed);

public sealed record OptionalPlan(IReadOnlyList<OptionalDownload> Requests)
{
    public double EstimatedCalls => Requests.Sum(work =>
        OpenMeteoClient.EstimateArchiveCalls(work.Start, work.End, OptionalWeather.Fields(work.Group).Count));
}

public sealed record OptionalLoadResult(
    IReadOnlyDictionary<(int CityId, WeatherGroup Group, int Year), OptionalChunk> Chunks,
    IReadOnlyList<(City City, WeatherGroup Group)> Failures);

public sealed class OptionalWeatherLoader(IOptionalWeatherArchive? archive, WeatherCache cache,
    Action<City, WeatherGroup, Exception>? reportFailure = null)
{
    public ArchiveProviderId Provider => cache.Provider;
    public ArchiveProviderSpec ProviderSpec => ArchiveProviderSpec.For(cache.Provider);

    public OptionalPlan Prepare(HistoryPlan baseline, IReadOnlyList<WeatherGroup> groups, CancellationToken token,
        OptionalLoadResult? session = null)
    {
        var requests = new List<OptionalDownload>();
        var supportedGroups = groups.Where(group => ProviderSpec.SupportsOptionalGroup(group)).ToArray();
        if (supportedGroups.Length == 0) return new(requests);
        for (var year = baseline.Requested.Last + 1; year >= baseline.Requested.First - 1; year--)
        {
            var (start, end) = HistoryLoader.RequestedUtcRange(baseline.Requested, year);
            foreach (var city in baseline.Cached)
                foreach (var group in supportedGroups)
                {
                    token.ThrowIfCancellationRequested();
                    var existing = session?.Chunks.GetValueOrDefault((city.City.Id, group, year)) ??
                        cache.ReadOptional(city.City, year, group);
                    var identity = BaseIdentity(city, year);
                    if (identity is not null && existing?.MatchesBase(identity) != true) existing = null;
                    foreach (var (first, last) in HistoryLoader.MissingRanges(existing?.StartUtc, existing?.EndUtc, start, end))
                        requests.Add(new(city.City, group, year, first, last));
                }
        }
        return new(requests);
    }

    public async Task<OptionalLoadResult> LoadAsync(OptionalPlan plan, HistoryResult baseline, int limit,
        IProgress<OptionalDownloadProgress>? progress, CancellationToken token, OptionalLoadResult? session = null)
    {
        var chunks = session?.Chunks.ToDictionary() ?? new();
        var failures = new HashSet<(City, WeatherGroup)>();
        var histories = baseline.Histories.ToDictionary(item => item.City.Id);
        var retained = baseline.Histories.TakeLast(limit).Select(item => item.City.Id).ToHashSet();
        var completed = 0;
        foreach (var work in plan.Requests)
        {
            if (token.IsCancellationRequested) break;
            var (city, group, year, start, end) = work;
            if (failures.Contains((city, group))) continue;
            var identity = BaseIdentity(histories[city.Id], year);
            if (archive is null || identity is null || !ProviderSpec.SupportsOptionalGroup(group) ||
                identity.ProviderId != cache.Provider)
            {
                failures.Add((city, group));
                continue;
            }

            var key = (city.Id, group, year);
            try
            {
                var existing = chunks.GetValueOrDefault(key) ?? cache.ReadOptional(city, year, group);
                if (existing?.MatchesBase(identity) != true) existing = null;
                if (existing is not null && existing.StartUtc <= start && existing.EndUtc >= end) continue;
                progress?.Report(new(work, completed));
                var downloaded = await archive.DownloadAsync(city, group, start, end, token).ConfigureAwait(false);
                if (downloaded.Group != group || downloaded.StartUtc != start || downloaded.EndUtc != end ||
                    !downloaded.MatchesBase(identity))
                    throw new InvalidDataException("Optional archive data did not match the base archive grid or UTC range.");
                var merged = Merge(existing, downloaded);
                cache.StoreOptional(city, year, merged, retained.Contains(city.Id));
                if (!retained.Contains(city.Id)) chunks[key] = merged;
                else chunks.Remove(key);
                progress?.Report(new(work, ++completed));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or
                InvalidOperationException or UnauthorizedAccessException or OperationCanceledException)
            {
                failures.Add((city, group));
                reportFailure?.Invoke(city, group, exception);
            }
        }
        return new(chunks, failures.ToArray());
    }

    public OptionalAnalysis[] Analyse(HistoryResult baseline, YearRange range, OptionalLoadResult? loaded, CancellationToken token)
    {
        var results = new List<OptionalAnalysis>();
        foreach (var group in Enum.GetValues<WeatherGroup>())
        {
            var result = OptionalClimate.Calculate(group, baseline.Histories, range,
                (city, year) => ReadCached(city, group, year, loaded), token);
            if (result.Series.Length > 0) results.Add(result);
        }
        return results.ToArray();
    }

    public OptionalChunk? ReadCached(CityHistory city, WeatherGroup group, int year, OptionalLoadResult? loaded)
    {
        if (!ProviderSpec.SupportsOptionalGroup(group)) return null;
        var identity = BaseIdentity(city, year);
        if (identity is null || identity.ProviderId != cache.Provider) return null;
        var chunk = loaded?.Chunks.GetValueOrDefault((city.City.Id, group, year)) ??
            cache.ReadOptional(city.City, year, group);
        return chunk?.MatchesBase(identity) == true ? chunk : null;
    }

    private static DatasetIdentity? BaseIdentity(CityHistory city, int year) =>
        city.Chunks.GetValueOrDefault(year)?.Dataset ?? city.Chunks.Values.FirstOrDefault()?.Dataset;

    private static OptionalChunk Merge(OptionalChunk? existing, OptionalChunk downloaded)
    {
        if (existing is null || downloaded.StartUtc <= existing.StartUtc && downloaded.EndUtc >= existing.EndUtc)
            return downloaded;
        if (existing.EndUtc < downloaded.StartUtc || downloaded.EndUtc < existing.StartUtc)
            throw new InvalidDataException("Optional archive chunks have a gap.");
        var start = Math.Min(existing.StartUtc, downloaded.StartUtc);
        var count = checked((int)((Math.Max(existing.EndUtc, downloaded.EndUtc) - start) / 3600));
        var columns = existing.Columns.Select((column, field) =>
        {
            var values = new float[count];
            column.CopyTo(values, (existing.StartUtc - start) / 3600);
            downloaded.Columns[field].CopyTo(values, (downloaded.StartUtc - start) / 3600);
            return values;
        }).ToArray();
        return downloaded with { StartUtc = start, Columns = columns };
    }
}

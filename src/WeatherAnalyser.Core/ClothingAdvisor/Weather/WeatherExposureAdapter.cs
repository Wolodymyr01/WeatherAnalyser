using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace WeatherAnalyser.Core.ClothingAdvisor.Weather;

/// <summary>
/// CA-07.01 (#128): Adapts existing WeatherAnalyser historical archives (CityHistory, ArchiveChunk,
/// OptionalChunk) into versioned SI WeatherExposureSlice contracts while reusing CityClock,
/// DatasetIdentity, SourceFingerprint, and ClothingAdvisorVersionStamp (#94).
/// </summary>
public static class WeatherExposureAdapter
{
    public const double KmhToMs = 1.0 / 3.6;

    /// <summary>
    /// Extracts a local-date-bounded exposure slice from a CityHistory and optional HumidityAndWind /
    /// SolarAndCloud chunks, preserving UTC source timestamps, DST/fractional-offset rules,
    /// interval semantics, and per-variable missingness.
    /// </summary>
    public static WeatherExposureSlice FromCityHistory(
        CityHistory history,
        DateOnly startLocalDate,
        DateOnly endLocalDate,
        LocalWindow window,
        IReadOnlyDictionary<int, OptionalChunk>? humidityAndWindChunks = null,
        IReadOnlyDictionary<int, OptionalChunk>? solarAndCloudChunks = null,
        string? sliceId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (endLocalDate < startLocalDate)
            throw new ArgumentException("endLocalDate cannot precede startLocalDate.", nameof(endLocalDate));

        var firstYear = startLocalDate.Year;
        var lastYear = endLocalDate.Year;
        var requiredYears = Enumerable.Range(firstYear - 1, lastYear - firstYear + 3).ToArray();

        DatasetIdentity? baseDataset = null;
        foreach (var y in Enumerable.Range(firstYear, lastYear - firstYear + 1))
        {
            if (!history.Chunks.TryGetValue(y, out var chunk))
                throw new InvalidOperationException($"CityHistory for '{history.City.Name}' is missing required archive year {y}.");
            if (!chunk.Dataset.IsSupported)
                throw new InvalidDataException($"Archive chunk for year {y} has an unsupported DatasetIdentity.");
            if (baseDataset is null)
                baseDataset = chunk.Dataset;
            else if (chunk.Dataset != baseDataset)
                throw new InvalidDataException($"Mixed DatasetIdentity detected across years ({baseDataset.Model} vs {chunk.Dataset.Model}).");
        }

        // Also validate boundary years if present so we never silently mix datasets across midnight/DST boundaries.
        foreach (var y in new[] { firstYear - 1, lastYear + 1 })
        {
            if (history.Chunks.TryGetValue(y, out var boundary) && boundary.Dataset != baseDataset)
                throw new InvalidDataException($"Boundary year {y} DatasetIdentity does not match target years.");
        }

        ValidateOptionalChunks(humidityAndWindChunks, WeatherGroup.HumidityAndWind, baseDataset!);
        ValidateOptionalChunks(solarAndCloudChunks, WeatherGroup.SolarAndCloud, baseDataset!);

        var points = new List<WeatherExposurePoint>();
        using var clock = new CityClock(history.City.TimeZone);
        var (firstExpectedUtc, lastExpectedUtc, expectedCount) = GetExpectedCoverage(clock, startLocalDate, endLocalDate, window, cancellationToken);

        // Scan sorted UTC hours from relevant chunks (including boundary years for timezone offsets and overnight windows).
        var relevantYears = requiredYears.Where(y => history.Chunks.ContainsKey(y)).OrderBy(y => y).ToArray();
        var seenUtc = new HashSet<long>();

        foreach (var year in relevantYears)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = history.Chunks[year];
            OptionalChunk? hwChunk = null;
            OptionalChunk? scChunk = null;
            humidityAndWindChunks?.TryGetValue(year, out hwChunk);
            solarAndCloudChunks?.TryGetValue(year, out scChunk);

            for (var i = 0; i < chunk.Hours.Length; i++)
            {
                if ((i & 255) == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                var utc = chunk.StartUtc + i * 3600L;
                if (utc < firstExpectedUtc || utc > lastExpectedUtc)
                    continue;
                if (utc % 3600L != 0)
                    throw new InvalidDataException("Archive chunk contains timestamps outside the UTC hourly grid.");
                var local = clock.LocalTime(utc);
                var analysisDate = window.AnalysisDate(local);
                if (analysisDate is not { } d || d < startLocalDate || d > endLocalDate)
                    continue;
                if (!seenUtc.Add(utc))
                    continue;

                var h = chunk.Hours[i];
                double? tempC = float.IsFinite(h.Temperature) ? h.Temperature : null;
                double? precipMm = float.IsFinite(h.Precipitation) && h.Precipitation >= 0f ? h.Precipitation : null;
                double? rainMm = float.IsFinite(h.Rain) && h.Rain >= 0f ? h.Rain : null;
                double? snowCm = float.IsFinite(h.Snow) && h.Snow >= 0f ? h.Snow : null;
                short? code = h.Code >= 0 ? h.Code : null;

                double? rhPct = ReadOptional(hwChunk, utc, 0, 0.0, 100.0);
                double? dewC = ReadOptional(hwChunk, utc, 1, double.NegativeInfinity, double.PositiveInfinity);
                double? windKmh = ReadOptional(hwChunk, utc, 2, 0.0, double.PositiveInfinity);
                double? gustKmh = ReadOptional(hwChunk, utc, 3, 0.0, double.PositiveInfinity);

                double? cloudPct = ReadOptional(scChunk, utc, 0, 0.0, 100.0);
                double? solarWm2 = ReadOptional(scChunk, utc, 1, 0.0, double.PositiveInfinity);
                double? sunSec = ReadOptional(scChunk, utc, 2, 0.0, 3600.0);

                points.Add(new WeatherExposurePoint(
                    utcSeconds: utc,
                    localTime: local,
                    analysisDate: d,
                    airTemperatureC: tempC,
                    relativeHumidityPct: rhPct,
                    dewPointC: dewC,
                    windSpeed10mMs: windKmh.HasValue ? windKmh.Value * KmhToMs : null,
                    windGust10mMs: gustKmh.HasValue ? gustKmh.Value * KmhToMs : null,
                    shortwaveRadiationWPerM2: solarWm2,
                    cloudCoverPct: cloudPct,
                    sunshineDurationSec: sunSec,
                    precipitationMmPerHr: precipMm,
                    rainMmPerHr: rainMm,
                    snowfallCmPerHr: snowCm,
                    weatherCode: code));
            }
        }

        points.Sort((a, b) => a.UtcSeconds.CompareTo(b.UtcSeconds));

        var coverage = BuildVariableCoverage(points, expectedCount);
        var missingVariables = coverage.Values
            .Where(c => c.ValidCount == 0)
            .Select(c => c.Variable.ToString())
            .ToList();

        var limitations = new List<string>
        {
            $"Source is gridded {baseDataset!.Provider} {baseDataset.Model} reanalysis ({baseDataset.ResolutionDegrees:0.##} deg), not a station measurement or weather forecast.",
            "Snowfall is preserved in cm/h separately from liquid rain (mm/h) and total precipitation (mm/h); no snow-to-liquid ratio is silently assumed.",
            "Missing or nonfinite archive readings remain null and are excluded from per-variable valid denominators rather than coerced to zero."
        };
        if (points.Count < expectedCount)
            limitations.Add($"Archive supplies {points.Count} of {expectedCount} requested hourly timestamps.");

        var providerSpec = ArchiveProviderSpec.For(baseDataset.ProviderId);
        if (!providerSpec.SupportsOptionalGroup(WeatherGroup.HumidityAndWind))
            limitations.Add($"{baseDataset.Model} does not supply optional HumidityAndWind group (relative humidity, dew point, 10 m wind/gusts unavailable).");
        if (!providerSpec.SupportsOptionalGroup(WeatherGroup.SolarAndCloud))
            limitations.Add($"{baseDataset.Model} does not supply optional SolarAndCloud group (shortwave radiation, cloud cover, sunshine unavailable).");

        var fingerprint = ComputeSliceFingerprint(
            WeatherSourceKind.HistoricalReanalysis,
            history.City,
            window,
            startLocalDate,
            endLocalDate,
            points,
            relevantYears,
            history,
            humidityAndWindChunks,
            solarAndCloudChunks);

        var startUtc = expectedCount > 0 ? firstExpectedUtc : new DateTimeOffset(startLocalDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        var endUtc = expectedCount > 0 ? lastExpectedUtc + 3600L : startUtc;
        var resolvedId = string.IsNullOrWhiteSpace(sliceId)
            ? $"hist:{history.City.Id}:{startLocalDate:yyyyMMdd}-{endLocalDate:yyyyMMdd}"
            : sliceId;

        return new WeatherExposureSlice(
            resolvedId,
            WeatherSourceKind.HistoricalReanalysis,
            history.City,
            baseDataset,
            fingerprint,
            window,
            startUtc,
            endUtc,
            points,
            coverage,
            missingVariables,
            limitations,
            expectedTimestampCount: expectedCount);
    }

    /// <summary>
    /// Creates a versioned exposure slice from explicit synthetic or manual SI points (for research fixtures or manual override).
    /// </summary>
    public static WeatherExposureSlice FromExplicitPoints(
        string sliceId,
        WeatherSourceKind sourceKind,
        City city,
        LocalWindow window,
        IReadOnlyList<WeatherExposurePoint> points,
        DatasetIdentity? dataset = null,
        IReadOnlyList<string>? extraLimitations = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sliceId);
        ArgumentNullException.ThrowIfNull(city);
        ArgumentNullException.ThrowIfNull(points);
        if (sourceKind == WeatherSourceKind.HistoricalReanalysis && dataset is null)
            throw new ArgumentException("HistoricalReanalysis slices require an explicit DatasetIdentity.", nameof(dataset));

        var ordered = points.OrderBy(p => p.UtcSeconds).ToList();
        if (ordered.Select(p => p.UtcSeconds).Distinct().Count() != ordered.Count)
            throw new ArgumentException("Explicit exposure points must have unique timestamps.", nameof(points));
        var coverage = BuildVariableCoverage(ordered);
        var missingVariables = coverage.Values
            .Where(c => c.ValidCount == 0)
            .Select(c => c.Variable.ToString())
            .ToList();

        var limitations = new List<string>();
        if (sourceKind == WeatherSourceKind.SyntheticFixture)
            limitations.Add("Synthetic deterministic fixture for verification/research; not observational or forecast data.");
        else if (sourceKind == WeatherSourceKind.ManualOverride)
            limitations.Add("User-supplied manual weather inputs; provenance is external to archive providers.");
        if (extraLimitations is not null)
            limitations.AddRange(extraLimitations);

        var fingerprint = ComputeExplicitPointsFingerprint(sourceKind, city, dataset, window, ordered);
        var startUtc = ordered.Count > 0 ? ordered[0].UtcSeconds : 0L;
        var endUtc = ordered.Count > 0 ? ordered[^1].UtcSeconds + 3600L : 0L;

        return new WeatherExposureSlice(
            sliceId,
            sourceKind,
            city,
            dataset,
            fingerprint,
            window,
            startUtc,
            endUtc,
            ordered,
            coverage,
            missingVariables,
            limitations);
    }

    internal static IReadOnlyDictionary<WeatherVariableKind, WeatherVariableCoverage> BuildVariableCoverage(
        IReadOnlyList<WeatherExposurePoint> points, int? expectedCount = null)
    {
        var n = expectedCount ?? points.Count;
        var dict = new Dictionary<WeatherVariableKind, WeatherVariableCoverage>(12)
        {
            [WeatherVariableKind.AirTemperature] = new(WeatherVariableKind.AirTemperature, "°C", WeatherIntervalSemantics.InstantaneousAtTimestamp, n, points.Count(p => p.AirTemperatureC.HasValue)),
            [WeatherVariableKind.RelativeHumidity] = new(WeatherVariableKind.RelativeHumidity, "%", WeatherIntervalSemantics.InstantaneousAtTimestamp, n, points.Count(p => p.RelativeHumidityPct.HasValue)),
            [WeatherVariableKind.DewPoint] = new(WeatherVariableKind.DewPoint, "°C", WeatherIntervalSemantics.InstantaneousAtTimestamp, n, points.Count(p => p.DewPointC.HasValue)),
            [WeatherVariableKind.WindSpeed10m] = new(WeatherVariableKind.WindSpeed10m, "m/s", WeatherIntervalSemantics.InstantaneousAtTimestamp, n, points.Count(p => p.WindSpeed10mMs.HasValue)),
            [WeatherVariableKind.WindGust10m] = new(WeatherVariableKind.WindGust10m, "m/s", WeatherIntervalSemantics.PrecedingHourPeak, n, points.Count(p => p.WindGust10mMs.HasValue)),
            [WeatherVariableKind.ShortwaveRadiation] = new(WeatherVariableKind.ShortwaveRadiation, "W/m²", WeatherIntervalSemantics.PrecedingHourMean, n, points.Count(p => p.ShortwaveRadiationWPerM2.HasValue)),
            [WeatherVariableKind.CloudCover] = new(WeatherVariableKind.CloudCover, "%", WeatherIntervalSemantics.InstantaneousAtTimestamp, n, points.Count(p => p.CloudCoverPct.HasValue)),
            [WeatherVariableKind.SunshineDuration] = new(WeatherVariableKind.SunshineDuration, "s", WeatherIntervalSemantics.PrecedingHourDuration, n, points.Count(p => p.SunshineDurationSec.HasValue)),
            [WeatherVariableKind.Precipitation] = new(WeatherVariableKind.Precipitation, "mm/h", WeatherIntervalSemantics.PrecedingHourAccumulation, n, points.Count(p => p.PrecipitationMmPerHr.HasValue)),
            [WeatherVariableKind.Rain] = new(WeatherVariableKind.Rain, "mm/h", WeatherIntervalSemantics.PrecedingHourAccumulation, n, points.Count(p => p.RainMmPerHr.HasValue)),
            [WeatherVariableKind.Snowfall] = new(WeatherVariableKind.Snowfall, "cm/h", WeatherIntervalSemantics.PrecedingHourAccumulation, n, points.Count(p => p.SnowfallCmPerHr.HasValue)),
            [WeatherVariableKind.WeatherCode] = new(WeatherVariableKind.WeatherCode, "wmo code", WeatherIntervalSemantics.InstantaneousAtTimestamp, n, points.Count(p => p.WeatherCode.HasValue))
        };
        return dict;
    }

    private static (long First, long Last, int Count) GetExpectedCoverage(
        CityClock clock, DateOnly start, DateOnly end, LocalWindow window, CancellationToken cancellationToken)
    {
        long startUtc = new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        long endUtc = new DateTimeOffset(end.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        long first = long.MaxValue, last = long.MinValue;
        int count = 0;
        // UTC padding covers the local offset and the trailing part of an overnight window.
        for (long utc = Math.Max(DateTimeOffset.MinValue.ToUnixTimeSeconds(), startUtc - 86400);
             utc <= Math.Min(DateTimeOffset.MaxValue.ToUnixTimeSeconds(), endUtc + 3 * 86400); utc += 3600)
        {
            if (utc % 86400 == 0)
                cancellationToken.ThrowIfCancellationRequested();
            if (window.AnalysisDate(clock.LocalTime(utc)) is not { } date || date < start || date > end)
                continue;
            if (count++ == 0)
                first = utc;
            last = utc;
        }
        return (first, last, count);
    }

    private static void ValidateOptionalChunks(
        IReadOnlyDictionary<int, OptionalChunk>? chunks,
        WeatherGroup expectedGroup,
        DatasetIdentity baseDataset)
    {
        if (chunks is null)
            return;

        foreach (var (year, chunk) in chunks)
        {
            if (chunk.Group != expectedGroup)
                throw new InvalidDataException($"Optional chunk for year {year} has group {chunk.Group}, expected {expectedGroup}.");
            if (!chunk.MatchesBase(baseDataset))
                throw new InvalidDataException($"Optional {expectedGroup} chunk for year {year} does not match base DatasetIdentity ({baseDataset.Model}).");
            var expectedColumns = OptionalWeather.Fields(expectedGroup).Count;
            if (chunk.Columns.Length != expectedColumns)
                throw new InvalidDataException($"Optional {expectedGroup} chunk for year {year} has {chunk.Columns.Length} columns, expected {expectedColumns}.");
        }
    }

    private static double? ReadOptional(OptionalChunk? chunk, long utc, int columnIndex, double min, double max)
    {
        if (chunk is null || columnIndex >= chunk.Columns.Length)
            return null;
        var offset = utc - chunk.StartUtc;
        if (offset < 0 || offset % 3600L != 0)
            return null;
        var idx = (int)(offset / 3600L);
        var col = chunk.Columns[columnIndex];
        if ((uint)idx >= (uint)col.Length)
            return null;
        var value = col[idx];
        return float.IsFinite(value) && value >= min && value <= max ? value : null;
    }

    private static string ComputeSliceFingerprint(
        WeatherSourceKind sourceKind,
        City city,
        LocalWindow window,
        DateOnly startDate,
        DateOnly endDate,
        IReadOnlyList<WeatherExposurePoint> points,
        int[] relevantYears,
        CityHistory history,
        IReadOnlyDictionary<int, OptionalChunk>? hwChunks,
        IReadOnlyDictionary<int, OptionalChunk>? scChunks)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendString(hash, WeatherExposureVersions.ExposureVersion);
        AppendInt32(hash, (int)sourceKind);
        AppendInt32(hash, city.Id);
        AppendString(hash, city.TimeZone);
        AppendWindow(hash, window);
        AppendInt32(hash, startDate.DayNumber);
        AppendInt32(hash, endDate.DayNumber);
        foreach (var year in relevantYears)
        {
            AppendInt32(hash, year);
            AppendString(hash, SourceFingerprint.ForChunk(history.Chunks[year]));
            if (hwChunks is not null && hwChunks.TryGetValue(year, out var hw))
                AppendString(hash, SourceFingerprint.ForOptionalChunk(hw));
            if (scChunks is not null && scChunks.TryGetValue(year, out var sc))
                AppendString(hash, SourceFingerprint.ForOptionalChunk(sc));
        }
        AppendInt32(hash, points.Count);
        if (points.Count > 0)
        {
            AppendInt64(hash, points[0].UtcSeconds);
            AppendInt64(hash, points[^1].UtcSeconds);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    internal static string ComputeExplicitPointsFingerprint(
        WeatherSourceKind sourceKind,
        City city,
        DatasetIdentity? dataset,
        LocalWindow window,
        IReadOnlyList<WeatherExposurePoint> points)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        AppendString(hash, WeatherExposureVersions.ExposureVersion);
        AppendInt32(hash, (int)sourceKind);
        AppendInt32(hash, city.Id);
        AppendString(hash, city.TimeZone);
        AppendNullableDouble(hash, city.Latitude);
        AppendNullableDouble(hash, city.Longitude);
        AppendInt32(hash, dataset is null ? 0 : 1);
        if (dataset is not null)
        {
            AppendString(hash, dataset.Provider);
            AppendString(hash, dataset.Model);
            AppendNullableDouble(hash, dataset.Latitude);
            AppendNullableDouble(hash, dataset.Longitude);
            AppendNullableDouble(hash, dataset.Elevation);
            AppendNullableDouble(hash, dataset.ResolutionDegrees);
            AppendString(hash, dataset.VariablesAndUnits);
            AppendInt32(hash, dataset.Schema);
        }
        AppendWindow(hash, window);
        AppendInt32(hash, points.Count);
        foreach (var p in points)
        {
            AppendInt64(hash, p.UtcSeconds);
            AppendInt64(hash, p.LocalTime.Ticks);
            AppendInt32(hash, p.AnalysisDate.DayNumber);
            AppendNullableDouble(hash, p.AirTemperatureC);
            AppendNullableDouble(hash, p.RelativeHumidityPct);
            AppendNullableDouble(hash, p.DewPointC);
            AppendNullableDouble(hash, p.WindSpeed10mMs);
            AppendNullableDouble(hash, p.WindGust10mMs);
            AppendNullableDouble(hash, p.ShortwaveRadiationWPerM2);
            AppendNullableDouble(hash, p.CloudCoverPct);
            AppendNullableDouble(hash, p.SunshineDurationSec);
            AppendNullableDouble(hash, p.PrecipitationMmPerHr);
            AppendNullableDouble(hash, p.RainMmPerHr);
            AppendNullableDouble(hash, p.SnowfallCmPerHr);
            AppendInt32(hash, p.WeatherCode ?? -1);
            AppendNullableDouble(hash, p.LeadTimeHours);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendWindow(IncrementalHash hash, LocalWindow window)
    {
        AppendInt32(hash, window.AllDay ? 1 : 0);
        AppendInt64(hash, window.Start.Ticks);
        AppendInt64(hash, window.End.Ticks);
    }

    private static void AppendInt32(IncrementalHash hash, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, value);
        hash.AppendData(buf);
    }

    private static void AppendInt64(IncrementalHash hash, long value)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(buf, value);
        hash.AppendData(buf);
    }

    private static void AppendNullableDouble(IncrementalHash hash, double? value)
    {
        Span<byte> buf = stackalloc byte[9];
        if (value is double v)
        {
            buf[0] = 1;
            var bits = double.IsNaN(v) ? 0x7FF8000000000000L : BitConverter.DoubleToInt64Bits(v);
            BinaryPrimitives.WriteInt64LittleEndian(buf[1..], bits);
        }
        else
        {
            buf.Clear();
        }
        hash.AppendData(buf);
    }

    private static void AppendString(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        AppendInt32(hash, bytes.Length);
        hash.AppendData(bytes);
    }
}

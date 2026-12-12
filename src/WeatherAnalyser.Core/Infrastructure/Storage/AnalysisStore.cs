using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WeatherAnalyser.Core;

public sealed record SavedAnalysis(YearRange Requested, YearRange Available, LocalWindow Window,
    ClimateCity[] Cities, int Month, int? BaselineId, double Threshold, TemperatureMeasure ThresholdMeasure,
    TemperatureMeasure DistributionMeasure, TemperatureMeasure TableMeasure, int Tab, int FirstSegment, int LastSegment,
    ProbabilitySettings? Probability = null, bool CustomPeriod = false, TrendSettings? Trend = null,
    OptionalAnalysis[]? Optional = null, WeatherGroup? OptionalTab = null, WeatherMetric[]? OptionalMetrics = null,
    ComfortResult? Comfort = null, bool ComfortSharesBaseSnapshot = false, AnalysisManifest? Manifest = null);

public static class AnalysisStore
{
    public const int CurrentVersion = Version;
    private const int Version = 3;
    public const long MaxDecompressedBytes = 64L * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        MaxDepth = 64
    };

    public static void Save(string path, SavedAnalysis analysis) => WeatherCache.WriteAtomically(path, file =>
    {
        using var compressor = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
        var comfort = analysis.Comfort;
        if (comfort is null || !analysis.ComfortSharesBaseSnapshot || !CanEmbedComfort(comfort, analysis.Available, analysis.Cities))
            analysis = analysis with { Comfort = null, ComfortSharesBaseSnapshot = false };
        if (analysis.Manifest is null || !analysis.Manifest.Matches(analysis))
            analysis = analysis with { Manifest = AnalysisManifest.From(analysis) };
        JsonSerializer.Serialize(compressor, new SavedFile(Version, analysis), Options);
    });

    public static bool CanEmbedComfort(ComfortResult comfort, YearRange available, IReadOnlyList<ClimateCity> cities) =>
        comfort.Range == available && comfort.Cities.Length == cities.Count &&
        comfort.Cities.Zip(cities).All(pair => pair.First.CityId == pair.Second.City.Id &&
            pair.First.Dataset is { } source && source == pair.Second.Dataset);

    public static SavedAnalysis Read(string path, long maxDecompressedBytes = MaxDecompressedBytes)
    {
        using var file = File.OpenRead(path);
        using var decompressor = new GZipStream(file, CompressionMode.Decompress);
        using var bounded = new BoundedReadStream(decompressor, maxDecompressedBytes);
        SavedFile? saved;
        try
        {
            saved = JsonSerializer.Deserialize<SavedFile>(bounded, Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("This file is not a valid WeatherAnalyser analysis.", exception);
        }
        if (saved is { Version: > Version })
            throw new InvalidDataException(
                $"Unsupported future WeatherAnalyser analysis version {saved.Version} (maximum supported is {Version}).");
        if (saved is not { Version: 1 or 2 or Version, Analysis: { } analysis } ||
            analysis.Cities is not { Length: >= 1 and <= 4 } ||
            analysis.Cities.Any(city => city?.City is null || city.Months is not { Length: 12 } ||
                city.Months.Where((month, index) => month is null || month.Month != index + 1 ||
                    month.Days is null || month.WindowsByYear is null || month.Precipitation is null ||
                    month.Weather is null || month.Weather.Any(row => row?.Counts?.Length != Enum.GetValues<WeatherType>().Length) ||
                    !ValidCoverage(month.Coverage, analysis.Available)).Any() ||
                city.Dataset is { IsSupported: false }) ||
            analysis.Cities.Select(city => city.City.Id).Distinct().Count() != analysis.Cities.Length ||
            analysis.Requested.First < 1940 || analysis.Requested.Last > HistoryLoader.LastCacheableYear ||
            analysis.Requested.Last < analysis.Requested.First || analysis.Available.Last < analysis.Available.First ||
            analysis.Available.First < analysis.Requested.First ||
            analysis.Available.Last > analysis.Requested.Last || !double.IsFinite(analysis.Threshold) ||
            analysis.Probability is { } probability && !probability.IsValid() ||
            analysis.Trend is { } trend && !trend.IsValid(analysis.Available) ||
            !ValidOptional(analysis) ||
            analysis.Comfort is { } comfort &&
            !ComfortStore.ValidResult(comfort, analysis.Cities.Select(city => city.City.Id).ToHashSet()) ||
            analysis.Manifest is { } manifest && !manifest.Matches(analysis))
            throw new InvalidDataException("This file is not a supported WeatherAnalyser analysis.");

        return analysis;
    }

    private static bool ValidOptional(SavedAnalysis analysis)
    {
        var groups = analysis.Optional ?? [];
        return (analysis.OptionalTab is null || groups.Any(group => group?.Group == analysis.OptionalTab)) &&
            (analysis.OptionalMetrics ?? []).All(metric => Enum.IsDefined(metric)) &&
            groups.All(group => group is not null && Enum.IsDefined(group.Group) && group.Series is { Length: > 0 } &&
                group.Series.All(series => series is not null && analysis.Cities.Any(city => city.City.Id == series.CityId) &&
                    OptionalWeather.Fields(group.Group).Any(field => field.Metric == series.Metric) &&
                    series.Months is { Length: 12 } && series.Months.Select((month, index) =>
                        month is not null && month.Month == index + 1 &&
                        (month.Value is double value ? double.IsFinite(value) && month.ComparableDays > 0 : month.ComparableDays == 0) &&
                        month.ComparableDays >= 0 && month.ComparableDays <= month.EligibleDays &&
                        month.EligibleDays <= analysis.Available.Count * 31 &&
                        month.Observations.Valid >= 0 && month.Observations.Valid <= month.Observations.Present &&
                        month.Observations.Present <= month.Observations.Expected).All(valid => valid)) &&
                group.Series.DistinctBy(series => (series.CityId, series.Metric)).Count() == group.Series.Length) &&
            groups.DistinctBy(group => group.Group).Count() == groups.Length;
    }

    private static bool ValidCoverage(MonthlyCoverage[]? coverage, YearRange range)
    {
        if (coverage is null) return true;
        if (coverage.Length != range.Count) return false;
        for (var index = 0; index < coverage.Length; index++)
        {
            if (coverage[index] is not { Observations: { } counts } item || item.Year != range.First + index ||
                !Valid(counts.Temperature) || !Valid(counts.TotalPrecipitation) || !Valid(counts.Rain) ||
                !Valid(counts.Snowfall) || !Valid(counts.WeatherCode)) return false;
        }
        return true;

        static bool Valid(ObservationCount count) =>
            count.Valid >= 0 && count.Present >= count.Valid && count.Expected >= count.Present;
    }

    private sealed record SavedFile(int Version, SavedAnalysis Analysis);
}

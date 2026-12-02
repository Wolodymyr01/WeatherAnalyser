using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WeatherAnalyser.Core;

public sealed record SavedAnalysis(YearRange Requested, YearRange Available, LocalWindow Window,
    ClimateCity[] Cities, int Month, int? BaselineId, double Threshold, TemperatureMeasure ThresholdMeasure,
    TemperatureMeasure DistributionMeasure, TemperatureMeasure TableMeasure, int Tab, int FirstSegment, int LastSegment,
    ProbabilitySettings? Probability = null);

public static class AnalysisStore
{
    private const int Version = 1;
    private static readonly JsonSerializerOptions Options = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    public static void Save(string path, SavedAnalysis analysis) => WeatherCache.WriteAtomically(path, file =>
    {
        using var compressor = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true);
        JsonSerializer.Serialize(compressor, new SavedFile(Version, analysis), Options);
    });

    public static SavedAnalysis Read(string path)
    {
        using var file = File.OpenRead(path);
        using var decompressor = new GZipStream(file, CompressionMode.Decompress);
        var saved = JsonSerializer.Deserialize<SavedFile>(decompressor, Options);
        if (saved is not { Version: Version, Analysis: { } analysis } ||
            analysis.Cities is not { Length: >= 1 and <= 4 } ||
            analysis.Cities.Any(city => city?.City is null || city.Months is not { Length: 12 } ||
                city.Months.Where((month, index) => month is null || month.Month != index + 1 ||
                    month.Days is null || month.WindowsByYear is null || month.Precipitation is null ||
                    month.Weather is null || month.Weather.Any(row => row?.Counts?.Length != Enum.GetValues<WeatherType>().Length)).Any()) ||
            analysis.Cities.Select(city => city.City.Id).Distinct().Count() != analysis.Cities.Length ||
            analysis.Available.First < 1940 || analysis.Available.Last > 2199 || analysis.Available.Count is < 1 or > 30 ||
            analysis.Requested.Count is not (20 or 30) || analysis.Available.First < analysis.Requested.First ||
            analysis.Available.Last > analysis.Requested.Last || !double.IsFinite(analysis.Threshold) ||
            analysis.Probability is { } probability && !probability.IsValid())
            throw new InvalidDataException("This file is not a supported WeatherAnalyser analysis.");

        return analysis;
    }

    private sealed record SavedFile(int Version, SavedAnalysis Analysis);
}

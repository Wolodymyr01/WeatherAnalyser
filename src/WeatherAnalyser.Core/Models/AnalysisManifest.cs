using System.Text.Json;

namespace WeatherAnalyser.Core;

public sealed record AlgorithmVersions(
    int Climate = 1,
    int Trends = 1,
    int Probability = 2,
    int Optional = 1,
    int Comfort = 1,
    int Extremes = 1,
    int Ranking = AnalyticalCache.RankingAlgorithmVersion,
    int ExtremeValue = 1,
    int Travel = 1)
{
    public static AlgorithmVersions Current { get; } = new();

    public bool IsValid() =>
        Climate >= 1 && Trends >= 1 && Probability >= 1 && Optional >= 1 &&
        Comfort >= 1 && Extremes >= 1 && Ranking >= 1 && ExtremeValue >= 1 && Travel >= 1;
}

public sealed record CalendarSemantics(
    string SourceTimestamps = "UTC",
    string LocalAttribution = "IANA historical local timezone with DST",
    string AccumulationRule = "Preceding-hour total prorated across local midnight/month boundaries")
{
    public static CalendarSemantics Default { get; } = new();

    public bool IsValid() =>
        !string.IsNullOrWhiteSpace(SourceTimestamps) &&
        !string.IsNullOrWhiteSpace(LocalAttribution) &&
        !string.IsNullOrWhiteSpace(AccumulationRule);
}

public sealed record ProbabilityTrendManifestParameters(
    ProbabilitySettings? Probability,
    TrendSettings? Trend,
    int EmpiricalBootstrapDraws = 1000,
    int BacktestMinTrainingYears = 10);

public sealed record ExtremesManifestParameters(
    double HeatwaveThresholdC,
    int HeatwaveMinDays,
    int EvtMinimumYears = ExtremeValue.MinimumYears,
    int EvtMinimumClusters = ExtremeValue.MinimumClusters,
    int EvtBootstrapDraws = 300,
    int EvtDeclusteringDays = ExtremeValue.DeclusteringDays,
    double GpdThresholdPercentile = 0.95);

public sealed record ComfortManifestParameters(
    string ProfileName,
    int LevelCount,
    bool SharesBaseSnapshot,
    int BootstrapDraws = 1000,
    ComfortProfile? Profile = null,
    ComfortCriterion[]? Criteria = null,
    int? ReferenceCityId = null);

public sealed record TravelManifestParameters(
    YearRange StartYears,
    TravelSettings Settings,
    string ProfileName,
    int BootstrapDraws = 1000,
    int MinimumCoveragePercent = TravelPlanner.MinimumCoveragePercent,
    ComfortProfile? Profile = null,
    int BootstrapSeed = TravelPlanner.BootstrapSeed);

public sealed record OptionalSourceFingerprint(WeatherGroup Group, int UtcYear, string Sha256);

public sealed record AnalysisDataSource(City City, DatasetIdentity? Dataset, string? Fingerprint = null,
    OptionalSourceFingerprint[]? OptionalSources = null);

public sealed record ResearchManifestParameters(
    ClimateSeason? Season = null,
    int? ReferenceCityId = null,
    SimilarityFeatureWeight[]? Weights = null,
    DiscoveryConstraint[]? Constraints = null,
    DiscoveryCriterion[]? Criteria = null,
    StabilitySettings? Stability = null,
    DatasetIdentity? ComparedDataset = null,
    string? ComparedFingerprint = null,
    int AlgorithmVersion = 1,
    int[]? MatchedYears = null);

public sealed record CityManifestEntry(
    int CityId,
    string Location,
    string CountryCode,
    double Latitude,
    double Longitude,
    string TimeZone,
    DatasetIdentity? Dataset,
    int ValidTemperatureDays,
    int ExpectedTemperatureDays,
    int ValidRainMonths,
    int ValidSnowMonths,
    int ValidWeatherHours,
    string? SourceFingerprint = null,
    int ExpectedRainMonths = 0,
    int ExpectedSnowMonths = 0,
    int ExpectedWeatherHours = 0,
    OptionalSourceFingerprint[]? OptionalSources = null)
{
    public bool IsValid() =>
        CityId > 0 &&
        !string.IsNullOrWhiteSpace(Location) &&
        !string.IsNullOrWhiteSpace(TimeZone) &&
        double.IsFinite(Latitude) && Latitude is >= -90 and <= 90 &&
        double.IsFinite(Longitude) && Longitude is >= -180 and <= 180 &&
        (Dataset is null || Dataset.IsSupported) &&
        ValidTemperatureDays >= 0 && ExpectedTemperatureDays >= ValidTemperatureDays &&
        ValidRainMonths >= 0 && (ExpectedRainMonths == 0 || ExpectedRainMonths >= ValidRainMonths) &&
        ValidSnowMonths >= 0 && (ExpectedSnowMonths == 0 || ExpectedSnowMonths >= ValidSnowMonths) &&
        ValidWeatherHours >= 0 && (ExpectedWeatherHours == 0 || ExpectedWeatherHours >= ValidWeatherHours) &&
        (OptionalSources is null || OptionalSources.All(source => source is not null && Enum.IsDefined(source.Group) &&
            source.UtcYear is >= 1939 and <= HistoryLoader.LastCacheableYear + 1 &&
            source.Sha256 is { Length: 64 } && source.Sha256.All(Uri.IsHexDigit)));
}

public sealed record AnalysisManifest(
    int SchemaVersion,
    string AppVersion,
    DateTimeOffset CreatedUtc,
    AlgorithmVersions Algorithms,
    YearRange RequestedRange,
    YearRange AvailableRange,
    LocalWindow Window,
    bool CustomPeriod,
    int Month,
    int? BaselineId,
    double Threshold,
    CityManifestEntry[] Cities,
    string[] OptionalGroups,
    bool IncludesComfort,
    string? ManifestKind = null,
    CalendarSemantics? Calendar = null,
    ProbabilityTrendManifestParameters? ProbabilityTrend = null,
    ExtremesManifestParameters? Extremes = null,
    ComfortManifestParameters? Comfort = null,
    TravelManifestParameters? Travel = null,
    bool? Stale = null,
    ResearchManifestParameters? Research = null)
{
    public const int CurrentSchemaVersion = 2;
    public const long MaxManifestBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        MaxDepth = 64
    };

    public static AnalysisManifest From(SavedAnalysis analysis, string? appVersion = null, DateTimeOffset? createdUtc = null)
    {
        var resolvedVersion = string.IsNullOrWhiteSpace(appVersion) ? ProductVersion.PublicVersion : appVersion;
        var entries = BuildCityEntries(analysis.Cities);
        var groups = (analysis.Optional ?? []).Select(group => group.Group.ToString()).Distinct().Order(StringComparer.Ordinal).ToArray();
        var includesComfort = analysis.Comfort is not null && analysis.ComfortSharesBaseSnapshot;
        var probTrend = analysis.Probability is not null || analysis.Trend is not null
            ? new ProbabilityTrendManifestParameters(analysis.Probability, analysis.Trend)
            : null;
        var comfortParams = includesComfort && analysis.Comfort is { } c
            ? new ComfortManifestParameters(c.Profile.Name, c.Profile.Levels.Length, analysis.ComfortSharesBaseSnapshot,
                Profile: c.Profile)
            : null;
        if (includesComfort && analysis.Comfort is { } comfort)
        {
            var sourcedComfort = comfort.Cities.ToDictionary(city => city.CityId);
            entries = entries.Select(entry => entry with { OptionalSources = sourcedComfort.GetValueOrDefault(entry.CityId)?.OptionalSources }).ToArray();
        }

        return new AnalysisManifest(
            CurrentSchemaVersion,
            resolvedVersion,
            createdUtc ?? DateTimeOffset.UtcNow,
            AlgorithmVersions.Current,
            analysis.Requested,
            analysis.Available,
            analysis.Window,
            analysis.CustomPeriod,
            analysis.Month,
            analysis.BaselineId,
            analysis.Threshold,
            entries,
            groups,
            includesComfort,
            ManifestKind: "comparison",
            Calendar: CalendarSemantics.Default,
            ProbabilityTrend: probTrend,
            Comfort: comfortParams);
    }

    public static AnalysisManifest ForExtremes(SavedAnalysis analysis, double heatwaveThresholdC, int heatwaveMinDays,
        string? appVersion = null, DateTimeOffset? createdUtc = null) =>
        From(analysis, appVersion, createdUtc) with
        {
            ManifestKind = "extremes",
            Extremes = new ExtremesManifestParameters(heatwaveThresholdC, heatwaveMinDays)
        };

    public static AnalysisManifest ForResult(string kind, YearRange range, LocalWindow window,
        IEnumerable<AnalysisDataSource> sources, bool stale = false)
    {
        var entries = sources.Select(source => new CityManifestEntry(source.City.Id, source.City.Location, source.City.CountryCode,
            source.City.Latitude, source.City.Longitude, source.City.TimeZone, source.Dataset,
            0, 0, 0, 0, 0, source.Fingerprint, OptionalSources: source.OptionalSources)).ToArray();
        var groups = entries.SelectMany(entry => entry.OptionalSources ?? []).Select(source => source.Group.ToString())
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        return new(CurrentSchemaVersion, ProductVersion.PublicVersion, DateTimeOffset.UtcNow, AlgorithmVersions.Current,
            range, range, window, false, 0, null, 0,
            entries, groups, kind is "comfort" or "comfort-rankings",
            ManifestKind: kind, Calendar: CalendarSemantics.Default, Stale: stale);
    }

    public static AnalysisManifest ForTravel(SavedAnalysis analysis, TravelResult travel, ComfortProfile profile,
        string? appVersion = null, DateTimeOffset? createdUtc = null) =>
        From(analysis, appVersion, createdUtc) with
        {
            ManifestKind = "travel",
            Travel = new TravelManifestParameters(travel.StartYears, travel.Settings, profile.Name, Profile: profile)
        };

    public static AnalysisManifest ForComfort(SavedAnalysis analysis, ComfortResult comfort,
        string? appVersion = null, DateTimeOffset? createdUtc = null) =>
        From(analysis, appVersion, createdUtc) with
        {
            ManifestKind = "comfort",
            IncludesComfort = true,
            Comfort = new ComfortManifestParameters(comfort.Profile.Name, comfort.Profile.Levels.Length,
                analysis.ComfortSharesBaseSnapshot, Profile: comfort.Profile)
        };

    private static CityManifestEntry[] BuildCityEntries(ClimateCity[] cities) =>
        cities.Select(city =>
        {
            var validTemp = city.Months.Sum(m => m.Days.Length);
            var expectedTemp = city.Months.Sum(m => m.TemperatureWindows);
            var validRain = city.Months.Sum(m => m.PrecipitationStats(PrecipitationMeasure.Rain).Count);
            var expectedRain = city.Months.Sum(m => m.Precipitation.Length);
            var validSnow = city.Months.Sum(m => m.PrecipitationStats(PrecipitationMeasure.Snowfall).Count);
            var expectedSnow = city.Months.Sum(m => m.Precipitation.Length);
            var validWeather = city.Months.Sum(m => m.Weather.Sum(w => w.Valid));
            var expectedWeather = city.Months.Sum(m => m.Weather.Sum(w => w.Expected));
            return new CityManifestEntry(
                city.City.Id,
                city.City.Location,
                city.City.CountryCode,
                city.City.Latitude,
                city.City.Longitude,
                city.City.TimeZone,
                city.Dataset,
                validTemp,
                Math.Max(validTemp, expectedTemp),
                validRain,
                validSnow,
                validWeather,
                city.SourceFingerprint,
                Math.Max(validRain, expectedRain),
                Math.Max(validSnow, expectedSnow),
                Math.Max(validWeather, expectedWeather));
        }).ToArray();

    public bool IsValid() =>
        SchemaVersion is >= 1 and <= CurrentSchemaVersion &&
        !string.IsNullOrWhiteSpace(AppVersion) &&
        Algorithms is not null && Algorithms.IsValid() &&
        (Calendar is null || Calendar.IsValid()) &&
        RequestedRange.First >= 1940 && RequestedRange.Last <= HistoryLoader.LastCacheableYear &&
        RequestedRange.Last >= RequestedRange.First &&
        AvailableRange.First >= RequestedRange.First && AvailableRange.Last <= RequestedRange.Last &&
        AvailableRange.Last >= AvailableRange.First &&
        Month is >= 0 and <= 11 &&
        double.IsFinite(Threshold) &&
        Cities is { Length: >= 1 } &&
        Cities.All(city => city is not null && city.IsValid()) &&
        Cities.Select(city => city.CityId).Distinct().Count() == Cities.Length &&
        OptionalGroups is not null;

    public bool Matches(SavedAnalysis analysis)
    {
        if (!IsValid()) return false;
        if (RequestedRange != analysis.Requested || AvailableRange != analysis.Available) return false;
        if (Window != analysis.Window || CustomPeriod != analysis.CustomPeriod) return false;
        if (Month != analysis.Month || BaselineId != analysis.BaselineId) return false;
        if (Math.Abs(Threshold - analysis.Threshold) > 1e-9) return false;
        if (Cities.Length != analysis.Cities.Length) return false;
        for (var i = 0; i < Cities.Length; i++)
        {
            var entry = Cities[i];
            var city = analysis.Cities[i];
            if (entry.CityId != city.City.Id ||
                !string.Equals(entry.CountryCode, city.City.CountryCode, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(entry.TimeZone, city.City.TimeZone, StringComparison.Ordinal) ||
                entry.Dataset != city.Dataset)
                return false;
            if (entry.SourceFingerprint is not null && city.SourceFingerprint is not null &&
                !string.Equals(entry.SourceFingerprint, city.SourceFingerprint, StringComparison.Ordinal))
                return false;
        }
        var expectedGroups = (analysis.Optional ?? []).Select(g => g.Group.ToString()).Distinct().Order(StringComparer.Ordinal).ToArray();
        if (!OptionalGroups.Order(StringComparer.Ordinal).SequenceEqual(expectedGroups, StringComparer.Ordinal)) return false;
        var expectedComfort = analysis.Comfort is not null && analysis.ComfortSharesBaseSnapshot;
        return IncludesComfort == expectedComfort;
    }

    public void SaveJson(string path)
    {
        if (!IsValid()) throw new InvalidDataException("Cannot save an invalid analysis manifest.");
        WeatherCache.WriteAtomically(path, stream => JsonSerializer.Serialize(stream, this, Options));
    }

    public static AnalysisManifest ReadJson(string path)
    {
        using var file = File.OpenRead(path);
        using var bounded = new BoundedReadStream(file, MaxManifestBytes);
        try
        {
            var manifest = JsonSerializer.Deserialize<AnalysisManifest>(bounded, Options)
                ?? throw new InvalidDataException("Invalid analysis manifest JSON.");
            if (manifest.SchemaVersion > CurrentSchemaVersion)
                throw new InvalidDataException(
                    $"Unsupported future analysis manifest schema version {manifest.SchemaVersion} (maximum supported is {CurrentSchemaVersion}).");
            if (manifest.SchemaVersion < 1 || !manifest.IsValid())
                throw new InvalidDataException("Unsupported or invalid analysis manifest.");
            return manifest;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Invalid analysis manifest JSON.", exception);
        }
    }
}

public sealed record RankingCityManifestEntry(
    int CityId,
    string Location,
    string CountryCode,
    double Latitude,
    double Longitude,
    string TimeZone,
    bool Complete,
    DatasetIdentity? Dataset,
    string? SourceFingerprint,
    int ValidTemperatureDays,
    int ExpectedTemperatureDays,
    int ValidRainMonths,
    int ValidSnowMonths,
    int ValidWeatherHours,
    MetricCoverageSummary? RankedMetricCoverage = null)
{
    public bool IsValid() =>
        CityId > 0 &&
        !string.IsNullOrWhiteSpace(Location) &&
        !string.IsNullOrWhiteSpace(TimeZone) &&
        double.IsFinite(Latitude) && Latitude is >= -90 and <= 90 &&
        double.IsFinite(Longitude) && Longitude is >= -180 and <= 180 &&
        (Dataset is null || Dataset.IsSupported) &&
        ValidTemperatureDays >= 0 && ExpectedTemperatureDays >= ValidTemperatureDays &&
        ValidRainMonths >= 0 && ValidSnowMonths >= 0 && ValidWeatherHours >= 0;
}

public sealed record RankingManifest(
    int SchemaVersion,
    string ManifestKind,
    string AppVersion,
    DateTimeOffset CreatedUtc,
    AlgorithmVersions Algorithms,
    YearRange Range,
    LocalWindow Window,
    int Month,
    string SortMetric,
    bool SortAscending,
    RankingFilterSpec? Filter,
    bool Stale,
    RankingCityManifestEntry[] Cities,
    int[]? SharedYears = null,
    AnalysisDataSource[]? CohortSources = null)
{
    public const int CurrentSchemaVersion = 1;
    public const string Kind = "ranking";
    public const long MaxManifestBytes = 4 * 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        MaxDepth = 64
    };

    public static RankingManifest From(RankingSnapshot snapshot, string? appVersion = null, DateTimeOffset? createdUtc = null,
        RankingCohortResult? cohort = null)
    {
        var resolvedVersion = string.IsNullOrWhiteSpace(appVersion) ? ProductVersion.PublicVersion : appVersion;
        var evaluated = cohort?.Cities.ToDictionary(row => row.Source.City.Id);
        var entries = snapshot.Cities.Select(item =>
        {
            var m = item.Complete && item.Months is not null && (uint)snapshot.MonthIndex < (uint)item.Months.Length
                ? item.Months[snapshot.MonthIndex] : null;
            var validTemp = m?.ValidTempDays ?? 0;
            var expectedTemp = Math.Max(validTemp, m?.ExpectedTempDays ?? 0);
            return new RankingCityManifestEntry(
                item.City.Id,
                item.City.Location,
                item.City.CountryCode,
                item.City.Latitude,
                item.City.Longitude,
                item.City.TimeZone,
                item.Complete,
                item.Dataset,
                item.SourceFingerprint,
                validTemp,
                expectedTemp,
                m?.ValidRainMonths ?? 0,
                m?.ValidSnowMonths ?? 0,
                m?.ValidWeatherHours ?? 0,
                evaluated?.GetValueOrDefault(item.City.Id)?.Coverage);
        }).ToArray();

        return new RankingManifest(
            CurrentSchemaVersion,
            Kind,
            resolvedVersion,
            createdUtc ?? DateTimeOffset.UtcNow,
            AlgorithmVersions.Current,
            snapshot.Range,
            snapshot.Window,
            snapshot.Month,
            string.IsNullOrWhiteSpace(snapshot.SortMetric) ? "MeanTemp" : snapshot.SortMetric,
            snapshot.SortAscending,
            snapshot.Filter,
            snapshot.IsStale,
            entries,
            cohort?.AlignedYears,
            cohort?.Cities.Where(row => row.Coverage.IsComparable).Select(row =>
                new AnalysisDataSource(row.Source.City, row.Source.Dataset, row.Source.SourceFingerprint)).ToArray());
    }

    public bool IsValid() =>
        SchemaVersion == CurrentSchemaVersion &&
        string.Equals(ManifestKind, Kind, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(AppVersion) &&
        Algorithms is not null && Algorithms.IsValid() &&
        Range.First >= 1940 && Range.Last <= HistoryLoader.LastCacheableYear &&
        Range.Last >= Range.First &&
        Month is >= 1 and <= 12 &&
        !string.IsNullOrWhiteSpace(SortMetric) &&
        Cities is not null &&
        Cities.All(city => city is not null && city.IsValid()) &&
        Cities.Select(city => city.CityId).Distinct().Count() == Cities.Length;

    public bool Matches(RankingSnapshot snapshot)
    {
        if (!IsValid()) return false;
        if (Range != snapshot.Range || Window != snapshot.Window || Month != snapshot.Month) return false;
        if (!string.Equals(SortMetric, string.IsNullOrWhiteSpace(snapshot.SortMetric) ? "MeanTemp" : snapshot.SortMetric, StringComparison.Ordinal))
            return false;
        if (SortAscending != snapshot.SortAscending || Stale != snapshot.IsStale) return false;
        if (Filter != snapshot.Filter) return false;
        if (Cities.Length != snapshot.Cities.Length) return false;
        for (var i = 0; i < Cities.Length; i++)
        {
            var entry = Cities[i];
            var item = snapshot.Cities[i];
            if (entry.CityId != item.City.Id ||
                entry.Complete != item.Complete ||
                !string.Equals(entry.CountryCode, item.City.CountryCode, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(entry.TimeZone, item.City.TimeZone, StringComparison.Ordinal) ||
                entry.Dataset != item.Dataset ||
                !string.Equals(entry.SourceFingerprint, item.SourceFingerprint, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    public void SaveJson(string path)
    {
        if (!IsValid()) throw new InvalidDataException("Cannot save an invalid ranking manifest.");
        WeatherCache.WriteAtomically(path, stream => JsonSerializer.Serialize(stream, this, Options));
    }

    public static RankingManifest ReadJson(string path)
    {
        using var file = File.OpenRead(path);
        using var bounded = new BoundedReadStream(file, MaxManifestBytes);
        try
        {
            var manifest = JsonSerializer.Deserialize<RankingManifest>(bounded, Options)
                ?? throw new InvalidDataException("Invalid ranking manifest JSON.");
            if (manifest.SchemaVersion > CurrentSchemaVersion)
                throw new InvalidDataException(
                    $"Unsupported future ranking manifest schema version {manifest.SchemaVersion} (maximum supported is {CurrentSchemaVersion}).");
            if (manifest.SchemaVersion < 1 || !manifest.IsValid())
                throw new InvalidDataException("Unsupported or invalid ranking manifest.");
            return manifest;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Invalid ranking manifest JSON.", exception);
        }
    }
}

using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Weather;

public enum ScenarioRequiredVariables
{
    AirTemperatureOnly = 0,
    CoreThermal = 1,        // AirTemperature + RelativeHumidity + WindSpeed10m
    FullOutdoorThermal = 2  // CoreThermal + ShortwaveRadiation + Precipitation
}

public sealed record HistoricalWeatherScenario(
    string ScenarioId,
    int SourceYear,
    DateOnly LocalStartDate,
    DateOnly LocalEndDate,
    double Weight,
    string? RoleLabel,
    WeatherExposureSlice Slice,
    double MeanAirTemperatureC,
    double MinAirTemperatureC,
    double MaxAirTemperatureC,
    double MeanWindSpeed10mMs,
    double TotalPrecipitationMm);

public sealed record HistoricalScenarioSet(
    string ScenariosVersion,
    WeatherSourceKind SourceKind,
    City City,
    DatasetIdentity Dataset,
    YearRange SourceYears,
    LocalWindow Window,
    int DurationDays,
    int CalendarSlackDays,
    ScenarioRequiredVariables RequiredVariables,
    int TotalCandidateBlocks,
    int EligibleBlocks,
    IReadOnlyDictionary<string, int> ExcludedBlocksByReason,
    IReadOnlyList<HistoricalWeatherScenario> Scenarios,
    int? BootstrapSeed,
    IReadOnlyList<string> Limitations);

/// <summary>
/// CA-07.04 (#131): Builds multivariate historical weather scenario blocks from CityHistory and
/// optional chunks while strictly preserving temporal autocorrelation and cross-variable dependence.
/// </summary>
public static class HistoricalScenarioGenerator
{
    public static HistoricalScenarioSet GenerateAllBlocks(
        CityHistory history,
        YearRange years,
        int targetStartMonth,
        int targetStartDay,
        int durationDays,
        LocalWindow window,
        IReadOnlyDictionary<int, OptionalChunk>? humidityAndWindChunks = null,
        IReadOnlyDictionary<int, OptionalChunk>? solarAndCloudChunks = null,
        int calendarSlackDays = 0,
        ScenarioRequiredVariables requiredVariables = ScenarioRequiredVariables.CoreThermal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (years.Last < years.First)
            throw new ArgumentException("Invalid YearRange.", nameof(years));
        if (targetStartMonth is < 1 or > 12)
            throw new ArgumentOutOfRangeException(nameof(targetStartMonth));
        if (targetStartDay is < 1 or > 31)
            throw new ArgumentOutOfRangeException(nameof(targetStartDay));
        if (durationDays is < 1 or > 31)
            throw new ArgumentOutOfRangeException(nameof(durationDays), "DurationDays must be in [1, 31].");
        if (calendarSlackDays is < 0 or > 15)
            throw new ArgumentOutOfRangeException(nameof(calendarSlackDays), "CalendarSlackDays must be in [0, 15].");
        if (!Enum.IsDefined(requiredVariables))
            throw new ArgumentOutOfRangeException(nameof(requiredVariables));

        DatasetIdentity? baseDataset = null;
        for (var y = years.First; y <= years.Last; y++)
        {
            if (history.Chunks.TryGetValue(y, out var chunk))
            {
                if (!chunk.Dataset.IsSupported)
                    throw new InvalidDataException($"Unsupported DatasetIdentity in year {y}.");
                if (baseDataset is null) baseDataset = chunk.Dataset;
                else if (chunk.Dataset != baseDataset)
                    throw new InvalidDataException($"Mixed DatasetIdentity detected across years ({baseDataset.Model} vs {chunk.Dataset.Model}).");
            }
        }
        if (baseDataset is null)
            throw new InvalidOperationException("CityHistory contains no chunks within the requested YearRange.");

        var excluded = new Dictionary<string, int>(StringComparer.Ordinal);
        var rawBlocks = new List<(int Year, DateOnly Start, DateOnly End, WeatherExposureSlice Slice)>();
        var totalCandidates = 0;

        for (var year = years.First; year <= years.Last; year++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            for (var slack = -calendarSlackDays; slack <= calendarSlackDays; slack++)
            {
                totalCandidates++;

                if (!TryResolveStartDate(year, targetStartMonth, targetStartDay, slack, out var startDate))
                {
                    Increment(excluded, "NonExistentCalendarDate");
                    continue;
                }

                var endDate = startDate.AddDays(durationDays - 1);
                if (!HasRequiredArchiveYears(history, startDate.Year, endDate.Year))
                {
                    Increment(excluded, "MissingArchiveYear");
                    continue;
                }

                WeatherExposureSlice slice;
                try
                {
                    slice = WeatherExposureAdapter.FromCityHistory(
                        history,
                        startDate,
                        endDate,
                        window,
                        humidityAndWindChunks,
                        solarAndCloudChunks,
                        sliceId: $"histblock:{history.City.Id}:{startDate:yyyyMMdd}+{durationDays}d",
                        cancellationToken: cancellationToken);
                }
                catch (InvalidOperationException)
                {
                    Increment(excluded, "MissingArchiveYear");
                    continue;
                }

                if (!slice.HasCompleteTimestampCoverage)
                {
                    Increment(excluded, "IncompleteTimestampCoverage");
                    continue;
                }

                var missingReason = CheckRequiredVariablesComplete(slice, requiredVariables);
                if (missingReason is not null)
                {
                    Increment(excluded, missingReason);
                    continue;
                }

                rawBlocks.Add((year, startDate, endDate, slice));
            }
        }

        var scenarios = new List<HistoricalWeatherScenario>(rawBlocks.Count);
        var weight = rawBlocks.Count > 0 ? 1.0 / rawBlocks.Count : 0.0;
        for (var i = 0; i < rawBlocks.Count; i++)
        {
            var (year, start, end, slice) = rawBlocks[i];
            scenarios.Add(BuildScenario($"block:{year}:{start:MMdd}", year, start, end, weight, null, slice));
        }

        var limitations = new List<string>
        {
            "Historical scenarios are empirical multivariate blocks from reanalysis (WeatherSourceKind.HistoricalReanalysis), not weather forecasts.",
            "Temporal autocorrelation and cross-variable dependence are preserved by keeping all variables from the same observed historical hours.",
            "Incomplete blocks with missing timestamps or required variables are excluded and reported in ExcludedBlocksByReason."
        };

        return new HistoricalScenarioSet(
            WeatherExposureVersions.ScenariosVersion,
            WeatherSourceKind.HistoricalReanalysis,
            history.City,
            baseDataset,
            years,
            window,
            durationDays,
            calendarSlackDays,
            requiredVariables,
            totalCandidates,
            scenarios.Count,
            new ReadOnlyDictionary<string, int>(excluded),
            new ReadOnlyCollection<HistoricalWeatherScenario>(scenarios),
            BootstrapSeed: null,
            new ReadOnlyCollection<string>(limitations));
    }

    /// <summary>
    /// Deterministically reduces a full historical scenario set to representative multivariate blocks
    /// (ColdExtreme/P10, Typical/P50, Warm/P90, plus optional WetWindyStress) with explicit empirical weights summing to 1.0.
    /// </summary>
    public static HistoricalScenarioSet SelectRepresentativeScenarios(
        HistoricalScenarioSet fullSet,
        bool includeWetWindyStress = true)
    {
        ArgumentNullException.ThrowIfNull(fullSet);
        if (fullSet.Scenarios.Count == 0)
            return fullSet;
        if (fullSet.Scenarios.Count <= 3)
            return fullSet;

        var byTemp = fullSet.Scenarios
            .OrderBy(s => s.MeanAirTemperatureC)
            .ThenBy(s => s.SourceYear)
            .ThenBy(s => s.LocalStartDate)
            .ToList();

        var n = byTemp.Count;
        var idxCold = Math.Clamp((int)Math.Floor(0.10 * (n - 1)), 0, n - 1);
        var idxMid = (n - 1) / 2;
        var idxWarm = Math.Clamp((int)Math.Ceiling(0.90 * (n - 1)), 0, n - 1);

        var picks = new List<(HistoricalWeatherScenario Scenario, string Role, double RawWeight)>
        {
            (byTemp[idxCold], "CoolP10", 0.25),
            (byTemp[idxMid], "TypicalP50", 0.50),
            (byTemp[idxWarm], "WarmP90", 0.25)
        };

        if (includeWetWindyStress)
        {
            var stress = fullSet.Scenarios
                .OrderByDescending(s => s.TotalPrecipitationMm * 2.0 + s.MeanWindSpeed10mMs)
                .ThenBy(s => s.MeanAirTemperatureC)
                .ThenBy(s => s.SourceYear)
                .First();

            if (!picks.Any(p => p.Scenario.ScenarioId == stress.ScenarioId))
            {
                picks =
                [
                    (byTemp[idxCold], "CoolP10", 0.20),
                    (byTemp[idxMid], "TypicalP50", 0.45),
                    (byTemp[idxWarm], "WarmP90", 0.20),
                    (stress, "WetWindyStress", 0.15)
                ];
            }
        }

        // Deduplicate if small sample caused quantile collisions, summing weights cleanly.
        var dedup = new Dictionary<string, (HistoricalWeatherScenario Scenario, string Role, double Weight)>(StringComparer.Ordinal);
        foreach (var (s, role, w) in picks)
        {
            if (dedup.TryGetValue(s.ScenarioId, out var existing))
                dedup[s.ScenarioId] = (existing.Scenario, $"{existing.Role}+{role}", existing.Weight + w);
            else
                dedup[s.ScenarioId] = (s, role, w);
        }

        var totalW = dedup.Values.Sum(v => v.Weight);
        var reduced = dedup.Values
            .Select(v => v.Scenario with { Weight = v.Weight / totalW, RoleLabel = v.Role })
            .ToList();

        var limitations = fullSet.Limitations.Concat(
        [
            $"Representative subset of {reduced.Count} actual historical blocks selected from {fullSet.EligibleBlocks} eligible blocks. Weights express selection priorities and cannot estimate historical frequencies."
        ]).ToList();

        return fullSet with
        {
            SourceKind = WeatherSourceKind.HistoricalRepresentativeSubset,
            Scenarios = new ReadOnlyCollection<HistoricalWeatherScenario>(reduced),
            Limitations = new ReadOnlyCollection<string>(limitations)
        };
    }

    /// <summary>
    /// Seeded reproducible block-bootstrap resampling over complete historical blocks.
    /// </summary>
    public static HistoricalScenarioSet BootstrapBlocks(HistoricalScenarioSet fullSet, int drawCount, int seed)
    {
        ArgumentNullException.ThrowIfNull(fullSet);
        if (drawCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(drawCount));
        if (fullSet.Scenarios.Count == 0)
            throw new InvalidOperationException("Cannot bootstrap from an empty HistoricalScenarioSet.");
        if (fullSet.SourceKind != WeatherSourceKind.HistoricalReanalysis)
            throw new ArgumentException("Bootstrap requires the empirical historical block population.", nameof(fullSet));

        var rng = new Random(seed);
        var drawn = new List<HistoricalWeatherScenario>(drawCount);
        var weight = 1.0 / drawCount;
        for (var i = 0; i < drawCount; i++)
        {
            var src = fullSet.Scenarios[rng.Next(fullSet.Scenarios.Count)];
            drawn.Add(src with
            {
                ScenarioId = $"boot:{seed}:{i}:{src.ScenarioId}",
                Weight = weight,
                RoleLabel = "BootstrapDraw"
            });
        }

        var limitations = fullSet.Limitations.Concat(
        [
            $"Block-bootstrap sample of {drawCount} multivariate draws with seed={seed} from {fullSet.EligibleBlocks} eligible historical blocks."
        ]).ToList();

        return fullSet with
        {
            Scenarios = new ReadOnlyCollection<HistoricalWeatherScenario>(drawn),
            BootstrapSeed = seed,
            Limitations = new ReadOnlyCollection<string>(limitations)
        };
    }

    private static HistoricalWeatherScenario BuildScenario(
        string id,
        int year,
        DateOnly start,
        DateOnly end,
        double weight,
        string? role,
        WeatherExposureSlice slice)
    {
        var temps = slice.Points.Where(p => p.AirTemperatureC.HasValue).Select(p => p.AirTemperatureC!.Value).ToArray();
        var winds = slice.Points.Where(p => p.WindSpeed10mMs.HasValue).Select(p => p.WindSpeed10mMs!.Value).ToArray();
        var precip = slice.Points.Where(p => p.PrecipitationMmPerHr.HasValue).Sum(p => p.PrecipitationMmPerHr!.Value);

        return new HistoricalWeatherScenario(
            id,
            year,
            start,
            end,
            weight,
            role,
            slice,
            temps.Length > 0 ? temps.Average() : double.NaN,
            temps.Length > 0 ? temps.Min() : double.NaN,
            temps.Length > 0 ? temps.Max() : double.NaN,
            winds.Length > 0 ? winds.Average() : double.NaN,
            precip);
    }

    private static bool TryResolveStartDate(int year, int month, int day, int slackDays, out DateOnly date)
    {
        date = default;
        if (day > DateTime.DaysInMonth(year, month))
            return false;
        date = new DateOnly(year, month, day).AddDays(slackDays);
        return true;
    }

    private static bool HasRequiredArchiveYears(CityHistory history, int startYear, int endYear)
    {
        for (var y = startYear; y <= endYear; y++)
        {
            if (!history.Chunks.ContainsKey(y))
                return false;
        }
        return true;
    }

    private static string? CheckRequiredVariablesComplete(WeatherExposureSlice slice, ScenarioRequiredVariables req)
    {
        if (!slice.VariableCoverage[WeatherVariableKind.AirTemperature].IsComplete)
            return "MissingAirTemperature";
        if (req == ScenarioRequiredVariables.AirTemperatureOnly)
            return null;

        if (!slice.VariableCoverage[WeatherVariableKind.RelativeHumidity].IsComplete)
            return "MissingRelativeHumidity";
        if (!slice.VariableCoverage[WeatherVariableKind.WindSpeed10m].IsComplete)
            return "MissingWindSpeed10m";
        if (req == ScenarioRequiredVariables.CoreThermal)
            return null;

        if (!slice.VariableCoverage[WeatherVariableKind.ShortwaveRadiation].IsComplete)
            return "MissingShortwaveRadiation";
        if (!slice.VariableCoverage[WeatherVariableKind.Precipitation].IsComplete)
            return "MissingPrecipitation";
        if (slice.Points.Any(p => p.RainMmPerHr is null && p.PrecipitationMmPerHr != 0.0))
            return "MissingLiquidRain";
        return null;
    }

    private static void Increment(Dictionary<string, int> counts, string key) =>
        counts[key] = counts.TryGetValue(key, out var c) ? c + 1 : 1;
}

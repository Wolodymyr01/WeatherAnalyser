using System.IO;
using System.Windows;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private readonly ClimateResearchViewModel climateResearch = new();
    private (ArchiveProviderId Provider, YearRange Range, LocalWindow Window, ClimateCity[] Climate, string Cities)? researchInputs;

    private void InitializeClimateResearch()
    {
        ResearchView.InputsChanged += InvalidateResearch;
        ResearchView.RunRequested += CalculateResearch;
        ResearchView.CancelRequested += climateResearch.Cancel;
        ResearchView.AddCityRequested += AddResearchCity;
    }

    private void InvalidateResearch()
    {
        climateResearch.Invalidate();
        ResearchView.SetResult(null);
        if (ready) UpdateAnalysisButtons();
    }

    private void RefreshResearchInputs()
    {
        if (!ReferenceEquals(DashboardTabs.SelectedItem, RankingsTab) || ClimateResearchMode.IsChecked != true) return;
        var cities = cachedCities.Concat(selected).DistinctBy(city => city.Id).ToArray();
        ResearchView.SetCities(cities);
        if (!TryRequestedPeriod(out var period) || !TryReadWindow(out var localWindow)) return;
        var key = (activeProvider, period, localWindow, climate, string.Join(",", cities.Select(city => city.Id)));
        if (researchInputs == key) return;
        researchInputs = key;
        InvalidateResearch();
    }

    private async void AddResearchCity(City city)
    {
        try { await AddCityAsync(city); }
        catch (Exception exception) { EventFailed("Add research city", exception, Status); }
    }

    private async void CalculateResearch(ClimateResearchView.Query query)
    {
        if (climateResearch.IsBusy) return;
        if (!TryRequestedPeriod(out var period) || !TryReadWindow(out var localWindow))
        {
            ResearchView.SetResult(null, "Apply a valid historical period and local time window first.");
            return;
        }

        var comparison = climate;
        var available = displayedRange;
        var windowForComparison = displayedWindow;
        var optional = optionalClimate;
        var comfort = available is { } comfortRange ? ComfortForAnalysis(comfortRange) : null;
        var matchingExtremes = ExtremeResultsPanel.IsEnabled && extremePeriod == available ? extremeResults : [];
        var comparisonHistory = displayedHistory?.Histories;
        var workflow = workflows;
        var cities = cachedCities.ToArray();
        var archiveModel = ArchiveProviderSpec.For(activeProvider).Model;
        ResearchView.SetBusy(true);
        ResearchView.SetResult(null, "Calculating from cached data…");
        UpdateAnalysisButtons();
        try
        {
            var completed = await climateResearch.RunAsync(token => Task.Run(async () =>
            {
                if (query.View == "provider-diagnostics" && query.City is { } location)
                {
                    if (period.First < ArchiveProviderSpec.Era5Land.FirstSupportedAnalysisYear)
                        throw new InvalidDataException("Choose a period starting in 1951 or later for ERA5-Land.");
                    var report = ProviderComparison.CompareCached(cacheDirectory, location, period, token);
                    return new ExportContext(query.View, ProviderDiagnostics: report,
                        ResultManifest: ProviderComparison.BuildManifest(report));
                }

                if (query.View is "analogues" or "discovery")
                {
                    if (cities.Length == 0) throw new InvalidDataException("Download or open a cached city before running this analysis.");
                    var ranked = await workflow.RankAllMonthsAsync(cities, period, localWindow, null, token);
                    var manifest = AnalysisManifest.ForResult(query.View, period, localWindow,
                        ranked.Select(city => new AnalysisDataSource(city.City, city.Dataset, city.SourceFingerprint)));
                    var matchingComparison = available == period && windowForComparison == localWindow &&
                        comparison.All(city => city.Dataset == ranked.FirstOrDefault(item => item.City.Id == city.City.Id)?.Dataset);
                    var includeStability = query.Weights.Any(weight => weight.Weight > 0 &&
                        weight.Feature is SimilarityFeatureKind.InterannualSd or SimilarityFeatureKind.DayToDayChange) ||
                        query.Criteria.Any(item => IsStability(item.Criterion)) || query.Constraints.Any(item => IsStability(item.Criterion));
                    var summaries = matchingComparison && includeStability
                        ? ClimateStability.Calculate(comparison, period, token: token).ToDictionary(item => item.City.Id) : null;
                    var optionalInputs = matchingComparison ? optional : [];
                    static bool IsStability(DiscoveryCriterionKind kind) =>
                        kind is DiscoveryCriterionKind.AnnualInterannualSdC or DiscoveryCriterionKind.AnnualDayToDayChangeC;
                    if (query.View == "analogues")
                    {
                        var reference = ranked.FirstOrDefault(city => city.City.Id == query.City?.Id);
                        if (reference is not { Complete: true })
                            throw new InvalidDataException("The reference city needs a complete cached archive for the selected period.");
                        var analogues = ClimateSimilarity.FindAnalogues(reference, ranked, period, query.Season, query.Weights,
                            summaries, optionalInputs);
                        return new ExportContext(query.View, Analogues: analogues, ResultManifest: manifest with
                        {
                            OptionalGroups = optionalInputs.Select(item => item.Group.ToString()).ToArray(),
                            Research = new(query.Season, reference.City.Id, analogues.Weights,
                                AlgorithmVersion: ClimateSimilarity.AlgorithmVersion, MatchedYears: analogues.MatchedYears)
                        });
                    }

                    var includeComfort = matchingComparison && comfort is not null &&
                        (query.Criteria.Any(item => item.Criterion == DiscoveryCriterionKind.AnnualComfortPercent) ||
                         query.Constraints.Any(item => item.Criterion == DiscoveryCriterionKind.AnnualComfortPercent));
                    var comfortShares = includeComfort ? CompleteYearComfortShares(comfort!, token) : null;
                    var discovery = ClimateDiscovery.Rank(ranked, period, query.Constraints, query.Criteria,
                        summaries, optionalInputs, comfortShares);
                    return new ExportContext(query.View, Discovery: discovery, ResultManifest: manifest with
                    {
                        OptionalGroups = optionalInputs.Select(item => item.Group.ToString()).ToArray(),
                        IncludesComfort = includeComfort,
                        Comfort = includeComfort ? new(comfort!.Profile.Name, comfort.Profile.Levels.Length, true, Profile: comfort.Profile) : null,
                        Research = new(Constraints: discovery.Constraints, Criteria: discovery.Criteria,
                            AlgorithmVersion: ClimateDiscovery.AlgorithmVersion, MatchedYears: discovery.MatchedYears)
                    });
                }

                if (available is not { } range || comparison.Length == 0)
                    throw new InvalidDataException("Analyse your selected cities from cache or reopen a saved comparison first.");
                var stability = ClimateStability.Calculate(comparison, range, token: token);
                var localManifest = AnalysisManifest.ForResult(query.View, range, windowForComparison,
                    comparison.Select(result => new AnalysisDataSource(result.City, result.Dataset, result.SourceFingerprint))) with
                {
                    Research = new(Stability: stability[0].Settings, AlgorithmVersion: ClimateStability.AlgorithmVersion)
                };
                if (query.View == "stability")
                    return new ExportContext(query.View, Stability: stability, ResultManifest: localManifest);

                var trends = Enum.GetValues<ClimateSeason>().ToDictionary(season => season,
                    season => ClimateTrends.Calculate(comparison, range, new(TemperatureMeasure.Mean, season, null), token));
                var passportExtremes = matchingExtremes;
                if (passportExtremes.Length == 0 && comparisonHistory is not null)
                    passportExtremes = await workflow.ExtremesAsync(comparison.Select(result => result.City).ToArray(),
                        range, 30, 3, comparisonHistory, token);
                var seasonalComfort = comfort is null ? [] :
                    ComfortComparison.Calendar(comfort, comfort.Profile.Levels.Length, cumulative: true, seasonal: true, token);
                var population = comparison.Select(city => new BulkRankingCity(city.City, true,
                    city.Months.Select(MonthlyRankingAggregate.From).ToArray(), city.Dataset, false, city.SourceFingerprint)).ToArray();
                var passports = comparison.Select((city, index) => ClimatePassport.Build(
                    city, range, windowForComparison, optional, trends.ToDictionary(entry => entry.Key, entry => entry.Value[index]),
                    stability[index], passportExtremes.FirstOrDefault(result => result.Daily.City.Id == city.City.Id &&
                        result.Daily.Dataset == city.Dataset)?.Summary,
                    seasonalComfort.ToDictionary(item => (ClimateSeason)item.Index, item => item.Cities[index]),
                    population)).ToArray();
                return new ExportContext(query.View, Passports: passports, ResultManifest: localManifest with
                {
                    OptionalGroups = optional.Select(item => item.Group.ToString()).ToArray(),
                    IncludesComfort = comfort is not null,
                    Comfort = comfort is null ? null : new(comfort.Profile.Name, comfort.Profile.Levels.Length, true, Profile: comfort.Profile)
                });
            }, token));
            if (!completed || climateResearch.Result is not { } result)
            {
                if (!lifetime.IsCancellationRequested && ResearchView.ViewId == query.View)
                    ResearchView.SetResult(null, "Calculation cancelled.");
                return;
            }

            var manifest = result.ResultManifest!;
            var source = manifest.Cities.Select(city => city.Dataset?.Model).OfType<string>().Distinct().ToArray();
            var caption = $"{(source.Length > 0 ? string.Join(" / ", source) : archiveModel)} · {manifest.AvailableRange} · {manifest.Window}";
            var detail = result.ProviderDiagnostics is { } report
                ? $"{report.City.Location} · {report.GridDistanceKm:0.0} km between grid centres · elevation difference {report.ElevationDeltaMeters:+0;-0;0} m. {report.InterpretationNote}"
                :
                (result.Discovery is { } discovery
                    ? $"{discovery.EligibleCount} eligible cities · {discovery.ParetoCount} Pareto alternatives · {discovery.MatchedYears?.Length ?? 0} shared years"
                    : result.Analogues is { } analogues
                        ? $"{analogues.Season} · {analogues.Matches.Count(row => row.IsComparable)} comparable cities · {analogues.MatchedYears?.Length ?? 0} shared years"
                        : null);
            ResearchView.SetResult(result, detail is null ? caption : $"{caption} · {detail}");
        }
        catch (InvalidDataException exception)
        {
            if (!lifetime.IsCancellationRequested) ResearchView.SetResult(null, exception.Message);
        }
        catch (Exception exception)
        {
            logger.RecordFailure("Calculate offline climate research", exception);
            if (!lifetime.IsCancellationRequested) ResearchView.SetResult(null, "Could not complete the analysis. Retry from the cached data.");
        }
        finally
        {
            ResearchView.SetBusy(false);
            if (!lifetime.IsCancellationRequested) UpdateAnalysisButtons();
        }
    }

    private static Dictionary<int, double> CompleteYearComfortShares(ComfortResult comfort, CancellationToken token)
    {
        var months = ComfortComparison.Calendar(comfort, comfort.Profile.Levels.Length, cumulative: true, seasonal: false, token);
        var result = new Dictionary<int, double>();
        for (var index = 0; index < comfort.Cities.Length; index++)
        {
            var shares = months.Select(month => month.Cities[index]).ToArray();
            if (shares.Any(share => share.Matched != share.Expected || share.Expected == 0)) continue;
            result[comfort.Cities[index].CityId] = 100d * shares.Sum(share => share.Qualified) / shares.Sum(share => share.Matched);
        }
        return result;
    }
}

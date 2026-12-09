using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Extensions.Logging;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private static readonly RankingMetric[] RankingMetrics =
    [
        new(nameof(RankingRow.MinTemp), "RankMetricMinTemp", "RankHeaderMinTemp", "°C"),
        new(nameof(RankingRow.MeanTemp), "RankMetricMeanTemp", "RankHeaderMeanTemp", "°C"),
        new(nameof(RankingRow.MaxTemp), "RankMetricMaxTemp", "RankHeaderMaxTemp", "°C"),
        new(nameof(RankingRow.TempSpread), "RankMetricTempSd", "RankHeaderTempSd", "°C"),
        new(nameof(RankingRow.Rain), "RankMetricRain", "RankHeaderRain", "mm"),
        new(nameof(RankingRow.Snow), "RankMetricSnow", "RankHeaderSnow", "cm"),
        new(nameof(RankingRow.Clear), "RankMetricClear", "RankHeaderClear", "%")
    ];

    private sealed record CountryFilterOption(string? CanonicalCountry, string Label);

    private bool rankingBusy => rankingsViewModel.IsBusy;
    private bool rankingStale => rankingsViewModel.IsStale;
    private bool syncingRankingSelection;
    private BulkRankingCity[] bulkRankingCities => rankingsViewModel.Cities;
    private RankingRow[] rankingRows = [];
    private RankingRow[] displayedRankingRows = [];
    private RankingCohortResult? latestRankingCohort => rankingsViewModel.Cohort;
    private RankingSnapshot? renderedRanking;
    private YearRange? rankingRange => rankingsViewModel.Range;
    private LocalWindow? rankingWindow => rankingsViewModel.Window;
    private int rankingMonth;
    private int? selectedRankingCityId;
    private string? rankingCaption;

    private void InitializeRankings()
    {
        BulkRankMetric.ItemsSource = RankingMetrics;
        BulkRankMetric.DisplayMemberPath = nameof(RankingMetric.Label);
        BulkRankMetric.SelectedIndex = 1;
        BulkDirection.SelectedIndex = 0;
        BulkViewMode.SelectedIndex = 0;
        BulkCountryFilter.ItemsSource = new[] { new CountryFilterOption(null, UiText.Get("AllCountries")) };
        BulkCountryFilter.SelectedIndex = 0;
        foreach (var metric in RankingMetrics)
        {
            var check = new CheckBox { Content = metric.Label, Tag = metric, Margin = new Thickness(0, 4, 12, 4), IsChecked = true };
            check.Checked += BulkDisplayChanged;
            check.Unchecked += BulkDisplayChanged;
            BulkMetricChoices.Children.Add(check);
        }
        BulkMap.CitySelected += BulkMapCitySelected;
        BulkStatus.Text = UiText.Get("RankInitialStatus");
        UpdateBulkLayout();
    }

    private void RefreshLocalizedRankings()
    {
        if (BulkRankMetric is null) return;
        BulkRankMetric.Items.Refresh();
        foreach (var check in BulkMetricChoices.Children.OfType<CheckBox>())
        {
            if (check.Tag is RankingMetric metric) check.Content = metric.Label;
        }
        RefreshRankingCountries();
        if (rankingCaption is not null && !rankingBusy)
        {
            UpdateRankingCaption();
            RenderRankings(autoFitMap: false);
        }
        else if (bulkRankingCities.Length == 0)
        {
            BulkStatus.Text = UiText.Get("RankInitialStatus");
        }
    }

    private void RefreshRankingCountries()
    {
        if (BulkCountryFilter is null) return;
        var currentCode = (BulkCountryFilter.SelectedItem as CountryFilterOption)?.CanonicalCountry;
        var all = new CountryFilterOption(null, UiText.Get("AllCountries"));
        var countries = cachedCities
            .Where(city => !string.IsNullOrWhiteSpace(city.Country))
            .GroupBy(city => city.Country, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var first = group.First();
                return new CountryFilterOption(first.Country, CityLocalizer.LocalizeCountry(first.CountryCode, first.Country));
            })
            .OrderBy(opt => opt.Label, StringComparer.CurrentCultureIgnoreCase)
            .Prepend(all)
            .ToArray();
        BulkCountryFilter.ItemsSource = countries;
        BulkCountryFilter.SelectedItem = countries.FirstOrDefault(c => string.Equals(c.CanonicalCountry, currentCode, StringComparison.OrdinalIgnoreCase))
            ?? all;
    }

    private void RankingMonthChanged()
    {
        if (bulkRankingCities.Length == 0 || rankingBusy) return;
        rankingMonth = Math.Max(0, MonthPicker.SelectedIndex);
        rankingRows = bulkRankingCities.Select(item => RankingRow.FromBulk(item, rankingMonth)).ToArray();
        UpdateRankingCaption();
        RenderRankings(autoFitMap: false);
    }

    private void RankingParametersChanged()
    {
        rankingsViewModel.MarkStale();
        if (bulkRankingCities.Length > 0)
        {
            UpdateRankingCaption();
            BulkStatus.Text = rankingCaption;
        }
    }

    private void RefreshRankingComparisonState()
    {
        if (!ready || bulkRankingCities.Length == 0) return;
        RenderRankings(autoFitMap: false);
    }

    private async void BulkRunClicked(object sender, RoutedEventArgs e)
    {
        try { await RunRankingAsync(); }
        catch (Exception exception) { EventFailed("BulkRunClicked", exception, BulkStatus); }
    }

    private async Task RunRankingAsync()
    {
        if (rankingBusy || !TryReadWindow(out var localWindow) || !TryRequestedPeriod(out var range)) return;
        var cities = cachedCities.ToArray();
        if (cities.Length == 0)
        {
            BulkStatus.Text = "Download at least one city to rank and map it.";
            return;
        }
        var month = Math.Max(0, MonthPicker.SelectedIndex);
        try
        {
            BulkRunButton.IsEnabled = false;
            BulkCancelButton.Visibility = Visibility.Visible;
            BulkStatus.Text = $"Calculating cached metrics for {cities.Length} cities…";
            var reported = 0;
            var progress = new Progress<int>(count =>
            {
                if (!rankingsViewModel.IsBusy || rankingsViewModel.IsStale || count <= reported) return;
                reported = count;
                BulkStatus.Text = $"Calculated {count} of {cities.Length} cached cities.";
            });
            var started = Stopwatch.GetTimestamp();
            if (!await rankingsViewModel.RunAsync(cities, range, localWindow, month,
                workflows.RankAllMonthsAsync, progress))
            {
                if (!lifetime.IsCancellationRequested)
                    BulkStatus.Text = "Ranking cancelled." + (rankingCaption is null ? "" : $" Showing {rankingCaption}");
                return;
            }
            var elapsedMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            var cacheHits = bulkRankingCities.Count(item => item.FromCache);
            logger.LogInformation(
                "Ranking completed for {Range} and {CityCount} cities ({CacheHits} from analytical cache) in {ElapsedMs:0.0} ms",
                range, cities.Length, cacheHits, elapsedMs);
            rankingMonth = month;
            UpdateRankingCaption();
            RenderRankings(autoFitMap: true);
            UpdateAnalysisButtons();
        }
        catch (Exception exception)
        {
            logger.RecordFailure("Rank cached cities", exception);
            if (!lifetime.IsCancellationRequested) BulkStatus.Text = "Could not rank the cached cities. Try again.";
        }
        finally
        {
            BulkRunButton.IsEnabled = true;
            BulkCancelButton.Visibility = Visibility.Collapsed;
        }
    }

    internal RankingSnapshot? CaptureRankingSnapshot()
    {
        return bulkRankingCities.Length > 0 && renderedRanking is { } rendered
            ? rendered with
            {
                IsStale = rankingStale || rendered.ComputedUtc != rankingsViewModel.CaptureSnapshot()?.ComputedUtc
            }
            : null;
    }

    private void UpdateRankingCaption()
    {
        if (rankingRange is not { } range || rankingWindow is not { } localWindow)
        {
            rankingCaption = null;
            return;
        }
        var stalePrefix = rankingStale ? "Outdated settings — run again to refresh · " : "";
        if (latestRankingCohort is { } cohort)
        {
            var unranked = cohort.Cities.Length - cohort.CohortSize;
            var cohortDetail = cohort.CohortSize > 0 && cohort.ExpectedYears > 0
                ? $" · Cohort: {cohort.CohortSize}/{cohort.Cities.Length} comparable ({cohort.MatchedYears}/{cohort.ExpectedYears} shared years)"
                : $" · {cohort.Cities.Length} cached cities";
            var unrankedDetail = unranked > 0 ? $" · {unranked} unranked (insufficient or noncomparable coverage)" : "";
            rankingCaption = $"{stalePrefix}{MonthNames[rankingMonth]} · {range} · Temperature {localWindow}{cohortDetail}.{unrankedDetail}";
            return;
        }
        var missing = rankingRows.Count(row => !row.IsComplete);
        rankingCaption = $"{stalePrefix}{MonthNames[rankingMonth]} · {range} · Temperature {localWindow} · {rankingRows.Length} cached cities." +
            (missing > 0 ? $" {missing} with incomplete period coverage are listed without a rank." : "");
    }

    private void BulkCancelClicked(object sender, RoutedEventArgs e) => rankingsViewModel.Cancel();

    private void BulkDisplayChanged(object sender, RoutedEventArgs e)
    {
        if (ready && rankingCaption is not null && !rankingBusy) RenderRankings(autoFitMap: false);
    }

    private void BulkViewModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready) UpdateBulkLayout();
    }

    private void BulkContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ready && e.WidthChanged) UpdateBulkLayout();
    }

    private void UpdateBulkLayout()
    {
        if (BulkContentGrid is null || BulkTable is null || BulkMapPanel is null || BulkSplitter is null) return;
        var mode = BulkViewMode?.SelectedIndex ?? 0; // 0 = Split, 1 = Table, 2 = Map
        var narrow = mode == 0 && BulkContentGrid.ActualWidth > 0 && BulkContentGrid.ActualWidth < 860;

        if (mode == 1) // Table only
        {
            BulkTable.Visibility = Visibility.Visible;
            BulkSplitter.Visibility = Visibility.Collapsed;
            BulkMapPanel.Visibility = Visibility.Collapsed;
            Grid.SetRow(BulkTable, 0);
            Grid.SetColumn(BulkTable, 0);
            BulkTableColumn.Width = new GridLength(1, GridUnitType.Star);
            BulkSplitterColumn.Width = new GridLength(0);
            BulkMapColumn.Width = new GridLength(0);
            BulkTopRow.Height = new GridLength(1, GridUnitType.Star);
            BulkBottomRow.Height = new GridLength(0);
        }
        else if (mode == 2) // Map only
        {
            BulkTable.Visibility = Visibility.Collapsed;
            BulkSplitter.Visibility = Visibility.Collapsed;
            BulkMapPanel.Visibility = Visibility.Visible;
            Grid.SetRow(BulkMapPanel, 0);
            Grid.SetColumn(BulkMapPanel, 0);
            BulkTableColumn.Width = new GridLength(1, GridUnitType.Star);
            BulkSplitterColumn.Width = new GridLength(0);
            BulkMapColumn.Width = new GridLength(0);
            BulkTopRow.Height = new GridLength(1, GridUnitType.Star);
            BulkBottomRow.Height = new GridLength(0);
        }
        else if (narrow) // Stacked split for constrained width
        {
            BulkTable.Visibility = Visibility.Visible;
            BulkSplitter.Visibility = Visibility.Collapsed;
            BulkMapPanel.Visibility = Visibility.Visible;
            BulkMapPanel.Margin = new Thickness(0, 8, 0, 0);
            Grid.SetRow(BulkTable, 0);
            Grid.SetColumn(BulkTable, 0);
            Grid.SetRow(BulkMapPanel, 1);
            Grid.SetColumn(BulkMapPanel, 0);
            BulkTableColumn.Width = new GridLength(1, GridUnitType.Star);
            BulkSplitterColumn.Width = new GridLength(0);
            BulkMapColumn.Width = new GridLength(0);
            BulkTopRow.Height = new GridLength(0.85, GridUnitType.Star);
            BulkBottomRow.Height = new GridLength(1.35, GridUnitType.Star);
        }
        else // Side-by-side split
        {
            BulkTable.Visibility = Visibility.Visible;
            BulkSplitter.Visibility = Visibility.Visible;
            BulkMapPanel.Visibility = Visibility.Visible;
            BulkMapPanel.Margin = new Thickness(0);
            Grid.SetRow(BulkTable, 0);
            Grid.SetColumn(BulkTable, 0);
            Grid.SetRow(BulkMapPanel, 0);
            Grid.SetColumn(BulkMapPanel, 2);
            BulkTableColumn.Width = new GridLength(1.15, GridUnitType.Star);
            BulkSplitterColumn.Width = new GridLength(8);
            BulkMapColumn.Width = new GridLength(1, GridUnitType.Star);
            BulkTopRow.Height = new GridLength(1, GridUnitType.Star);
            BulkBottomRow.Height = new GridLength(0);
        }
    }

    private void BulkFilterChanged(object sender, TextChangedEventArgs e)
    {
        if (ready && rankingCaption is not null && !rankingBusy) RenderRankings(autoFitMap: false);
    }

    private void BulkFilterSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready && rankingCaption is not null && !rankingBusy) RenderRankings(autoFitMap: false);
    }

    private void BulkFilterCheckedChanged(object sender, RoutedEventArgs e)
    {
        if (ready && rankingCaption is not null && !rankingBusy) RenderRankings(autoFitMap: false);
    }

    private void BulkClearFiltersClicked(object sender, RoutedEventArgs e)
    {
        BulkFilterText.Text = "";
        BulkCountryFilter.SelectedIndex = 0;
        BulkCompleteOnly.IsChecked = false;
        BulkMinFilter.Text = "";
        BulkMaxFilter.Text = "";
        if (ready && rankingCaption is not null && !rankingBusy) RenderRankings(autoFitMap: false);
    }

    private bool TryReadRankingFilter(out RankingFilterSpec spec, out string? error)
    {
        error = null;
        double? minVal = null;
        double? maxVal = null;
        var minText = BulkMinFilter?.Text?.Trim();
        var maxText = BulkMaxFilter?.Text?.Trim();

        if (!string.IsNullOrEmpty(minText))
        {
            if (!double.TryParse(minText, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed) || !double.IsFinite(parsed))
            {
                error = "Minimum filter must be a valid number.";
                spec = new(null, null, false, null, null);
                return false;
            }
            minVal = parsed;
        }
        if (!string.IsNullOrEmpty(maxText))
        {
            if (!double.TryParse(maxText, NumberStyles.Float, CultureInfo.CurrentCulture, out var parsed) || !double.IsFinite(parsed))
            {
                error = "Maximum filter must be a valid number.";
                spec = new(null, null, false, null, null);
                return false;
            }
            maxVal = parsed;
        }
        if (minVal.HasValue && maxVal.HasValue && minVal.Value > maxVal.Value)
        {
            error = "Minimum filter cannot be greater than maximum filter.";
            spec = new(null, null, false, null, null);
            return false;
        }

        var country = (BulkCountryFilter?.SelectedItem as CountryFilterOption)?.CanonicalCountry;
        spec = new RankingFilterSpec(BulkFilterText?.Text, country, BulkCompleteOnly?.IsChecked == true, minVal, maxVal);
        return true;
    }

    private void RenderRankings(bool autoFitMap = false)
    {
        if (BulkRankMetric.SelectedItem is not RankingMetric sort) return;

        if (!TryReadRankingFilter(out var filter, out var filterError))
        {
            BulkFilterError.Text = filterError;
            BulkFilterError.Visibility = Visibility.Visible;
            return;
        }
        BulkFilterError.Text = "";
        BulkFilterError.Visibility = Visibility.Collapsed;

        // Compute metric-specific coverage, common cohort, and ranks in Core so table and map stay identical.
        var metricKind = ParseRankingMetricKind(sort.Field);
        rankingsViewModel.ApplyDisplay(rankingMonth, metricKind, BulkDirection.SelectedIndex == 1, filter);
        var rankedAll = rankingsViewModel.AllRows;
        rankingRows = rankedAll;
        UpdateRankingCaption();
        var filtered = rankingsViewModel.DisplayedRows;
        displayedRankingRows = filtered;

        BulkFilterCount.Text = rankingRows.Length == 0
            ? ""
            : filter.HasActiveFilter
                ? $"Showing {filtered.Length} of {rankingRows.Length} cached cities"
                : $"{rankingRows.Length} cached cities";

        var metrics = BulkMetricChoices.Children.OfType<CheckBox>().Where(check => check.IsChecked == true)
            .Select(check => (RankingMetric)check.Tag).Append(sort).Distinct();
        BulkTable.Columns.Clear();
        Configure(BulkTable, RankingTempFields, RankingBoundedFields,
            [
                (nameof(RankingRow.Rank), "Rank", .65), (nameof(RankingRow.City), "City", 2.4),
                .. metrics.Select(metric => (metric.Field, metric.Heading, 1d)),
                (nameof(RankingRow.Coverage), "Coverage", 1.2),
            ]);
        BulkTable.CanUserSortColumns = true;
        BulkTable.FrozenColumnCount = 2;
        if (BulkTable.Columns.Count >= 3)
        {
            BulkTable.Columns[0].MinWidth = 56;
            BulkTable.Columns[1].MinWidth = 148;
            BulkTable.Columns[^1].MinWidth = 88;
            for (var i = 2; i < BulkTable.Columns.Count - 1; i++)
                BulkTable.Columns[i].MinWidth = 76;
        }
        foreach (var column in BulkTable.Columns.OfType<DataGridTextColumn>().Skip(2).SkipLast(1))
            ((Binding)column.Binding).StringFormat = "0.00";

        syncingRankingSelection = true;
        try
        {
            BulkTable.ItemsSource = filtered;
            var selectedRow = selectedRankingCityId is int sid
                ? filtered.FirstOrDefault(r => r.CityId == sid)
                : null;
            BulkTable.SelectedItem = selectedRow;
            if (selectedRow is null) selectedRankingCityId = null;
        }
        finally
        {
            syncingRankingSelection = false;
        }
        renderedRanking = rankingsViewModel.CaptureSnapshot();

        // Compute scale domain for legend & map markers
        var validValues = rankedAll.Select(row => row.MetricValue(sort.Field))
            .Where(value => value.HasValue && double.IsFinite(value.Value))
            .Select(value => value!.Value)
            .ToArray();
        var scaleMin = 0d;
        var scaleMax = validValues.Length > 0 ? Math.Max(validValues.Max(), 0.1) : 1d;
        var hasMissing = filtered.Any(row => !row.IsComplete || !row.MetricValue(sort.Field).HasValue);

        UpdateBulkLegend(sort, scaleMax, hasMissing);

        var comparisonIds = selected.Select(city => city.Id).ToHashSet();
        var shortContext = rankingRange is { } rng && rankingWindow is { } win
            ? $"{MonthNames[rankingMonth]} · {rng} · {win}"
            : "";
        var datasetsByCityId = bulkRankingCities
            .Where(item => item.Dataset is not null)
            .ToDictionary(item => item.City.Id, item => item.Dataset!);
        var distinctDatasets = filtered
            .Select(row => datasetsByCityId.TryGetValue(row.CityId, out var ds) ? $"{ds.Provider} {ds.Model} ({ds.ResolutionDegrees:G}°)" : null)
            .Where(label => label is not null)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var datasetSummary = distinctDatasets.Length > 0
            ? string.Join(" + ", distinctDatasets)
            : WorldMapData.DefaultDatasetAttribution;

        var mapPoints = filtered.Select(row =>
        {
            var city = cachedCities.FirstOrDefault(c => c.Id == row.CityId);
            var dsLabel = datasetsByCityId.TryGetValue(row.CityId, out var ds)
                ? $"{ds.Model} ({ds.ResolutionDegrees:G}°)"
                : null;
            return new MapCityPoint(
                row.CityId,
                city?.LocalizedName ?? row.City.Split(',')[0],
                city?.LocalizedLocation ?? row.City,
                city?.LocalizedCountry ?? row.Country,
                row.Latitude,
                row.Longitude,
                row.MetricValue(sort.Field),
                row.Rank,
                row.IsComplete,
                comparisonIds.Contains(row.CityId),
                row.GridLatitude,
                row.GridLongitude,
                row.Elevation,
                dsLabel,
                row.CoverageDetail);
        }).ToArray();

        BulkMap.SetData(mapPoints, sort.Field, sort.Label, sort.Unit, scaleMin, scaleMax, shortContext, selectedRankingCityId, autoFitMap, datasetSummary);
        UpdateSelectedCityBar();
        BulkStatus.Text = rankingCaption;
    }

    private void UpdateBulkLegend(RankingMetric sort, double scaleMax, bool hasMissing)
    {
        BulkLegend.ShowMissing = hasMissing;
        if (RankingTempFields.Contains(sort.Field))
        {
            BulkLegend.Kind = ScaleLegendKind.Celsius;
            BulkLegend.Unit = "°C";
        }
        else if (sort.Field == nameof(RankingRow.Clear))
        {
            BulkLegend.Kind = ScaleLegendKind.Percent;
            BulkLegend.Unit = "%";
        }
        else
        {
            BulkLegend.Kind = ScaleLegendKind.NonNegative;
            BulkLegend.Magnitude = scaleMax;
            BulkLegend.Unit = sort.Unit;
        }
    }

    private void BulkTableSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingRankingSelection) return;
        selectedRankingCityId = (BulkTable.SelectedItem as RankingRow)?.CityId;
        BulkMap.SetSelectedCity(selectedRankingCityId);
        UpdateSelectedCityBar();
    }

    private void BulkMapCitySelected(int cityId)
    {
        selectedRankingCityId = cityId;
        syncingRankingSelection = true;
        try
        {
            var match = displayedRankingRows.FirstOrDefault(row => row.CityId == cityId);
            BulkTable.SelectedItem = match;
            if (match is not null) BulkTable.ScrollIntoView(match);
        }
        finally
        {
            syncingRankingSelection = false;
        }
        UpdateSelectedCityBar();
    }

    private void UpdateSelectedCityBar()
    {
        var row = selectedRankingCityId is int sid
            ? displayedRankingRows.FirstOrDefault(item => item.CityId == sid)
            : null;
        if (row is null)
        {
            BulkSelectedInfo.Text = "Select a city in the table or on the map to inspect provenance.";
            BulkCenterCityButton.IsEnabled = false;
            BulkAddCompareButton.IsEnabled = false;
            BulkAddCompareButton.Content = "Compare";
            return;
        }

        var sort = BulkRankMetric.SelectedItem as RankingMetric;
        var val = sort is not null ? row.MetricValue(sort.Field) : null;
        var metricSummary = sort is not null && row.IsComplete && val.HasValue
            ? $"{val.Value.ToString("0.00", CultureInfo.CurrentCulture)} {sort.Unit}" + (row.Rank.HasValue ? $" (#{row.Rank.Value})" : "")
            : (!string.IsNullOrWhiteSpace(row.CoverageDetail) ? row.CoverageDetail : row.Coverage);
        var elevText = row.Elevation.HasValue
            ? string.Create(CultureInfo.CurrentCulture, $", {row.Elevation.Value:0} m")
            : "";
        var gridInfo = row.GridLatitude.HasValue && row.GridLongitude.HasValue
            ? string.Create(CultureInfo.CurrentCulture,
                $" · ERA5 grid {row.GridLatitude.Value:0.00}°, {row.GridLongitude.Value:0.00}°{elevText}")
            : "";
        BulkSelectedInfo.Text = $"{row.City} · {metricSummary}{gridInfo}";
        BulkCenterCityButton.IsEnabled = true;

        var inComparison = selected.Any(city => city.Id == row.CityId);
        if (inComparison)
        {
            BulkAddCompareButton.Content = "In comparison";
            BulkAddCompareButton.IsEnabled = false;
        }
        else if (selected.Count >= 4)
        {
            BulkAddCompareButton.Content = "Full (4/4)";
            BulkAddCompareButton.IsEnabled = false;
        }
        else
        {
            BulkAddCompareButton.Content = "Compare";
            BulkAddCompareButton.IsEnabled = cachedCities.Any(city => city.Id == row.CityId);
        }
    }

    private void BulkMapZoomInClicked(object sender, RoutedEventArgs e) => BulkMap.ZoomIn();
    private void BulkMapZoomOutClicked(object sender, RoutedEventArgs e) => BulkMap.ZoomOut();
    private void BulkMapFitClicked(object sender, RoutedEventArgs e) => BulkMap.FitToCities();
    private void BulkMapResetClicked(object sender, RoutedEventArgs e) => BulkMap.ResetView();

    private void BulkMapCenterSelectedClicked(object sender, RoutedEventArgs e)
    {
        if (selectedRankingCityId is int sid) BulkMap.CenterOnCity(sid);
    }

    private async void BulkAddCompareClicked(object sender, RoutedEventArgs e)
    {
        if (selectedRankingCityId is not int sid) return;
        var city = cachedCities.FirstOrDefault(item => item.Id == sid);
        if (city is null) return;
        try { await AddCityAsync(city); }
        catch (Exception exception) { EventFailed("BulkAddCompareClicked", exception, BulkStatus); }
    }

    private static RankingMetricKind ParseRankingMetricKind(string field) => field switch
    {
        nameof(RankingRow.MinTemp) => RankingMetricKind.MinTemp,
        nameof(RankingRow.MaxTemp) => RankingMetricKind.MaxTemp,
        nameof(RankingRow.TempSpread) => RankingMetricKind.TempSpread,
        nameof(RankingRow.Rain) => RankingMetricKind.Rain,
        nameof(RankingRow.Snow) => RankingMetricKind.Snow,
        nameof(RankingRow.Clear) => RankingMetricKind.Clear,
        _ => RankingMetricKind.MeanTemp
    };

    private sealed record RankingMetric(string Field, string LabelKey, string HeadingKey, string Unit)
    {
        public string Label => UiText.Get(LabelKey);
        public string Heading => UiText.Get(HeadingKey);
    }
}

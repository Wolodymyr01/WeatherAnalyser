using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private City[] cachedCities = [];
    private City[] onlineCities = [];
    private ComparisonPlan? preparedPlan;
    private readonly LatestRequest checkingPlan = new();

    private void ThemeClicked(object sender, RoutedEventArgs e)
    {
        preferences = preferences with { Dark = !preferences.Dark };
        ApplyAppearance();
        SavePreferences();
        RefreshDashboard();
        ScrollToSelectedTab();
    }

    private void ApplyAppearance()
    {
        ((App)Application.Current).ApplyAppearance(preferences.Dark);
        ThemeButton.Content = UiText.Get(preferences.Dark ? "SwitchToLight" : "SwitchToDark");
    }

    private void SavePreferences()
    {
        try { preferencesStore.Save(preferences); }
        catch (Exception exception) when (IsCacheError(exception))
        {
            Status.Text = UiText.Format("PreferencesSaveFailed", exception.Message);
        }
    }

    private async void SearchClicked(object sender, RoutedEventArgs e)
    {
        try { await SearchAsync(); }
        catch (Exception exception) { EventFailed("SearchClicked", exception, SearchStatus); }
    }

    private async void SearchKeyDown(object sender, KeyEventArgs e)
    {
        try { await SearchFromKeyboardAsync(e); }
        catch (Exception exception) { EventFailed("SearchKeyDown", exception, SearchStatus); }
    }

    private Task SearchFromKeyboardAsync(KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return Task.CompletedTask;
        e.Handled = true;
        return SearchAsync();
    }

    private void CityFilterChanged(object sender, TextChangedEventArgs e)
    {
        if (!ready) return;
        onlineCities = [];
        ShowCityResults();
    }

    private (string Term, string Country) SearchInput() => (CityQuery.Text.Trim(), CountryQuery.Text.Trim().ToUpperInvariant());

    private void ShowCityResults(string? status = null)
    {
        var (term, country) = SearchInput();
        var parts = term.Split(',', 2, StringSplitOptions.TrimEntries);
        var secondPart = parts.Length >= 2 ? parts[1] : null;

        bool Matches(City city) => CityLocalizer.MatchesQuery(city, parts[0], secondPart, country);

        var cachedIds = cachedCities.Select(city => city.Id).ToHashSet();
        var previousId = (SearchResults.SelectedItem as CityResult)?.City.Id;
        var cachedOnly = CachedOnlyFilter?.IsChecked == true;
        var local = (cachedOnly ? cachedCities : preferences.RecentCities.Concat(cachedCities)).Where(Matches);
        var hasOnline = onlineCities.Length > 0 && !cachedOnly;
        var combined = hasOnline
            ? onlineCities.Concat(local).DistinctBy(city => city.Id)
            : local.DistinctBy(city => city.Id);
        var mapped = combined.Select(city => new CityResult(city, cachedIds.Contains(city.Id) ? UiText.Get("SourceCached") :
            preferences.RecentCities.Any(item => item.Id == city.Id) ? UiText.Get("SourceRecent") : UiText.Get("SourceOnline")));
        var rows = hasOnline
            ? mapped.ToArray()
            : mapped.OrderBy(row => row.Country.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(row => row.City.LocalizedName, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var view = new ListCollectionView(rows);
        if (!hasOnline) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CityResult.Country)));
        SearchResults.ItemsSource = view;
        var visible = !hasOnline && string.IsNullOrEmpty(term) && string.IsNullOrEmpty(country)
            ? rows.Where(row => !(preferences.CollapsedCountries ?? []).Contains(row.Country.Code))
            : rows.AsEnumerable();
        SearchResults.SelectedItem = hasOnline
            ? rows.FirstOrDefault()
            : visible.FirstOrDefault(row => row.City.Id == previousId) ?? visible.FirstOrDefault();
        SearchStatus.Text = status ?? (rows.Length > 0 ? UiText.Get("SearchOfflineHint") : UiText.Get("SearchEmptyHint"));
        UpdateSidebarSummary();
    }

    private void SidebarModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || SidebarCitiesPanel is null || SidebarSettingsPanel is null) return;
        var showCities = SidebarCitiesMode.IsChecked == true;
        SidebarCitiesPanel.Visibility = showCities ? Visibility.Visible : Visibility.Collapsed;
        SidebarSettingsPanel.Visibility = showCities ? Visibility.Collapsed : Visibility.Visible;
    }

    private void CachedOnlyFilterChanged(object sender, RoutedEventArgs e)
    {
        if (ready) ShowCityResults();
    }

    private void ToggleAllCountriesClicked(object sender, RoutedEventArgs e)
    {
        var allCodes = preferences.RecentCities.Concat(cachedCities).Select(c => c.CountryCode).Distinct(StringComparer.Ordinal).ToArray();
        var collapsed = (preferences.CollapsedCountries ?? []).ToHashSet(StringComparer.Ordinal);
        var anyCollapsed = allCodes.Any(code => collapsed.Contains(code));
        preferences = preferences with { CollapsedCountries = anyCollapsed ? [] : allCodes.Order(StringComparer.Ordinal).ToArray() };
        SavePreferences();
        ShowCityResults();
    }

    private void UpdateSidebarSummary()
    {
        if (SidebarCitiesMode is not null)
            SidebarCitiesMode.Content = cachedCities.Length > 0
                ? UiText.Format("SidebarCitiesCount", cachedCities.Length)
                : UiText.Get("Cities");
        if (SidebarActiveSummary is not null)
        {
            var periodText = TryRequestedPeriod(out var range) ? $"{range.First}–{range.Last}" : "";
            var winText = FormatWindow(window);
            SidebarActiveSummary.Text = string.IsNullOrEmpty(periodText) ? winText : $"{periodText} · {winText}";
        }
    }

    private async Task SearchAsync()
    {
        if (!SearchButton.IsEnabled || lifetime.IsCancellationRequested) return;
        var input = SearchInput();
        if (input.Term.Length < 2)
        {
            SearchStatus.Text = UiText.Get("SearchEnterTwoChars");
            return;
        }
        if (input.Country.Length != 0 && (input.Country.Length != 2 || input.Country.Any(character => character is < 'A' or > 'Z')))
        {
            SearchStatus.Text = UiText.Get("SearchInvalidCountryCode");
            return;
        }
        SearchButton.IsEnabled = false;
        SearchStatus.Text = UiText.Get("SearchSearching");
        try
        {
            var (resolvedQuery, resolvedCountry) = CityLocalizer.ResolveSearchQuery(input.Term, string.IsNullOrEmpty(input.Country) ? null : input.Country);
            var matches = await client.SearchAsync(resolvedQuery, resolvedCountry ?? input.Country, lifetime.Token);
            if (matches.Length == 0 && !resolvedQuery.Equals(input.Term, StringComparison.OrdinalIgnoreCase))
                matches = await client.SearchAsync(input.Term, input.Country, lifetime.Token);
            if (input != SearchInput()) return;
            onlineCities = matches;
            ShowCityResults(matches.Length > 0 ? UiText.Get("SearchSelectCity") : UiText.Get("SearchNoNewCities"));
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException or
            KeyNotFoundException or OperationCanceledException or IOException)
        {
            logger.RecordFailure("City search", exception);
            if (input == SearchInput() && !lifetime.IsCancellationRequested)
                ShowCityResults(UiText.Get("SearchUnavailable"));
        }
        finally
        {
            SearchButton.IsEnabled = true;
        }
    }

    private async void AddClicked(object sender, RoutedEventArgs e)
    {
        try { await AddSearchResultAsync(); }
        catch (Exception exception) { EventFailed("AddClicked", exception, SearchStatus); }
    }

    private async void SearchResultDoubleClicked(object sender, MouseButtonEventArgs e)
    {
        try { await AddDoubleClickedResultAsync(e); }
        catch (Exception exception) { EventFailed("SearchResultDoubleClicked", exception, SearchStatus); }
    }

    private Task AddDoubleClickedResultAsync(MouseButtonEventArgs e) =>
        e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(SearchResults, source) is ListBoxItem
            ? AddSearchResultAsync() : Task.CompletedTask;

    private async void SearchResultKeyDown(object sender, KeyEventArgs e)
    {
        try { await AddSearchResultFromKeyboardAsync(e); }
        catch (Exception exception) { EventFailed("SearchResultKeyDown", exception, SearchStatus); }
    }

    private Task AddSearchResultFromKeyboardAsync(KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return Task.CompletedTask;
        e.Handled = true;
        return AddSearchResultAsync();
    }

    private Task AddSearchResultAsync() => AddCityAsync((SearchResults.SelectedItem as CityResult)?.City);

    private void CountryGroupLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander { DataContext: CollectionViewGroup { Name: CountryGroup country } } group) return;
        group.Tag = null;
        group.IsExpanded = !string.IsNullOrEmpty(SearchInput().Term) || !string.IsNullOrEmpty(SearchInput().Country) ||
            !(preferences.CollapsedCountries ?? []).Contains(country.Code);
        group.Tag = country.Code;
    }

    private void CountryGroupToggled(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander { Tag: string code } group || !ReferenceEquals(e.Source, group)) return;
        var collapsed = (preferences.CollapsedCountries ?? []).ToHashSet(StringComparer.Ordinal);
        if (!group.IsExpanded && SearchResults.SelectedItem is CityResult selectedRow && selectedRow.Country.Code == code)
            SearchResults.SelectedItem = null;
        if (group.IsExpanded ? collapsed.Remove(code) : collapsed.Add(code))
        {
            preferences = preferences with { CollapsedCountries = collapsed.Order(StringComparer.Ordinal).ToArray() };
            SavePreferences();
        }
    }

    private void RefreshQuotaNote()
    {
        var caps = UiText.Format("QuotaLimitsLine", OpenMeteoClient.FreeCallsPerMinute, OpenMeteoClient.FreeCallsPerHour,
            OpenMeteoClient.FreeCallsPerDay, OpenMeteoClient.FreeCallsPerMonth);
        var now = DateTimeOffset.UtcNow;
        var observed = client.LastArchiveQuota;
        QuotaNote.Text = observed is not null && observed.ResetsUtc > now
            ? UiText.Format("QuotaObservedLine", caps, observed.Remaining, observed.Limit,
                observed.Window.TotalSeconds, Math.Ceiling((observed.ResetsUtc - now).TotalSeconds))
            : UiText.Format("QuotaNoReading", caps);
    }

    private async Task RefreshPlanAsync()
    {
        if (lifetime.IsCancellationRequested) return;
        InvalidatePlan();
        if (!TryRequestedPeriod(out var range)) return;
        if (selected.Count == 0)
        {
            ArchiveEstimate.Text = UiText.Get("ArchivePickCities");
            BannerEstimateText.Text = "";
            DownloadEstimateBanner.Visibility = Visibility.Collapsed;
            UpdateActionBanner();
            return;
        }

        using var operation = checkingPlan.Start(lifetime.Token);
        var cities = selected.ToArray();
        var recentSession = session;
        var groups = SelectedOptionalGroups();
        var optionalSession = downloadedOptional;
        ArchiveEstimate.Text = UiText.Format("ArchiveChecking", FormatYearRange(range));
        try
        {
            var plan = await workflows.PrepareComparisonAsync(cities, range, recentSession, groups, optionalSession, operation.Token);
            if (!checkingPlan.CanPublish(operation)) return;
            preparedPlan = plan;
            var quotaShare = plan.EstimatedCalls / OpenMeteoClient.FreeCallsPerDay;
            var rangeLabel = FormatYearRange(range);
            ArchiveEstimate.Text = plan.HttpRequests == 0
                ? UiText.Format(plan.Base.CachedRange is null ? "ArchiveEstimateEmpty" : "ArchiveEstimateReady", rangeLabel)
                : UiText.Format("ArchiveEstimateDownload", rangeLabel, plan.HttpRequests, plan.Optional.Requests.Count,
                    plan.EstimatedCalls, quotaShare);
            UpdateAvailability();
            UpdateActionBanner();
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.RecordFailure("Prepare archive request", exception);
            if (checkingPlan.CanPublish(operation))
                ArchiveEstimate.Text = UiText.Get("ArchiveEstimateError");
        }
        finally
        {
            checkingPlan.Finish(operation);
        }
    }

    private WeatherGroup[] SelectedOptionalGroups()
    {
        var groups = new List<WeatherGroup>(2);
        if (HumidityAndWindOption.IsChecked == true) groups.Add(WeatherGroup.HumidityAndWind);
        if (SolarAndCloudOption.IsChecked == true) groups.Add(WeatherGroup.SolarAndCloud);
        return groups.ToArray();
    }

    private async void OptionalGroupChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        try { await RefreshPlanAsync(); }
        catch (Exception exception) { EventFailed("OptionalGroupChanged", exception, ArchiveEstimate); }
    }

    internal sealed record CityResult(City City, string Source)
    {
        public string AccessibleName => $"{City.LocalizedLocation}, {Source}";
        public CountryGroup Country => new(City.CountryCode, City.LocalizedCountry);
    }

    internal sealed record CountryGroup(string Code, string Name);
}

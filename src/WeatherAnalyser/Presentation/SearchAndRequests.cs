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
        ThemeButton.Content = preferences.Dark ? "Switch to light" : "Switch to dark";
    }

    private void SavePreferences()
    {
        try { preferencesStore.Save(preferences); }
        catch (Exception exception) when (IsCacheError(exception))
        {
            Status.Text = $"Preferences could not be saved. {exception.Message}";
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
        var comparer = CultureInfo.InvariantCulture.CompareInfo;
        const CompareOptions options = CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace;

        bool Matches(City city) =>
            city.CountryCode.StartsWith(country, StringComparison.OrdinalIgnoreCase) &&
            (parts[0].Length == 0 || comparer.IsPrefix(city.Name, parts[0], options)) &&
            (parts.Length < 2 || parts[1].Length == 0 || comparer.IsPrefix(city.Country, parts[1], options) ||
                comparer.IsPrefix(city.CountryCode, parts[1], options) || comparer.IsPrefix(city.Region ?? "", parts[1], options));

        var cachedIds = cachedCities.Select(city => city.Id).ToHashSet();
        var previousId = (SearchResults.SelectedItem as CityResult)?.City.Id;
        var rows = preferences.RecentCities.Concat(cachedCities).Where(Matches)
            .Concat(onlineCities).DistinctBy(city => city.Id)
            .Select(city => new CityResult(city, cachedIds.Contains(city.Id) ? "Cached" :
                preferences.RecentCities.Any(item => item.Id == city.Id) ? "Recent" : "Online"))
            .OrderBy(row => row.Country.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var view = new ListCollectionView(rows);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(CityResult.Country)));
        SearchResults.ItemsSource = view;
        var visible = string.IsNullOrEmpty(term) && string.IsNullOrEmpty(country)
            ? rows.Where(row => !(preferences.CollapsedCountries ?? []).Contains(row.Country.Code))
            : rows.AsEnumerable();
        SearchResults.SelectedItem = visible.FirstOrDefault(row => row.City.Id == previousId) ?? visible.FirstOrDefault();
        SearchStatus.Text = status ?? (rows.Length > 0 ? "Recent and cached cities are selectable offline."
            : "Search for a new city, or filter by name to find a saved one.");
    }

    private async Task SearchAsync()
    {
        if (!SearchButton.IsEnabled || lifetime.IsCancellationRequested) return;
        var input = SearchInput();
        if (input.Term.Length < 2)
        {
            SearchStatus.Text = "Enter at least two characters to search online.";
            return;
        }
        if (input.Country.Length != 0 && (input.Country.Length != 2 || input.Country.Any(character => character is < 'A' or > 'Z')))
        {
            SearchStatus.Text = "Enter a two-letter country code, such as PL.";
            return;
        }
        SearchButton.IsEnabled = false;
        SearchStatus.Text = "Searching Open-Meteo…";
        try
        {
            var matches = await client.SearchAsync(input.Term, input.Country, lifetime.Token);
            if (input != SearchInput()) return;
            onlineCities = matches;
            ShowCityResults(matches.Length > 0 ? "Select a city to add." : "No new cities found. Saved matches remain available.");
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException or
            KeyNotFoundException or OperationCanceledException or IOException)
        {
            logger.RecordFailure("City search", exception);
            if (input == SearchInput() && !lifetime.IsCancellationRequested)
                ShowCityResults("Online search unavailable. Try again.");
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
        var caps = $"Published free limits · {OpenMeteoClient.FreeCallsPerMinute:N0}/min · {OpenMeteoClient.FreeCallsPerHour:N0}/hour · " +
            $"{OpenMeteoClient.FreeCallsPerDay:N0}/day · {OpenMeteoClient.FreeCallsPerMonth:N0}/month";
        var now = DateTimeOffset.UtcNow;
        var observed = client.LastArchiveQuota;
        QuotaNote.Text = observed is not null && observed.ResetsUtc > now
            ? $"{caps}\nLast reported by the archive · {observed.Remaining:#,0.#}/{observed.Limit:#,0.#} calls left " +
                $"in its {observed.Window.TotalSeconds:0}s window · resets in {Math.Ceiling((observed.ResetsUtc - now).TotalSeconds):0}s"
            : $"{caps} · no current usage reading";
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
        ArchiveEstimate.Text = UiText.Format("ArchiveChecking", range);
        try
        {
            var plan = await workflows.PrepareComparisonAsync(cities, range, recentSession, groups, optionalSession, operation.Token);
            if (!checkingPlan.CanPublish(operation)) return;
            preparedPlan = plan;
            var quotaShare = plan.EstimatedCalls / OpenMeteoClient.FreeCallsPerDay;
            ArchiveEstimate.Text = plan.HttpRequests == 0
                ? UiText.Format(plan.Base.CachedRange is null ? "ArchiveEstimateEmpty" : "ArchiveEstimateReady", range)
                : UiText.Format("ArchiveEstimateDownload", range, plan.HttpRequests, plan.Optional.Requests.Count,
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
        public string AccessibleName => $"{City.Location}, {Source}";
        public CountryGroup Country => new(City.CountryCode, City.Country);
    }

    internal sealed record CountryGroup(string Code, string Name);
}

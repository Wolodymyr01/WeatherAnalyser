using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Navigation;
using System.Windows.Threading;
using WeatherAnalyser.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace WeatherAnalyser;

public partial class MainWindow : Window
{
    private static readonly DateTimeFormatInfo EnglishDates = CultureInfo.GetCultureInfo("en-GB").DateTimeFormat;
    private static readonly string[] MonthNames = EnglishDates.MonthNames.Take(12).ToArray();
    private static readonly string[] ShortMonths = EnglishDates.AbbreviatedMonthNames.Take(12).ToArray();
    private static readonly string[] TemperatureLabels = ["Daily minimum", "Daily mean", "Daily maximum"];
    private static readonly string[] PrecipitationLabels = ["Rain", "Snowfall", "Total precipitation"];
    private static readonly string[] PrecipitationUnits = ["mm", "cm", "mm water eq."];
    private static readonly string[] WeatherLabels =
        ["Clear", "Partly cloudy", "Overcast", "Fog", "Rain", "Freezing precipitation", "Snow", "Thunderstorm", "Other"];
    private static readonly System.Windows.Media.Brush[] LightCityColors =
        new[] { "#006DAB", "#A74C16", "#08775E", "#804C9E" }.Select(ChartView.FrozenBrush).ToArray();
    private static readonly System.Windows.Media.Brush[] DarkCityColors =
        new[] { "#6BBEFF", "#FFB477", "#65D9B2", "#DBA8FF" }.Select(ChartView.FrozenBrush).ToArray();
    private static readonly System.Windows.Media.Brush[] WeatherColors =
        new[] { "#E1AD35", "#76BDD0", "#647C98", "#ABBAC4", "#1C6CB1", "#74439E", "#B0DAEE", "#333653", "#9E7964" }
            .Select(ChartView.FrozenBrush).ToArray();

    private readonly ObservableCollection<City> selected = [];
    private readonly HttpClient http = new() { Timeout = TimeSpan.FromSeconds(40) };
    private readonly OpenMeteoClient client;
    private readonly WeatherCache cache;
    private readonly WeatherWorkflows workflows;
    private readonly ILogger<MainWindow> logger;
    private readonly PreferencesStore preferencesStore;
    private readonly DispatcherTimer quotaTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private UserPreferences preferences;
    private CancellationTokenSource? loading;
    private readonly LatestRequest calculating = new();
    private readonly CancellationTokenSource lifetime = new();
    private IReadOnlyList<CityHistory> session = [];
    private ClimateCity[] climate = [];
    private HistoryResult? history;
    private bool historyCustomPeriod;
    private LocalWindow window = new(new TimeOnly(17, 0), new TimeOnly(19, 0));
    private int limit = 100;
    private bool ready;
    private bool cacheLimitBusy;
    private System.Windows.Media.Brush[] CityColors => preferences.Dark ? DarkCityColors : LightCityColors;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WeatherAnalyser")) { }

    internal MainWindow(string cacheDirectory, IWeatherArchive? archive = null, ILogger<MainWindow>? diagnostics = null)
    {
        logger = diagnostics ?? (Application.Current as App)?.Logger<MainWindow>() ?? NullLogger<MainWindow>.Instance;
        InitializeComponent();
        SetCustomYears(HistoryLoader.RequestedRange(30, DateTimeOffset.UtcNow));
        SourceInitialized += (_, _) => FitStartupWindow();
        lastAnalysisPath = Path.Combine(cacheDirectory, "last-analysis.weatheranalysis");
        cache = new WeatherCache(cacheDirectory, (cityId, year, exception) =>
            logger.RecordFailure("Cache chunk validation", exception, LogLevel.Warning, year, cityId));
        preferencesStore = new PreferencesStore(cacheDirectory);
        try { preferences = preferencesStore.Read(); }
        catch (Exception exception) when (IsCacheError(exception)) { preferences = new(false, []); }
        ApplyAppearance();
        client = new OpenMeteoClient(http);
        workflows = new WeatherWorkflows(new HistoryLoader(archive ?? client, cache,
            (year, exception) => logger.RecordFailure("Archive download or cache write", exception, year: year)));
        SelectedCities.ItemsSource = selected;
        MonthPicker.ItemsSource = MonthNames;
        MonthPicker.SelectedIndex = DateTime.Today.Month - 1;
        DistributionMeasure.ItemsSource = TemperatureLabels;
        DistributionMeasure.SelectedIndex = (int)TemperatureMeasure.Mean;
        ThresholdMeasure.ItemsSource = TemperatureLabels;
        ThresholdMeasure.SelectedIndex = (int)TemperatureMeasure.Mean;
        TemperatureTableMeasure.ItemsSource = TemperatureLabels;
        TemperatureTableMeasure.SelectedIndex = (int)TemperatureMeasure.Mean;
        InitializeRankings();
        InitializeProbability();
        InitializeStatistics();
        InitializeTrends();
        InitializeAdvancedProbability();
        foreach (var chart in new[] { MinChart, MeanChart, MaxChart, RainChart, SnowChart, TotalChart, MonthlyThresholdChart })
        {
            chart.MonthSelected += month => MonthPicker.SelectedIndex = month - 1;
        }
        foreach (var chart in new[] { MinChart, MeanChart, MaxChart }) chart.RangeSelected += SelectTemperatureRange;
        LinkHoverGroup(MinChart, MeanChart, MaxChart);
        LinkHoverGroup(ProbabilityDayChart, ProbabilityAnyChart, ProbabilityAllChart);
        LinkHoverGroup(RainChart, SnowChart, TotalChart);
        ConfigureTables();
        quotaTimer.Tick += (_, _) => RefreshQuotaNote();
        RefreshQuotaNote();
        ready = true;
        UpdateContextBar();
        UpdateActionBanner();
        ShowCityResults();
        UpdateSelection();
        Loaded += WindowLoaded;
        Closing += (_, _) => PersistLastAnalysis();
        Closed += (_, _) =>
        {
            quotaTimer.Stop();
            lifetime.Cancel();
            calculating.Cancel();
            checkingPlan.Cancel();
            http.Dispose();
        };
    }

    private async void WindowLoaded(object sender, RoutedEventArgs e)
    {
        try { await InitializeWindowAsync(); }
        catch (Exception exception) { EventFailed("WindowLoaded", exception, Status); }
    }

    private async Task InitializeWindowAsync()
    {
        quotaTimer.Start();
        try { limit = await Task.Run(cache.ReadLimit, lifetime.Token); }
        catch (Exception exception) when (IsCacheError(exception))
        {
            logger.RecordFailure("Read cache limit", exception);
            CacheStatus.Text = "Could not read the cache limit.";
        }
        LimitText.Text = limit.ToString(CultureInfo.InvariantCulture);
        await RefreshCacheAsync();
        if (selected.Count == 0 && !analysisFileBusy) await RestoreLastAnalysisAsync();
    }

    private async void CachedAddClicked(object sender, RoutedEventArgs e)
    {
        try { await AddCityAsync((CacheTable.SelectedItem as CacheRow)?.City); }
        catch (Exception exception) { EventFailed("CachedAddClicked", exception, CacheStatus); }
    }

    private async Task AddCityAsync(City? city)
    {
        if (loading is not null) return;
        if (city is null) { Status.Text = "Select a city first."; return; }
        if (selected.Any(item => item.Id == city.Id)) { Status.Text = $"{city.Name} is already selected."; return; }
        if (selected.Count >= 4) { Status.Text = "Remove a city before adding another. The comparison limit is four."; return; }
        try { using var clock = new CityClock(city.TimeZone); }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidOperationException or DllNotFoundException)
        {
            Status.Text = exception.Message;
            return;
        }
        selected.Add(city);
        SelectedCities.SelectedItem = city;
        UpdateSelection();
        preferences = preferences with { RecentCities = new[] { city }.Concat(preferences.RecentCities)
            .DistinctBy(item => item.Id).Take(30).ToArray() };
        SavePreferences();
        ShowCityResults();
        await RefreshPlanAsync();
    }

    private async void RemoveClicked(object sender, RoutedEventArgs e)
    {
        try { await RemoveCityAsync(); }
        catch (Exception exception) { EventFailed("RemoveClicked", exception, Status); }
    }

    private async Task RemoveCityAsync()
    {
        if (loading is not null || SelectedCities.SelectedItem is not City city) return;
        selected.Remove(city);
        session = session.Where(item => item.City.Id != city.Id).ToArray();
        UpdateSelection();
        await RefreshPlanAsync();
    }

    private void UpdateSelection()
    {
        RememberAnalysis();
        calculating.Cancel();
        history = null;
        climate = [];
        displayedRange = null;
        if (restoringAnalysis) return;
        var baselineId = (Baseline.SelectedItem as City)?.Id;
        SelectedLabel.Text = $"Selected cities · {selected.Count} of 4";
        Baseline.ItemsSource = selected.ToArray();
        Baseline.SelectedItem = selected.FirstOrDefault(city => city.Id == baselineId) ?? selected.FirstOrDefault();
        RemoveButton.IsEnabled = selected.Count > 0;
        CoverageStatus.Text = selected.Count > 0 ? "Select Analyse cities to load this comparison."
            : "Add a city to analyse its historical weather.";
        Status.Text = "";
        RefreshDashboard();
    }

    private void AllDayChanged(object sender, RoutedEventArgs e)
    {
        if (StartTime is null || EndTime is null) return;
        StartTime.IsEnabled = EndTime.IsEnabled = AllDay.IsChecked != true;
    }

    private bool TryReadWindow(out LocalWindow value)
    {
        value = default;
        if (AllDay.IsChecked == true)
        {
            value = new(default, default, AllDay: true);
            return true;
        }
        if (!TimeOnly.TryParseExact(StartTime.Text.Trim(), "HH':'mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !TimeOnly.TryParseExact(EndTime.Text.Trim(), "HH':'mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
        {
            Status.Text = "Enter both times in 24-hour HH:mm format, for example 17:00.";
            return false;
        }
        if (start == end)
        {
            Status.Text = "Choose different start and end times, or select All local hours.";
            return false;
        }
        value = new(start, end);
        return true;
    }

    private async void WindowClicked(object sender, RoutedEventArgs e)
    {
        try { await ApplyWindowAsync(); }
        catch (Exception exception) { EventFailed("WindowClicked", exception, Status); }
    }

    private async void WindowKeyDown(object sender, KeyEventArgs e)
    {
        try { await ApplyWindowFromKeyboardAsync(e); }
        catch (Exception exception) { EventFailed("WindowKeyDown", exception, Status); }
    }

    private Task ApplyWindowFromKeyboardAsync(KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return Task.CompletedTask;
        e.Handled = true;
        return ApplyWindowAsync();
    }

    private async Task ApplyWindowAsync()
    {
        if (!TryReadWindow(out var requestedWindow) || loading is not null) return;
        ranking?.Cancel();
        if (history is null && displayedRange is { } savedRange && requestedWindow != displayedWindow)
        {
            await RecalculateSavedWindowAsync(savedRange, requestedWindow);
            return;
        }
        window = requestedWindow;
        if (history is not null && loading is null) await CalculateAsync();
        else if (loading is null) Status.Text = $"Temperature window set to {window}.";
    }

    private async void AnalyseClicked(object sender, RoutedEventArgs e)
    {
        try { await AnalyseAsync(allowDownload: true); }
        catch (Exception exception) { EventFailed("AnalyseClicked", exception, Status); }
    }
    private async void AnalyseCachedClicked(object sender, RoutedEventArgs e)
    {
        try { await AnalyseAsync(allowDownload: false); }
        catch (Exception exception) { EventFailed("AnalyseCachedClicked", exception, Status); }
    }

    private async Task AnalyseAsync(bool allowDownload)
    {
        if (loading is not null || cacheLimitBusy || analysisFileBusy || preparedPlan is not { } plan ||
            !TryReadWindow(out var requestedWindow)) return;
        if (!TryRequestedPeriod(out var period) || plan.Requested != period)
        {
            await RefreshPlanAsync();
            return;
        }
        RememberAnalysis();
        window = requestedWindow;
        calculating.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        loading = request;
        try
        {
            SetLoading(true);
            Status.Text = $"Loading stored hourly data for {plan.Requested}…";
            if (allowDownload && plan.HttpRequests > 0)
            {
                DownloadProgressBar.Maximum = plan.HttpRequests;
                DownloadProgressBar.Value = 0;
                DownloadProgressLabel.Text = $"0 of {plan.HttpRequests:N0} requests complete";
                DownloadProgressPanel.Visibility = Visibility.Visible;
            }
            UpdateActionBanner();
            var progress = new Progress<DownloadProgress>(update =>
            {
                if (ReferenceEquals(loading, request))
                {
                    Status.Text = $"Downloading {update.CityName} · ERA5 · {update.Year}";
                    DownloadProgressBar.Value = update.CompletedRequests;
                    DownloadProgressLabel.Text = $"{update.CompletedRequests:N0} of {update.PlannedRequests:N0} requests complete";
                    RefreshQuotaNote();
                }
            });

            var started = Stopwatch.GetTimestamp();
            var loaded = await workflows.LoadAsync(plan, limit, progress, request.Token, allowDownload);
            if (lifetime.IsCancellationRequested || !ReferenceEquals(loading, request)) return;
            history = loaded;
            historyCustomPeriod = Period.SelectedIndex == 2;
            session = loaded.Histories;
            logger.LogInformation("History load for {Requested} finished with coverage {Available}, {ErrorCount} errors and cancellation {Cancelled} in {ElapsedMs} ms",
                plan.Requested, loaded.Available, loaded.Errors.Count, loaded.Cancelled, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            logger.RecordFailure("Load weather history", exception);
            Status.Text = "Could not read the city cache. Try again.";
            return;
        }
        finally
        {
            loading = null;
            DownloadProgressPanel.Visibility = Visibility.Collapsed;
            SetLoading(false);
            UpdateActionBanner();
        }

        if (lifetime.IsCancellationRequested) return;
        RefreshQuotaNote();
        if (history is not null) await CalculateAsync();
        await RefreshCacheAsync();
        await RefreshPlanAsync();
    }

    private void CancelClicked(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        loading?.Cancel();
    }

    private void SetLoading(bool value)
    {
        AddButton.IsEnabled = CachedAddButton.IsEnabled = Period.IsEnabled = CustomPeriodPanel.IsEnabled = !value;
        LimitButton.IsEnabled = !value && !cacheLimitBusy;
        UpdateAvailability();
        RemoveButton.IsEnabled = !value && selected.Count > 0;
        CancelButton.IsEnabled = value;
        CancelButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        UpdateAnalysisButtons();
    }

    private void UpdateAvailability()
    {
        var available = loading is null && !cacheLimitBusy && preparedPlan is not null;
        AnalyseButton.IsEnabled = available;
        AnalyseCachedButton.IsEnabled = available && preparedPlan?.CachedRange is not null;
    }

    private async Task CalculateAsync()
    {
        if (history is not { } current) return;
        using var operation = calculating.Start(lifetime.Token);
        var token = operation.Token;
        var localWindow = window;
        var notices = new List<string>();
        if (current.Cancelled) notices.Add("Download stopped. Completed chunks are available.");
        notices.AddRange(current.Errors);
        try
        {
            if (current.Available is not { } range)
            {
                var unavailable = $"No complete common calendar years available for {current.Requested}.";
                if (displayedRange is null) CoverageStatus.Text = unavailable;
                else notices.Insert(0, $"{unavailable} Showing the previous analysis.");
                Status.Text = notices.Count == 0 ? "Download history for every selected city to compare them." : string.Join("  ", notices);
                return;
            }

            if (range != current.Requested)
                notices.Insert(0, $"Requested {current.Requested}. Showing the available common baseline.");
            Status.Text = "Calculating city-local statistics…";
            var started = Stopwatch.GetTimestamp();
            var calculated = await workflows.AnalyseAsync(current, range, localWindow, token);
            if (!calculating.CanPublish(operation)) return;
            logger.LogInformation("Analysis completed for {Range} and {CityCount} cities in {ElapsedMs} ms",
                range, calculated.Length, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            climate = calculated;
            displayedRange = range;
            displayedRequested = current.Requested;
            displayedCustomPeriod = historyCustomPeriod;
            displayedWindow = localWindow;
            CoverageStatus.Text = $"ERA5 · {range} · Temperature {localWindow}";
            if (climate.All(city => city.Months.All(month => month.TemperatureWindows == 0)))
                notices.Add("The selected time window contains no hourly samples. Try a wider window.");
            Status.Text = string.Join("  ", notices);
            UpdateActionBanner();
            RefreshDashboard();
            RememberAnalysis();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.RecordFailure("Calculate climate statistics", exception);
            if (calculating.CanPublish(operation))
                Status.Text = "Could not calculate the city-local statistics. Try again.";
        }
        finally
        {
            calculating.Finish(operation);
        }
    }

    private async void LimitClicked(object sender, RoutedEventArgs e)
    {
        try { await ApplyCacheLimitAsync(); }
        catch (Exception exception) { EventFailed("LimitClicked", exception, CacheStatus); }
    }

    private async Task ApplyCacheLimitAsync()
    {
        if (!LimitButton.IsEnabled || lifetime.IsCancellationRequested) return;
        if (!int.TryParse(LimitText.Text, out var next) || next is < 1 or > 100)
        {
            CacheStatus.Text = "Enter a city limit from 1 to 100.";
            return;
        }
        if (next < limit && CacheTable.Items.Count > next &&
            MessageBox.Show(this, "Lowering the limit will remove the least recently used city histories from disk.",
                "Reduce cache limit", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        {
            LimitText.Text = limit.ToString(CultureInfo.InvariantCulture);
            return;
        }
        cacheLimitBusy = true;
        LimitButton.IsEnabled = false;
        UpdateAvailability();
        try
        {
            await Task.Run(() => cache.SetLimit(next), lifetime.Token);
            if (lifetime.IsCancellationRequested) return;
            limit = next;
            await RefreshCacheAsync();
            await RefreshPlanAsync();
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            logger.RecordFailure("Change cache limit", exception);
            CacheStatus.Text = "Could not change the cache limit. Try again.";
        }
        finally
        {
            cacheLimitBusy = false;
            LimitButton.IsEnabled = loading is null;
            UpdateAvailability();
        }
    }

    private async Task RefreshCacheAsync()
    {
        try
        {
            var rows = await Task.Run(() => cache.List().Select(city => new CacheRow(city.City, city.FromUtc,
                city.ToUtc, city.Bytes / 1048576d)).ToArray());
            if (lifetime.IsCancellationRequested) return;
            CacheTable.ItemsSource = rows;
            cachedCities = rows.Select(row => row.City).ToArray();
            CacheViewButton.Content = rows.Length > 0 ? $"Data & cache ({rows.Length})" : "Data & cache";
            ShowCityResults();
            CacheStatus.Text = $"{rows.Length} of {limit} city slots used · {rows.Sum(row => row.MiB):F1} MiB";
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            logger.RecordFailure("List city cache", exception);
            if (!lifetime.IsCancellationRequested) CacheStatus.Text = "Could not read the city cache. Try again.";
        }
    }

    private static bool IsCacheError(Exception exception) => exception is IOException or UnauthorizedAccessException or JsonException;
    private void DetailChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || restoringAnalysis) return;
        if (ReferenceEquals(sender, MonthPicker)) ranking?.Cancel();
        RefreshDashboard();
    }
    private void SourceClicked(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception exception) { CacheStatus.Text = exception.Message; }
        e.Handled = true;
    }

    private static void LinkHoverGroup(params ChartView[] charts)
    {
        foreach (var source in charts)
        {
            source.HoverXChanged += x =>
            {
                foreach (var target in charts)
                {
                    if (!ReferenceEquals(target, source)) target.HoverX = x;
                }
            };
        }
    }

    private void ToggleSidebarClicked(object sender, RoutedEventArgs e)
    {
        var collapsed = SidebarBorder.Visibility == Visibility.Visible;
        SidebarBorder.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        ExpandSidebarButton.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        SidebarColumn.Width = collapsed ? new GridLength(32) : new GridLength(284);
        SidebarGapColumn.Width = new GridLength(collapsed ? 8 : 12);
    }

    private void CacheViewClicked(object sender, RoutedEventArgs e) => SetCacheViewOpen(CachePanel.Visibility != Visibility.Visible);
    private void CloseCacheViewClicked(object sender, RoutedEventArgs e) => SetCacheViewOpen(false);

    internal void SetCacheViewOpen(bool open)
    {
        CachePanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        DashboardTabs.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        UpdateContextBar();
    }

    private void DashboardTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || !ReferenceEquals(e.OriginalSource, DashboardTabs)) return;
        if (!restoringAnalysis) SetCorrelation(Math.Max(0, MonthPicker.SelectedIndex));
        UpdateContextBar();
    }

    private void PrecipSkyModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || PrecipitationPanel is null || WeatherTypesPanel is null) return;
        var precip = PrecipitationModeButton.IsChecked == true;
        PrecipitationPanel.Visibility = precip ? Visibility.Visible : Visibility.Collapsed;
        WeatherTypesPanel.Visibility = precip ? Visibility.Collapsed : Visibility.Visible;
        UpdateContextBar();
    }

    private void UpdateContextBar()
    {
        if (!ready || ContextBar is null) return;
        if (CachePanel.Visibility == Visibility.Visible)
        {
            ContextBar.Visibility = Visibility.Collapsed;
            return;
        }
        var selectedTab = DashboardTabs.SelectedItem;
        var inCorrelation = ReferenceEquals(selectedTab, StatisticsTab) && CorrelationModeButton.IsChecked == true;
        var inTrends = ReferenceEquals(selectedTab, StatisticsTab) && TrendsModeButton.IsChecked == true;
        var correlationNeedsMonth = inCorrelation && CorrelationScopePicker.SelectedIndex > 0;

        var showMonth = ReferenceEquals(selectedTab, TemperatureTab) ||
                        ReferenceEquals(selectedTab, ThresholdTab) ||
                        ReferenceEquals(selectedTab, PrecipitationTab) ||
                        ReferenceEquals(selectedTab, RankingsTab) ||
                        (ReferenceEquals(selectedTab, StatisticsTab) && !inTrends && (!inCorrelation || correlationNeedsMonth));
        var showBaseline = ReferenceEquals(selectedTab, TemperatureTab) ||
                           ReferenceEquals(selectedTab, PrecipitationTab);
        var showLegend = climate.Length > 0 && (ReferenceEquals(selectedTab, TemperatureTab) ||
                         ReferenceEquals(selectedTab, ThresholdTab) ||
                         ReferenceEquals(selectedTab, PrecipitationTab) ||
                         (ReferenceEquals(selectedTab, StatisticsTab) && !inCorrelation));

        MonthGroup.Visibility = showMonth ? Visibility.Visible : Visibility.Collapsed;
        BaselineGroup.Visibility = showBaseline ? Visibility.Visible : Visibility.Collapsed;
        Legend.Visibility = showLegend ? Visibility.Visible : Visibility.Collapsed;
        ContextBar.Visibility = showMonth || showBaseline || showLegend ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateActionBanner()
    {
        if (ActionBanner is null) return;
        var hasStatus = !string.IsNullOrWhiteSpace(Status.Text) &&
                        !Status.Text.Equals("Restored saved analysis from disk.", StringComparison.Ordinal);
        var downloading = DownloadProgressPanel.Visibility == Visibility.Visible;
        var needsDownload = DownloadEstimateBanner.Visibility == Visibility.Visible;
        ActionBanner.Visibility = hasStatus || downloading || needsDownload ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record CacheRow(City City, DateTimeOffset? FromUtc, DateTimeOffset? ToUtc, double MiB);
}

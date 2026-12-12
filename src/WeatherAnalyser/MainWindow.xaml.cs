using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Navigation;
using System.Windows.Threading;
using WeatherAnalyser.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace WeatherAnalyser;

public partial class MainWindow : Window
{
    private static string[] MonthNames => CultureInfo.CurrentUICulture.DateTimeFormat.MonthNames.Take(12).ToArray();
    private static string[] ShortMonths => CultureInfo.CurrentUICulture.DateTimeFormat.AbbreviatedMonthNames.Take(12).ToArray();
    private static string[] TemperatureLabels => Enum.GetNames<TemperatureMeasure>().Select(UiText.Get).ToArray();
    private static string[] PrecipitationLabels => Enum.GetNames<PrecipitationMeasure>().Select(UiText.Get).ToArray();
    private static readonly string[] PrecipitationUnits = ["mm", "cm", "mm water eq."];
    private static string[] WeatherLabels => Enum.GetNames<WeatherType>().Select(name => UiText.Get($"Weather_{name}")).ToArray();
    private static string FormatYearRange(YearRange range) =>
        range.First == range.Last ? UiText.Format("YearRangeSingle", range.First) : UiText.Format("YearRangeMulti", range.First, range.Last, range.Count);
    private static string FormatWindow(LocalWindow w) => w.AllDay ? UiText.Get("WindowAllDay")
        : w.CrossesMidnight ? UiText.Format("WindowOvernight", w.Start, w.End) : UiText.Format("WindowLocal", w.Start, w.End);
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
    private readonly string cacheDirectory;
    private readonly IWeatherArchive? customArchive;
    private ArchiveProviderId activeProvider = ArchiveProviderId.OpenMeteoEra5;
    private WeatherCache cache;
    private WeatherWorkflows workflows;
    private readonly ILogger<MainWindow> logger;
    private readonly PreferencesStore preferencesStore;
    private readonly DispatcherTimer quotaTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private UserPreferences preferences;
    private CancellationTokenSource? loading;
    private long analysisRevision;
    private OptionalLoadResult? downloadedOptional;
    private readonly LatestRequest calculating = new();
    private readonly CancellationTokenSource lifetime = new();
    internal readonly AnalysisSessionStore sessionStore = new();
    internal readonly RankingsViewModel rankingsViewModel = new();
    internal readonly TravelViewModel travelViewModel = new();
    internal readonly ComfortViewModel comfortViewModel = new();
    private IReadOnlyList<CityHistory> session = [];
    private ClimateCity[] climate = [];
    private HistoryResult? history;
    private HistoryResult? displayedHistory;
    private bool historyCustomPeriod;
    private LocalWindow window = new(new TimeOnly(17, 0), new TimeOnly(19, 0));
    private int limit = 100;
    private bool ready;
    private bool cacheLimitBusy;
    internal System.Windows.Media.Brush[] CityColors => preferences.Dark ? DarkCityColors : LightCityColors;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WeatherAnalyser")) { }

    internal MainWindow(string cacheDirectory, IWeatherArchive? archive = null, ILogger<MainWindow>? diagnostics = null)
    {
        logger = diagnostics ?? (Application.Current as App)?.Logger<MainWindow>() ?? NullLogger<MainWindow>.Instance;
        InitializeComponent();
        SetCustomYears(HistoryLoader.RequestedRange(30, DateTimeOffset.UtcNow));
        SourceInitialized += (_, _) => FitStartupWindow();
        lastAnalysisPath = Path.Combine(cacheDirectory, "last-analysis.weatheranalysis");
        this.cacheDirectory = cacheDirectory;
        customArchive = archive;
        preferencesStore = new PreferencesStore(cacheDirectory);
        try { preferences = preferencesStore.Read(); }
        catch (Exception exception) when (IsCacheError(exception)) { preferences = new(false, []); }
        ArchiveProviderSpec.TryParse(preferences.Provider, out activeProvider);
        Localizer.Instance.SetLanguage(preferences.Language);
        LanguagePicker.ItemsSource = Localizer.SupportedLanguages;
        LanguagePicker.SelectedItem = Localizer.SupportedLanguages.FirstOrDefault(l => l.Code == Localizer.Instance.CurrentCode)
            ?? Localizer.SupportedLanguages[0];
        ApplyAppearance();
        client = new OpenMeteoClient(http);
        cache = null!;
        workflows = null!;
        ConfigureProvider(activeProvider);
        ProviderPicker.SelectedIndex = activeProvider == ArchiveProviderId.OpenMeteoEra5Land ? 1 : 0;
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
        InitializeComfort();
        InitializeExtremesAndTravel();
        InitializeHelp();
        foreach (var chart in new[] { MinChart, MeanChart, MaxChart, RainChart, SnowChart, TotalChart, MonthlyThresholdChart })
        {
            chart.MonthSelected += month => MonthPicker.SelectedIndex = month - 1;
        }
        foreach (var chart in new[] { MinChart, MeanChart, MaxChart }) chart.RangeSelected += SelectTemperatureRange;
        LinkHoverGroup(MinChart, MeanChart, MaxChart);
        LinkHoverGroup(ProbabilityDayChart, ProbabilityAnyChart, ProbabilityAllChart);
        LinkHoverGroup(RainChart, SnowChart, TotalChart);
        ConfigureTables();
        InitializeClimateResearch();
        DashboardTabs.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) ScrollToSelectedTab();
        };
        quotaTimer.Tick += (_, _) => RefreshQuotaNote();
        RefreshQuotaNote();
        ready = true;
        UpdateContextBar();
        UpdateActionBanner();
        ShowCityResults();
        UpdateSelection();
        PreviewKeyDown += HandleNavigationShortcut;
        Loaded += WindowLoaded;
        Closing += (_, _) => PersistLastAnalysis();
        Closed += (_, _) =>
        {
            quotaTimer.Stop();
            lifetime.Cancel();
            calculating.Cancel();
            checkingPlan.Cancel();
            comfortViewModel.Cancel();
            comfortSummaryRequest.Cancel();
            comfortRankRequest.Cancel();
            rankingsViewModel.Cancel();
            CancelExtremeTravel();
            rankingsViewModel.Dispose();
            travelViewModel.Dispose();
            comfortViewModel.Dispose();
            climateResearch.Dispose();
            sessionStore.Dispose();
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
        if (city is null) { Status.Text = UiText.Get("StatusSelectCityFirst"); return; }
        if (selected.Any(item => item.Id == city.Id)) { Status.Text = UiText.Format("StatusCityAlreadySelected", city.LocalizedName); return; }
        if (selected.Count >= 4) { Status.Text = UiText.Get("StatusCityLimitFour"); return; }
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
        if (SelectedCities.SelectedItem is not City city) return;
        selected.Remove(city);
        session = session.Where(item => item.City.Id != city.Id).ToArray();
        UpdateSelection();
        await RefreshPlanAsync();
    }

    private void ConfigureProvider(ArchiveProviderId provider)
    {
        activeProvider = provider;
        var spec = ArchiveProviderSpec.For(provider);
        cache = new WeatherCache(cacheDirectory, (cityId, year, exception) =>
            logger.RecordFailure("Cache chunk validation", exception, LogLevel.Warning, year, cityId), provider);
        var adapter = customArchive is null ? new OpenMeteoArchiveAdapter(client, provider) : null;
        var historyLoader = new HistoryLoader(customArchive ?? (IWeatherArchive)adapter!, cache,
            (year, exception) => logger.RecordFailure("Archive download or cache write", exception, year: year));
        var optionalArchive = customArchive is null ? (IOptionalWeatherArchive)adapter! : customArchive as IOptionalWeatherArchive;
        workflows = new WeatherWorkflows(historyLoader,
            new OptionalWeatherLoader(optionalArchive, cache,
                (city, group, exception) => logger.RecordFailure($"Download {group}", exception, cityId: city.Id)),
            new RankingEngine(cache, historyLoader));
        sessionStore.UpdateSelection(selected, provider);

        var supportsHumidity = spec.SupportsOptionalGroup(WeatherGroup.HumidityAndWind);
        var supportsSolar = spec.SupportsOptionalGroup(WeatherGroup.SolarAndCloud);
        HumidityAndWindOption.IsEnabled = supportsHumidity;
        SolarAndCloudOption.IsEnabled = supportsSolar;
        if (!supportsHumidity) HumidityAndWindOption.IsChecked = false;
        if (!supportsSolar) SolarAndCloudOption.IsChecked = false;
        if (ProviderRestrictionNote is not null)
        {
            ProviderRestrictionNote.Text = provider == ArchiveProviderId.OpenMeteoEra5Land
                ? UiText.Get("ProviderEra5LandNote")
                : "";
            ProviderRestrictionNote.Visibility = provider == ArchiveProviderId.OpenMeteoEra5Land
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private async void ProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || restoringAnalysis) return;
        var selectedTag = (ProviderPicker.SelectedItem as ComboBoxItem)?.Tag as string;
        if (!ArchiveProviderSpec.TryParse(selectedTag, out var nextProvider) || nextProvider == activeProvider) return;
        try { await SwitchProviderAsync(nextProvider); }
        catch (Exception exception) { EventFailed("ProviderChanged", exception, Status); }
    }

    internal async Task SwitchProviderAsync(ArchiveProviderId nextProvider)
    {
        calculating.Cancel();
        checkingPlan.Cancel();
        preparedPlan = null;
        rankingsViewModel.Clear();
        comfortViewModel.Cancel();
        comfortSummaryRequest.Cancel();
        comfortRankRequest.Cancel();
        CancelExtremeTravel();
        loading?.Cancel();

        analysisRevision++;
        session = [];
        history = null;
        cachedCities = [];
        CacheTable.ItemsSource = null;
        displayedHistory = null;
        downloadedOptional = null;
        climate = [];
        optionalClimate = [];
        displayedRange = null;
        rankingRows = [];
        displayedRankingRows = [];
        renderedRanking = null;
        rankingCaption = null;
        ResetComfortComparison();
        InvalidateExtremeTravel();
        InvalidateResearch();

        ConfigureProvider(nextProvider);
        preferences = preferences with { Provider = ArchiveProviderSpec.ToCliKey(nextProvider) };
        SavePreferences();
        var spec = ArchiveProviderSpec.For(nextProvider);
        CoverageStatus.Text = $"{spec.Model} · {UiText.Get("CoverageClickAnalyse")}";
        Status.Text = $"Switched archive source to {spec.Model} ({spec.ResolutionDegrees:0.##}°).";
        RefreshDashboard();
        UpdateAnalysisButtons();
        await RefreshCacheAsync();
        await RefreshPlanAsync();
    }

    private void HandleNavigationShortcut(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        NavigationTask? targetTask = e.Key switch
        {
            Key.D1 => NavigationTask.Overview,
            Key.D2 => NavigationTask.Compare,
            Key.D3 => NavigationTask.Explore,
            Key.D4 => NavigationTask.Plan,
            Key.D5 => NavigationTask.Research,
            _ => null
        };
        if (targetTask is not { } task) return;
        NavigateToTask(task);
        e.Handled = true;
    }

    internal void NavigateToTask(NavigationTask task)
    {
        var slot = NavigationCatalog.Default.PrimarySlotForTask(task);
        if (slot is null) return;
        NavigateToSlot(slot);
    }

    private void NavigateToSlot(NavigationSlot slot)
    {
        SetCacheViewOpen(false);
        if (slot.Id == "research.cache")
        {
            SetCacheViewOpen(true);
            return;
        }
        if (slot.Id == "research.whats-new")
        {
            OpenWhatsNewSection();
            return;
        }
        if (FindName(slot.TargetTabName) is TabItem tab)
            DashboardTabs.SelectedItem = tab;
        if (slot.SubModeControlName is not null && FindName(slot.SubModeControlName) is RadioButton mode)
            mode.IsChecked = true;
        if (slot.SubModeControlName == nameof(ClimateResearchMode) && slot.ExporterViewId is { } view)
            ResearchView.Open(view);
    }

    private void OpenTaskNavigation(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = TaskNavigationButton, Placement = PlacementMode.Bottom };
        foreach (var task in Enum.GetValues<NavigationTask>())
        {
            var group = new MenuItem { Header = task.ToString() };
            foreach (var slot in NavigationCatalog.Default.SlotsForTask(task))
            {
                var target = new MenuItem { Header = slot.Label, InputGestureText = slot.Shortcut ?? "" };
                target.Click += (_, _) => NavigateToSlot(slot);
                group.Items.Add(target);
            }
            menu.Items.Add(group);
        }
        TaskNavigationButton.ContextMenu = menu;
        menu.IsOpen = true;
    }

    private void UpdateSelection()
    {
        RememberAnalysis();
        analysisRevision++;
        sessionStore.UpdateSelection(selected);
        calculating.Cancel();
        history = null;
        displayedHistory = null;
        downloadedOptional = null;
        ResetComfortComparison();
        InvalidateExtremeTravel();
        optionalClimate = [];
        climate = [];
        displayedRange = null;
        if (restoringAnalysis) return;
        var baselineId = (Baseline.SelectedItem as City)?.Id;
        SelectedLabel.Text = UiText.Format("SelectedCitiesCount", selected.Count, 4);
        Baseline.ItemsSource = selected.ToArray();
        Baseline.SelectedItem = selected.FirstOrDefault(city => city.Id == baselineId) ?? selected.FirstOrDefault();
        RemoveButton.IsEnabled = selected.Count > 0;
        CoverageStatus.Text = selected.Count > 0 ? UiText.Get("CoverageClickAnalyse")
            : UiText.Get("CoverageAddCity");
        Status.Text = "";
        RefreshDashboard();
        RefreshRankingComparisonState();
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
        if (!TryReadWindow(out var requestedWindow)) return;
        RankingParametersChanged();
        if (history is null && displayedRange is { } savedRange && requestedWindow != displayedWindow)
        {
            await RecalculateSavedWindowAsync(savedRange, requestedWindow);
            return;
        }
        window = requestedWindow;
        if (history is not null) await CalculateAsync();
        else Status.Text = $"Temperature window set to {window}.";
    }

    private async void AnalyseClicked(object sender, RoutedEventArgs e)
    {
        try { await AnalyseAsync(allowDownload: loading is null); }
        catch (Exception exception) { EventFailed("AnalyseClicked", exception, Status); }
    }
    private async void AnalyseCachedClicked(object sender, RoutedEventArgs e)
    {
        try { await AnalyseAsync(allowDownload: false); }
        catch (Exception exception) { EventFailed("AnalyseCachedClicked", exception, Status); }
    }

    private async Task AnalyseAsync(bool allowDownload)
    {
        if (cacheLimitBusy || analysisFileBusy || preparedPlan is not { } plan ||
            !TryReadWindow(out var requestedWindow)) return;
        if (!TryRequestedPeriod(out var period) || plan.Base.Requested != period)
        {
            await RefreshPlanAsync();
            return;
        }
        var baseline = plan.Base;
        if (!allowDownload && loading is not null)
        {
            var selectionRevision = analysisRevision;
            using var check = calculating.Start(lifetime.Token);
            Status.Text = UiText.Format("ArchiveChecking", period);
            UpdateActionBanner();
            try
            {
                baseline = await workflows.PrepareAsync(selected.ToArray(), period, session, check.Token);
                if (!calculating.CanPublish(check) || selectionRevision != analysisRevision) return;
            }
            catch (OperationCanceledException) when (check.IsCancellationRequested) { return; }
            finally { calculating.Finish(check); }
        }
        if ((!allowDownload || plan.HttpRequests == 0) && baseline.CachedRange is null)
        {
            Status.Text = UiText.Get("NoCachedComparison");
            UpdateActionBanner();
            return;
        }

        RememberAnalysis();
        window = requestedWindow;
        var revision = ++analysisRevision;
        var customPeriod = Period.SelectedIndex == 2;
        var optionalSession = downloadedOptional is { } recent ? recent with { Failures = [] } : null;
        calculating.Cancel();
        if (!allowDownload || plan.HttpRequests == 0)
        {
            Status.Text = UiText.Format("StatusLoadingCached", period);
            history = new HistoryResult(baseline.Cached, period, baseline.CachedRange, [], false);
            historyCustomPeriod = customPeriod;
            session = history.Histories;
            downloadedOptional = optionalSession;
            await CalculateAsync();
            return;
        }

        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var cacheLimit = limit;
        loading = request;
        var baseCompleted = 0;
        HistoryResult? loaded = null;
        var extra = optionalSession;
        var downloadFailed = false;
        try
        {
            DownloadNotice.Text = "";
            DownloadWorkLabel.Text = "";
            SetDownloadActivity(true);
            UpdateDownloadProgress(0, plan.HttpRequests);
            UpdateActionBanner();
            var progress = new Progress<DownloadProgress>(update =>
            {
                if (!ReferenceEquals(loading, request)) return;
                baseCompleted = update.CompletedRequests;
                DownloadWorkLabel.Text = UiText.Format("DownloadCity", update.CityName, update.Year);
                UpdateDownloadProgress(baseCompleted, plan.HttpRequests);
            });
            var started = Stopwatch.GetTimestamp();
            loaded = await workflows.LoadAsync(plan.Base, cacheLimit, progress, request.Token, allowDownload: true);
            if (lifetime.IsCancellationRequested) return;
            if (!request.IsCancellationRequested && plan.Optional.Requests.Count > 0)
            {
                var optionalProgress = new Progress<OptionalDownloadProgress>(update =>
                {
                    if (!ReferenceEquals(loading, request)) return;
                    DownloadWorkLabel.Text = UiText.Format("DownloadGroup", update.Work.City.Name,
                        UiText.Get(update.Work.Group.ToString()), update.Work.Year);
                    UpdateDownloadProgress(baseCompleted + update.Completed, plan.HttpRequests);
                });
                extra = await workflows.DownloadOptionalAsync(plan.Optional, loaded, cacheLimit, optionalProgress, optionalSession, request.Token);
            }
            logger.LogInformation("History load for {Requested} finished with coverage {Available}, {ErrorCount} errors and cancellation {Cancelled} in {ElapsedMs} ms",
                period, loaded.Available, loaded.Errors.Count, request.IsCancellationRequested, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            logger.RecordFailure("Load weather history", exception);
            downloadFailed = true;
            DownloadNotice.Text = UiText.Get("DownloadFailed");
        }
        catch (Exception exception)
        {
            EventFailed("AnalyseClicked", exception, Status);
            downloadFailed = true;
            DownloadNotice.Text = UiText.Get("DownloadFailed");
        }
        finally
        {
            loading = null;
            InvalidatePlan();
            SetDownloadActivity(false);
            UpdateActionBanner();
        }

        if (lifetime.IsCancellationRequested) return;
        RefreshQuotaNote();
        if (loaded is not null)
        {
            var failure = loaded.Errors.Count > 0 || extra?.Failures.Count > 0 || downloadFailed;
            DownloadNotice.Text = UiText.Get(request.IsCancellationRequested ? "DownloadStopped" :
                failure ? "DownloadFailed" : "DownloadFinished");
            if (revision == analysisRevision)
            {
                history = loaded with { Cancelled = request.IsCancellationRequested };
                historyCustomPeriod = customPeriod;
                session = loaded.Histories;
                downloadedOptional = extra;
                await CalculateAsync();
                if (revision == analysisRevision && plan.Optional.Requests.Count > 0 && !failure &&
                    !request.IsCancellationRequested && !optionalClimate.Any(item => plan.Optional.Requests.Any(work => work.Group == item.Group)))
                    DownloadNotice.Text = UiText.Get("DownloadNoOptional");
            }
            else if (!ReferenceEquals(extra, optionalSession) && history is { Available: not null } current &&
                current.Requested == period && current.Histories.Select(item => item.City.Id)
                    .SequenceEqual(loaded.Histories.Select(item => item.City.Id)) &&
                TryRequestedPeriod(out var activePeriod) && activePeriod == period)
            {
                downloadedOptional = extra;
                await CalculateAsync();
            }
        }
        UpdateActionBanner();
        await RefreshCacheAsync();
        await RefreshPlanAsync();
    }

    private void UpdateDownloadProgress(int completed, int total)
    {
        DownloadProgressBar.Maximum = total;
        DownloadProgressBar.Value = completed;
        DownloadProgressLabel.Text = UiText.Format("DownloadCount", completed, total);
        RefreshQuotaNote();
    }

    private void CancelClicked(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        loading?.Cancel();
    }

    private void SetDownloadActivity(bool value)
    {
        LimitButton.IsEnabled = !value && !cacheLimitBusy;
        UpdateAvailability();
        CancelButton.IsEnabled = value;
        CancelButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        DownloadProgressPanel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateAvailability()
    {
        var available = !cacheLimitBusy && preparedPlan is not null;
        var downloading = loading is not null;
        var needsDownload = preparedPlan?.HttpRequests > 0;
        var cached = preparedPlan?.Base.CachedRange;
        AnalyseButton.IsEnabled = available;
        AnalyseButton.Content = UiText.Get(downloading ? "AnalyseCachedCities" :
            preparedPlan is { Base.HttpRequests: 0, Optional.Requests.Count: > 0 } ? "DownloadMissing" : "AnalyseCities");
        AnalyseButton.ToolTip = downloading ? UiText.Get("AnalyseCachedTooltip") : null;
        AnalyseCachedButton.IsEnabled = available && (downloading || cached is not null);
        AnalyseCachedButton.Content = UiText.Get(downloading ? "AnalyseCachedCities" : "UseCached");
        AnalyseCachedButton.Visibility = (downloading ? available && SidebarBorder.Visibility != Visibility.Visible :
            cached is not null && needsDownload) ? Visibility.Visible : Visibility.Collapsed;
        AnalyseCachedButton.ToolTip = downloading ? AnalyseButton.ToolTip : cached?.ToString();
        BannerEstimateText.Text = needsDownload && !downloading ? ArchiveEstimate.Text : "";
        DownloadEstimateBanner.Visibility = needsDownload && !downloading || AnalyseCachedButton.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task CalculateAsync()
    {
        if (history is not { } current) return;
        using var operation = calculating.Start(lifetime.Token);
        var token = operation.Token;
        var localWindow = window;
        var extra = downloadedOptional;
        var notices = new List<string>();
        notices.AddRange(current.Errors.Select(item => UiText.Format(item.Reason.ToString(), item.City.Name)));
        if (extra is not null)
            notices.AddRange(extra.Failures.Select(item => UiText.Format("OptionalFailed", item.City.Name, UiText.Get(item.Group.ToString()))));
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
            var calculated = await workflows.AnalyseAsync(current, range, localWindow, extra, token);
            if (!calculating.CanPublish(operation)) return;
            logger.LogInformation("Analysis completed for {Range} and {CityCount} cities in {ElapsedMs} ms",
                range, calculated.Cities.Length, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            climate = calculated.Cities;
            displayedHistory = current;
            optionalClimate = calculated.Optional;
            displayedRange = range;
            displayedRequested = current.Requested;
            displayedCustomPeriod = historyCustomPeriod;
            displayedWindow = localWindow;
            CoverageStatus.Text = ComparisonCoverage(range, localWindow);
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
        var source = cache;
        var workflow = workflows;
        try
        {
            var rows = await Task.Run(() => source.List().Select(city => new CacheRow(city.City, city.FromUtc,
                city.ToUtc, city.Bytes / 1048576d)).ToArray());
            if (lifetime.IsCancellationRequested || !ReferenceEquals(source, cache)) return;
            CacheTable.ItemsSource = rows;
            cachedCities = rows.Select(row => row.City).ToArray();
            var activeCities = cachedCities;
            _ = Task.Run(() =>
            {
                try
                {
                    var otherProvider = source.Provider == ArchiveProviderId.OpenMeteoEra5
                        ? ArchiveProviderId.OpenMeteoEra5Land : ArchiveProviderId.OpenMeteoEra5;
                    var otherCities = new WeatherCache(source.Root, provider: otherProvider).List().Select(item => item.City);
                    workflow.PruneAnalyticalCache(activeCities.Concat(otherCities).ToArray());
                }
                catch (Exception exception) when (IsCacheError(exception))
                {
                    logger.RecordFailure("Prune cached ranking aggregates", exception);
                }
            });
            RefreshComfortReference();
            RefreshRankingCountries();
            CacheViewButton.Content = rows.Length > 0 ? UiText.Format("DataAndCacheCount", rows.Length) : UiText.Get("DataAndCache");
            ShowCityResults();
            CacheStatus.Text = UiText.Format("CacheSlotsUsed", rows.Length, limit, rows.Sum(row => row.MiB));
            RefreshResearchInputs();
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            logger.RecordFailure("List city cache", exception);
            if (!lifetime.IsCancellationRequested && ReferenceEquals(source, cache)) CacheStatus.Text = UiText.Get("CacheReadError");
        }
    }

    private static bool IsCacheError(Exception exception) => exception is IOException or UnauthorizedAccessException or JsonException;
    private void DetailChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || restoringAnalysis) return;
        if (ReferenceEquals(sender, MonthPicker)) RankingMonthChanged();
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

    private void RemoveChipClicked(object sender, RoutedEventArgs e)
    {
        if (loading is not null || sender is not Button { Tag: City city }) return;
        SelectedCities.SelectedItem = city;
        RemoveClicked(sender, e);
    }

    private void LanguageChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || LanguagePicker.SelectedItem is not LanguageOption lang) return;
        if (lang.Code == Localizer.Instance.CurrentCode) return;
        Localizer.Instance.SetLanguage(lang.Code);
        preferences = preferences with { Language = lang.Code };
        SavePreferences();
        ApplyLocalizedPickers();
        ApplyAppearance();
        RefreshLocalizedTableHeaders();
        RefreshLocalizedRankings();
        RefreshLocalizedAdvancedProbability();
        RefreshQuotaNote();
        SelectedLabel.Text = UiText.Format("SelectedCitiesCount", selected.Count, 4);
        CacheViewButton.Content = cachedCities.Length > 0 ? UiText.Format("DataAndCacheCount", cachedCities.Length) : UiText.Get("DataAndCache");
        if (displayedRange is { } activeRange)
            CoverageStatus.Text = ComparisonCoverage(activeRange, displayedWindow);
        UpdateAvailability();
        SelectedCities.Items.Refresh();
        Baseline.Items.Refresh();
        ProbabilityCity.Items.Refresh();
        CorrelationReference.Items.Refresh();
        ScatterTargetCity.Items.Refresh();
        ExtremeEventCity.Items.Refresh();
        ExtremeFitCity.Items.Refresh();
        TrendCity.Items.Refresh();
        ComfortRankReference.Items.Refresh();
        ComfortDailyCity.Items.Refresh();
        CacheTable.Items.Refresh();
        RefreshHelpContent();
        if (ProviderRestrictionNote is not null && activeProvider == ArchiveProviderId.OpenMeteoEra5Land)
            ProviderRestrictionNote.Text = UiText.Get("ProviderEra5LandNote");
        ResearchView.RefreshLocalization();
        RefreshDashboard();
        ShowCityResults();
    }

    private void ApplyLocalizedPickers()
    {
        var monthIndex = Math.Max(0, MonthPicker.SelectedIndex);
        MonthPicker.ItemsSource = MonthNames;
        MonthPicker.SelectedIndex = monthIndex;
        foreach (var picker in new[] { DistributionMeasure, ThresholdMeasure, TemperatureTableMeasure, ProbabilityMeasure, CorrelationMeasure, TrendMeasure })
        {
            if (picker is null) continue;
            var idx = Math.Max(0, picker.SelectedIndex);
            picker.ItemsSource = TemperatureLabels;
            picker.SelectedIndex = idx;
        }
        if (TrendSeason is not null)
        {
            var idx = Math.Max(0, TrendSeason.SelectedIndex);
            TrendSeason.ItemsSource = TrendSeasons;
            TrendSeason.SelectedIndex = idx;
        }
        UpdateSidebarSummary();
    }

    private void ToggleSidebarClicked(object sender, RoutedEventArgs e)
    {
        var collapsed = SidebarBorder.Visibility == Visibility.Visible;
        SidebarBorder.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        ExpandSidebarButton.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        SidebarSplitter.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        SidebarColumn.Width = collapsed ? new GridLength(32) : new GridLength(316);
        SidebarGapColumn.Width = new GridLength(collapsed ? 6 : 10);
        UpdateAvailability();
        UpdateActionBanner();
    }

    private void CacheViewClicked(object sender, RoutedEventArgs e) => SetCacheViewOpen(CachePanel.Visibility != Visibility.Visible);
    private void CloseCacheViewClicked(object sender, RoutedEventArgs e) => SetCacheViewOpen(false);

    internal void SetCacheViewOpen(bool open)
    {
        CachePanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        DashboardTabs.Visibility = open ? Visibility.Collapsed : Visibility.Visible;
        if (!open) ScrollToSelectedTab();
        UpdateContextBar();
    }

    private void DashboardTabChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || !ReferenceEquals(e.OriginalSource, DashboardTabs)) return;
        if (!restoringAnalysis) SetCorrelation(Math.Max(0, MonthPicker.SelectedIndex));
        UpdateComfortCoverageStatus();
        ScrollToSelectedTab();
        UpdateContextBar();
    }

    private string ComparisonCoverage(YearRange range, LocalWindow window)
    {
        var models = climate.Select(city => city.Dataset?.Model).OfType<string>().Distinct().ToArray();
        var archive = models.Length > 0 ? string.Join(" / ", models) : "Historical archive";
        return $"{archive} · {FormatYearRange(range)} · {UiText.Get("TabTemperature")} {FormatWindow(window)}";
    }

    private void ScrollToSelectedTab()
    {
        if (DashboardTabs.SelectedItem is not TabItem tab) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (DashboardTabs.IsVisible && ReferenceEquals(DashboardTabs.SelectedItem, tab))
                tab.BringIntoView(new Rect(tab.RenderSize));
        }, DispatcherPriority.Loaded);
    }

    private void PrecipSkyModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || PrecipitationPanel is null || WeatherTypesPanel is null) return;
        var precip = PrecipitationModeButton.IsChecked == true;
        var sky = WeatherTypesModeButton.IsChecked == true;
        PrecipitationPanel.Visibility = precip ? Visibility.Visible : Visibility.Collapsed;
        WeatherTypesPanel.Visibility = sky ? Visibility.Visible : Visibility.Collapsed;
        OptionalGroupHost.Visibility = !precip && !sky ? Visibility.Visible : Visibility.Collapsed;
        UpdateContextBar();
    }

    private void RiskModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || ThresholdPanel is null || ProbabilityPanel is null || ExtremesPanel is null) return;
        ThresholdPanel.Visibility = RiskThresholdsMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ProbabilityPanel.Visibility = RiskProbabilitiesMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ExtremesPanel.Visibility = RiskExtremesMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateComfortCoverageStatus();
        UpdateContextBar();
    }

    private void ExploreModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || ExploreMetricsPanel is null || ComfortRankingPanel is null || ResearchView is null) return;
        ExploreMetricsPanel.Visibility = ExploreMetricsMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ComfortRankingPanel.Visibility = ComfortRankingMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ResearchView.Visibility = ClimateResearchMode.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (ComfortRankingMode.IsChecked == true) RefreshComfortReference();
        UpdateContextBar();
    }

    private void TravelComfortModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || ComfortComparisonPanel is null || TravelPlannerPanel is null) return;
        var comfort = ComfortComparisonMode.IsChecked == true;
        ComfortComparisonPanel.Visibility = comfort ? Visibility.Visible : Visibility.Collapsed;
        TravelPlannerPanel.Visibility = comfort ? Visibility.Collapsed : Visibility.Visible;
        UpdateComfortCoverageStatus();
        UpdateContextBar();
    }

    private void UpdateContextBar()
    {
        if (!ready || ContextBar is null) return;
        RefreshResearchInputs();
        UpdateAnalysisButtons();
        if (CachePanel.Visibility == Visibility.Visible)
        {
            ContextBar.Visibility = Visibility.Collapsed;
            return;
        }
        var selectedTab = DashboardTabs.SelectedItem;
        var inCorrelation = ReferenceEquals(selectedTab, StatisticsTab) && CorrelationModeButton.IsChecked == true;
        var inTrends = ReferenceEquals(selectedTab, StatisticsTab) && TrendsModeButton.IsChecked == true;
        var inThresholds = ReferenceEquals(selectedTab, RiskTab) && RiskThresholdsMode.IsChecked == true;
        var inOptional = ReferenceEquals(selectedTab, PrecipitationTab) && OptionalGroupHost.Visibility == Visibility.Visible;
        var inExploreMetrics = ReferenceEquals(selectedTab, RankingsTab) && ExploreMetricsMode.IsChecked == true;
        var correlationNeedsMonth = inCorrelation && CorrelationScopePicker.SelectedIndex > 0;

        var showMonth = ReferenceEquals(selectedTab, TemperatureTab) ||
                        inThresholds ||
                        (ReferenceEquals(selectedTab, PrecipitationTab) && !inOptional) ||
                        inExploreMetrics ||
                        (ReferenceEquals(selectedTab, StatisticsTab) && !inTrends && (!inCorrelation || correlationNeedsMonth));
        var showBaseline = ReferenceEquals(selectedTab, TemperatureTab) ||
                           (ReferenceEquals(selectedTab, PrecipitationTab) && !inOptional);
        var showLegend = climate.Length > 0 && (ReferenceEquals(selectedTab, TemperatureTab) ||
                         inThresholds ||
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
        var hasStatus = !string.IsNullOrWhiteSpace(Status.Text);
        var downloading = DownloadProgressPanel.Visibility == Visibility.Visible;
        var needsDownload = DownloadEstimateBanner.Visibility == Visibility.Visible;
        ActionBanner.Visibility = hasStatus || downloading || needsDownload || !string.IsNullOrEmpty(DownloadNotice.Text)
            ? Visibility.Visible : Visibility.Collapsed;
    }

    private sealed record CacheRow(City City, DateTimeOffset? FromUtc, DateTimeOffset? ToUtc, double MiB);
}

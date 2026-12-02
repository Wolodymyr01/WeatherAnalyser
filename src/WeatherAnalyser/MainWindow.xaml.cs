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
    private readonly HistoryLoader loader;
    private readonly PreferencesStore preferencesStore;
    private readonly DispatcherTimer quotaTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private UserPreferences preferences;
    private CancellationTokenSource? loading;
    private CancellationTokenSource? calculating;
    private readonly CancellationTokenSource lifetime = new();
    private IReadOnlyList<CityHistory> session = [];
    private ClimateCity[] climate = [];
    private HistoryResult? history;
    private LocalWindow window = new(new TimeOnly(17, 0), new TimeOnly(19, 0));
    private int limit = 100;
    private bool ready;
    private System.Windows.Media.Brush[] CityColors => preferences.Dark ? DarkCityColors : LightCityColors;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WeatherAnalyser")) { }

    internal MainWindow(string cacheDirectory, IWeatherArchive? archive = null)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => FitStartupWindow();
        lastAnalysisPath = Path.Combine(cacheDirectory, "last-analysis.weatheranalysis");
        cache = new WeatherCache(cacheDirectory);
        preferencesStore = new PreferencesStore(cacheDirectory);
        try { preferences = preferencesStore.Read(); }
        catch (Exception exception) when (IsCacheError(exception)) { preferences = new(false, []); }
        ApplyAppearance();
        client = new OpenMeteoClient(http);
        loader = new HistoryLoader(archive ?? client, cache);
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
        foreach (var chart in new[] { MinChart, MeanChart, MaxChart, RainChart, SnowChart, TotalChart, MonthlyThresholdChart })
        {
            chart.MonthSelected += month => MonthPicker.SelectedIndex = month - 1;
        }
        foreach (var chart in new[] { MinChart, MeanChart, MaxChart }) chart.RangeSelected += SelectTemperatureRange;
        ConfigureTables();
        quotaTimer.Tick += (_, _) => RefreshQuotaNote();
        RefreshQuotaNote();
        ready = true;
        ShowCityResults();
        UpdateSelection();
        Loaded += async (_, _) =>
        {
            quotaTimer.Start();
            try { limit = cache.ReadLimit(); }
            catch (Exception exception) when (IsCacheError(exception)) { CacheStatus.Text = exception.Message; }
            LimitText.Text = limit.ToString(CultureInfo.InvariantCulture);
            await RefreshCacheAsync();
            if (selected.Count == 0 && !analysisFileBusy) await RestoreLastAnalysisAsync();
        };
        Closing += (_, _) => PersistLastAnalysis();
        Closed += (_, _) =>
        {
            quotaTimer.Stop();
            lifetime.Cancel();
            calculating?.Cancel();
            checkingPlan?.Cancel();
            http.Dispose();
        };
    }

    private void CachedAddClicked(object sender, RoutedEventArgs e) => AddCity((CacheTable.SelectedItem as CacheRow)?.City);

    private void AddCity(City? city)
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
    }

    private void RemoveClicked(object sender, RoutedEventArgs e)
    {
        if (loading is not null || SelectedCities.SelectedItem is not City city) return;
        selected.Remove(city);
        session = session.Where(item => item.City.Id != city.Id).ToArray();
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        RememberAnalysis();
        calculating?.Cancel();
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
        _ = RefreshPlanAsync();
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

    private async void WindowClicked(object sender, RoutedEventArgs e) => await ApplyWindowAsync();

    private async void WindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await ApplyWindowAsync();
    }

    private async Task ApplyWindowAsync()
    {
        if (!TryReadWindow(out var requestedWindow) || loading is not null) return;
        if (history is null && displayedRange is { } savedRange && requestedWindow != displayedWindow)
        {
            await RecalculateSavedWindowAsync(savedRange, requestedWindow);
            return;
        }
        window = requestedWindow;
        if (history is not null && loading is null) await CalculateAsync();
        else if (loading is null) Status.Text = $"Temperature window set to {window}.";
    }

    private async void AnalyseClicked(object sender, RoutedEventArgs e) => await AnalyseAsync(allowDownload: true);
    private async void AnalyseCachedClicked(object sender, RoutedEventArgs e) => await AnalyseAsync(allowDownload: false);

    private async Task AnalyseAsync(bool allowDownload)
    {
        if (loading is not null || analysisFileBusy || preparedPlan is not { } plan || !TryReadWindow(out var requestedWindow)) return;
        if (plan.Requested != RequestedPeriod())
        {
            await RefreshPlanAsync();
            return;
        }
        RememberAnalysis();
        window = requestedWindow;
        calculating?.Cancel();
        history = null;
        climate = [];
        displayedRange = null;
        RefreshDashboard();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        loading = request;
        SetLoading(true);
        CoverageStatus.Text = $"Requested baseline · {plan.Requested}";
        Status.Text = "Loading stored hourly data…";
        if (allowDownload && plan.HttpRequests > 0)
        {
            DownloadProgressBar.Maximum = plan.HttpRequests;
            DownloadProgressBar.Value = 0;
            DownloadProgressLabel.Text = $"0 of {plan.HttpRequests:N0} requests complete";
            DownloadProgressPanel.Visibility = Visibility.Visible;
        }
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

        try
        {
            history = await Task.Run(() => loader.LoadAsync(plan, limit, progress, request.Token, allowDownload));
            session = history.Histories;
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            Status.Text = $"Could not read the city cache. {exception.Message}";
        }
        finally
        {
            loading = null;
            preparedPlan = null;
            DownloadProgressPanel.Visibility = Visibility.Collapsed;
            SetLoading(false);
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
        AddButton.IsEnabled = CachedAddButton.IsEnabled = LimitButton.IsEnabled = Period.IsEnabled = !value;
        AnalyseButton.IsEnabled = !value && preparedPlan is not null;
        AnalyseCachedButton.IsEnabled = !value && preparedPlan is not null;
        RemoveButton.IsEnabled = !value && selected.Count > 0;
        CancelButton.IsEnabled = value;
        CancelButton.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        UpdateAnalysisButtons();
    }

    private async Task CalculateAsync()
    {
        if (history is not { } current) return;
        calculating?.Cancel();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        calculating = operation;
        var token = operation.Token;
        var localWindow = window;
        var notices = new List<string>();
        if (current.Cancelled) notices.Add("Download stopped. Completed chunks are available.");
        notices.AddRange(current.Errors);
        try
        {
            if (current.Available is not { } range)
            {
                CoverageStatus.Text = $"No complete common calendar years available for {current.Requested}.";
                Status.Text = notices.Count == 0 ? "Download history for every selected city to compare them." : string.Join("  ", notices);
                climate = [];
                RefreshDashboard();
                return;
            }

            CoverageStatus.Text = $"ERA5 · {range} · Temperature {localWindow}";
            if (range != current.Requested)
                notices.Insert(0, $"Requested {current.Requested}. Showing the available common baseline.");
            Status.Text = "Calculating city-local statistics…";
            var calculated = await Task.Run(() => current.Histories
                .Select(city => ClimateAnalysis.Calculate(city, range, localWindow, token)).ToArray(), token);
            if (token.IsCancellationRequested) return;
            climate = calculated;
            displayedRange = range;
            displayedRequested = current.Requested;
            displayedWindow = localWindow;
            if (climate.All(city => city.Months.All(month => month.TemperatureWindows == 0)))
                notices.Add("The selected time window contains no hourly samples. Try a wider window.");
            Status.Text = string.Join("  ", notices);
            RefreshDashboard();
            RememberAnalysis();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or DllNotFoundException)
        {
            Status.Text = $"Could not calculate the city-local statistics. {exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(calculating, operation)) calculating = null;
        }
    }

    private async void LimitClicked(object sender, RoutedEventArgs e)
    {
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
        try
        {
            cache.SetLimit(next);
            limit = next;
            var preview = RefreshPlanAsync();
            await RefreshCacheAsync();
            await preview;
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            CacheStatus.Text = $"Could not change the cache limit. {exception.Message}";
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
            ShowCityResults();
            CacheStatus.Text = $"{rows.Length} of {limit} city slots used · {rows.Sum(row => row.MiB):F1} MiB";
        }
        catch (Exception exception) when (IsCacheError(exception))
        {
            CacheStatus.Text = $"Could not read the city cache. {exception.Message}";
        }
    }

    private static bool IsCacheError(Exception exception) => exception is IOException or UnauthorizedAccessException or JsonException;
    private void DetailChanged(object sender, SelectionChangedEventArgs e) { if (ready && !restoringAnalysis) RefreshDashboard(); }
    private void SourceClicked(object sender, RequestNavigateEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception exception) { CacheStatus.Text = exception.Message; }
        e.Handled = true;
    }

    private sealed record CacheRow(City City, DateTimeOffset? FromUtc, DateTimeOffset? ToUtc, double MiB);
}

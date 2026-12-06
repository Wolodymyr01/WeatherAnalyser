using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WeatherAnalyser;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static async Task OptionalArchiveContract()
    {
        var group = WeatherGroup.SolarAndCloud;
        var start = Utc(2024, 2, 29, 0);
        var end = start + 86400;
        var fields = OptionalWeather.Fields(group);
        var hourly = fields.ToDictionary(field => field.ProviderField, field => (object)Enumerable
            .Repeat<float?>(field.Metric == WeatherMetric.SolarEnergy ? 100 : null, 24).ToArray());
        hourly["time"] = Enumerable.Range(0, 24).Select(hour => start + hour * 3600).ToArray();
        var units = fields.ToDictionary(field => field.ProviderField, field => field.SourceUnit);
        string Payload() => JsonSerializer.Serialize(new
        {
            latitude = 52.25, longitude = 21.0, elevation = 100.0, hourly, hourly_units = units
        });
        using var http = new HttpClient(new ArchiveHandler(Payload(), uri =>
        {
            True(uri.Contains("models=era5") && uri.Contains("wind_speed_unit=kmh"), "Optional request pins model and units");
            True(fields.All(field => uri.Contains(field.ProviderField)) && !uri.Contains("temperature_2m"),
                "Optional request sends only its fields");
        }));
        var response = await new OpenMeteoClient(http).DownloadAsync(Warsaw, group, start, end, default);
        Equal(100f, response.Columns[1][0], "Parse irradiance");
        True(float.IsNaN(response.Columns[0][0]), "Null cloud cover stays missing");
        Equal(end, response.EndUtc, "Optional response covers leap day");
        units["shortwave_radiation"] = "MJ/m²";
        using var wrong = JsonDocument.Parse(Payload());
        try
        {
            OpenMeteoClient.ParseOptionalArchive(wrong.RootElement, group, start, end);
            throw new Exception("Wrong optional units were accepted.");
        }
        catch (InvalidDataException) { }
        Near(1.5, OpenMeteoClient.EstimateArchiveCalls(start, start + 14 * 86400, 15), "Published 14-day quota example");
        Near(3, OpenMeteoClient.EstimateArchiveCalls(start, start + 28 * 86400, 15), "Published 28-day quota example");
        Near(1, OpenMeteoClient.EstimateArchiveCalls(start, end, fields.Count), "Minimum request weight");
        Near(29 / 14d, OpenMeteoClient.EstimateArchiveCalls(start + 3600, start + 28 * 86400 + 3600, 10),
            "Quota weights the actual inclusive dates");
    }

    private static void OptionalCalculations()
    {
        var range = new YearRange(2024, 2024);
        var radiation = WeatherGroup.SolarAndCloud;
        var fractionalBoundary = Utc(2024, 1, 31, 19);
        var missingCloud = Utc(2024, 2, 2, 12);
        var kolkata = Fixture(Kolkata, range);
        var solar = OptionalClimate.Calculate(radiation, [kolkata], range, (city, year) =>
        {
            var chunk = city.Chunks[year];
            return OptionalFixture(city.City, radiation, chunk.StartUtc, chunk.EndUtc, (metric, utc) => metric switch
            {
                WeatherMetric.CloudCover when utc == missingCloud => float.NaN,
                WeatherMetric.SolarEnergy when utc == fractionalBoundary => 100,
                WeatherMetric.Sunshine when utc == fractionalBoundary => 1800,
                _ => 0
            });
        });
        OptionalMonth Month(WeatherMetric id, int month) => solar.Series.Single(series => series.Metric == id).Months[month - 1];
        Near(.18, Month(WeatherMetric.SolarEnergy, 1).Value!.Value * 31, "January's share of a half-hour interval");
        Near(.18, Month(WeatherMetric.SolarEnergy, 2).Value!.Value * 29, "February's share conserves the energy");
        Near(.25, Month(WeatherMetric.Sunshine, 1).Value!.Value * 31, "Sunshine seconds allocated and converted to hours");
        Near(.25, Month(WeatherMetric.Sunshine, 2).Value!.Value * 29, "Sunshine duration conserved across month boundary");
        Near(0, Month(WeatherMetric.SolarEnergy, 12).Value!.Value, "Zero solar total is valid");
        var cloud = Month(WeatherMetric.CloudCover, 2);
        Equal(28, cloud.EligibleDays, "Missing cloud sample excludes its leap-year day");
        Equal(new ObservationCount(696, 696, 695), cloud.Observations, "Cloud coverage distinguishes hourly presence and validity");
        Equal(775, Month(WeatherMetric.SolarEnergy, 1).Observations.Expected, "Each January day touches 25 fractional-offset intervals");

        var polar = Fixture(Oslo with { TimeZone = "Arctic/Longyearbyen" }, range);
        var polarSolar = OptionalClimate.Calculate(radiation, [polar], range, (city, year) =>
        {
            var chunk = city.Chunks[year];
            return OptionalFixture(city.City, radiation, chunk.StartUtc, chunk.EndUtc, (_, _) => 0);
        });
        var winterSunshine = polarSolar.Series.Single(series => series.Metric == WeatherMetric.Sunshine).Months[0];
        Near(0, winterSunshine.Value!.Value, "Polar-night sunshine can validly be zero");

        var weather = WeatherGroup.HumidityAndWind;
        var warsaw = Fixture(Warsaw, range);
        var peer = Fixture(London with { TimeZone = Warsaw.TimeZone }, range);
        var missingFirst = Utc(2024, 3, 5, 10);
        var missingSecond = Utc(2024, 3, 6, 10);
        var compared = OptionalClimate.Calculate(weather, [warsaw, peer], range, (city, year) =>
        {
            var chunk = city.Chunks[year];
            return OptionalFixture(city.City, weather, chunk.StartUtc, chunk.EndUtc, (metric, utc) =>
            {
                if (metric == WeatherMetric.WindGust) return utc % 86400 == 43200 ? 40 : 10;
                if (metric != WeatherMetric.Humidity) return 5;
                if (utc == (city.City.Id == Warsaw.Id ? missingFirst : missingSecond)) return float.NaN;
                return utc >= missingSecond - 10 * 3600 && utc < missingSecond + 10 * 3600 ? 100 : 50;
            });
        });
        var humidity = compared.Series.Single(item => item.CityId == Warsaw.Id && item.Metric == WeatherMetric.Humidity).Months[2];
        Equal(30, humidity.EligibleDays, "One incomplete March day excluded");
        Equal(29, humidity.ComparableDays, "Different missing dates reduce the common denominator");
        Equal(new ObservationCount(743, 743, 742), humidity.Observations, "Spring DST expects 23 hours on the shortened day");
        Near(50, humidity.Value!.Value, "Paired summary excludes the other city's missing day");
        var gust = compared.Series.Single(item => item.CityId == Warsaw.Id && item.Metric == WeatherMetric.WindGust);
        Near(40, gust.Months[2].Value!.Value, "Monthly peak gust uses mean daily maximum");
        Equal(745, gust.Months[9].Observations.Expected, "Autumn DST includes the repeated hour");
        True(OptionalClimate.Calculate(weather, [warsaw], range, (_, _) => null).Series.Length == 0,
            "Absent groups have no analytical series");
    }

    private static void LocalisedText()
    {
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("pl-PL");
            Equal("Wilgotność i wiatr", UiText.Get(nameof(WeatherGroup.HumidityAndWind)), "Polish catalogue loads translated string");
            True(UiText.Format("ArchiveEstimateDownload", 2024, 3, 0, 1.5, .15).Contains("1,5"),
                "Message formats numeric values with the current culture");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ja-JP");
            Equal("Humidity & wind", UiText.Get(nameof(WeatherGroup.HumidityAndWind)), "Unsupported language falls back to English");
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
        }
    }

    private static async Task OptionalCacheAndResume(string root)
    {
        var range = new YearRange(2024, 2024);
        var cache = new WeatherCache(root);
        var archive = new OptionalFixtureArchive();
        var baseLoader = new HistoryLoader(archive, cache);
        var loader = new OptionalWeatherLoader(archive, cache);
        var initial = baseLoader.Prepare([Warsaw], range, []);
        var groups = new[] { WeatherGroup.HumidityAndWind, WeatherGroup.SolarAndCloud };
        Equal(3, initial.HttpRequests, "Cold cache needs base data");
        Equal(6, loader.Prepare(initial, groups, default).Requests.Count, "Both optional groups can be planned with the first load");
        var history = await baseLoader.LoadAsync(initial, 100, null, default);
        var stored = baseLoader.Prepare([Warsaw], range, []);
        Equal(0, stored.HttpRequests, "Stored base data needs no API calls");
        var plan = loader.Prepare(stored, groups, default);
        using var cancellation = new CancellationTokenSource();
        archive.OnOptional = () => cancellation.Cancel();
        await loader.LoadAsync(plan, history, 100, null, cancellation.Token);
        Equal(1, archive.OptionalCalls.Count, "Optional transfer stopped after first completed request");
        archive.OnOptional = null;
        var retry = loader.Prepare(stored, groups, default);
        Equal(5, retry.Requests.Count, "Resume excludes completed group interval");
        await loader.LoadAsync(retry, history, 100, null, default);
        Equal(0, loader.Prepare(stored, groups, default).Requests.Count, "Fully cached groups stay offline");
        Equal(3, archive.BaseCalls, "Optional download didn't repeat any base requests");
        Equal(2, loader.Analyse(history, range, null, default).Length, "Both groups available solely from disk");

        var damaged = Path.Combine(root, "era5-v2", Warsaw.Id.ToString(), "2024.1.optional.gz");
        File.WriteAllText(damaged, "damaged");
        var repair = loader.Prepare(stored, groups, default);
        Equal(1, repair.Requests.Count, "Corrupt optional data is replanned independently");
        archive.WrongGrid = true;
        var rejected = await loader.LoadAsync(repair, history, 100, null, default);
        Equal(1, rejected.Failures.Count, "Different grid rejected");
        True(cache.ReadOptional(Warsaw, 2024, WeatherGroup.HumidityAndWind) is null, "Rejected payload isn't published");
        True(cache.Read(Warsaw, 2024) is not null, "Corrupt or rejected optional data leaves base cache usable");
    }

    private static OptionalChunk OptionalFixture(City city, WeatherGroup group, long start, long end,
        Func<WeatherMetric, long, float> value)
    {
        var identity = Chunk(city, start, start + 3600, Sample).Dataset;
        var columns = OptionalWeather.Fields(group).Select(field => Enumerable.Range(0, checked((int)((end - start) / 3600)))
            .Select(index => value(field.Metric, start + index * 3600L)).ToArray()).ToArray();
        return new(group, OptionalWeather.Identity(group, identity.Latitude, identity.Longitude, identity.Elevation), start, columns);
    }

    private static void CheckOptionalDownloads(string root, string screenshots)
    {
        var archive = new OptionalFixtureArchive();
        var range = new YearRange(2024, 2024);
        var cache = new WeatherCache(root);
        foreach (var city in new[] { Warsaw, London, Lisbon })
            foreach (var (year, chunk) in Fixture(city, range).Chunks)
                cache.Store(city, year, chunk, 100);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        archive.Pause = release.Task;
        var window = new MainWindow(root, archive) { Width = 1200, Height = 820, ShowInTaskbar = false };
        window.Show();
        try
        {
            var search = Control<ListBox>(window, "SearchResults");
            Pump(() => search.Items.Count == 3);
            Select(Warsaw);
            Control<ComboBox>(window, "Period").SelectedIndex = 2;
            Control<TextBox>(window, "FirstYear").Text = "2024";
            Control<TextBox>(window, "LastYear").Text = "2024";
            RaiseApplyYears(window);
            var analyse = Control<Button>(window, "AnalyseButton");
            var cached = Control<Button>(window, "AnalyseCachedButton");
            var tabs = Control<TabControl>(window, "DashboardTabs");
            var baseTabCount = tabs.Items.Count;
            var temperature = Control<DataGrid>(window, "TemperatureTable");
            var progress = Control<FrameworkElement>(window, "DownloadProgressPanel");
            var humidity = Control<CheckBox>(window, "HumidityAndWindOption");
            var solar = Control<CheckBox>(window, "SolarAndCloudOption");

            Pump(() => analyse.IsEnabled);
            Click(window, "AnalyseButton");
            Pump(() => temperature.Items.Count == 1);
            Equal(baseTabCount, tabs.Items.Count, "Base-only load shows no optional analysis tabs");
            humidity.IsChecked = true;
            Pump(() => analyse.IsEnabled && Equals(analyse.Content, UiText.Get("DownloadMissing")));
            Equal(baseTabCount, tabs.Items.Count, "Selecting a download does not show analysis controls");
            Click(window, "AnalyseButton");
            Pump(() => archive.EnteredOptional.Task.IsCompleted && analyse.IsEnabled);
            Equal(UiText.Get("AnalyseCachedCities"), analyse.Content, "Primary button identifies cached analysis during a download");
            Equal(Visibility.Collapsed, cached.Visibility, "Expanded sidebar shows a single cached analysis action");
            Equal(Visibility.Visible, progress.Visibility, "Optional download is waiting on the API");
            True(Control<Button>(window, "RemoveButton").IsEnabled, "City selection remains available during download");
            Control<ListBox>(window, "SelectedCities").SelectedIndex = 0;
            Click(window, "RemoveButton");
            Select(London);
            Pump(() => analyse.IsEnabled);
            Click(window, "CollapseSidebarButton");
            Equal(Visibility.Visible, cached.Visibility, "Collapsed sidebar offers cached analysis in the download banner");
            Click(window, "ExpandSidebarButton");
            Click(window, "AnalyseButton");
            Pump(() => Control<Button>(window, "SaveAnalysisButton").IsEnabled && temperature.Items.Count == 1);
            Equal(Visibility.Visible, progress.Visibility, "Cached analysis completes while API remains paused");
            Snapshot(window, Path.Combine(screenshots, "cached-analysis-during-download-light.png"));
            Click(window, "ThemeButton");
            Snapshot(window, Path.Combine(screenshots, "cached-analysis-during-download-dark.png"));
            Click(window, "ThemeButton");
            var optionalPills = Control<WrapPanel>(window, "OptionalGroupPills");
            Equal(0, optionalPills.Children.Count, "A different cached city still has no optional sub-view");
            release.SetResult();
            Pump(() => progress.Visibility == Visibility.Collapsed && cached.IsEnabled);
            Equal(0, optionalPills.Children.Count, "Completing the old download does not replace newer results");
            Equal(0, archive.BaseCalls, "Only missing optional data is requested for cached cities");

            Control<ListBox>(window, "SelectedCities").SelectedIndex = 0;
            Click(window, "RemoveButton");
            Select(Warsaw);
            Pump(() => analyse.IsEnabled && Equals(analyse.Content, UiText.Get("AnalyseCities")));
            Click(window, "AnalyseButton");
            Pump(() => optionalPills.Children.Count == 1);
            window.SelectOptionalGroup(WeatherGroup.HumidityAndWind);
            window.Width = 1000;
            window.Height = 720;
            Snapshot(window, Path.Combine(screenshots, "optional-humidity-light.png"));
            var lightChart = FindVisual<ChartView>(Control<ContentControl>(window, "OptionalGroupHost"));
            var lightColor = ((SolidColorBrush)lightChart.Model!.Series[0].Color).Color;
            Click(window, "ThemeButton");
            Snapshot(window, Path.Combine(screenshots, "optional-humidity-dark.png"));
            var darkChart = FindVisual<ChartView>(Control<ContentControl>(window, "OptionalGroupHost"));
            True(lightColor != ((SolidColorBrush)darkChart.Model!.Series[0].Color).Color,
                "Optional chart picks up the shared city palette on a theme change");

            Select(London);
            Select(Lisbon);
            Select(Oslo with { Name = "Oslo and the surrounding municipality", Region = "Eastern Norway" });
            solar.IsChecked = true;
            Pump(() => analyse.IsEnabled && !cached.IsEnabled);
            Click(window, "AnalyseButton");
            Pump(() => optionalPills.Children.Count == 2 && progress.Visibility == Visibility.Collapsed);
            Equal(3, archive.BaseCalls, "Cold city downloads its base and selected optional groups in one operation");
            window.SelectOptionalGroup(WeatherGroup.SolarAndCloud);
            window.Width = 1270;
            window.Height = 900;
            Snapshot(window, Path.Combine(screenshots, "optional-solar-dark.png"));
            Click(window, "ThemeButton");
            Snapshot(window, Path.Combine(screenshots, "optional-solar-light.png"));
        }
        finally { window.Close(); }

        var saved = AnalysisStore.Read(Path.Combine(root, "last-analysis.weatheranalysis"));
        Equal(WeatherGroup.SolarAndCloud, saved.OptionalTab, "Selected optional view persists by group ID");
        True(saved.Optional?.Length == 2 && saved.OptionalMetrics?.Contains(WeatherMetric.CloudCover) == true,
            "Optional data and metric IDs are saved for offline restoration");
        var requests = archive.OptionalCalls.Count;
        var reopened = new MainWindow(root, archive) { ShowInTaskbar = false };
        reopened.Show();
        try
        {
            var pills = Control<WrapPanel>(reopened, "OptionalGroupPills");
            Pump(() => pills.Children.OfType<RadioButton>().Any(r => r.IsChecked == true && Equals(r.Content, UiText.Get(nameof(WeatherGroup.SolarAndCloud)))));
            Equal(requests, archive.OptionalCalls.Count, "Restoration uses saved optional results without downloading");
        }
        finally { reopened.Close(); }

        void Select(City city)
        {
            var search = Control<ListBox>(window, "SearchResults");
            search.ItemsSource = new[] { new MainWindow.CityResult(city, "Cached") };
            search.SelectedIndex = 0;
            Click(window, "AddButton");
        }
    }

    private sealed class OptionalFixtureArchive : IWeatherArchive, IOptionalWeatherArchive
    {
        internal int BaseCalls { get; private set; }
        internal List<OptionalDownload> OptionalCalls { get; } = [];
        internal Task? Pause { get; set; }
        internal TaskCompletionSource EnteredOptional { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Action? OnOptional { get; set; }
        internal bool WrongGrid { get; set; }

        public Task<ArchiveChunk> DownloadAsync(City city, long start, long end, CancellationToken token)
        {
            BaseCalls++;
            return Task.FromResult(Chunk(city, start, end, Sample));
        }

        public async Task<OptionalChunk> DownloadAsync(City city, WeatherGroup group, long start, long end, CancellationToken token)
        {
            EnteredOptional.TrySetResult();
            if (Pause is { } paused) await paused.WaitAsync(token);
            OptionalCalls.Add(new(city, group, DateTimeOffset.FromUnixTimeSeconds(start).Year, start, end));
            OnOptional?.Invoke();
            var result = OptionalFixture(city, group, start, end, (metric, utc) => metric switch
            {
                WeatherMetric.Humidity => 44 + (utc / 86400 + city.Id) % 46,
                WeatherMetric.CloudCover => 32 + (utc / 86400 + city.Id) % 54,
                WeatherMetric.SolarEnergy => 70 + (utc / 86400 + city.Id) % 20,
                WeatherMetric.Sunshine => 30,
                _ => 10
            });
            return WrongGrid ? result with { Dataset = result.Dataset with { Latitude = 0 } } : result;
        }
    }
}

using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using WeatherAnalyser;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static void CoverageContracts()
    {
        var range = new YearRange(2025, 2025);
        var eve = new LocalWindow(new(17, 0), new(19, 0));
        var fixture = Fixture(Warsaw, range, utc => utc == Utc(2025, 7, 2, 15)
            ? Sample(utc) with { Temperature = float.NaN, Rain = float.NaN, Code = -1 }
            : Sample(utc));
        var missing = fixture.Chunks.ToDictionary();
        var year = missing[2025];
        missing[2025] = year with { StartUtc = year.StartUtc + 3600, Hours = year.Hours[1..] };
        var climate = ClimateAnalysis.Calculate(fixture with { Chunks = missing }, range, eve);
        var january = climate.Months[0].Coverage!.Single().Observations;
        Equal(new ObservationCount(744, 743, 743), january.WeatherCode, "An absent timestamp reduces observed coverage");
        Equal(new ObservationCount(744, 743, 743), january.Rain, "Missing accumulation has its own coverage");
        True(double.IsNaN(climate.Months[0].Precipitation[0].Rain), "Do not publish an incomplete precipitation total");
        var july = climate.Months[6].Coverage!.Single().Observations;
        Equal(new ObservationCount(62, 62, 61), july.Temperature, "NaN preserves timestamp coverage");
        Equal(new ObservationCount(744, 744, 743), july.Rain, "Rain validity is independent");
        Equal(new ObservationCount(744, 744, 744), july.Snowfall, "Zero snow is valid");
        Equal(new ObservationCount(744, 744, 743), july.WeatherCode, "Missing weather code is independent");

        var repeated = new LocalWindow(new(2, 0), new(3, 0));
        var dst = ClimateAnalysis.Calculate(fixture, range, repeated);
        Equal(new ObservationCount(30, 30, 30), dst.Months[2].Coverage!.Single().Observations.Temperature, "Spring gap");
        Equal(new ObservationCount(32, 32, 32), dst.Months[9].Coverage!.Single().Observations.Temperature, "Autumn fold");
        var fractional = ClimateAnalysis.Calculate(Fixture(Kolkata, range), range, eve);
        Equal(new ObservationCount(745, 745, 745), fractional.Months[0].Coverage!.Single().Observations.Rain,
            "Fractional overlap credits both local months with an interval");
    }

    private static void FlexiblePeriods()
    {
        var requested = new YearRange(1996, 2025);
        var available = new YearRange(1997, 2025);
        Equal<YearRange?>(available, HistoryLoader.CommonRange([Fixture(Warsaw, requested), Fixture(London, available)], requested),
            "Use all 29 common years");
        var full = Fixture(Warsaw, requested);
        var separated = full.Chunks.Where(pair => pair.Key is >= 1996 and <= 2000 or >= 2018 and <= 2022).ToDictionary();
        Equal<YearRange?>(new YearRange(2019, 2021), HistoryLoader.CommonRange([full with { Chunks = separated }], requested),
            "Choose latest equal-length run");
        Equal<YearRange?>(null, HistoryLoader.CommonRange([Fixture(Warsaw, new(2000, 2000)), Fixture(London, new(2002, 2002))],
            new(2000, 2002)), "No common year");
        Equal(2024, HistoryLoader.LatestSupportedYear(new(2026, 1, 7, 0, 0, 0, TimeSpan.Zero)), "Lag excludes boundary year");
        Equal(2025, HistoryLoader.LatestSupportedYear(new(2026, 1, 8, 0, 0, 0, TimeSpan.Zero)), "Lag boundary is inclusive");
    }

    private static void VersionedCache(string root)
    {
        var range = new YearRange(1941, 1941);
        var fixture = Fixture(Warsaw, range);
        var legacy = Path.Combine(root, "era5-v1", Warsaw.Id.ToString());
        Directory.CreateDirectory(legacy);
        File.WriteAllText(Path.Combine(legacy, "city.json"), JsonSerializer.Serialize(Warsaw));
        foreach (var (year, chunk) in fixture.Chunks) WriteLegacyChunk(Path.Combine(legacy, $"{year}.hours.gz"), chunk);
        var legacyFile = Path.Combine(legacy, "1941.hours.gz");
        var legacyBytes = File.ReadAllBytes(legacyFile);
        var errors = new List<Exception>();
        var archive = new FakeArchive { FailAfter = 0 };
        var cache = new WeatherCache(root, (_, _, error) => errors.Add(error));
        var loader = new HistoryLoader(archive, cache);
        var plan = loader.Prepare([Warsaw], range, []);
        Equal<YearRange?>(range, plan.CachedRange, "Read v1 offline at first complete supported year");
        Equal(0, plan.HttpRequests, "Compatible legacy chunks need no requests");
        var chunk1941 = fixture.Chunks[1941];
        var identity = chunk1941.Dataset;
        cache.Store(Warsaw, 1941, chunk1941, 100);
        Equal(identity, cache.Read(Warsaw, 1941)!.Dataset, "Identity round trips through v2");
        var currentFile = Path.Combine(root, "era5-v2", Warsaw.Id.ToString(), "1941.hours.gz");
        var original = File.ReadAllBytes(currentFile);
        try
        {
            cache.Store(Warsaw, 1941, chunk1941 with { Identity = identity with { Schema = 99 } }, 100);
            throw new Exception("Incompatible schema was written");
        }
        catch (InvalidDataException) { }
        True(original.SequenceEqual(File.ReadAllBytes(currentFile)), "A rejected replacement preserves the previous v2 file");
        using (var locked = new FileStream(currentFile, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try
            {
                cache.Store(Warsaw, 1941, chunk1941, 100);
                throw new Exception("Locked file unexpectedly replaced");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        True(original.SequenceEqual(File.ReadAllBytes(currentFile)), "A failed atomic replacement preserves the original");
        Equal(0, Directory.GetFiles(Path.GetDirectoryName(currentFile)!, "*.tmp").Length, "Failed write cleans temporary file");
        File.WriteAllBytes(currentFile, original[..^4]);
        Equal(identity, cache.Read(Warsaw, 1941)!.Dataset, "Truncated v2 falls back to validated v1");
        Equal(1, errors.Count, "Log corrupt chunk once");
        True(legacyBytes.SequenceEqual(File.ReadAllBytes(legacyFile)), "v1 remains intact");
        var shifted = fixture.Chunks.ToDictionary();
        shifted[1942] = shifted[1942] with { Longitude = shifted[1942].Longitude + .25 };
        Equal<YearRange?>(null, HistoryLoader.CommonRange([fixture with { Chunks = shifted }], range),
            "A grid change disqualifies a year that depends on a boundary chunk");
    }

    private static void WriteLegacyChunk(string path, ArchiveChunk chunk)
    {
        using var gzip = new GZipStream(File.Create(path), CompressionLevel.Fastest);
        using var writer = new BinaryWriter(gzip);
        writer.Write(1);
        writer.Write(chunk.StartUtc);
        writer.Write(chunk.Hours.Length);
        writer.Write(chunk.Latitude);
        writer.Write(chunk.Longitude);
        writer.Write(chunk.Elevation);
        foreach (var hour in chunk.Hours)
        {
            writer.Write(hour.Temperature);
            writer.Write(hour.Precipitation);
            writer.Write(hour.Rain);
            writer.Write(hour.Snow);
            writer.Write(hour.Code);
        }
    }

    private static void SavedFormats(string root)
    {
        Directory.CreateDirectory(root);
        var range = new YearRange(2024, 2024);
        var climate = ClimateAnalysis.Calculate(Fixture(Warsaw, range), range, new(default, default, AllDay: true));
        var legacy = climate with { Dataset = null, Months = climate.Months.Select(month => month with { Coverage = null }).ToArray() };
        var requested = new YearRange(2005, 2024);
        var analysis = new SavedAnalysis(requested, range, new(default, default, AllDay: true), [legacy], 0, null,
            0, TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 1, 36);
        var path = Path.Combine(root, "legacy.weatheranalysis");
        using (var stream = new GZipStream(File.Create(path), CompressionLevel.Fastest))
        {
            var options = new JsonSerializerOptions
            {
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
            };
            JsonSerializer.Serialize(stream, new { Version = 1, Analysis = analysis }, options);
        }
        var result = AnalysisStore.Read(path);
        Equal(requested, result.Requested, "v1 saved analysis keeps original requested years");
        True(result.Cities.Single().Months[0].Coverage is null, "Do not invent observation counts for v1 saved analysis");
        True(result.Trend is null, "Legacy files use default trend settings");
        var trends = new TrendSettings(TemperatureMeasure.Maximum, ClimateSeason.Winter, range, 7);
        AnalysisStore.Save(path, result with { Trend = trends });
        Equal(trends, AnalysisStore.Read(path).Trend, "Trend settings survive saving and loading offline");
    }

    private static void RequestLifetime()
    {
        var requests = new LatestRequest();
        using var lifetime = new CancellationTokenSource();
        using var old = requests.Start(lifetime.Token);
        using var current = requests.Start(lifetime.Token);
        True(old.IsCancellationRequested && !requests.CanPublish(old), "Superseded work cannot publish");
        requests.Finish(old);
        True(requests.CanPublish(current), "Superseded work cannot clear a newer request");
        lifetime.Cancel();
        True(!requests.CanPublish(current), "Closing the window prevents publication");
        requests.Finish(current);
    }

    private static void LogFiles(string root)
    {
        using (var factory = DesktopLogging.Create(root, fileSizeLimit: 350, fileCount: 3))
        {
            var logger = factory.CreateLogger("Checks");
            for (var index = 0; index < 12; index++) logger.LogInformation("Log record {Index} {Padding}", index, new string('x', 350));
            logger.RecordFailure("File check", new IOException("private-file-name"));
        }
        var files = Directory.GetFiles(root, "*.jsonl");
        Equal(3, files.Length, "File size rolls and retention prunes older files");
        var text = string.Join("\n", files.Select(File.ReadAllText));
        True(text.Contains("File check") && text.Contains("System.IO.IOException") && !text.Contains("private-file-name"),
            "Flush on disposal and record safe error details");
        var unavailable = Path.Combine(root, "not-a-directory");
        File.WriteAllText(unavailable, "");
        using var fallback = DesktopLogging.Create(unavailable);
        fallback.CreateLogger("Checks").LogInformation("Continue with unavailable directory");
    }

    private static void CheckPeriodAndHandlerRecovery(string root, string screenshots)
    {
        var range = new YearRange(2024, 2024);
        var cache = new WeatherCache(root);
        foreach (var (year, chunk) in Fixture(Warsaw, range).Chunks) cache.Store(Warsaw, year, chunk, 100);
        using var factory = DesktopLogging.Create(Path.Combine(root, "logs"));
        var archive = new UnexpectedArchive();
        var window = new MainWindow(root, archive, factory.CreateLogger<MainWindow>()) { ShowInTaskbar = false };
        window.Show();
        try
        {
            Pump(() => Control<ListBox>(window, "SearchResults").Items.Count == 1);
            Click(window, "AddButton");
            Control<ComboBox>(window, "Period").SelectedIndex = 2;
            Control<TextBox>(window, "FirstYear").Text = "2024";
            Control<TextBox>(window, "LastYear").Text = "1940";
            RaiseApplyYears(window);
            True(Control<TextBlock>(window, "PeriodError").Text.Contains("ordered range"), "Invalid custom range has inline feedback");
            Control<TextBox>(window, "LastYear").Text = "2025";
            RaiseApplyYears(window);
            var analyse = Control<Button>(window, "AnalyseButton");
            var status = Control<TextBlock>(window, "Status");
            Pump(() => analyse.IsEnabled);
            Click(window, "AnalyseButton");
            Pump(() => archive.Attempts == 1 && analyse.IsEnabled && status.Text.Contains("operation failed"));
            True(window.IsVisible, "A synchronous archive fault leaves desktop open");
            Click(window, "AnalyseButton");
            Pump(() => archive.Attempts == 2 && analyse.IsEnabled && status.Text.Contains("operation failed"));
            True(window.IsVisible, "An asynchronous archive fault leaves desktop open");
            Control<TextBox>(window, "LastYear").Text = "2024";
            RaiseApplyYears(window);
            Pump(() => analyse.IsEnabled && Control<TextBlock>(window, "ArchiveEstimate").Text.Contains("0 HTTP requests"));
            Click(window, "AnalyseButton");
            Pump(() => Control<DataGrid>(window, "TemperatureTable").Items.Count == 1 && Control<Button>(window, "SaveAnalysisButton").IsEnabled);
            Equal(2, archive.Attempts, "A new period uses the cache after failed downloads");
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Control<FrameworkElement>(window, "CustomPeriodPanel").BringIntoView();
            Snapshot(window, Path.Combine(screenshots, "custom-period-light.png"));
            Click(window, "ThemeButton");
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Control<FrameworkElement>(window, "CustomPeriodPanel").BringIntoView();
            Snapshot(window, Path.Combine(screenshots, "custom-period-dark.png"));
        }
        finally { window.Close(); }
        var saved = AnalysisStore.Read(Path.Combine(root, "last-analysis.weatheranalysis"));
        Equal(range, saved.Requested, "Save and read a one-year custom period");
        True(saved.CustomPeriod && saved.Cities.Single().Months[0].Coverage is not null, "Persist custom period and coverage");
        var reopened = new MainWindow(root, archive, factory.CreateLogger<MainWindow>()) { ShowInTaskbar = false };
        reopened.Show();
        try
        {
            Pump(() => Control<DataGrid>(reopened, "TemperatureTable").Items.Count == 1);
            Equal(2, Control<ComboBox>(reopened, "Period").SelectedIndex, "Reopen a custom period");
            Equal("2024", Control<TextBox>(reopened, "FirstYear").Text, "Restore exact first year");
            Equal("2024", Control<TextBox>(reopened, "LastYear").Text, "Restore exact last year");
            Equal(2, archive.Attempts, "Reopen a custom analysis without a network request");
        }
        finally { reopened.Close(); }
        factory.Dispose();
        var log = string.Join("\n", Directory.GetFiles(Path.Combine(root, "logs"), "*.jsonl").Select(File.ReadAllText));
        Equal(2, log.Split('\n').Count(line => line.Contains("AnalyseClicked") && line.Contains("ApplicationException")),
            "Log each unexpected event error once");
    }

    private static void RaiseApplyYears(MainWindow window) =>
        Control<Button>(window, "ApplyYearsButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private sealed class UnexpectedArchive : IWeatherArchive
    {
        private int attempts;
        public int Attempts => Volatile.Read(ref attempts);

        public Task<ArchiveChunk> DownloadAsync(City city, long start, long end, CancellationToken token)
        {
            if (Interlocked.Increment(ref attempts) == 1) throw new ApplicationException("Synchronous archive test failure.");
            return ThrowAsync(token);
        }

        private static async Task<ArchiveChunk> ThrowAsync(CancellationToken token)
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            throw new ApplicationException("Asynchronous archive test failure.");
        }
    }
}

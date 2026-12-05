using System.IO;
using System.Windows;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace WeatherAnalyser;

public partial class App : Application
{
    private static readonly (string Key, string Light, string Dark)[] Palette =
    [
        ("Background", "#ECF2F7", "#10161D"),
        ("Surface", "#FFFFFF", "#1B232D"),
        ("ControlSurface", "#F2F6FA", "#263342"),
        ("Header", "#112A40", "#0B1723"),
        ("Ink", "#172D43", "#E5EDF6"),
        ("Muted", "#4E657B", "#A9BDCF"),
        ("Border", "#D6E0EA", "#3B4D60"),
        ("Accent", "#235D88", "#255D88"),
        ("Focus", "#3979A8", "#81BCE6"),
        ("ChartGrid", "#DFE7EF", "#384B5D"),
        ("ChartSelection", "#EAF3FA", "#233C51")
    ];

    internal void ApplyAppearance(bool dark)
    {
#pragma warning disable WPF0001 // Use the Fluent templates for standard controls and their popups.
        ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        foreach (var (key, light, night) in Palette)
            Resources[key] = ChartView.FrozenBrush(dark ? night : light);
    }

    private readonly Mutex instance = new(false, @"Local\WeatherAnalyser.Desktop");
    private readonly bool showStartupWindow;
    private bool ownsMutex;
    private ILoggerFactory loggerFactory = NullLoggerFactory.Instance;
    internal ILogger<T> Logger<T>() => loggerFactory.CreateLogger<T>();

    public App() : this(true) { }

    internal App(bool showStartupWindow) => this.showStartupWindow = showStartupWindow;

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!showStartupWindow)
        {
            base.OnStartup(e);
            return;
        }

        try { ownsMutex = instance.WaitOne(0); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex)
        {
            MessageBox.Show("WeatherAnalyser is already open.", "WeatherAnalyser");
            Shutdown();
            return;
        }
        loggerFactory = DesktopLogging.Create(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WeatherAnalyser", "Logs"));
        Logger<App>().LogInformation("WeatherAnalyser started ({Version})", typeof(App).Assembly.GetName().Version);
        base.OnStartup(e);
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Logger<App>().LogInformation("WeatherAnalyser exiting with code {ExitCode}", e.ApplicationExitCode);
            loggerFactory.Dispose();
        }
        finally
        {
            if (ownsMutex) instance.ReleaseMutex();
            instance.Dispose();
            base.OnExit(e);
        }
    }
}

using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private const string AnalysisFilter = "WeatherAnalyser analysis (*.weatheranalysis)|*.weatheranalysis";
    private readonly string lastAnalysisPath;
    private SavedAnalysis? latestAnalysis;
    private YearRange? displayedRange;
    private YearRange displayedRequested;
    private LocalWindow displayedWindow;
    private bool restoringAnalysis;
    private bool analysisFileBusy;

    internal static Rect StartupBounds(Rect workArea, Size intended)
    {
        var width = Math.Min(intended.Width, workArea.Width);
        var height = Math.Min(intended.Height, workArea.Height);
        return new Rect(workArea.Left + (workArea.Width - width) / 2,
            workArea.Top + (workArea.Height - height) / 2, width, height);
    }

    private void FitStartupWindow()
    {
        var bounds = StartupBounds(SystemParameters.WorkArea, new Size(Width, Height));
        MinWidth = Math.Min(MinWidth, bounds.Width);
        MinHeight = Math.Min(MinHeight, bounds.Height);
        Width = bounds.Width;
        Height = bounds.Height;
        Left = bounds.Left;
        Top = bounds.Top;
    }

    private void RememberAnalysis()
    {
        if (displayedRange is not { } range || climate.Length == 0) return;
        latestAnalysis = new SavedAnalysis(displayedRequested, range, displayedWindow, climate,
            MonthPicker.SelectedIndex, (Baseline.SelectedItem as City)?.Id, threshold,
            SelectedTemperature(ThresholdMeasure.SelectedIndex), SelectedTemperature(DistributionMeasure.SelectedIndex),
            SelectedTemperature(TemperatureTableMeasure.SelectedIndex), DashboardTabs.SelectedIndex, firstSegment, lastSegment,
            CurrentProbabilitySettings());
    }

    private static TemperatureMeasure SelectedTemperature(int index) =>
        index is >= 0 and <= 2 ? (TemperatureMeasure)index : TemperatureMeasure.Mean;

    private void UpdateAnalysisButtons()
    {
        SaveAnalysisButton.IsEnabled = climate.Length > 0 && !analysisFileBusy && loading is null;
        LoadAnalysisButton.IsEnabled = !analysisFileBusy && loading is null;
    }

    private void PersistLastAnalysis()
    {
        RememberAnalysis();
        if (latestAnalysis is not { } analysis) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lastAnalysisPath)!);
            AnalysisStore.Save(lastAnalysisPath, analysis);
        }
        catch (Exception exception) when (IsCacheError(exception) || exception is InvalidDataException)
        {
            MessageBox.Show(this, $"The most recent analysis could not be saved. {exception.Message}", "WeatherAnalyser");
        }
    }

    private async void SaveAnalysisClicked(object sender, RoutedEventArgs e)
    {
        RememberAnalysis();
        if (climate.Length == 0 || latestAnalysis is not { } analysis) return;
        var dialog = new SaveFileDialog { Filter = AnalysisFilter, DefaultExt = ".weatheranalysis", FileName = "Weather analysis" };
        if (dialog.ShowDialog(this) != true) return;
        analysisFileBusy = true;
        UpdateAnalysisButtons();
        try
        {
            await Task.Run(() => AnalysisStore.Save(dialog.FileName, analysis));
            if (!lifetime.IsCancellationRequested) Status.Text = $"Saved {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception exception) when (IsCacheError(exception) || exception is InvalidDataException)
        {
            Status.Text = $"Could not save the analysis. {exception.Message}";
        }
        finally
        {
            analysisFileBusy = false;
            UpdateAnalysisButtons();
        }
    }

    private async void LoadAnalysisClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = AnalysisFilter };
        if (dialog.ShowDialog(this) == true) await LoadAnalysisFileAsync(dialog.FileName);
    }

    private Task RestoreLastAnalysisAsync() => File.Exists(lastAnalysisPath)
        ? LoadAnalysisFileAsync(lastAnalysisPath, automatic: true) : Task.CompletedTask;

    internal async Task LoadAnalysisFileAsync(string path, bool automatic = false)
    {
        analysisFileBusy = true;
        UpdateAnalysisButtons();
        try
        {
            var analysis = await Task.Run(() => AnalysisStore.Read(path));
            if (lifetime.IsCancellationRequested || automatic && selected.Count > 0 || loading is not null) return;
            RestoreAnalysis(analysis);
            _ = RefreshPlanAsync();
        }
        catch (Exception exception) when (IsCacheError(exception) || exception is InvalidDataException)
        {
            Status.Text = $"Could not restore the analysis. {exception.Message}";
        }
        finally
        {
            analysisFileBusy = false;
            UpdateAnalysisButtons();
        }
    }

    private void RestoreAnalysis(SavedAnalysis analysis)
    {
        restoringAnalysis = true;
        try
        {
            calculating?.Cancel();
            history = null;
            session = [];
            selected.Clear();
            foreach (var city in analysis.Cities) selected.Add(city.City);
            SelectedLabel.Text = $"Selected cities · {selected.Count} of 4";
            RemoveButton.IsEnabled = true;
            Baseline.ItemsSource = selected.ToArray();
            Baseline.SelectedItem = selected.FirstOrDefault(city => city.Id == analysis.BaselineId) ?? selected.First();
            Period.SelectedIndex = analysis.Requested.Count == 20 ? 1 : 0;
            MonthPicker.SelectedIndex = Math.Clamp(analysis.Month, 0, 11);
            TemperatureTableMeasure.SelectedIndex = (int)SelectedTemperature((int)analysis.TableMeasure);
            ThresholdMeasure.SelectedIndex = (int)SelectedTemperature((int)analysis.ThresholdMeasure);
            DistributionMeasure.SelectedIndex = (int)SelectedTemperature((int)analysis.DistributionMeasure);
            DashboardTabs.SelectedIndex = Math.Clamp(analysis.Tab, 0, DashboardTabs.Items.Count - 1);
            firstSegment = Math.Clamp(analysis.FirstSegment, 1, 36);
            lastSegment = Math.Clamp(analysis.LastSegment, firstSegment, 36);
            window = displayedWindow = analysis.Window;
            AllDay.IsChecked = window.AllDay;
            StartTime.Text = window.AllDay ? "17:00" : window.Start.ToString("HH':'mm", CultureInfo.InvariantCulture);
            EndTime.Text = window.AllDay ? "19:00" : window.End.ToString("HH':'mm", CultureInfo.InvariantCulture);
            threshold = analysis.Threshold;
            RestoreProbabilitySettings(analysis.Probability);
            ThresholdValue.Text = threshold.ToString("G", CultureInfo.CurrentCulture);
            ThresholdError.Text = "";
            displayedRange = analysis.Available;
            displayedRequested = analysis.Requested;
            climate = analysis.Cities;
            CoverageStatus.Text = $"ERA5 · {analysis.Available} · Temperature {window}";
            Status.Text = "Restored saved analysis from disk.";
        }
        finally
        {
            restoringAnalysis = false;
        }
        RefreshDashboard();
        RememberAnalysis();
    }

    private async Task RecalculateSavedWindowAsync(YearRange range, LocalWindow requestedWindow)
    {
        if (analysisFileBusy || lifetime.IsCancellationRequested) return;
        var cities = selected.ToArray();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        calculating?.Cancel();
        calculating = operation;
        Status.Text = "Checking saved years in the local archive…";
        try
        {
            var plan = await Task.Run(() => loader.Prepare(cities, range, [], operation.Token));
            if (operation.IsCancellationRequested) return;
            if (plan.CachedRange != range)
            {
                Status.Text = "The saved years are no longer fully cached. Choose Analyse cities to download coverage for a new window.";
                return;
            }
            var cached = await Task.Run(() => loader.LoadAsync(plan, limit, null, operation.Token, allowDownload: false));
            if (operation.IsCancellationRequested) return;
            history = cached with { Requested = displayedRequested };
            session = cached.Histories;
            window = requestedWindow;
            calculating = null;
            await CalculateAsync();
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception exception) when (IsCacheError(exception))
        {
            Status.Text = $"Could not access the cached data. {exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(calculating, operation)) calculating = null;
        }
    }
}

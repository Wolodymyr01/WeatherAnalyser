using System.Globalization;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using Microsoft.Extensions.Logging;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private const string AnalysisFilter = "WeatherAnalyser analysis (*.weatheranalysis)|*.weatheranalysis";
    private const string ExportFilter =
        "Excel workbook (*.xlsx)|*.xlsx|CSV table (*.csv)|*.csv|Analysis manifest (*.manifest.json)|*.manifest.json|Chart vector (*.svg)|*.svg|High-DPI image (*.png)|*.png";
    private readonly string lastAnalysisPath;
    private SavedAnalysis? latestAnalysis;
    private YearRange? displayedRange;
    private YearRange displayedRequested;
    private LocalWindow displayedWindow;
    private bool displayedCustomPeriod;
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
        var activeGroup = ActiveOptionalGroup;
        var comfort = ComfortForAnalysis(range);
        latestAnalysis = new SavedAnalysis(displayedRequested, range, displayedWindow, climate,
            MonthPicker.SelectedIndex, (Baseline.SelectedItem as City)?.Id, threshold,
            SelectedTemperature(ThresholdMeasure.SelectedIndex), SelectedTemperature(DistributionMeasure.SelectedIndex),
            SelectedTemperature(TemperatureTableMeasure.SelectedIndex),
            activeGroup is null ? DashboardTabs.SelectedIndex : 0, firstSegment, lastSegment,
            CurrentProbabilitySettings(), displayedCustomPeriod, trendSettings.IsValid(range) ? trendSettings : null,
            optionalClimate, activeGroup, optionalSelection.Values.ToArray(),
            comfort, ComfortSharesBaseSnapshot: comfort is not null);
    }

    private static TemperatureMeasure SelectedTemperature(int index) =>
        index is >= 0 and <= 2 ? (TemperatureMeasure)index : TemperatureMeasure.Mean;

    private void UpdateAnalysisButtons()
    {
        SaveAnalysisButton.IsEnabled = climate.Length > 0 && !analysisFileBusy;
        ExportAnalysisButton.IsEnabled = (climate.Length > 0 || bulkRankingCities.Length > 0) && !analysisFileBusy;
        LoadAnalysisButton.IsEnabled = !analysisFileBusy;
    }

    private async void ExportAnalysisClicked(object sender, RoutedEventArgs e)
    {
        try { await ExportAnalysisAsync(); }
        catch (Exception exception) { EventFailed("ExportAnalysisClicked", exception, Status); }
    }

    private (FrameworkElement? Visual, ChartView? Chart, string Title, string Subtitle) ResolveActiveExportVisual()
    {
        if (CachePanel.Visibility == Visibility.Visible || ReferenceEquals(DashboardTabs.SelectedItem, HelpTab))
            return (null, null, "", "");

        var subtitle = displayedRange is { } rng ? $"{FormatYearRange(rng)} · {FormatWindow(displayedWindow)}" : "";
        var tab = DashboardTabs.SelectedItem;

        if (ReferenceEquals(tab, TemperatureTab))
            return (MeanChart.Model is not null ? MeanChart : null, MeanChart.Model is not null ? MeanChart : null, UiText.Get("MeanDailyTemp"), subtitle);

        if (ReferenceEquals(tab, PrecipitationTab))
        {
            if (PrecipitationModeButton.IsChecked == true)
                return (RainChart.Model is not null ? RainChart : null, RainChart.Model is not null ? RainChart : null, UiText.Get("Rain"), subtitle);
            if (WeatherTypesModeButton.IsChecked == true)
                return (ConditionsChart.Model is not null ? ConditionsChart : null, ConditionsChart.Model is not null ? ConditionsChart : null, UiText.Get("SubWeatherTypes"), subtitle);
            if (ActiveOptionalGroup is { } group && optionalViews.TryGetValue(group, out var optView) && optView.Chart.Model is not null)
                return (optView.Chart, optView.Chart, UiText.Get(group.ToString()), subtitle);
            return (null, null, "", subtitle);
        }

        if (ReferenceEquals(tab, RiskTab))
        {
            if (RiskThresholdsMode.IsChecked == true)
                return (MonthlyThresholdChart.Model is not null ? MonthlyThresholdChart : null, MonthlyThresholdChart.Model is not null ? MonthlyThresholdChart : null, UiText.Get("SubThresholds"), subtitle);
            if (RiskProbabilitiesMode.IsChecked == true)
            {
                if (EmpiricalProbabilityMode.IsChecked == true)
                    return (EmpiricalProbabilityChart.Model is not null ? EmpiricalProbabilityChart : null, EmpiricalProbabilityChart.Model is not null ? EmpiricalProbabilityChart : null, UiText.Get("Empirical"), subtitle);
                if (BacktestProbabilityMode.IsChecked == true)
                    return (CalibrationChart.Model is not null ? CalibrationChart : null, CalibrationChart.Model is not null ? CalibrationChart : null, UiText.Get("Backtest"), subtitle);
                return (ProbabilityDayChart.Model is not null ? ProbabilityDayChart : null, ProbabilityDayChart.Model is not null ? ProbabilityDayChart : null, UiText.Get("SubProbabilities"), subtitle);
            }
            if (RiskExtremesMode.IsChecked == true)
                return (ExtremeChart.Model is not null ? ExtremeChart : null, ExtremeChart.Model is not null ? ExtremeChart : null, UiText.Get("ExtremesTab"), subtitle);
            return (null, null, "", subtitle);
        }

        if (ReferenceEquals(tab, StatisticsTab))
        {
            if (CorrelationModeButton.IsChecked == true)
                return (CorrelationLagChart.Model is not null ? CorrelationLagChart : null, CorrelationLagChart.Model is not null ? CorrelationLagChart : null, UiText.Get("CrossCorrTitle"), CorrelationSummary.Text);
            if (DistributionsModeButton.IsChecked == true)
                return (HistogramChart.Model is not null ? HistogramChart : null, HistogramChart.Model is not null ? HistogramChart : null, DistributionTitle.Text, subtitle);
            if (TrendsModeButton.IsChecked == true)
                return (TrendChart.Model is not null ? TrendChart : null, TrendChart.Model is not null ? TrendChart : null, UiText.Get("SubTrends"), TrendStatus.Text);
            return (null, null, "", subtitle);
        }

        if (ReferenceEquals(tab, RankingsTab) && ExploreMetricsMode.IsChecked == true && bulkRankingCities.Length > 0)
            return (BulkMap, null, UiText.Get("TabExploreRank"), rankingCaption ?? subtitle);

        if (ReferenceEquals(tab, TravelComfortTab) && ComfortComparisonMode.IsChecked == true && ComfortChart.Model is not null)
            return (ComfortChart, ComfortChart, UiText.Get("SubComfortProfile"), subtitle);

        return (null, null, "", subtitle);
    }

    private static string BuildExportFilter(bool hasTable, bool hasManifest, bool hasPng, bool hasSvg)
    {
        var parts = new List<string>();
        if (hasTable)
        {
            parts.Add("Excel workbook (*.xlsx)|*.xlsx");
            parts.Add("CSV table (*.csv)|*.csv");
        }
        if (hasManifest)
            parts.Add("Analysis manifest (*.manifest.json)|*.manifest.json");
        if (hasPng)
            parts.Add("PNG image (*.png)|*.png");
        if (hasSvg)
            parts.Add("SVG vector chart (*.svg)|*.svg");
        return string.Join("|", parts);
    }

    private async Task ExportAnalysisAsync()
    {
        RememberAnalysis();
        var onRankings = ReferenceEquals(DashboardTabs.SelectedItem, RankingsTab) && bulkRankingCities.Length > 0;
        if (!onRankings && (climate.Length == 0 || latestAnalysis is null)) return;

        var (activeVisual, activeChart, visualTitle, visualSubtitle) = ResolveActiveExportVisual();
        var filter = BuildExportFilter(
            hasTable: onRankings || latestAnalysis is not null,
            hasManifest: latestAnalysis is not null,
            hasPng: activeVisual is not null,
            hasSvg: activeChart is not null);
        if (string.IsNullOrEmpty(filter)) return;

        var dialog = new SaveFileDialog
        {
            Filter = filter,
            DefaultExt = ".xlsx",
            FileName = onRankings ? "Weather rankings" : "Weather analysis"
        };
        if (dialog.ShowDialog(this) != true) return;

        var target = dialog.FileName;
        var ext = Path.GetExtension(target).ToLowerInvariant();
        analysisFileBusy = true;
        try
        {
            UpdateAnalysisButtons();
            if (ext == ".png")
            {
                if (activeVisual is null)
                    throw new InvalidOperationException("The current view does not have an exportable chart or map.");
                VisualExport.SaveElementAsPng(activeVisual, target);
            }
            else if (ext == ".svg")
            {
                if (activeChart is null)
                    throw new InvalidOperationException("Vector SVG export is only supported for chart views.");
                VisualExport.SaveChartAsSvg(activeChart, target, visualTitle, visualSubtitle,
                    climate.Select(c => c.City.LocalizedName).ToArray());
            }
            else
            {
                var analysis = latestAnalysis;
                var manifest = analysis is not null ? AnalysisManifest.From(analysis) : null;
                await Task.Run(() =>
                {
                    if (target.EndsWith(".manifest.json", StringComparison.OrdinalIgnoreCase) || ext == ".json")
                    {
                        if (manifest is null) throw new InvalidOperationException("Analyse at least one city before exporting a manifest.");
                        manifest.SaveJson(target);
                    }
                    else
                    {
                        var table = onRankings
                            ? TabularExport.BuildRankingTable(bulkRankingCities, rankingMonth)
                            : TabularExport.BuildMonthlySummaryTable(analysis!.Cities, analysis.Available, analysis.Window);
                        if (ext == ".xlsx") TabularExport.WriteXlsx(target, [table], manifest);
                        else TabularExport.WriteCsv(target, table, manifest);
                    }
                });
            }
            if (!lifetime.IsCancellationRequested) Status.Text = $"Exported {Path.GetFileName(target)}.";
        }
        catch (Exception exception) when (IsCacheError(exception) || exception is InvalidDataException or InvalidOperationException)
        {
            logger.RecordFailure("Export analysis", exception);
            if (!lifetime.IsCancellationRequested) Status.Text = "Could not export the selected file.";
        }
        finally
        {
            analysisFileBusy = false;
            UpdateAnalysisButtons();
        }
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
            logger.RecordFailure("Save latest analysis", exception);
            MessageBox.Show(this, "The most recent analysis could not be saved.", "WeatherAnalyser");
        }
    }

    private async void SaveAnalysisClicked(object sender, RoutedEventArgs e)
    {
        try { await SaveAnalysisAsync(); }
        catch (Exception exception) { EventFailed("SaveAnalysisClicked", exception, Status); }
    }

    private async Task SaveAnalysisAsync()
    {
        RememberAnalysis();
        if (climate.Length == 0 || latestAnalysis is not { } analysis) return;
        var dialog = new SaveFileDialog { Filter = AnalysisFilter, DefaultExt = ".weatheranalysis", FileName = "Weather analysis" };
        if (dialog.ShowDialog(this) != true) return;
        analysisFileBusy = true;
        try
        {
            UpdateAnalysisButtons();
            await Task.Run(() => AnalysisStore.Save(dialog.FileName, analysis));
            logger.LogInformation("Saved analysis for {Range} and {CityCount} cities", analysis.Available, analysis.Cities.Length);
            if (!lifetime.IsCancellationRequested) Status.Text = $"Saved {Path.GetFileName(dialog.FileName)}.";
        }
        catch (Exception exception) when (IsCacheError(exception) || exception is InvalidDataException)
        {
            logger.RecordFailure("Save analysis", exception);
            Status.Text = "Could not save the analysis. Try again.";
        }
        finally
        {
            analysisFileBusy = false;
            UpdateAnalysisButtons();
        }
    }

    private async void LoadAnalysisClicked(object sender, RoutedEventArgs e)
    {
        try { await OpenAnalysisAsync(); }
        catch (Exception exception) { EventFailed("LoadAnalysisClicked", exception, Status); }
    }

    private async Task OpenAnalysisAsync()
    {
        var dialog = new OpenFileDialog { Filter = AnalysisFilter };
        if (dialog.ShowDialog(this) == true) await LoadAnalysisFileAsync(dialog.FileName);
    }

    private Task RestoreLastAnalysisAsync() => File.Exists(lastAnalysisPath)
        ? LoadAnalysisFileAsync(lastAnalysisPath, automatic: true) : Task.CompletedTask;

    internal async Task LoadAnalysisFileAsync(string path, bool automatic = false)
    {
        if (analysisFileBusy || lifetime.IsCancellationRequested) return;
        analysisFileBusy = true;
        var revision = ++analysisRevision;
        try
        {
            UpdateAnalysisButtons();
            var analysis = await Task.Run(() => AnalysisStore.Read(path));
            if (lifetime.IsCancellationRequested || automatic && selected.Count > 0 || revision != analysisRevision) return;
            RestoreAnalysis(analysis);
            logger.LogInformation("Restored analysis for {Range} and {CityCount} cities", analysis.Available, analysis.Cities.Length);
        }
        catch (Exception exception) when (IsCacheError(exception) || exception is InvalidDataException)
        {
            logger.RecordFailure("Restore analysis", exception);
            Status.Text = "Could not restore the analysis. Check the file and try again.";
            return;
        }
        finally
        {
            analysisFileBusy = false;
            UpdateAnalysisButtons();
        }
        await RefreshPlanAsync();
    }

    private void RestoreAnalysis(SavedAnalysis analysis)
    {
        restoringAnalysis = true;
        try
        {
            calculating.Cancel();
            RankingParametersChanged();
            history = null;
            displayedHistory = null;
            downloadedOptional = null;
            session = [];
            selected.Clear();
            foreach (var city in analysis.Cities) selected.Add(city.City);
            SelectedLabel.Text = UiText.Format("SelectedCitiesCount", selected.Count, 4);
            RemoveButton.IsEnabled = true;
            Baseline.ItemsSource = selected.ToArray();
            Baseline.SelectedItem = selected.FirstOrDefault(city => city.Id == analysis.BaselineId) ?? selected.First();
            RestorePeriod(analysis);
            displayedCustomPeriod = analysis.CustomPeriod;
            MonthPicker.SelectedIndex = Math.Clamp(analysis.Month, 0, 11);
            TemperatureTableMeasure.SelectedIndex = (int)SelectedTemperature((int)analysis.TableMeasure);
            ThresholdMeasure.SelectedIndex = (int)SelectedTemperature((int)analysis.ThresholdMeasure);
            DistributionMeasure.SelectedIndex = (int)SelectedTemperature((int)analysis.DistributionMeasure);
            DashboardTabs.SelectedIndex = Math.Clamp(analysis.Tab, 0, DashboardTabs.Items.Count - optionalViews.Count - 1);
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
            RestoreTrendSettings(analysis.Trend);
            displayedRequested = analysis.Requested;
            climate = analysis.Cities;
            optionalClimate = analysis.Optional ?? [];
            ResetComfortComparison();
            InvalidateExtremeTravel();
            if (analysis.Comfort is { } comfort)
            {
                SetComfortProfile(comfort.Profile);
                var baseSnapshot = analysis.ComfortSharesBaseSnapshot &&
                    AnalysisStore.CanEmbedComfort(comfort, analysis.Available, climate) ? climate : null;
                SetComfortResult(comfort, baseSnapshot: baseSnapshot);
            }
            optionalSelection.Clear();
            foreach (var group in optionalClimate)
                foreach (var metric in analysis.OptionalMetrics ?? [])
                    if (group.Series.Any(item => item.Metric == metric)) optionalSelection[group.Group] = metric;
            CoverageStatus.Text = $"ERA5 · {FormatYearRange(analysis.Available)} · {UiText.Get("TabTemperature")} {FormatWindow(window)}";
            if (analysis.Available != analysis.Requested) CoverageStatus.Text += $" · Requested {analysis.Requested}";
            Status.Text = "";
        }
        finally
        {
            restoringAnalysis = false;
        }
        RefreshDashboard();
        if (analysis.OptionalTab is { } tab && optionalViews.ContainsKey(tab))
            SelectOptionalGroup(tab);
        RememberAnalysis();
    }

    private async Task RecalculateSavedWindowAsync(YearRange range, LocalWindow requestedWindow)
    {
        if (analysisFileBusy || lifetime.IsCancellationRequested) return;
        if (range.First < HistoryLoader.FirstSupportedYear)
        {
            Status.Text = "Choose a range from 1941 onward to recalculate with complete boundary coverage.";
            return;
        }
        var cities = selected.ToArray();
        using var operation = calculating.Start(lifetime.Token);
        Status.Text = "Checking saved years in the local archive…";
        try
        {
            var plan = await workflows.PrepareAsync(cities, range, [], operation.Token);
            if (!calculating.CanPublish(operation)) return;
            if (plan.CachedRange != range)
            {
                Status.Text = "The saved years are no longer fully cached. Choose Analyse cities to download coverage for a new window.";
                return;
            }
            var cached = await workflows.LoadAsync(plan, limit, null, operation.Token, allowDownload: false);
            if (!calculating.CanPublish(operation)) return;
            history = cached with { Requested = displayedRequested };
            downloadedOptional = null;
            historyCustomPeriod = displayedCustomPeriod;
            session = cached.Histories;
            window = requestedWindow;
            calculating.Finish(operation);
            await CalculateAsync();
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception exception) when (IsCacheError(exception))
        {
            logger.RecordFailure("Recalculate saved analysis", exception);
            if (calculating.CanPublish(operation)) Status.Text = "Could not access the cached data. Try again.";
        }
        finally
        {
            calculating.Finish(operation);
        }
    }
}

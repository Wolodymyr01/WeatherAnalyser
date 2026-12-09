using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Shapes;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private readonly LatestRequest extremeRequest = new();
    private readonly LatestRequest extremeFitRequest = new();
    private ExtremeCityResult[] extremeResults = [];
    private YearRange extremePeriod;
    private double extremeThreshold;
    private int extremeDuration;
    private bool extremeBusy;
    private bool extremeFitBusy;

    private sealed record EpicChoice<T>(T Id, string Label);
    private sealed record ExtremeCell(double? Value, string Detail);
    private sealed record ExtremeRow(int Year, ExtremeCell[] Cities);
    private sealed record ExtremeEventRow(string Kind, DateOnly Start, DateOnly End, int Days, string Boundary);

    private void InitializeExtremesAndTravel()
    {
        ExtremeMetricPicker.ItemsSource = Enum.GetValues<ExtremeMetric>().Select(id => new EpicChoice<ExtremeMetric>(id, MetricLabel(id))).ToArray();
        ExtremeMetricPicker.SelectedIndex = 0;
        ExtremeFitMetric.ItemsSource = new[] { ExtremeMetric.TXx, ExtremeMetric.Rx1day }
            .Select(id => new EpicChoice<ExtremeMetric>(id, MetricLabel(id))).ToArray();
        ExtremeFitMetric.SelectedIndex = 0;
        ExtremeFitMethodPicker.ItemsSource = Enum.GetValues<ExtremeFitMethod>()
            .Select(id => new EpicChoice<ExtremeFitMethod>(id, UiText.Get("Extreme" + id))).ToArray();
        ExtremeFitMethodPicker.SelectedIndex = 0;
        SetColumns(ExtremeEventTable, ("ExtremeEventType", nameof(ExtremeEventRow.Kind), null),
            ("ExtremeStart", nameof(ExtremeEventRow.Start), "d"), ("ExtremeEnd", nameof(ExtremeEventRow.End), "d"),
            ("ExtremeDays", nameof(ExtremeEventRow.Days), "N0"), ("ExtremeBoundary", nameof(ExtremeEventRow.Boundary), null));
        SetColumns(ExtremeReturnTable, ("ExtremeFitPeriod", nameof(ExtremeReturnLevel.Years), "N0"),
            ("ExtremeFitEmpirical", nameof(ExtremeReturnLevel.Empirical), "N1"), ("ExtremeFitEstimate", nameof(ExtremeReturnLevel.Estimate), "N1"),
            ("ExtremeFitLower", nameof(ExtremeReturnLevel.Low), "N1"), ("ExtremeFitUpper", nameof(ExtremeReturnLevel.High), "N1"));
        SetColumns(ExtremeThresholdTable, ("ExtremeFitPercentile", nameof(ExtremeThreshold.Percentile), "P0"),
            ("ExtremeFitCutoff", nameof(ExtremeThreshold.Value), "N1"), ("ExtremeFitClusters", nameof(ExtremeThreshold.Clusters), "N0"),
            ("ExtremeFitShape", nameof(ExtremeThreshold.Shape), "N2"), ("ExtremeFitScale", nameof(ExtremeThreshold.Scale), "N2"));
        ClearExtremeFit();
        InitializeTravel();
    }

    private static string MetricLabel(ExtremeMetric id) => UiText.Get("Extreme" + id);

    private static string MetricUnit(ExtremeMetric metric) => metric switch
    {
        ExtremeMetric.TXx or ExtremeMetric.TNn => "°C",
        ExtremeMetric.Rx1day or ExtremeMetric.Rx5day => "mm",
        _ => UiText.Get("ExtremeDays")
    };

    private async void RunExtremes(object sender, RoutedEventArgs e)
    {
        if (extremeBusy) return;
        if (selected.Count == 0 || !TryRequestedPeriod(out var period))
        {
            ExtremeStatus.Text = UiText.Get("ExtremeNeedsCities");
            return;
        }
        if (!TryEpicNumber(ExtremeHeat.Text, out var threshold) ||
            !int.TryParse(ExtremeDuration.Text, out var duration) || duration is < 2 or > 366)
        {
            ExtremeStatus.Text = UiText.Get("ExtremeInputs");
            return;
        }
        using var request = extremeRequest.Start(lifetime.Token);
        extremeFitRequest.Cancel();
        extremeBusy = true;
        ExtremeRunButton.IsEnabled = false;
        ExtremeCancelButton.Visibility = Visibility.Visible;
        ExtremeStatus.Text = UiText.Get("ExtremePending");
        try
        {
            var results = await workflows.ExtremesAsync(selected.ToArray(), period, threshold, duration, session, request.Token);
            if (!extremeRequest.CanPublish(request) || !TryRequestedPeriod(out var active) || active != period) return;
            extremeResults = results;
            extremePeriod = period;
            extremeThreshold = threshold;
            extremeDuration = duration;
            UpdateComfortCoverageStatus();
            ExtremeResultsPanel.Visibility = Visibility.Visible;
            ExtremeResultsPanel.IsEnabled = true;
            var cities = results.Select(item => item.Daily.City).ToArray();
            ExtremeEventCity.ItemsSource = ExtremeFitCity.ItemsSource = cities;
            ExtremeEventCity.SelectedIndex = ExtremeFitCity.SelectedIndex = 0;
            ClearExtremeFit();
            RenderExtremes();
            UpdateAnalysisButtons();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (ExtremeStatus.Text == UiText.Get("ExtremePending")) ExtremeStatus.Text = UiText.Get("ComfortUnavailable");
        }
        catch (Exception exception)
        {
            logger.RecordFailure("Calculate climate extremes", exception);
            if (extremeRequest.CanPublish(request)) ExtremeStatus.Text = UiText.Get("ExtremeFailed");
        }
        finally
        {
            extremeRequest.Finish(request);
            extremeBusy = false;
            ExtremeRunButton.IsEnabled = true;
            ExtremeCancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private static bool TryEpicNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) && double.IsFinite(value);

    private void ExtremesEdited(object sender, TextChangedEventArgs e)
    {
        if (ready) InvalidateExtremes();
    }

    private void InvalidateExtremes()
    {
        extremeRequest.Cancel();
        extremeFitRequest.Cancel();
        if (extremeResults.Length == 0) return;
        ExtremeResultsPanel.IsEnabled = false;
        ExtremeStatus.Text = UiText.Get("ExtremeStale");
    }

    private void ExtremeViewChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready) RenderExtremes();
    }

    private void CancelExtremes(object sender, RoutedEventArgs e) => extremeRequest.Cancel();

    private void RenderExtremes()
    {
        if (extremeResults.Length == 0 || ExtremeMetricPicker.SelectedValue is not ExtremeMetric metric) return;
        var unit = MetricUnit(metric);
        var coverage = metric switch
        {
            ExtremeMetric.Rx5day => (Func<ExtremeAnnual, int>)(year => year.RollingPrecipitationDays),
            ExtremeMetric.CDD or ExtremeMetric.CWD or ExtremeMetric.Rx1day => year => year.PrecipitationDays,
            _ => year => year.TemperatureDays
        };
        var rows = extremeResults[0].Summary.Years.Select((year, index) => new ExtremeRow(year.Year,
            extremeResults.Select(item =>
            {
                var data = item.Summary.Years[index];
                var detail = UiText.Format("ExtremeCoverageCell", item.Daily.City.Location, data.Year,
                    data.Get(metric) is double value ? value.ToString("N1") : UiText.Get("Missing"), unit, coverage(data), data.ExpectedDays);
                return new ExtremeCell(data.Get(metric), detail);
            }).ToArray())).ToArray();
        var years = rows.Length;
        var all = rows.SelectMany(row => row.Cities).Where(cell => cell.Value.HasValue).Select(cell => cell.Value!.Value).ToArray();
        var series = extremeResults.Select((city, index) => new ChartSeries(CityColors[index], index, ChartKind.Line,
            rows.Select(row => new ChartPoint(row.Year, row.Cities[index].Value ?? double.NaN, row.Cities[index].Detail)).ToArray())).ToArray();
        var low = all.Length == 0 ? 0 : unit == "°C" ? all.Min() - 1 : 0;
        var high = all.Length == 0 ? 1 : Math.Max(low + 1, all.Max() + 1);
        var step = Math.Max(1, (int)Math.Ceiling(years / 9d));
        var ticks = rows.Where((_, i) => i % step == 0).Select(row => ((double)row.Year, row.Year.ToString(CultureInfo.CurrentCulture))).ToArray();
        ExtremeChart.Model = all.Length == 0 ? null : new(extremePeriod.First - .5, extremePeriod.Last + .5,
            low, high, series, unit, Ticks: ticks);
        if (ExtremeLegendBar is not null) ExtremeLegendBar.Visibility = unit == "°C" ? Visibility.Visible : Visibility.Collapsed;
        SetLegend(ExtremeLegend, extremeResults.Select(item => item.Daily.City));
        SetColumns(ExtremeTable, ("ExtremeYear", nameof(ExtremeRow.Year), null));
        for (var index = 0; index < extremeResults.Length; index++)
        {
            var path = $"Cities[{index}]";
            var column = new DataGridTextColumn
            {
                Header = WrappedHeader(UiText.Format("OptionalValue", extremeResults[index].Daily.City.Name, unit)),
                MinWidth = 100, Width = new(1, DataGridLengthUnitType.Star), ElementStyle = AlignedCell(),
                Binding = new Binding($"{path}.Value") { StringFormat = unit == UiText.Get("ExtremeDays") ? "N0" : "N1", TargetNullValue = UiText.Get("Missing") }
            };
            if (unit == "°C") NumericCells.AttachTemperaturePath(column, $"{path}.Value");
            var style = new Style(typeof(DataGridCell), column.CellStyle);
            style.Setters.Add(new Setter(ToolTipProperty, new Binding($"{path}.Detail")));
            style.Setters.Add(new Setter(ToolTipService.ShowsToolTipOnKeyboardFocusProperty, true));
            style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.HelpTextProperty, new Binding($"{path}.Detail")));
            column.CellStyle = style;
            ExtremeTable.Columns.Add(column);
        }
        ExtremeTable.ItemsSource = rows;
        if (!ExtremeResultsPanel.IsEnabled) return;
        ExtremeStatus.Text = UiText.Format("ExtremeSummary", extremePeriod, MetricLabel(metric));
        if (all.Length == 0) ExtremeStatus.Text += " " + UiText.Get("ExtremeUnavailable");
        if (metric == ExtremeMetric.HeatwaveDays) ExtremeStatus.Text += " " + UiText.Format("ExtremeEventNote", extremeThreshold, extremeDuration);
    }

    private void SetLegend(WrapPanel panel, IEnumerable<City> cities)
    {
        panel.Children.Clear();
        foreach (var (city, index) in cities.Select((city, index) => (city, index)))
        {
            var pen = ChartView.CreatePen(CityColors[index], index);
            panel.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new(0, 0, 12, 3), ToolTip = city.Location,
                Children =
                {
                    new Line { X2 = 18, Stroke = pen.Brush, StrokeThickness = pen.Thickness, StrokeDashArray = pen.DashStyle.Dashes,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 4, 0) },
                    new TextBlock { Text = city.Name }
                }
            });
        }
    }

    private void ExtremeEventCityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ExtremeEventCity.SelectedItem is not City city) return;
        var result = extremeResults.First(item => item.Daily.City.Id == city.Id);
        ExtremeEventTable.ItemsSource = result.Summary.Events.Select(item => new ExtremeEventRow(
            UiText.Get("Extreme" + item.Kind), item.Start, item.End, item.Days,
            UiText.Get(item.StartUncertain || item.EndUncertain ? "ExtremeCensored" : "ExtremeCertain"))).ToArray();
    }

    private void ExtremeFitInputChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        extremeFitRequest.Cancel();
        ClearExtremeFit();
    }

    private void ClearExtremeFit()
    {
        ExtremeFitStatus.Text = "";
        ExtremeFitStats.Text = "";
        ExtremeQqChart.Model = null;
        ExtremeReturnTable.ItemsSource = null;
        ExtremeThresholdTable.ItemsSource = null;
        if (ExtremeThresholdTable.Columns.Count > 5) ExtremeThresholdTable.Columns.RemoveAt(5);
        ExtremeThresholdTitle.Visibility = ExtremeThresholdTable.Visibility = Visibility.Collapsed;
    }

    private void CancelExtremeFit(object sender, RoutedEventArgs e) => extremeFitRequest.Cancel();

    private async void RunExtremeFit(object sender, RoutedEventArgs e)
    {
        if (extremeFitBusy || ExtremeFitCity.SelectedItem is not City city ||
            ExtremeFitMetric.SelectedValue is not ExtremeMetric metric || ExtremeFitMethodPicker.SelectedValue is not ExtremeFitMethod method) return;
        var source = extremeResults.First(item => item.Daily.City.Id == city.Id);
        using var request = extremeFitRequest.Start(lifetime.Token);
        extremeFitBusy = true;
        ExtremeFitRunButton.IsEnabled = false;
        ExtremeFitCancelButton.Visibility = Visibility.Visible;
        ClearExtremeFit();
        ExtremeFitStatus.Text = UiText.Get("ExtremeFitWorking");
        try
        {
            var fit = await Task.Run(() => ExtremeValue.Calculate(source.Daily, source.Summary, metric, method, request.Token), request.Token);
            if (!extremeFitRequest.CanPublish(request)) return;
            ExtremeFitStatus.Text = UiText.Format("ExtremeFitReport", MetricLabel(metric), fit.Years, fit.Samples) + ". " +
                UiText.Get("ExtremeFit" + fit.Status);
            if (method == ExtremeFitMethod.Gpd) ExtremeFitStatus.Text += " " + UiText.Get("ExtremeGpdIntervalNote");
            if (fit.Sensitivity is { } sensitivity)
            {
                ExtremeFitStatus.Text += " " + UiText.Format("ExtremeSensitivity" + sensitivity.Status, sensitivity.Years);
                ExtremeThresholdTable.Columns.Add(new DataGridTextColumn
                {
                    Header = WrappedHeader(UiText.Format("ExtremeSensitivityHorizon", sensitivity.Years)),
                    Binding = new Binding(nameof(ExtremeThreshold.ReturnLevel)) { StringFormat = "N1", TargetNullValue = UiText.Get("Missing") },
                    ElementStyle = AlignedCell(), Width = new(1, DataGridLengthUnitType.Star)
                });
            }
            ExtremeReturnTable.ItemsSource = fit.Levels;
            ExtremeThresholdTitle.Visibility = ExtremeThresholdTable.Visibility =
                fit.Thresholds.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            ExtremeThresholdTable.ItemsSource = fit.Thresholds;
            if (fit.Diagnostics.Length == 0) return;
            ExtremeFitStats.Text = UiText.Format("ExtremeFitStatistics", fit.Shape?.ToString("N2"), fit.Agreement?.ToString("N2"));
            var low = fit.Diagnostics.Min(item => Math.Min(item.Modelled, item.Observed));
            var high = fit.Diagnostics.Max(item => Math.Max(item.Modelled, item.Observed));
            ExtremeQqChart.Model = new(low, high, low, high,
                [
                    new((System.Windows.Media.Brush)FindResource("Muted"), 1, ChartKind.Line,
                        [new(low, low, ""), new(high, high, "")], Reference: true),
                    new(CityColors[0], 0, ChartKind.Points, fit.Diagnostics.Select(item =>
                        new ChartPoint(item.Modelled, item.Observed, $"{item.Modelled:N1} / {item.Observed:N1}")).ToArray())
                ],
                MetricUnit(metric), XTitle: UiText.Get("ExtremeFitModelled"));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
            if (ExtremeFitStatus.Text == UiText.Get("ExtremeFitWorking")) ExtremeFitStatus.Text = "";
        }
        catch (Exception exception)
        {
            logger.RecordFailure("Fit extreme values", exception);
            if (extremeFitRequest.CanPublish(request)) ExtremeFitStatus.Text = UiText.Get("ExtremeFailed");
        }
        finally
        {
            extremeFitRequest.Finish(request);
            extremeFitBusy = false;
            ExtremeFitRunButton.IsEnabled = true;
            ExtremeFitCancelButton.Visibility = Visibility.Collapsed;
        }
    }
}

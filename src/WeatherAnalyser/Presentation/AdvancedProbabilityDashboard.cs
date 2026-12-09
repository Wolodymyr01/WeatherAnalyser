using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private static string[] ProbabilityEvents =>
        [UiText.Get("ColSingleDay"), UiText.Get("EventAtLeastOneDay"), UiText.Get("ColEveryDay")];
    private readonly LatestRequest advancedProbabilityRequest = new();
    private ProbabilityInput? advancedInput;
    private EmpiricalPeriod[] empiricalResults = [];
    private BacktestResult? backtestResult;
    private ProbabilityEvent selectedBacktestEvent = ProbabilityEvent.Day;
    private bool empiricalRequested;
    private bool updatingAdvancedThreshold;
    private bool advancedProbabilityBusy;
    private double? advancedThresholdValue;
    private DataGridColumn? empiricalYearsColumn;

    private void InitializeAdvancedProbability()
    {
        ComparisonEvent.ItemsSource = ProbabilityEvents;
        ComparisonEvent.SelectedIndex = 0;
        BuildBacktestEventToggles();
        ConfigureAdvancedProbabilityColumns();
    }

    private void ConfigureAdvancedProbabilityColumns()
    {
        EmpiricalProbabilityTable.Columns.Clear();
        AddAnalysisColumn(EmpiricalProbabilityTable, nameof(EmpiricalRow.Period), UiText.Get("Period"), .95);
        foreach (var (field, key) in new[] { (nameof(EmpiricalRow.Observed), "ColHistoricalPct"), (nameof(EmpiricalRow.Normal), "ColNormalPct") })
            NumericCells.AttachBoundedPath(AddAnalysisColumn(EmpiricalProbabilityTable, field, UiText.Get(key), .95, "0.0", nameof(EmpiricalRow.IntervalDetails)), field, 0, 100);
        AddAnalysisColumn(EmpiricalProbabilityTable, nameof(EmpiricalRow.Interval), UiText.Get("ColInterval95"), 1.45, tooltip: nameof(EmpiricalRow.IntervalDetails));
        AddAnalysisColumn(EmpiricalProbabilityTable, nameof(EmpiricalRow.Events), UiText.Get("ColEvents"), .75, "0", nameof(EmpiricalRow.IntervalDetails));
        empiricalYearsColumn = null;

        BacktestTable.Columns.Clear();
        AddAnalysisColumn(BacktestTable, nameof(BacktestRow.Model), UiText.Get("ColModel"), 1.2);
        AddAnalysisColumn(BacktestTable, nameof(BacktestRow.Count), UiText.Get("ColOutcomes"), .8, "N0");
        AddAnalysisColumn(BacktestTable, nameof(BacktestRow.Years), UiText.Get("ColYears"), .65, "0");
        AddAnalysisColumn(BacktestTable, nameof(BacktestRow.Brier), UiText.Get("ColBrier"), .85, "0.0000");
        AddAnalysisColumn(BacktestTable, nameof(BacktestRow.NormalBrier), UiText.Get("ColNormalBrier"), 1.05, "0.0000");
        AddAnalysisColumn(BacktestTable, nameof(BacktestRow.LogLoss), UiText.Get("ColLogLoss"), .85, "0.0000");
        AddAnalysisColumn(BacktestTable, nameof(BacktestRow.NormalLogLoss), UiText.Get("ColNormalLogLoss"), 1.05, "0.0000");

        CalibrationTable.Columns.Clear();
        AddAnalysisColumn(CalibrationTable, nameof(CalibrationRow.Bin), UiText.Get("ColPredictedRange"), 1);
        AddAnalysisColumn(CalibrationTable, nameof(CalibrationRow.Model), UiText.Get("ColModel"), 1);
        AddAnalysisColumn(CalibrationTable, nameof(CalibrationRow.Predicted), UiText.Get("ColMeanPredictedPct"), 1.3, "0.0");
        AddAnalysisColumn(CalibrationTable, nameof(CalibrationRow.Observed), UiText.Get("ColObservedPct"), 1.1, "0.0");
        AddAnalysisColumn(CalibrationTable, nameof(CalibrationRow.Count), UiText.Get("ColOutcomes"), .9, "N0");
    }

    private void BuildBacktestEventToggles()
    {
        if (BacktestEventToggles is null) return;
        BacktestEventToggles.Children.Clear();
        var events = Enum.GetValues<ProbabilityEvent>();
        var labels = ProbabilityEvents;
        for (var i = 0; i < events.Length; i++)
        {
            var evt = events[i];
            var btn = new RadioButton
            {
                Content = labels[i],
                GroupName = "BacktestEventGroup",
                Style = (Style)FindResource("SegmentedRadio"),
                IsChecked = evt == selectedBacktestEvent,
                Margin = new Thickness(0, 0, 6, 4)
            };
            btn.Checked += (_, _) =>
            {
                selectedBacktestEvent = evt;
                PopulateBacktestTable();
            };
            BacktestEventToggles.Children.Add(btn);
        }
    }

    private void PopulateBacktestTable()
    {
        if (backtestResult is null)
        {
            BacktestTable.ItemsSource = null;
            RenderCalibration();
            return;
        }
        var rows = backtestResult.Comparisons
            .Where(c => c.Event == selectedBacktestEvent)
            .Select(c => new BacktestRow(c))
            .ToArray();
        BacktestTable.ItemsSource = rows;
        BacktestTable.SelectedIndex = rows.Length > 0 ? 0 : -1;
        RenderCalibration();
    }

    private void RefreshLocalizedAdvancedProbability()
    {
        var eventIndex = Math.Max(0, ComparisonEvent.SelectedIndex);
        ComparisonEvent.ItemsSource = ProbabilityEvents;
        ComparisonEvent.SelectedIndex = eventIndex;
        BuildBacktestEventToggles();
        ConfigureAdvancedProbabilityColumns();
        if (backtestResult is not null) PopulateBacktestTable();
        RefreshAdvancedProbability();
    }

    private void AdvancedProbabilityModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        if (advancedProbabilityBusy)
        {
            advancedProbabilityRequest.Cancel();
            advancedProbabilityBusy = false;
            SetAdvancedBusy(false);
            if (empiricalResults.Length == 0) empiricalRequested = false;
        }
        var empirical = EmpiricalProbabilityMode.IsChecked == true;
        var backtest = BacktestProbabilityMode.IsChecked == true;
        NormalProbabilityPanel.Visibility = empirical || backtest ? Visibility.Collapsed : Visibility.Visible;
        AdvancedProbabilityPanel.Visibility = empirical || backtest ? Visibility.Visible : Visibility.Collapsed;
        EmpiricalProbabilityPanel.Visibility = empirical ? Visibility.Visible : Visibility.Collapsed;
        BacktestProbabilityPanel.Visibility = backtest ? Visibility.Visible : Visibility.Collapsed;
        ComparisonEvent.Visibility = ComparisonEventLabel.Visibility = empirical ? Visibility.Visible : Visibility.Collapsed;
        RunBacktest.Visibility = backtest ? Visibility.Visible : Visibility.Collapsed;
        RefreshAdvancedProbability();
    }

    private void AdvancedThresholdChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || updatingAdvancedThreshold || AdvancedThreshold.SelectedItem is not double threshold) return;
        advancedThresholdValue = threshold;
        RefreshAdvancedProbability();
    }

    private void ComparisonEventChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready) RenderEmpirical();
    }

    private void RefreshAdvancedProbability()
    {
        if (!ready) return;
        updatingAdvancedThreshold = true;
        try
        {
            if (AdvancedThreshold.ItemsSource is not double[] assigned || !assigned.SequenceEqual(probabilityThresholds))
                AdvancedThreshold.ItemsSource = probabilityThresholds;
            var threshold = advancedThresholdValue ?? probabilityThresholds[0];
            advancedThresholdValue = probabilityThresholds.Contains(threshold) ? threshold : probabilityThresholds[0];
            AdvancedThreshold.SelectedItem = advancedThresholdValue;
        }
        finally { updatingAdvancedThreshold = false; }

        var selectedCity = climate.FirstOrDefault(city => city.City.Id == probabilityCityId);
        var settings = CurrentProbabilitySettings();
        var input = selectedCity is not null && displayedRange is { } range
            ? new ProbabilityInput(selectedCity, range, settings.Measure, settings.Direction, advancedThresholdValue!.Value)
            : null;
        if (!Equals(input, advancedInput))
        {
            advancedProbabilityRequest.Cancel();
            advancedInput = input;
            empiricalRequested = false;
            empiricalResults = [];
            backtestResult = null;
            BacktestTable.ItemsSource = null;
            BacktestDetails.Text = "";
            CalibrationChart.Model = null;
            EmpiricalProbabilityTable.ItemsSource = null;
            EmpiricalProbabilityChart.Model = null;
            SetAdvancedBusy(false);
        }
        AdvancedThreshold.IsEnabled = input is not null;
        ComparisonEvent.IsEnabled = input is not null;
        if (input is null)
        {
            AdvancedProbabilityStatus.Text = UiText.Get("AdvProbEmptyStatus");
            return;
        }
        if (advancedProbabilityBusy) return;
        if (EmpiricalProbabilityMode.IsChecked == true)
        {
            if (!empiricalRequested) CalculateEmpirical(input);
            else if (empiricalResults.Length > 0) RenderEmpirical();
        }
        if (BacktestProbabilityMode.IsChecked == true)
        {
            if (backtestResult is null)
                AdvancedProbabilityStatus.Text = input.Years.Count > ProbabilityBacktest.TrainingYears
                    ? UiText.Format("BacktestTrainingInfo", ProbabilityBacktest.TrainingYears)
                    : UiText.Format("BacktestMinYearsRequired", ProbabilityBacktest.TrainingYears + 1);
            else
                ShowBacktestContext(backtestResult);
            RenderCalibration();
        }
    }

    private async void CalculateEmpirical(ProbabilityInput input)
    {
        empiricalRequested = true;
        using var request = advancedProbabilityRequest.Start(lifetime.Token);
        SetAdvancedBusy(true);
        AdvancedProbabilityStatus.Text = "Calculating observed frequencies and intervals…";
        try
        {
            var result = await workflows.EmpiricalAsync(input.City, input.Years, input.Settings, request.Token);
            if (!advancedProbabilityRequest.CanPublish(request)) return;
            empiricalResults = result;
            SetAdvancedBusy(false);
            RenderEmpirical();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (!advancedProbabilityRequest.CanPublish(request)) return;
            empiricalRequested = false;
            EventFailed("Calculate empirical probabilities", exception, AdvancedProbabilityStatus);
        }
        finally
        {
            if (advancedProbabilityRequest.CanPublish(request)) SetAdvancedBusy(false);
            advancedProbabilityRequest.Finish(request);
        }
    }

    private async void RunBacktestClicked(object sender, RoutedEventArgs e)
    {
        if (advancedInput is not { } input || input.Years.Count <= ProbabilityBacktest.TrainingYears) return;
        using var request = advancedProbabilityRequest.Start(lifetime.Token);
        SetAdvancedBusy(true);
        AdvancedProbabilityStatus.Text = "Evaluating held-out years…";
        try
        {
            var result = await workflows.BacktestAsync(input.City, input.Years, input.Settings, request.Token);
            if (!advancedProbabilityRequest.CanPublish(request)) return;
            backtestResult = result;
            PopulateBacktestTable();
            ShowBacktestContext(result);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (advancedProbabilityRequest.CanPublish(request)) EventFailed("Backtest probabilities", exception, AdvancedProbabilityStatus);
        }
        finally
        {
            if (advancedProbabilityRequest.CanPublish(request)) SetAdvancedBusy(false);
            advancedProbabilityRequest.Finish(request);
        }
    }

    private void CancelProbabilityWorkClicked(object sender, RoutedEventArgs e)
    {
        advancedProbabilityRequest.Cancel();
        SetAdvancedBusy(false);
        if (EmpiricalProbabilityMode.IsChecked == true) empiricalRequested = false;
        AdvancedProbabilityStatus.Text = EmpiricalProbabilityMode.IsChecked == true
            ? "Comparison canceled. Apply the thresholds or change the selection to run it again."
            : "Backtest canceled. Use Run backtest to retry.";
    }

    private void SetAdvancedBusy(bool active)
    {
        advancedProbabilityBusy = active;
        CancelProbabilityWork.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        RunBacktest.IsEnabled = !active && advancedInput is { } input && input.Years.Count > ProbabilityBacktest.TrainingYears;
    }

    private void RenderEmpirical()
    {
        if (empiricalResults.Length == 0 || advancedInput is not { } input) return;
        var kind = (ProbabilityEvent)Math.Max(0, ComparisonEvent.SelectedIndex);
        var normalResults = probabilityResults.Where(period => period.Threshold == input.Threshold)
            .ToDictionary(period => (period.Month, period.Segment));
        var rows = empiricalResults.Select(period =>
        {
            var normal = normalResults[(period.Month, period.Segment)];
            var (observed, basis, expected) = kind switch
            {
                ProbabilityEvent.AnyDay => (period.Any, normal.AnyPercent, period.ExpectedYears),
                ProbabilityEvent.EveryDay => (period.All, normal.AllPercent, period.ExpectedYears),
                _ => (period.Day, normal.DayPercent, period.ExpectedDays)
            };
            return new EmpiricalRow(PeriodLabel(normal), (period.Month - 1) * 3 + period.Segment + 1, observed,
                double.IsFinite(basis) ? basis : null, expected, period.BlockYears);
        }).ToArray();
        var unit = UiText.Get(kind == ProbabilityEvent.Day ? "UnitDaysLower" : "UnitYearSegments");
        if (empiricalYearsColumn is not null)
            empiricalYearsColumn.Visibility = kind == ProbabilityEvent.Day ? Visibility.Visible : Visibility.Collapsed;
        AdvancedProbabilityStatus.Text = rows.All(row => !row.Observed.HasValue)
            ? UiText.Format("EmpiricalInsufficient", EmpiricalProbability.MinimumYears)
            : UiText.Format("EmpiricalSampleNote", unit, EmpiricalProbability.MinimumIntervalYears);
        EmpiricalProbabilityTable.ItemsSource = rows;
        ChartPoint Point(EmpiricalRow row) => new(row.X, row.Observed ?? double.NaN, $"{row.Period} · Historical {ProbabilityPercent(row.Observed ?? double.NaN)}\n" +
            $"{row.Events} events · {row.ObservedSamples} {unit}\n{row.IntervalDetails}", row.Frequency.Low95 ?? double.NaN, row.Frequency.High95 ?? double.NaN);
        var observedSeries = new ChartSeries(CityColors[0], 0, ChartKind.Line, rows.Select(Point).ToArray());
        var normalSeries = new ChartSeries(CityColors[1], 1, ChartKind.Line, rows.Select(row =>
            new ChartPoint(row.X, row.Normal ?? double.NaN, $"{row.Period} · Normal {ProbabilityPercent(row.Normal ?? double.NaN)}")).ToArray());
        EmpiricalProbabilityChart.Model = new(.5, 36.5, 0, 100, [normalSeries, observedSeries], "%",
            Ticks: ShortMonths.Select((name, index) => ((double)(index * 3 + 2), name)).ToArray(), PointsPerMonth: 3);
    }

    private void ShowBacktestContext(BacktestResult result)
    {
        AdvancedProbabilityStatus.Text = result.Comparisons.Length == 0
            ? UiText.Get("BacktestNoOutcomes")
            : UiText.Format("BacktestContextLine", result.InitialTraining.First, result.InitialTraining.Last);
    }

    private void BacktestSelectionChanged(object sender, SelectionChangedEventArgs e) => RenderCalibration();

    private void RenderCalibration()
    {
        if (BacktestTable?.SelectedItem is not BacktestRow row)
        {
            if (CalibrationChart is not null) CalibrationChart.Model = null;
            if (CalibrationTable is not null) CalibrationTable.ItemsSource = null;
            if (BacktestDetails is not null) BacktestDetails.Text = "";
            return;
        }
        var comparison = row.Comparison;
        var decision = comparison.Model == ProbabilityModel.Normal ? UiText.Get("BacktestDecisionNormal") :
            comparison.SupportsCandidate ? UiText.Get("BacktestDecisionImproved") :
            comparison.Years.Length < 5 ? UiText.Get("BacktestDecisionTooFewYears") :
            UiText.Get("BacktestDecisionNotMet");
        BacktestDetails.Text = UiText.Format("BacktestDetailsFormat", row.Model, row.Event,
            string.Join(", ", comparison.Years.Select(year => year.Year)), decision) +
            (comparison.Model == ProbabilityModel.Normal ? "" : " " + UiText.Get("BacktestCalibrationLegend"));
        if (comparison.Model != ProbabilityModel.Empirical && comparison.MatchedEmpirical is { } empirical)
        {
            BacktestDetails.Text += $"\nMatched historical empirical baseline ({empirical.Count:N0} outcomes) · " +
                $"Brier {empirical.Brier:0.0000} · log loss {empirical.LogLoss:0.0000}";
            if (comparison.EmpiricalDifference is { } interval)
                BacktestDetails.Text += $"\nCandidate minus empirical, 95% paired intervals · Brier [{interval.BrierLow:0.0000}, {interval.BrierHigh:0.0000}] · " +
                    $"log loss [{interval.LogLossLow:0.0000}, {interval.LogLossHigh:0.0000}]";
            if (backtestResult?.RecommendedFor(comparison.Event) is { } recommendation)
                BacktestDetails.Text += $"\n{recommendation.Reason}";
        }
        var diagonal = new ChartSeries((Brush)FindResource("Muted"), 1, ChartKind.Line,
            [new(0, 0, ""), new(100, 100, "")], Reference: true);
        var series = new List<ChartSeries> { diagonal, CalibrationSeries(row.Model, comparison.Candidate, 0) };
        var normalLabel = UiText.Get("ModelNormal");
        if (comparison.Model != ProbabilityModel.Normal) series.Add(CalibrationSeries(normalLabel, comparison.Normal, 1));
        CalibrationChart.Model = new(0, 100, 0, 100, series, UiText.Get("ColObservedPct"), XTitle: UiText.Get("ColPredictedPct"),
            Ticks: [(0, "0"), (25, "25"), (50, "50"), (75, "75"), (100, "100")]);
        CalibrationTable.ItemsSource = comparison.Candidate.Calibration.SelectMany((bin, index) =>
        {
            var candidate = CalibrationRow.From(row.Model, bin, index);
            return comparison.Model == ProbabilityModel.Normal ? new[] { candidate } :
                new[] { candidate, CalibrationRow.From(normalLabel, comparison.Normal.Calibration[index], index) };
        }).Where(bin => bin.Count > 0).ToArray();

        ChartSeries CalibrationSeries(string label, ForecastScore score, int index) => new(CityColors[index], index, ChartKind.Line,
            score.Calibration.Select((bin, binIndex) => new ChartPoint(bin.Prediction * 100, bin.Observed * 100,
                $"{label} · Bin {10 * binIndex}–{10 * (binIndex + 1)}%\nPredicted {bin.Prediction:P1} · Observed {bin.Observed:P1} · {bin.Count:N0} outcomes")).ToArray());
    }

    private sealed record ProbabilityInput(ClimateCity City, YearRange Years, TemperatureMeasure Measure, ThresholdDirection Direction, double Threshold)
    {
        internal ProbabilitySettings Settings => new([Threshold], Measure, Direction, City.City.Id);
    }

    private sealed record EmpiricalRow(string Period, int X, EventFrequency Frequency, double? Normal, int Expected, int BlockYears)
    {
        public double? Observed => Frequency.Percent;
        public int Events => Frequency.Events;
        public int Years => Frequency.Years;
        public string ObservedSamples => $"{Frequency.Observations:N0} / {Expected:N0}";
        public string Interval => Frequency.Low95 is { } low ? $"{low:0.0}–{Frequency.High95:0.0}"
            : Observed.HasValue ? "Unavailable" : "Insufficient data";
        public string IntervalDetails => !Observed.HasValue ? "Too few eligible years for a historical estimate."
            : !Frequency.Low95.HasValue ? Frequency.Years < EmpiricalProbability.MinimumIntervalYears
                ? $"The historical estimate is available. The interval requires {EmpiricalProbability.MinimumIntervalYears} eligible years."
                : "The historical estimate is available. An interval requires both events and non-events."
            : $"95% interval: {Interval}. " + (BlockYears == 1
                ? "Bootstrap resamples individual years." : "Bootstrap resamples contiguous two-year blocks.");
    }

    private sealed record BacktestRow(ModelComparison Comparison)
    {
        public string Event => ProbabilityEvents[(int)Comparison.Event];
        public string Model => Comparison.Model switch
        {
            ProbabilityModel.Normal => UiText.Get("ModelNormal"),
            ProbabilityModel.Empirical => UiText.Get("ModelEmpirical"),
            ProbabilityModel.SkewNormal => UiText.Get("ModelSkewNormal"),
            ProbabilityModel.KernelDensity => "KDE",
            ProbabilityModel.Autoregressive => "AR(1)",
            ProbabilityModel.RollingEmpirical5 => "Rolling 5y (empirical)",
            ProbabilityModel.RollingEmpirical10 => "Rolling 10y (empirical)",
            ProbabilityModel.RollingEmpirical15 => "Rolling 15y (empirical)",
            ProbabilityModel.RecencyWeightedEmpirical => "Recency-weighted (10y HL)",
            ProbabilityModel.TrendAdjustedNormal => "Trend-adjusted normal",
            ProbabilityModel.ReferenceNormal30 => "Fixed 30-year reference normal",
            _ => Comparison.Model.ToString()
        };
        public int Count => Comparison.Candidate.Count;
        public int Years => Comparison.Years.Length;
        public double Brier => Comparison.Candidate.Brier;
        public double LogLoss => Comparison.Candidate.LogLoss;
        public double? NormalBrier => Comparison.Model == ProbabilityModel.Normal ? null : Comparison.Normal.Brier;
        public double? NormalLogLoss => Comparison.Model == ProbabilityModel.Normal ? null : Comparison.Normal.LogLoss;
    }

    private sealed record CalibrationRow(string Bin, string Model, double Predicted, double Observed, int Count)
    {
        public static CalibrationRow From(string model, CalibrationBin bin, int index) =>
            new($"{10 * index}–{10 * (index + 1)}%", model, 100 * bin.Prediction, 100 * bin.Observed, bin.Count);
    }
}

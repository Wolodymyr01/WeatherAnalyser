using System.IO;
using System.Windows;
using System.Windows.Controls;
using WeatherAnalyser;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static void AdvancedStatistics()
    {
        TrendSeries();
        EmpiricalFrequencies();
        BacktestScores();
        ProbabilityThresholdBoundaries();
    }

    private static void TrendSeries()
    {
        var years = new YearRange(2000, 2005);
        var city = DailyFixture(new(2000, 1, 1), new(2005, 12, 31),
            date => date == new DateOnly(2002, 7, 1) ? null : date.Year - 2000);
        var settings = new TrendSettings(TemperatureMeasure.Mean, ClimateSeason.Annual, new(2000, 2003), 2);
        var trend = ClimateTrends.Calculate(city, years, settings);
        Equal(3, trend.ReferenceYears, "Only complete periods contribute to annual normal");
        Equal(4, trend.ExpectedReferenceYears, "All reference years are disclosed");
        Near(4d / 3, trend.Normal!.Value, "Reference years receive equal weight");
        Equal(366, trend.Series[0].ExpectedDays, "Leap year has one additional expected day");
        Equal(364, trend.Series[2].ValidDays, "Gap is counted in annual coverage");
        True(trend.Series[2].Temperature is null && trend.Series[3].RollingAnomaly is null, "Missing year breaks both series");
        Near(3.5 - 4d / 3, trend.Series[4].RollingAnomaly!.Value, "Trailing mean resumes after consecutive years");
        Near(10, trend.RegressionPerDecade!.Value, "Regression uses actual years across gap");
        Near(10, trend.SenPerDecade!.Value, "Sen slope uses actual years across gap");
        Near(1, trend.KendallTau!.Value, "Ordered years are perfectly concordant");
        Equal<int?>(10, trend.KendallScore, "Five eligible years produce ten concordant pairs");
        var secondCity = DailyFixture(new(2000, 1, 1), new(2005, 12, 31),
            date => date == new DateOnly(2005, 7, 1) ? null : 10 - (date.Year - 2000)) with { City = London };
        var paired = ClimateTrends.Calculate([city, secondCity], years, settings);
        True(paired.All(row => row.TrendYearsUsed.SequenceEqual(new[] { 2000, 2001, 2003, 2004 })),
            "Cities use identical complete years for comparable fitted trends");
        True(paired.All(row => row.ReferenceYearsUsed.SequenceEqual(new[] { 2000, 2001, 2003 })),
            "Cities calculate normals over identical eligible reference years");

        var winter = ClimateTrends.Calculate(city, years, settings with { Season = ClimateSeason.Winter });
        Equal(60, winter.Series[0].ValidDays, "First winter does not borrow December from outside the available history");
        Equal(91, winter.Series[4].ValidDays, "Leap winter includes 29 February and previous December");
        Near((31 * 3d + 60 * 4d) / 91, winter.Series[4].Temperature!.Value, "Winter uses the January year");
        var flat = ClimateTrends.Calculate(DailyFixture(new(2000, 1, 1), new(2005, 12, 31), _ => 5), years,
            settings with { Reference = new(2000, 2001) });
        True(flat.Normal is null && flat.Series[1].RollingTemperature == 5, "Absolute rolling values work without a usable normal");
        Equal<double?>(0, flat.SenPerDecade, "Constant temperature has zero slope");
        True(flat.KendallTau is null && flat.KendallScore == 0, "All ties produce zero score and undefined tau");
        var dstYear = new YearRange(2025, 2025);
        var dstCity = ClimateAnalysis.Calculate(Fixture(Warsaw, dstYear), dstYear, new(new(2, 0), new(3, 0)));
        var dst = ClimateTrends.Calculate(dstCity, dstYear, settings with { Reference = null }).Series.Single();
        Equal(364, dst.ValidDays, "A DST window without readings has no daily statistic");
    }

    private static void EmpiricalFrequencies()
    {
        var years = new YearRange(2000, 2021);
        var city = DailyFixture(new(2000, 1, 1), new(2021, 12, 31), date =>
            date.Month == 2 && date.Day >= 21 ? date.Year < 2011 || date.Year == 2021 && date.Day == 21 ? 10 :
                date.Year == 2021 ? null : 0 : null);
        var settings = new ProbabilitySettings([10], TemperatureMeasure.Mean, ThresholdDirection.AtOrAbove, Warsaw.Id);
        var result = EmpiricalProbability.Calculate(city, years, settings).Single(row => row.Month == 2 && row.Segment == 2);
        var warmDays = Enumerable.Range(2000, 11).Sum(year => DateTime.DaysInMonth(year, 2) - 20);
        var coldDays = Enumerable.Range(2011, 10).Sum(year => DateTime.DaysInMonth(year, 2) - 20);
        Equal(warmDays + 1, result.Day.Events, "Threshold equality and valid days from partial periods count");
        Equal(warmDays + coldDays + 1, result.Day.Observations, "Daily denominator uses only valid days");
        Equal(warmDays + coldDays + 8, result.ExpectedDays, "Expected dates include both common and leap Februaries");
        Equal(21, result.Any.Observations, "A partial year-segment is excluded from joint events");
        Equal(11, result.Any.Events, "Any-day counts one event per warm complete year");
        Equal(11, result.All.Events, "All-days retains within-year dependence");
        Equal(2, result.BlockYears, "Adjacent dependent years trigger a block resample");
        True(result.Any.Low95 < result.Any.Percent && result.Any.High95 > result.Any.Percent, "Varying yearly clusters have a nondegenerate interval");
        var repeat = EmpiricalProbability.Calculate(city, years, settings).Single(row => row.Month == 2 && row.Segment == 2);
        Equal(result, repeat, "Fixed seed gives exactly repeatable intervals");
        var below = EmpiricalProbability.Calculate(city, years, settings with { Direction = ThresholdDirection.AtOrBelow })
            .Single(row => row.Month == 2 && row.Segment == 2);
        Equal<double?>(100, below.All.Percent, "Joint equality includes all complete events in the opposite direction");
        True(below.All.Low95 is null, "All successes do not imply a precise 100% interval");

        var january = DailyFixture(new(2000, 1, 1), new(2002, 1, 10), date => date.Month == 1 && date.Day <= 10 ? 5 : null);
        var month = january.Months[0];
        month.Days[11] = month.Days[10]; // Duplicate and missing date in the same year.
        month.Days[21] = month.Days[21] with { Mean = double.NaN };
        var partial = EmpiricalProbability.Calculate(january, new(2000, 2002), settings).First();
        Equal(27, partial.Day.Observations, "Duplicate dates and nonfinite values are excluded");
        True(partial.Any.Percent is null, "Insufficient complete years have no joint estimate");
    }

    private static void BacktestScores()
    {
        var years = new YearRange(2000, 2012);
        var settings = new ProbabilitySettings([5], TemperatureMeasure.Mean, ThresholdDirection.AtOrAbove, Warsaw.Id);
        ClimateCity Constant(double future) => DailyFixture(new(2000, 1, 1), new(2012, 1, 10),
            date => date.Month == 1 && date.Day <= 10 ? date.Year <= 2009 ? 0 : date.Year == 2010 ? 10 : future : null);
        var earlier = ProbabilityBacktest.Calculate(Constant(10), new(2000, 2010), settings);
        var score = earlier.Comparisons.Single(row => row.Event == ProbabilityEvent.Day && row.Model == ProbabilityModel.Normal);
        Equal(2010, score.Years.Single().Year, "First ten years are exclusively training");
        Equal(10, score.Candidate.Count, "Single-day scores use one outcome per valid held-out day");
        Near(1, score.Candidate.Brier, "Zero forecast for an observed event has Brier score one");
        Near(-Math.Log(ProbabilityBacktest.LogLossFloor), score.Candidate.LogLoss, "Zero probability is clipped for log loss");
        Equal(10, score.Candidate.Calibration[0].Count, "Zero forecasts are included in first calibration bin");
        var futureChanged = ProbabilityBacktest.Calculate(Constant(-100), years, settings);
        foreach (var row in earlier.Comparisons)
        {
            var later = futureChanged.Comparisons.Single(entry => entry.Model == row.Model && entry.Event == row.Event);
            Equal(row.Years[0], later.Years[0], "Changing future observations cannot change an earlier held-out score");
        }
        var warm = ProbabilityBacktest.Calculate(Constant(10), new(2000, 2010),
            settings with { Direction = ThresholdDirection.AtOrBelow });
        var one = warm.Comparisons.Single(row => row.Model == ProbabilityModel.Normal && row.Event == ProbabilityEvent.Day);
        Equal(10, one.Candidate.Calibration[^1].Count, "Probability one is included in last calibration bin");
        Near(1, one.Candidate.Brier, "Certain prediction for a non-event has Brier score one");
        True(earlier.Comparisons.All(row => row.Model is ProbabilityModel.Normal or ProbabilityModel.Empirical),
            "Constant training data cannot fit the alternatives");

        var clustered = DailyFixture(new(2000, 1, 1), new(2012, 1, 10),
            date => date.Month == 1 && date.Day <= 10 ? 4 * (date.Year % 2) + date.Day / 2d : null);
        var comparison = ProbabilityBacktest.Calculate(clustered, years, settings);
        var ar = comparison.Comparisons.Single(row => row.Model == ProbabilityModel.Autoregressive && row.Event == ProbabilityEvent.AnyDay);
        var arAgain = ProbabilityBacktest.Calculate(clustered, years, settings).Comparisons
            .Single(row => row.Model == ar.Model && row.Event == ar.Event);
        Near(ar.Candidate.LogLoss, arAgain.Candidate.LogLoss, "Joint simulation is deterministic");
        Equal(ar.Candidate.Count, ar.Normal.Count, "The candidate and matched normal score the same outcomes");
        True(comparison.Comparisons.Any(row => row.Model == ProbabilityModel.KernelDensity) &&
            comparison.Comparisons.Any(row => row.Model == ProbabilityModel.SkewNormal), "Eligible samples fit both daily alternatives");
        True(comparison.Comparisons.All(row => row.Event == ProbabilityEvent.Day ||
            row.Model is not (ProbabilityModel.SkewNormal or ProbabilityModel.KernelDensity)), "Marginal models do not predict joint events");
    }

    private static void ProbabilityThresholdBoundaries()
    {
        const double threshold = 5;
        var years = new YearRange(2000, 2010);
        foreach (var direction in Enum.GetValues<ThresholdDirection>())
        {
            var sign = direction == ThresholdDirection.AtOrAbove ? 1 : -1;
            foreach (var (distance, expected) in new[] { (0.000005, 1d), (0.000015, 0d) })
            {
                var climate = DailyFixture(new(2000, 1, 1), new(2010, 1, 10), date =>
                    date.Month == 1 && date.Day <= 10 ? threshold - sign * distance + (date.Day - 5.5) * 1e-8 : null);
                var settings = new ProbabilitySettings([threshold], TemperatureMeasure.Mean, direction, Warsaw.Id);
                var normal = TemperatureProbability.Calculate(climate, years, settings)[0];
                var empirical = EmpiricalProbability.Calculate(climate, years, settings)[0];
                Near(expected * 100, normal.DayPercent, "Gaussian mass applies the direction-specific tolerance");
                Near(expected * 100, empirical.Day.Percent!.Value, "Empirical outcomes share the Gaussian event boundary");

                var comparisons = ProbabilityBacktest.Calculate(climate, years, settings).Comparisons;
                foreach (var model in new[] { ProbabilityModel.Normal, ProbabilityModel.Empirical, ProbabilityModel.KernelDensity, ProbabilityModel.SkewNormal })
                {
                    var occupied = comparisons.Single(row => row.Model == model && row.Event == ProbabilityEvent.Day)
                        .Candidate.Calibration.Single(bin => bin.Count > 0);
                    Near(expected, occupied.Prediction, $"{model} uses the shared event boundary");
                    Near(expected, occupied.Observed, "Held-out labels use the shared event boundary");
                }
            }
        }
    }

    private static ClimateCity DailyFixture(DateOnly first, DateOnly last, Func<DateOnly, double?> value)
    {
        var days = new List<TemperatureDay>();
        for (var date = first; date <= last; date = date.AddDays(1))
            if (value(date) is { } temperature) days.Add(new(date, temperature, temperature, temperature));
        var months = days.ToLookup(day => day.Date.Month);
        return new(Warsaw, Enumerable.Range(1, 12).Select(month =>
            new ClimateMonth(month, new Dictionary<int, int>(), months[month].ToArray(), [], [])).ToArray(), "");
    }

    private static void Near(double expected, double actual, string label) =>
        True(Math.Abs(expected - actual) < 1e-8, $"{label} ({expected} vs {actual})");

    private static void CheckAdvancedStatisticsDashboard(MainWindow window, TabControl tabs, string screenshots, YearRange range)
    {
        tabs.SelectedItem = Control<TabItem>(window, "StatisticsTab");
        Control<RadioButton>(window, "TrendsModeButton").IsChecked = true;
        var trendSummary = Control<DataGrid>(window, "TrendSummary");
        var trendStatus = Control<TextBlock>(window, "TrendStatus");
        Pump(() => trendSummary.Items.Count == 4, () => trendStatus.Text);
        var chart = Control<ChartView>(window, "TrendChart");
        Equal(8, chart.Model!.Series.Count, "Trends show observed and rolling series for four offline cities");
        Control<ComboBox>(window, "TrendPlot").SelectedIndex = 1;
        Equal(8, chart.Model!.Series.Count, "Absolute temperature can be selected independently of the normal");
        var trendDetails = Control<DataGrid>(window, "TrendTable");
        Equal(4, trendDetails.Columns.Count, "Trend details leave coverage counts out of the chronological table");
        Equal(nameof(TrendPoint.RollingTemperature), ((System.Windows.Data.Binding)((DataGridTextColumn)trendDetails.Columns[^1]).Binding).Path.Path,
            "The rolling detail follows the absolute chart selection");
        Equal(5, trendSummary.Columns.Count, "Common reference and fit coverage is shown once outside the summary grid");
        Control<ComboBox>(window, "TrendPlot").SelectedIndex = 0;
        Equal(nameof(TrendPoint.RollingAnomaly), ((System.Windows.Data.Binding)((DataGridTextColumn)trendDetails.Columns[^1]).Binding).Path.Path,
            "The rolling detail follows the anomaly chart selection");
        Control<TextBox>(window, "ReferenceFirst").Text = "1900";
        Click(window, "TrendApply");
        True(trendStatus.Text.Contains("within"), "Invalid reference years receive inline feedback");
        Control<TextBox>(window, "ReferenceFirst").Text = (range.Last - 19).ToString();
        Control<ComboBox>(window, "TrendSeason").SelectedIndex = 1;
        Click(window, "TrendApply");
        Click(window, "CancelTrend");
        True(trendStatus.Text.Contains("canceled"), "Trend work can be canceled");
        Click(window, "TrendApply");
        Pump(() => trendStatus.Text.Contains("Winter") && trendSummary.Items.Count == 4, () => trendStatus.Text);
        var trendTable = Control<DataGrid>(window, "TrendTable");
        Equal(range.First, NumericCells.Field(trendTable.Items[0], "Year"), "Trend details remain chronological");
        True(NumericCells.Field(trendTable.Items[0], "Temperature") is null, "Winter outside the available history is visibly missing");
        True(trendTable.Columns[1].CellStyle is not null && trendTable.Columns[2].CellStyle is not null,
            "Absolute and signed trend columns use shared color mappings");
        Control<ComboBox>(window, "TrendCity").SelectedIndex = 3;
        var width = window.Width;
        window.Width = window.MinWidth;
        Snapshot(window, Path.Combine(screenshots, "trends-dark.png"));
        Click(window, "ThemeButton");
        Snapshot(window, Path.Combine(screenshots, "trends-light.png"));
        trendTable.BringIntoView();
        Snapshot(window, Path.Combine(screenshots, "trends-details-light.png"));
        window.Width = width;

        tabs.SelectedItem = Control<TabItem>(window, "ProbabilityTab");
        Control<RadioButton>(window, "EmpiricalProbabilityMode").IsChecked = true;
        var thresholds = Control<ComboBox>(window, "AdvancedThreshold");
        thresholds.SelectedIndex = 2;
        var empirical = Control<DataGrid>(window, "EmpiricalProbabilityTable");
        var probabilityStatus = Control<TextBlock>(window, "AdvancedProbabilityStatus");
        Pump(() => empirical.Items.Count == 36, () => probabilityStatus.Text);
        var eventPicker = Control<ComboBox>(window, "ComparisonEvent");
        True(eventPicker.Focusable && eventPicker.IsTabStop, "Event picker participates in keyboard navigation");
        eventPicker.SelectedIndex = 1;
        var empiricalChart = Control<ChartView>(window, "EmpiricalProbabilityChart").Model!;
        Equal(100d, empiricalChart.YMax, "Probability comparison uses a fixed percent axis");
        Equal(2, empiricalChart.Series.Count, "Observed and normal estimates are drawn together");
        Equal("Jan 1–10", NumericCells.Field(empirical.Items[0], "Period"), "Observed results preserve segment order");
        Snapshot(window, Path.Combine(screenshots, "empirical-light.png"));
        Click(window, "ThemeButton");
        Snapshot(window, Path.Combine(screenshots, "empirical-dark.png"));
        empirical.BringIntoView();
        Snapshot(window, Path.Combine(screenshots, "empirical-details-dark.png"));

        Control<RadioButton>(window, "BacktestProbabilityMode").IsChecked = true;
        Click(window, "RunBacktest");
        Click(window, "CancelProbabilityWork");
        True(probabilityStatus.Text.Contains("canceled"), "Backtesting can be canceled without publishing stale results");
        Click(window, "RunBacktest");
        var scoreTable = Control<DataGrid>(window, "BacktestTable");
        Pump(() => scoreTable.Items.Count > 3, () => probabilityStatus.Text);
        var scoreRows = scoreTable.Items.Cast<object>().ToArray();
        var candidate = Array.FindIndex(scoreRows, row => Equals(NumericCells.Field(row, "Model"), "Empirical"));
        True(candidate >= 0, "Backtest reports the empirical candidate");
        scoreTable.SelectedIndex = candidate;
        var calibration = Control<DataGrid>(window, "CalibrationTable");
        True(calibration.Items.Count > 0, "Calibration bins expose counts independently of chart tooltips");
        scoreTable.BringIntoView();
        Snapshot(window, Path.Combine(screenshots, "backtest-dark.png"));
        Control<ChartView>(window, "CalibrationChart").BringIntoView();
        Snapshot(window, Path.Combine(screenshots, "backtest-calibration-dark.png"));
        Click(window, "ThemeButton");
        scoreTable.BringIntoView();
        Snapshot(window, Path.Combine(screenshots, "backtest-light.png"));
        Click(window, "ThemeButton");
        Control<RadioButton>(window, "NormalProbabilityMode").IsChecked = true;
    }

    private static void CheckShortSavedAnalysis(MainWindow window, string root)
    {
        var years = new YearRange(2024, 2024);
        var windowHours = new LocalWindow(default, default, AllDay: true);
        var city = ClimateAnalysis.Calculate(Fixture(Warsaw, years), years, windowHours);
        city = city with { City = city.City with { Name = "Very long city name for a one-year climate analysis" } };
        var path = Path.Combine(root, "short-climate.weatheranalysis");
        AnalysisStore.Save(path, new(years, years, windowHours, [city], 0, null,
            20, TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 4, 1, 36));
        var load = window.LoadAnalysisFileAsync(path);
        Pump(() => load.IsCompleted);
        load.GetAwaiter().GetResult();
        Control<RadioButton>(window, "TrendsModeButton").IsChecked = true;
        var trend = Control<DataGrid>(window, "TrendSummary");
        Pump(() => trend.Items.Count == 1);
        True(NumericCells.Field(trend.Items[0], "Normal") is null, "A single-year saved analysis has no reference normal");
        Control<ComboBox>(window, "TrendPlot").SelectedIndex = 1;
        Equal(2, Control<ChartView>(window, "TrendChart").Model!.Series.Count, "Single-city series is available without a normal");
        Control<TabControl>(window, "DashboardTabs").SelectedItem = Control<TabItem>(window, "ProbabilityTab");
        Control<RadioButton>(window, "BacktestProbabilityMode").IsChecked = true;
        True(!Control<Button>(window, "RunBacktest").IsEnabled, "Backtest explains and rejects an insufficient year range");
        Control<RadioButton>(window, "EmpiricalProbabilityMode").IsChecked = true;
        var status = Control<TextBlock>(window, "AdvancedProbabilityStatus");
        Pump(() => status.Text.Contains("Insufficient observed data"), () => status.Text);
    }
}

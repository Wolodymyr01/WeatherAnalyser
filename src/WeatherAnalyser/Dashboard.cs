using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private static readonly HashSet<string> NonMetricColumns = ["City", "Country", "Month", "Period", "Measure", "Coverage", "Type", "Assessment"];
    private static readonly HashSet<string> TemperatureStatsFields = [nameof(StatsRow.Average), nameof(StatsRow.Median), nameof(StatsRow.P10), nameof(StatsRow.P90)];
    private static readonly HashSet<string> ProbabilityTempFields = [nameof(ProbabilityRow.Mean)];
    private static readonly HashSet<string> RankingTempFields = [nameof(RankingRow.MinTemp), nameof(RankingRow.MeanTemp), nameof(RankingRow.MaxTemp)];
    private string? temperatureSortField;
    private ListSortDirection temperatureSortDirection;

    private void ConfigureTables()
    {
        Configure(TemperatureTable, TemperatureStatsFields, (nameof(StatsRow.City), "City", 1.6), (nameof(StatsRow.Measure), "Daily statistic", 1.2),
            (nameof(StatsRow.Average), "Mean", .65), (nameof(StatsRow.Sd), "SD", .55), (nameof(StatsRow.Median), "Median", .65),
            (nameof(StatsRow.P10), "P10", .55), (nameof(StatsRow.P90), "P90", .55), (nameof(StatsRow.Delta), "Δ (matched n)", 1.1));
        Configure(PrecipitationTable, (nameof(StatsRow.City), "City", 1.6), (nameof(StatsRow.Measure), "Measure", 1.5),
            (nameof(StatsRow.Average), "Mean", .65), (nameof(StatsRow.Sd), "SD", .55), (nameof(StatsRow.Median), "Median", .65),
            (nameof(StatsRow.P10), "P10", .55), (nameof(StatsRow.P90), "P90", .55),
            (nameof(StatsRow.Coverage), "Valid years", .85), (nameof(StatsRow.Delta), "Δ (matched n)", 1.1));
        Configure(ConditionsTable, (nameof(ConditionRow.City), "City", 1.4), (nameof(ConditionRow.Type), "Weather type", 1.4),
            (nameof(ConditionRow.Share), "Share", .8), (nameof(ConditionRow.Hours), "Hours", .8),
            (nameof(ConditionRow.Delta), "Δ pp (matched months)", 1.3));
        Configure(DistributionTable, (nameof(NormalRow.City), "City", 1.6), (nameof(NormalRow.Count), "Days", .55),
            (nameof(NormalRow.Skew), "Skewness", .75), (nameof(NormalRow.Correlation), "Q–Q r", .65),
            (nameof(NormalRow.Assessment), "Descriptive assessment", 2.8));
        Configure(WetTable, (nameof(WetRow.City), "City", 1.4), (nameof(WetRow.Measure), "Measure", 1.2),
            (nameof(WetRow.Zero), "Zero totals", .9), (nameof(WetRow.Positive), "Positive n", .9),
            (nameof(WetRow.Median), "Positive median", 1), (nameof(WetRow.P10), "Positive P10", 1), (nameof(WetRow.P90), "Positive P90", 1));
        Configure(ThresholdTable, (nameof(ThresholdRow.City), "City", 2),
            (nameof(ThresholdRow.Below), "Below", .75), (nameof(ThresholdRow.Equal), "Equal", .75),
            (nameof(ThresholdRow.Above), "Above", .75), (nameof(ThresholdRow.Coverage), "Valid / sampled", 1.1));
        Configure(MonthlyThresholdTable, (nameof(MonthlyThresholdRow.Month), "Calendar period", 1.3), (nameof(MonthlyThresholdRow.City), "City", 2),
            (nameof(MonthlyThresholdRow.Mean), "Mean days", .8), (nameof(MonthlyThresholdRow.Minimum), "Min days", .75),
            (nameof(MonthlyThresholdRow.Maximum), "Max days", .75), (nameof(MonthlyThresholdRow.Coverage), "Years used", .9));
        NumericCells.Attach(CacheTable.Columns[4], nameof(CacheRow.MiB));
        ConfigureSegmentDifferenceTable(MeanDifferenceFirstHalf, 0);
        ConfigureSegmentDifferenceTable(MeanDifferenceSecondHalf, 18);
        Configure(ProbabilityTable, ProbabilityTempFields, (nameof(ProbabilityRow.Period), "Period", 1.15),
            (nameof(ProbabilityRow.Mean), "Mean °C", .8), (nameof(ProbabilityRow.Sd), "SD °C", .7),
            (nameof(ProbabilityRow.Day), "Single day", .9), (nameof(ProbabilityRow.Any), "At least one", 1),
            (nameof(ProbabilityRow.All), "Every day", .9));
        TemperatureTable.CanUserSortColumns = true;
        TemperatureTable.Sorting += (_, e) =>
        {
            e.Handled = true;
            temperatureSortField = e.Column.SortMemberPath;
            temperatureSortDirection = e.Column.SortDirection == ListSortDirection.Ascending
                ? ListSortDirection.Descending : ListSortDirection.Ascending;
            ApplyTemperatureSort();
        };
    }

    private static void Configure(DataGrid grid, params (string Field, string Header, double Width)[] columns) =>
        Configure(grid, null, columns);

    private static void Configure(DataGrid grid, HashSet<string>? temperatureFields,
        params (string Field, string Header, double Width)[] columns)
    {
        grid.CanUserSortColumns = false;
        foreach (var column in columns)
        {
            var cell = new DataGridTextColumn
            {
                Header = column.Header,
                Binding = new Binding(column.Field),
                SortMemberPath = column.Field,
                Width = new DataGridLength(column.Width, DataGridLengthUnitType.Star),
                MinWidth = 45
            };
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(TextBlock.Text)) { RelativeSource = RelativeSource.Self }));
            cell.ElementStyle = textStyle;
            if (temperatureFields?.Contains(column.Field) == true) NumericCells.AttachTemperature(cell, column.Field);
            else if (!NonMetricColumns.Contains(column.Field)) NumericCells.Attach(cell, column.Field);
            grid.Columns.Add(cell);
        }
    }

    private void ApplyTemperatureSort()
    {
        if (temperatureSortField is not { } field || CollectionViewSource.GetDefaultView(TemperatureTable.ItemsSource) is not ListCollectionView view)
            return;
        view.CustomSort = new NumericCells.RowComparer(field, temperatureSortDirection, !NonMetricColumns.Contains(field));
        foreach (var column in TemperatureTable.Columns)
            column.SortDirection = column.SortMemberPath == field ? temperatureSortDirection : null;
    }

    private void RefreshDashboard()
    {
        var index = Math.Max(0, MonthPicker.SelectedIndex);
        var monthName = MonthNames[index];
        var baselineId = (Baseline.SelectedItem as City)?.Id;
        var baseline = climate.FirstOrDefault(city => city.City.Id == baselineId)?.Months[index];

        Legend.Children.Clear();
        for (var cityIndex = 0; cityIndex < climate.Length; cityIndex++)
        {
            var city = climate[cityIndex].City;
            var entry = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 0) };
            var pen = ChartView.CreatePen(CityColors[cityIndex], cityIndex);
            entry.Children.Add(new Line
            {
                X1 = 0, X2 = 22, Y1 = 8, Y2 = 8, Stroke = pen.Brush, StrokeThickness = 2,
                StrokeDashArray = pen.DashStyle.Dashes, Width = 24, Height = 16, Margin = new Thickness(0, 0, 4, 0)
            });
            entry.Children.Add(new TextBlock
            {
                Text = city.Location, ToolTip = city.Display, FontSize = 12, VerticalAlignment = VerticalAlignment.Center
            });
            Legend.Children.Add(entry);
        }
        GridDetails.Text = climate.Length == 0 ? "Load a city to see its reported archive grid location."
            : string.Join("\n", climate.Select(city => $"{city.City.Display} · {city.Grid}"));

        TemperatureNote.Text = $"Hourly readings in {(displayedRange.HasValue ? displayedWindow : window)}. " +
            "Each month has three points for days 1–10, 11–20 and 21–end. Whiskers show the 10th–90th percentiles. Drag across a chart to zoom.";
        TemperatureTableTitle.Text = $"{monthName} temperature statistics · °C";
        PrecipitationTableTitle.Text = $"{monthName} precipitation statistics";
        ConditionsTitle.Text = $"{monthName} weather types";
        var tableMeasure = SelectedTemperature(TemperatureTableMeasure.SelectedIndex);
        TemperatureTable.ItemsSource = climate.Select(city =>
        {
            var month = city.Months[index];
            var stats = month.Temperature(tableMeasure);
            var delta = baseline is null || city.City.Id == baselineId ? null : FormatDifference(month.TemperatureDifference(baseline, tableMeasure));
            return StatsRow.From(city.City.Location, TemperatureLabels[(int)tableMeasure], stats,
                $"{stats.Count} / {month.TemperatureWindows}", delta);
        }).ToArray();
        ApplyTemperatureSort();
        PrecipitationTable.ItemsSource = climate.SelectMany(city =>
        {
            var month = city.Months[index];
            return Enum.GetValues<PrecipitationMeasure>().Select(measure =>
            {
                var stats = month.PrecipitationStats(measure);
                var delta = baseline is null || city.City.Id == baselineId ? null : FormatDifference(month.PrecipitationDifference(baseline, measure));
                return StatsRow.From(city.City.Location, $"{PrecipitationLabels[(int)measure]} ({PrecipitationUnits[(int)measure]})",
                    stats, $"{stats.Count} / {month.Precipitation.Length}", delta);
            });
        }).ToArray();

        SetTemperatureCharts(index);
        SetSegmentDifferences(baselineId);

        var precipCharts = new[] { RainChart, SnowChart, TotalChart };
        for (var metric = 0; metric < precipCharts.Length; metric++)
        {
            var measure = (PrecipitationMeasure)metric;
            var unit = PrecipitationUnits[metric];
            var series = SeasonalSeries(month => month.PrecipitationStats(measure), unit, "year-months");
            var axis = AxisRange(series.SelectMany(line => line.Points).Select(point => point.High), zero: true);
            SetSeasonal(precipCharts[metric], series, axis, metric == 2 ? "mm" : unit, index);
        }
        SetConditions(index, baseline, baselineId);
        SetDistributions(index);
        SetThreshold(index);
        SetProbability(index);
        UpdateAnalysisButtons();
    }

    private ChartSeries[] SeasonalSeries(Func<ClimateMonth, Summary> summarize, string unit, string samples) =>
        climate.Select((city, cityIndex) =>
        {
            var offset = (cityIndex - (climate.Length - 1) / 2d) * .075;
            var points = city.Months.Select(month =>
            {
                var stats = summarize(month);
                var tooltip = $"{city.City.Location} · {MonthNames[month.Month - 1]}\n" +
                    $"Mean {Format(stats.Mean)} {unit} · SD {Format(stats.StandardDeviation)} · " +
                    $"P10–P90 {Format(stats.P10)} to {Format(stats.P90)} · {stats.Count} {samples}";
                return new ChartPoint(month.Month + offset, stats.Mean, tooltip, stats.P10, stats.P90);
            }).ToArray();
            return new ChartSeries(CityColors[cityIndex], cityIndex, ChartKind.Line, points);
        }).ToArray();

    private static void SetSeasonal(ChartView chart, ChartSeries[] series, Axis axis, string unit, int index) =>
        chart.Model = new(.5, 12.5, axis.Min, axis.Max, series, unit, ShortMonths, index + 1, SelectMonth: true,
            YIntervals: axis.Intervals);

    private void SetConditions(int index, ClimateMonth? baseline, int? baselineId)
    {
        var rows = new List<ConditionRow>();
        ConditionsLegend.Children.Clear();
        var series = Enum.GetValues<WeatherType>().Select(type =>
        {
            var label = WeatherLabels[(int)type];
            var points = climate.Select((city, cityIndex) =>
            {
                var month = city.Months[index];
                var share = month.WeatherShare(type);
                var count = month.Weather.Sum(row => row.Counts[(int)type]);
                var delta = baseline is null || city.City.Id == baselineId ? null : FormatDifference(month.WeatherDifference(baseline, type));
                rows.Add(new(city.City.Location, label, Percent(share), count.ToString("N0"), delta ?? "—"));
                return new ChartPoint(cityIndex + 1, share, $"{city.City.Location} · {label} · {Percent(share)} · {count:N0} hours");
            }).ToArray();
            if (points.Any(point => point.Y > 0))
            {
                var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 4) };
                legend.Children.Add(new Rectangle
                {
                    Width = 11, Height = 11, Fill = WeatherColors[(int)type], Margin = new Thickness(0, 0, 4, 0)
                });
                legend.Children.Add(new TextBlock { Text = label, FontSize = 12 });
                ConditionsLegend.Children.Add(legend);
            }
            return new ChartSeries(WeatherColors[(int)type], 0, ChartKind.Stack, points);
        }).ToArray();
        ConditionsTable.ItemsSource = rows.OrderBy(row => row.City).ToArray();
        ConditionsChart.Model = new(.5, Math.Max(1, climate.Length) + .5, 0, 100, series,
            "%", climate.Select(city => city.City.Name).ToArray());
        ConditionsCoverage.Text = string.Join("  •  ", climate.Select(city =>
        {
            var month = city.Months[index];
            return $"{city.City.Name} · {month.Weather.Sum(row => row.Valid):N0}/{month.Weather.Sum(row => row.Expected):N0} valid hours";
        }));
    }

    private void SetDistributions(int index)
    {
        var measure = (TemperatureMeasure)Math.Max(0, DistributionMeasure.SelectedIndex);
        DistributionTitle.Text = $"{MonthNames[index]} · {TemperatureLabels[(int)measure].ToLowerInvariant()} temperature";
        var series = climate.Select((city, cityIndex) =>
        {
            var values = city.Months[index].Days.Select(day => day.Get(measure)).Order().ToArray();
            return (city, cityIndex, values, stats: Summary.From(values), qq: NormalPlot.From(values));
        }).ToArray();
        var x = AxisRange(series.SelectMany(item => item.values));
        var y = AxisRange(series.SelectMany(item => new[] { item.stats.P10, item.stats.P90 }));

        var boxes = series.Where(item => item.values.Length > 0).Select(item => new ChartSeries(
            CityColors[item.cityIndex], item.cityIndex, ChartKind.Box, [new ChartPoint(item.cityIndex + 1, item.stats.Median,
                $"{item.city.City.Location} · median {Format(item.stats.Median)} °C · {item.stats.Count} days",
                item.stats.P10, item.stats.P90, Summary.Quantile(item.values, .25), Summary.Quantile(item.values, .75))])).ToArray();
        BoxChart.Model = new(.5, Math.Max(1, climate.Length) + .5, y.Min, y.Max, boxes, "°C",
            climate.Select(city => city.City.Name).ToArray(), YIntervals: y.Intervals);

        const int bins = 16;
        var step = (x.Max - x.Min) / bins;
        var histogram = series.Where(item => item.values.Length > 0).Select(item =>
        {
            var frequencies = new int[bins];
            foreach (var value in item.values) frequencies[Math.Clamp((int)((value - x.Min) / step), 0, bins - 1)]++;
            var points = frequencies.Select((count, bin) =>
            {
                var low = x.Min + bin * step;
                var high = low + step;
                var share = 100d * count / item.values.Length;
                return new ChartPoint((low + high) / 2, share,
                    $"{item.city.City.Location} · {Format(low)} to {Format(high)} °C · {Percent(share)} ({count} days)", low, high);
            }).ToArray();
            return new ChartSeries(CityColors[item.cityIndex], item.cityIndex, ChartKind.Histogram, points);
        }).ToArray();
        var histRange = AxisRange(histogram.SelectMany(item => item.Points).Select(point => point.Y), zero: true);
        HistogramChart.Model = new(x.Min, x.Max, 0, histRange.Max, histogram, "%", XTitle: "Observed temperature (°C)",
            YIntervals: histRange.Intervals);

        var qqSeries = new List<ChartSeries>();
        var zLimit = Math.Max(2, Math.Ceiling(series.SelectMany(item => item.qq.Theoretical).DefaultIfEmpty().Max()));
        foreach (var item in series.Where(item => item.qq.Theoretical.Length > 0))
        {
            var color = CityColors[item.cityIndex];
            var slope = (item.qq.UpperQuartile - item.qq.LowerQuartile) / (2 * .67448975);
            var intercept = (item.qq.UpperQuartile + item.qq.LowerQuartile) / 2;
            if (slope > 0)
                qqSeries.Add(new(color, 1, ChartKind.Line,
                    [new(-zLimit, intercept - zLimit * slope, ""), new(zLimit, intercept + zLimit * slope, "")], Reference: true));
            qqSeries.Add(new(color, item.cityIndex, ChartKind.Points, item.qq.Theoretical.Select((quantile, position) =>
                new ChartPoint(quantile, item.qq.Observed[position],
                    $"{item.city.City.Location} · {Format(item.qq.Observed[position])} °C at z = {quantile:F2}")).ToArray()));
        }
        QqChart.Model = new(-zLimit, zLimit, x.Min, x.Max, qqSeries, "°C", XTitle: "Theoretical normal quantile",
            YIntervals: x.Intervals);
        DistributionTable.ItemsSource = series.Select(item => new NormalRow(item.city.City.Location, item.values.Length.ToString("N0"),
            Format(item.stats.Skewness, "0.00"), Format(item.qq.Correlation, "0.000"), Assessment(item.stats, item.qq))).ToArray();

        WetTable.ItemsSource = climate.SelectMany(city => new[] { PrecipitationMeasure.Rain, PrecipitationMeasure.Snowfall }.Select(metric =>
        {
            var values = city.Months[index].Precipitation.Select(row => row.Get(metric)).Where(double.IsFinite).ToArray();
            var positive = Summary.From(values.Where(value => value > 0));
            var zero = values.Length > 0 ? Percent(100d * (values.Length - positive.Count) / values.Length) : "—";
            return new WetRow(city.City.Location, $"{PrecipitationLabels[(int)metric]} ({PrecipitationUnits[(int)metric]})",
                zero, positive.Count.ToString("N0"), Format(positive.Median), Format(positive.P10), Format(positive.P90));
        })).ToArray();
    }

    private static string Assessment(Summary stats, NormalPlot plot)
    {
        if (stats.Count < 20) return "Too few days to assess shape";
        if (!double.IsFinite(plot.Correlation)) return "Constant values";
        if (plot.Correlation >= .99 && Math.Abs(stats.Skewness) <= .35) return "Close to normal by these diagnostics";
        if (Math.Abs(stats.Skewness) > .35) return stats.Skewness > 0 ? "Skewed toward warmer values" : "Skewed toward colder values";
        return "Departures from normal in the Q–Q plot";
    }

    private static Axis AxisRange(IEnumerable<double> observations, bool zero = false)
    {
        var values = observations.Where(double.IsFinite).ToArray();
        if (values.Length == 0) return new(0, 1, 4);
        var low = zero ? 0 : values.Min();
        var high = values.Max();
        var span = high - low;
        var padding = span > 0 ? span * .035 : 1;
        var min = zero ? 0 : low - padding;
        var max = high + padding;
        var rawStep = (max - min) / 5d;
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(rawStep)));
        var normalized = rawStep / magnitude;
        var step = (normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 2.5 ? 2.5 : normalized <= 5 ? 5 : 10) * magnitude;
        var first = zero ? 0 : Math.Floor(min / step) * step;
        var last = Math.Ceiling(max / step) * step;
        return new(first, last, (int)Math.Round((last - first) / step));
    }

    private readonly record struct Axis(double Min, double Max, int Intervals);

    private static string Format(double value, string pattern = "0.0") => double.IsFinite(value) ? value.ToString(pattern) : "—";
    private static string Percent(double value) => double.IsFinite(value) ? $"{value:0.0}%" : "—";
    private static string FormatDifference(Difference value) =>
        value.Count > 0 ? $"{value.Value:+0.0;-0.0;0.0} ({value.Count:N0})" : "—";

    private sealed record StatsRow(string City, string Measure, string Average, string Sd, string Median,
        string P10, string P90, string Coverage, string Delta)
    {
        public static StatsRow From(string city, string measure, Summary stats, string coverage, string? delta) =>
            new(city, measure, Format(stats.Mean), Format(stats.StandardDeviation), Format(stats.Median),
                Format(stats.P10), Format(stats.P90), coverage, delta ?? "—");
    }
    private sealed record ConditionRow(string City, string Type, string Share, string Hours, string Delta);
    private sealed record NormalRow(string City, string Count, string Skew, string Correlation, string Assessment);
    private sealed record WetRow(string City, string Measure, string Zero, string Positive, string Median, string P10, string P90);
}

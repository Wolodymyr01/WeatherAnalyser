using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private static readonly HashSet<string> NonMetricColumns = ["City", "Country", "Month", "Period", "Measure", "Coverage", "Type", "Assessment", "Shape"];
    private static readonly HashSet<string> TemperatureStatsFields = [nameof(StatsRow.Average), nameof(StatsRow.Median), nameof(StatsRow.P10), nameof(StatsRow.P90)];
    private static readonly HashSet<string> ProbabilityTempFields = [nameof(ProbabilityRow.Mean)];
    private static readonly HashSet<string> ProbabilityBoundedFields = [nameof(ProbabilityRow.Day), nameof(ProbabilityRow.Any), nameof(ProbabilityRow.All)];
    private static readonly HashSet<string> RankingTempFields = [nameof(RankingRow.MinTemp), nameof(RankingRow.MeanTemp), nameof(RankingRow.MaxTemp)];
    private static readonly HashSet<string> RankingBoundedFields = [nameof(RankingRow.Clear)];
    private static readonly HashSet<string> DistributionTempFields = [nameof(NormalRow.Mean), nameof(NormalRow.P10), nameof(NormalRow.Median), nameof(NormalRow.P90)];
    private string? temperatureSortField;
    private ListSortDirection temperatureSortDirection;
    private int? highlightedCityIndex;

    private void ConfigureTables()
    {
        Configure(TemperatureTable, TemperatureStatsFields, null, (nameof(StatsRow.City), "City", 1.6), (nameof(StatsRow.Measure), "Daily statistic", 1.2),
            (nameof(StatsRow.Average), "Mean", .65), (nameof(StatsRow.Sd), "SD", .55), (nameof(StatsRow.Median), "Median", .65),
            (nameof(StatsRow.P10), "P10", .55), (nameof(StatsRow.P90), "P90", .55), (nameof(StatsRow.Delta), "Δ (matched n)", 1.1));
        Configure(PrecipitationTable, (nameof(StatsRow.City), "City", 1.6), (nameof(StatsRow.Measure), "Measure", 1.5),
            (nameof(StatsRow.Average), "Mean", .65), (nameof(StatsRow.Sd), "SD", .55), (nameof(StatsRow.Median), "Median", .65),
            (nameof(StatsRow.P10), "P10", .55), (nameof(StatsRow.P90), "P90", .55),
            (nameof(StatsRow.Coverage), "Valid years", .85), (nameof(StatsRow.Delta), "Δ (matched n)", 1.1));
        Configure(DistributionTable, DistributionTempFields, null, (nameof(NormalRow.City), "City", 1.6),
            (nameof(NormalRow.Mean), "Mean °C", .7), (nameof(NormalRow.Sd), "SD °C", .6),
            (nameof(NormalRow.P10), "P10 °C", .65), (nameof(NormalRow.Median), "Median °C", .75), (nameof(NormalRow.P90), "P90 °C", .65),
            (nameof(NormalRow.Skew), "Skew", .65), (nameof(NormalRow.Correlation), "Q–Q r", .65),
            (nameof(NormalRow.Shape), "Shape", 1.4));
        Configure(WetTable, null, [nameof(WetRow.Zero)], (nameof(WetRow.City), "City", 1.4), (nameof(WetRow.Measure), "Measure", 1.2),
            (nameof(WetRow.Zero), "Zero totals", .9), (nameof(WetRow.Positive), "Positive n", .9),
            (nameof(WetRow.Median), "Positive median", 1), (nameof(WetRow.P10), "Positive P10", 1), (nameof(WetRow.P90), "Positive P90", 1));
        Configure(ThresholdTable, (nameof(ThresholdRow.City), "City", 2.2),
            (nameof(ThresholdRow.Below), "Below", .9), (nameof(ThresholdRow.Above), "Above", .9));
        foreach (var col in ThresholdTable.Columns.OfType<DataGridTextColumn>())
        {
            var style = new Style(typeof(TextBlock), col.ElementStyle);
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(ThresholdRow.Detail))));
            col.ElementStyle = style;
        }
        NumericCells.Attach(CacheTable.Columns[4], nameof(CacheRow.MiB));
        ConfigureSegmentDifferenceTable(MeanDifferenceFirstHalf, 0);
        ConfigureSegmentDifferenceTable(MeanDifferenceSecondHalf, 18);
        Configure(ProbabilityTable, ProbabilityTempFields, ProbabilityBoundedFields, (nameof(ProbabilityRow.Period), "Period", 1.15),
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
        BulkTable.Sorting += (_, e) =>
        {
            e.Handled = true;
            var metric = RankingMetrics.FirstOrDefault(m => m.Field == e.Column.SortMemberPath);
            if (metric is null) return;
            if (ReferenceEquals(BulkRankMetric.SelectedItem, metric))
                BulkDirection.SelectedIndex = BulkDirection.SelectedIndex == 0 ? 1 : 0;
            else
                BulkRankMetric.SelectedItem = metric;
        };
    }

    private static void Configure(DataGrid grid, params (string Field, string Header, double Width)[] columns) =>
        Configure(grid, null, null, columns);

    private static void Configure(DataGrid grid, HashSet<string>? temperatureFields, HashSet<string>? boundedFields,
        params (string Field, string Header, double Width)[] columns)
    {
        grid.CanUserSortColumns = false;
        foreach (var column in columns)
        {
            var isText = NonMetricColumns.Contains(column.Field);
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
            if (!isText)
            {
                textStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
                textStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(0, 0, 8, 0)));
            }
            cell.ElementStyle = textStyle;
            if (temperatureFields?.Contains(column.Field) == true) NumericCells.AttachTemperature(cell, column.Field);
            else if (boundedFields?.Contains(column.Field) == true) NumericCells.AttachBounded(cell, column.Field, 0, 100);
            else if (!isText) NumericCells.Attach(cell, column.Field);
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

    private void ApplyCityHighlight()
    {
        ComfortChart.HighlightedSeriesIndex = highlightedCityIndex;
        foreach (var view in optionalViews.Values) view.Chart.HighlightedSeriesIndex = highlightedCityIndex;
        var index = highlightedCityIndex is int i && i < climate.Length ? highlightedCityIndex : null;
        highlightedCityIndex = index;
        foreach (var chart in new[] { MinChart, MeanChart, MaxChart, RainChart, SnowChart, TotalChart, MonthlyThresholdChart, BoxChart, HistogramChart, TrendChart })
            chart.HighlightedSeriesIndex = index;
    }

    private void RefreshDashboard()
    {
        var index = Math.Max(0, MonthPicker.SelectedIndex);
        var monthName = MonthNames[index];
        var baselineId = (Baseline.SelectedItem as City)?.Id;
        var baseline = climate.FirstOrDefault(city => city.City.Id == baselineId)?.Months[index];

        if (highlightedCityIndex >= climate.Length) highlightedCityIndex = null;
        Legend.Children.Clear();
        for (var cityIndex = 0; cityIndex < climate.Length; cityIndex++)
        {
            var captured = cityIndex;
            var city = climate[cityIndex].City;
            var entry = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 12, 0),
                Cursor = Cursors.Hand,
                Opacity = highlightedCityIndex is null || highlightedCityIndex == cityIndex ? 1 : .4,
                ToolTip = $"{city.Display}\nClick to highlight or restore all cities"
            };
            entry.MouseLeftButtonUp += (_, _) =>
            {
                highlightedCityIndex = highlightedCityIndex == captured ? null : captured;
                RefreshLegendOpacity();
                ApplyCityHighlight();
            };
            var pen = ChartView.CreatePen(CityColors[cityIndex], cityIndex);
            entry.Children.Add(new Line
            {
                X1 = 0, X2 = 20, Y1 = 8, Y2 = 8, Stroke = pen.Brush, StrokeThickness = 2,
                StrokeDashArray = pen.DashStyle.Dashes, Width = 22, Height = 16, Margin = new Thickness(0, 0, 4, 0)
            });
            entry.Children.Add(new TextBlock
            {
                Text = city.Location, FontSize = 12, VerticalAlignment = VerticalAlignment.Center
            });
            Legend.Children.Add(entry);
        }
        ApplyCityHighlight();
        RefreshOptionalDashboard();
        RenderComfortCalendar();
        RenderExtremes();
        RenderTravel();
        if (comfortResult is not null) SetComfortResultStatus();
        UpdateContextBar();
        ShowObservationCoverage(index);
        GridDetails.Text = climate.Length == 0 ? "Load a city to see its reported archive grid location."
            : string.Join("\n", climate.Select(city =>
                $"{city.City.Display} · {city.Grid}" + (city.Dataset is { } data ? $" · {data.Provider} {data.Model}, {data.ResolutionDegrees:G}°" : "")));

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
        WetTable.ItemsSource = climate.SelectMany(city => new[] { PrecipitationMeasure.Rain, PrecipitationMeasure.Snowfall }.Select(metric =>
        {
            var values = city.Months[index].Precipitation.Select(row => row.Get(metric)).Where(double.IsFinite).ToArray();
            var positive = Summary.From(values.Where(value => value > 0));
            var zero = values.Length > 0 ? Percent(100d * (values.Length - positive.Count) / values.Length) : "—";
            return new WetRow(city.City.Location, $"{PrecipitationLabels[(int)metric]} ({PrecipitationUnits[(int)metric]})",
                zero, positive.Count.ToString("N0"), Format(positive.Median), Format(positive.P10), Format(positive.P90));
        })).ToArray();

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
        SetStatistics(index);
        SetThreshold(index);
        SetProbability(index);
        UpdateAnalysisButtons();
    }

    private void RefreshLegendOpacity()
    {
        for (var i = 0; i < Legend.Children.Count; i++)
            Legend.Children[i].Opacity = highlightedCityIndex is null || highlightedCityIndex == i ? 1 : .4;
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
        ConditionsLegend.Children.Clear();
        var activeTypes = new List<WeatherType>();
        var series = Enum.GetValues<WeatherType>().Select(type =>
        {
            var label = WeatherLabels[(int)type];
            var points = climate.Select((city, cityIndex) =>
            {
                var month = city.Months[index];
                var share = month.WeatherShare(type);
                var count = month.Weather.Sum(row => row.Counts[(int)type]);
                return new ChartPoint(cityIndex + 1, share, $"{city.City.Location} · {label} · {Percent(share)} · {count:N0} hours");
            }).ToArray();
            if (points.Any(point => point.Y > 0))
            {
                activeTypes.Add(type);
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

        ConditionsTable.Columns.Clear();
        ConditionsTable.CanUserSortColumns = false;
        ConditionsTable.Columns.Add(new DataGridTextColumn
        {
            Header = "Weather type",
            Binding = new Binding(nameof(ConditionMatrixRow.Type)),
            Width = new DataGridLength(1.5, DataGridLengthUnitType.Star),
            MinWidth = 130
        });
        for (var cityIndex = 0; cityIndex < climate.Length; cityIndex++)
        {
            var path = $"Cells[{cityIndex}]";
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            textStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(0, 0, 8, 0)));
            textStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding($"{path}.Detail")));
            var column = new DataGridTextColumn
            {
                Header = climate[cityIndex].City.Name,
                Binding = new Binding($"{path}.Text"),
                ElementStyle = textStyle,
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                MinWidth = 80
            };
            NumericCells.AttachBoundedPath(column, $"{path}.Value", 0, 100);
            ConditionsTable.Columns.Add(column);
        }
        ConditionsTable.ItemsSource = activeTypes.Select(type => new ConditionMatrixRow(
            WeatherLabels[(int)type],
            climate.Select(city =>
            {
                var month = city.Months[index];
                var share = month.WeatherShare(type);
                var hours = month.Weather.Sum(row => row.Counts[(int)type]);
                var delta = baseline is null || city.City.Id == baselineId ? null : FormatDifference(month.WeatherDifference(baseline, type));
                var detail = $"{city.City.Location} · {WeatherLabels[(int)type]}\n{Percent(share)} ({hours:N0} hours)" +
                    (delta is null ? "" : $"\nΔ vs baseline: {delta} pp");
                return new MatrixCell(double.IsFinite(share) ? share : null, Percent(share), detail);
            }).ToArray())).ToArray();

        ConditionsChart.Model = new(.5, Math.Max(1, climate.Length) + .5, 0, 100, series,
            "%", climate.Select(city => city.City.Name).ToArray());
        ConditionsCoverage.Text = string.Join("  •  ", climate.Select(city =>
        {
            var month = city.Months[index];
            return $"{city.City.Name} · {month.Weather.Sum(row => row.Valid):N0}/{month.Weather.Sum(row => row.Expected):N0} valid hours";
        }));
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
    internal sealed record ConditionMatrixRow(string Type, MatrixCell[] Cells);
    private sealed record NormalRow(string City, string Mean, string Sd, string P10, string Median, string P90, string Skew, string Correlation, string Shape);
    private sealed record WetRow(string City, string Measure, string Zero, string Positive, string Median, string P10, string P90);
}

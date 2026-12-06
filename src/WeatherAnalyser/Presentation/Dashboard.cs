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
        Configure(TemperatureTable, TemperatureStatsFields, null, (nameof(StatsRow.City), "City", 1.6), (nameof(StatsRow.Measure), "DailyStatistic", 1.2),
            (nameof(StatsRow.Average), "ColMean", .65), (nameof(StatsRow.Sd), "ColSd", .55), (nameof(StatsRow.Median), "ColMedian", .65),
            (nameof(StatsRow.P10), "ColP10", .55), (nameof(StatsRow.P90), "ColP90", .55), (nameof(StatsRow.Delta), "ColDeltaMatched", 1.1));
        Configure(PrecipitationTable, (nameof(StatsRow.City), "City", 1.8),
            (nameof(StatsRow.Average), "ColMean", .75), (nameof(StatsRow.Sd), "ColSd", .65), (nameof(StatsRow.Median), "ColMedian", .75),
            (nameof(StatsRow.P10), "ColP10", .65), (nameof(StatsRow.P90), "ColP90", .65), (nameof(StatsRow.Delta), "ColDeltaMatched", 1.15));
        Configure(DistributionTable, DistributionTempFields, null, (nameof(NormalRow.City), "City", 1.6),
            (nameof(NormalRow.Mean), "ColMeanC", .7), (nameof(NormalRow.Sd), "ColSdC", .6),
            (nameof(NormalRow.P10), "ColP10C", .65), (nameof(NormalRow.Median), "ColMedianC", .75), (nameof(NormalRow.P90), "ColP90C", .65),
            (nameof(NormalRow.Skew), "ColSkew", .65), (nameof(NormalRow.Correlation), "ColQqR", .65),
            (nameof(NormalRow.Shape), "ColShape", 1.4));
        Configure(WetTable, null, [nameof(WetRow.Zero)], (nameof(WetRow.City), "City", 1.8),
            (nameof(WetRow.Zero), "ColZeroTotals", .95), (nameof(WetRow.Positive), "ColPositiveN", .95),
            (nameof(WetRow.Median), "ColPositiveMedian", 1), (nameof(WetRow.P10), "ColPositiveP10", 1), (nameof(WetRow.P90), "ColPositiveP90", 1));
        Configure(ThresholdTable, (nameof(ThresholdRow.City), "City", 2.2),
            (nameof(ThresholdRow.Below), "ColBelow", .9), (nameof(ThresholdRow.Above), "ColAbove", .9));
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
            (nameof(ProbabilityRow.Mean), "ColMeanC", .8), (nameof(ProbabilityRow.Sd), "ColSdC", .7),
            (nameof(ProbabilityRow.Day), "ColSingleDay", .9), (nameof(ProbabilityRow.Any), "ColAtLeastOne", 1),
            (nameof(ProbabilityRow.All), "ColEveryDay", .9));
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
        params (string Field, string HeaderKey, double Width)[] columns)
    {
        grid.CanUserSortColumns = false;
        foreach (var column in columns)
        {
            var isText = NonMetricColumns.Contains(column.Field);
            var cell = new DataGridTextColumn
            {
                Header = UiText.Get(column.HeaderKey),
                Binding = new Binding(column.Field),
                SortMemberPath = column.Field,
                Width = new DataGridLength(column.Width, DataGridLengthUnitType.Star),
                MinWidth = 45
            };
            cell.SetValue(FrameworkElement.TagProperty, column.HeaderKey);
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

    private void RefreshLocalizedTableHeaders()
    {
        foreach (var grid in new[] { TemperatureTable, PrecipitationTable, DistributionTable, WetTable, ThresholdTable, ProbabilityTable })
        {
            foreach (var col in grid.Columns)
            {
                if (col.GetValue(FrameworkElement.TagProperty) is string key)
                    col.Header = UiText.Get(key);
            }
        }
        RefreshSegmentDifferenceHeaders(MeanDifferenceFirstHalf, 0);
        RefreshSegmentDifferenceHeaders(MeanDifferenceSecondHalf, 18);
    }

    private static void RefreshSegmentDifferenceHeaders(DataGrid grid, int start)
    {
        if (grid.Columns.Count > 0) grid.Columns[0].Header = UiText.Get("City");
        for (var i = 1; i < grid.Columns.Count && i <= 18; i++)
        {
            var segIndex = start + i - 1;
            if (grid.Columns[i].Header is TextBlock tb)
                tb.Text = $"{ShortMonths[segIndex / 3]}\n{SegmentLabels[segIndex % 3]}";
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
                ToolTip = UiText.Format("LegendCityTooltip", city.LocalizedDisplay)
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
                Text = city.LocalizedLocation, FontSize = 12, VerticalAlignment = VerticalAlignment.Center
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
        GridDetails.Text = climate.Length == 0 ? UiText.Get("GridDetailsEmpty")
            : string.Join("\n", climate.Select(city =>
                $"{city.City.LocalizedDisplay} · {city.Grid}" + (city.Dataset is { } data ? $" · {data.Provider} {data.Model}, {data.ResolutionDegrees:G}°" : "")));

        TemperatureNote.Text = UiText.Format("TemperatureNoteText", FormatWindow(displayedRange.HasValue ? displayedWindow : window));
        TemperatureTableTitle.Text = UiText.Format("TempTableTitleFormat", monthName);
        PrecipitationTableTitle.Text = UiText.Format("PrecipTableTitleFormat", monthName);
        ConditionsTitle.Text = UiText.Format("ConditionsTitleFormat", monthName);
        var tableMeasure = SelectedTemperature(TemperatureTableMeasure.SelectedIndex);
        TemperatureTable.ItemsSource = climate.Select(city =>
        {
            var month = city.Months[index];
            var stats = month.Temperature(tableMeasure);
            var delta = baseline is null || city.City.Id == baselineId ? null : FormatDifference(month.TemperatureDifference(baseline, tableMeasure));
            return StatsRow.From(city.City.LocalizedLocation, TemperatureLabels[(int)tableMeasure], stats,
                $"{stats.Count} / {month.TemperatureWindows}", delta);
        }).ToArray();
        ApplyTemperatureSort();
        UpdatePrecipitationTables(index, baseline, baselineId);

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

    private void PrecipTableMetricChanged(object sender, RoutedEventArgs e)
    {
        if (!ready) return;
        var index = Math.Max(0, MonthPicker.SelectedIndex);
        var baselineId = (Baseline.SelectedItem as City)?.Id;
        var baseline = climate.FirstOrDefault(city => city.City.Id == baselineId)?.Months[index];
        UpdatePrecipitationTables(index, baseline, baselineId);
    }

    private void UpdatePrecipitationTables(int index, ClimateMonth? baseline, int? baselineId)
    {
        var measure = PrecipMetricSnow?.IsChecked == true ? PrecipitationMeasure.Snowfall
            : PrecipMetricTotal?.IsChecked == true ? PrecipitationMeasure.Total
            : PrecipitationMeasure.Rain;
        var unit = PrecipitationUnits[(int)measure];
        PrecipitationTableTitle.Text = $"{MonthNames[index]} · {PrecipitationLabels[(int)measure]} ({unit})";
        PrecipitationTable.ItemsSource = climate.Select(city =>
        {
            var month = city.Months[index];
            var stats = month.PrecipitationStats(measure);
            var delta = baseline is null || city.City.Id == baselineId ? null : FormatDifference(month.PrecipitationDifference(baseline, measure));
            return StatsRow.From(city.City.LocalizedLocation, $"{PrecipitationLabels[(int)measure]} ({unit})",
                stats, $"{stats.Count} / {month.Precipitation.Length}", delta);
        }).ToArray();

        var wetMetric = measure == PrecipitationMeasure.Snowfall ? PrecipitationMeasure.Snowfall : PrecipitationMeasure.Rain;
        WetTable.ItemsSource = climate.Select(city =>
        {
            var values = city.Months[index].Precipitation.Select(row => row.Get(wetMetric)).Where(double.IsFinite).ToArray();
            var positive = Summary.From(values.Where(value => value > 0));
            var zero = values.Length > 0 ? Percent(100d * (values.Length - positive.Count) / values.Length) : "—";
            return new WetRow(city.City.LocalizedLocation, $"{PrecipitationLabels[(int)wetMetric]} ({PrecipitationUnits[(int)wetMetric]})",
                zero, positive.Count.ToString("N0"), Format(positive.Median), Format(positive.P10), Format(positive.P90));
        }).ToArray();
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
                var tooltip = $"{city.City.LocalizedLocation} · {MonthNames[month.Month - 1]}\n" +
                    UiText.Format("SeasonalTooltipStats", Format(stats.Mean), unit, Format(stats.StandardDeviation),
                        Format(stats.P10), Format(stats.P90), stats.Count, samples);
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
                return new ChartPoint(cityIndex + 1, share,
                    UiText.Format("ConditionPointTooltip", city.City.LocalizedLocation, label, Percent(share), count));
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
            Header = UiText.Get("ColWeatherType"),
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
                Header = climate[cityIndex].City.LocalizedName,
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
                var detail = UiText.Format("ConditionCellTooltip", city.City.LocalizedLocation, WeatherLabels[(int)type], Percent(share), hours) +
                    (delta is null ? "" : "\n" + UiText.Format("ConditionCellDelta", delta));
                return new MatrixCell(double.IsFinite(share) ? share : null, Percent(share), detail);
            }).ToArray())).ToArray();

        ConditionsChart.Model = new(.5, Math.Max(1, climate.Length) + .5, 0, 100, series,
            "%", climate.Select(city => city.City.LocalizedName).ToArray());
        ConditionsCoverage.Text = string.Join("  •  ", climate.Select(city =>
        {
            var month = city.Months[index];
            return UiText.Format("ConditionsValidHours", city.City.LocalizedName, month.Weather.Sum(row => row.Valid), month.Weather.Sum(row => row.Expected));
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

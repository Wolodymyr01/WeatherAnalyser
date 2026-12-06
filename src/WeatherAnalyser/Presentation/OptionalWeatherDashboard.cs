using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private OptionalAnalysis[] optionalClimate = [];
    private readonly Dictionary<WeatherGroup, OptionalView> optionalViews = new();
    private readonly Dictionary<WeatherGroup, WeatherMetric> optionalSelection = new();
    private bool refreshingOptionalViews;

    private sealed record MetricChoice(WeatherMetric Id, string Label);
    private sealed record OptionalCell(double? Value, string Detail);
    private sealed record OptionalRow(string Month, OptionalCell[] Cells);
    private sealed record OptionalView(RadioButton Pill, StackPanel Body, ComboBox Picker, ChartView Chart, Button Reset, TextBlock Note, DataGrid Table);

    private WeatherGroup? ActiveOptionalGroup =>
        ReferenceEquals(DashboardTabs.SelectedItem, PrecipitationTab)
            ? optionalViews.Where(pair => pair.Value.Pill.IsChecked == true).Select(pair => (WeatherGroup?)pair.Key).FirstOrDefault()
            : null;

    internal void SelectOptionalGroup(WeatherGroup group)
    {
        if (!optionalViews.TryGetValue(group, out var view)) return;
        DashboardTabs.SelectedItem = PrecipitationTab;
        view.Pill.IsChecked = true;
    }

    private void RefreshOptionalDashboard()
    {
        foreach (var group in optionalViews.Keys.Except(optionalClimate.Select(item => item.Group)).ToArray())
        {
            var view = optionalViews[group];
            if (view.Pill.IsChecked == true) PrecipitationModeButton.IsChecked = true;
            OptionalGroupPills.Children.Remove(view.Pill);
            if (ReferenceEquals(OptionalGroupHost.Content, view.Body)) OptionalGroupHost.Content = null;
            optionalViews.Remove(group);
        }
        foreach (var analysis in optionalClimate)
        {
            if (!optionalViews.TryGetValue(analysis.Group, out var view))
            {
                view = CreateOptionalView(analysis.Group);
                optionalViews.Add(analysis.Group, view);
                OptionalGroupPills.Children.Add(view.Pill);
            }
            var choices = analysis.Series.Select(item => item.Metric).Distinct().Select(id =>
                new MetricChoice(id, UiText.Get(id.ToString()))).ToArray();
            var saved = optionalSelection.GetValueOrDefault(analysis.Group);
            var metric = choices.Any(choice => choice.Id == saved) ? saved : choices[0].Id;
            refreshingOptionalViews = true;
            view.Picker.ItemsSource = choices;
            view.Picker.SelectedValue = metric;
            refreshingOptionalViews = false;
            optionalSelection[analysis.Group] = metric;
            RenderOptionalMetric(view, analysis.Group, metric, preserveRange: metric == saved);
        }
    }

    private OptionalView CreateOptionalView(WeatherGroup group)
    {
        var picker = new ComboBox
        {
            MinWidth = 205, DisplayMemberPath = nameof(MetricChoice.Label), SelectedValuePath = nameof(MetricChoice.Id)
        };
        var label = new Label { Content = UiText.Get("Metric"), Target = picker, Padding = new(0, 3, 8, 3) };
        AutomationProperties.SetName(picker, UiText.Get("Metric"));
        var reset = new Button { Content = UiText.Get("ShowAllMonths"), Margin = new(8, 0, 0, 0), IsEnabled = false };
        var controls = new WrapPanel { Margin = new(0, 0, 0, 6), Children = { label, picker, reset } };
        var chart = new ChartView { MinHeight = 205, Height = 240, Margin = new(0, 5, 0, 8) };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 8) };
        note.SetResourceReference(StyleProperty, "Note");
        var table = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, CanUserSortColumns = false,
            CanUserAddRows = false, HeadersVisibility = DataGridHeadersVisibility.Column
        };
        var body = new StackPanel { Children = { controls, note, chart, table } };
        var pill = new RadioButton
        {
            Content = UiText.Get(group.ToString()),
            GroupName = "PrecipSkyMode",
            Style = (Style)FindResource("SegmentedRadio"),
            Margin = new(0, 0, 6, 4)
        };
        var view = new OptionalView(pill, body, picker, chart, reset, note, table);
        pill.Checked += (_, _) =>
        {
            OptionalGroupHost.Content = view.Body;
            PrecipSkyModeChanged(pill, new RoutedEventArgs());
        };
        picker.SelectionChanged += (_, _) =>
        {
            if (refreshingOptionalViews || picker.SelectedValue is not WeatherMetric metric) return;
            optionalSelection[group] = metric;
            RenderOptionalMetric(view, group, metric);
        };
        chart.RangeSelected += (start, end) => SetOptionalChartRange(view, start, end);
        reset.Click += (_, _) => SetOptionalChartRange(view, .5, 12.5);
        return view;
    }

    private static void SetOptionalChartRange(OptionalView view, double start, double end)
    {
        if (view.Chart.Model is not { } model || end <= start) return;
        view.Chart.Model = model with { XMin = start, XMax = end };
        view.Reset.IsEnabled = start > .5 || end < 12.5;
    }

    private void RenderOptionalMetric(OptionalView view, WeatherGroup group, WeatherMetric metric, bool preserveRange = false)
    {
        var data = optionalClimate.First(item => item.Group == group).Series.Where(item => item.Metric == metric)
            .ToDictionary(item => item.CityId);
        var field = OptionalWeather.Fields(group).Single(item => item.Metric == metric);
        var unit = field.DisplayUnit;
        var label = UiText.Get(metric.ToString());
        var aggregation = UiText.Get(field.Meaning switch
        {
            HourlyMeaning.DailyPeak => "OptionalPeak",
            HourlyMeaning.PrecedingMeanPower or HourlyMeaning.PrecedingDuration => "OptionalTotal",
            _ => "OptionalAverage"
        });
        view.Note.Text = UiText.Format("OptionalNote", displayedRange, aggregation);
        AutomationProperties.SetName(view.Chart, UiText.Format("OptionalValue", label, unit));
        AutomationProperties.SetName(view.Table, UiText.Format("OptionalValue", label, unit));
        var cells = climate.Select(city => data.TryGetValue(city.City.Id, out var series)
            ? series.Months.Select(month => new OptionalCell(month.Value,
                UiText.Format("OptionalCell", city.City.Location, MonthNames[month.Month - 1],
                    month.Value?.ToString("N1") ?? UiText.Get("Missing"), unit,
                    month.ComparableDays, month.EligibleDays, month.Observations.Valid,
                    month.Observations.Present, month.Observations.Expected))).ToArray()
            : Enumerable.Repeat(new OptionalCell(null, UiText.Get("Missing")), 12).ToArray()).ToArray();
        var seriesList = cells.Select((city, index) => new ChartSeries(CityColors[index], index, ChartKind.Line,
            city.Select((cell, month) => new ChartPoint(month + 1, cell.Value ?? double.NaN, cell.Detail)).ToArray(),
            HighlightGroup: index)).ToArray();
        var values = cells.SelectMany(city => city).Where(cell => cell.Value.HasValue).Select(cell => cell.Value!.Value).ToArray();
        var low = unit == "°C" ? Math.Min(0, values.DefaultIfEmpty().Min()) : 0;
        var high = unit == "%" ? 100 : unit == "h" ? 24 : Math.Max(low + 1, values.DefaultIfEmpty().Max());
        var (start, end) = preserveRange && view.Chart.Model is { } current ? (current.XMin, current.XMax) : (.5, 12.5);
        view.Chart.Model = new ChartModel(start, end, low, high, seriesList, unit, ShortMonths, Zoomable: true);
        view.Chart.HighlightedSeriesIndex = highlightedCityIndex;
        view.Reset.IsEnabled = start > .5 || end < 12.5;

        view.Table.Columns.Clear();
        view.Table.Columns.Add(new DataGridTextColumn
        {
            Header = UiText.Get("Month"), Binding = new Binding(nameof(OptionalRow.Month)), Width = new(115)
        });
        for (var index = 0; index < climate.Length; index++)
        {
            var path = $"Cells[{index}]";
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            textStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(0, 0, 8, 0)));
            var city = climate[index].City;
            var column = new DataGridTextColumn
            {
                Header = new TextBlock
                {
                    Text = UiText.Format("OptionalValue", city.Name, unit), ToolTip = city.Location, TextWrapping = TextWrapping.Wrap
                },
                Binding = new Binding($"{path}.Value") { StringFormat = "N1", TargetNullValue = UiText.Get("Missing") },
                ElementStyle = textStyle,
                MinWidth = 95,
                Width = new(1, DataGridLengthUnitType.Star)
            };
            if (unit == "%") NumericCells.AttachBoundedPath(column, $"{path}.Value", 0, 100);
            if (unit == "°C") NumericCells.AttachTemperaturePath(column, $"{path}.Value");
            var cellStyle = new Style(typeof(DataGridCell), column.CellStyle);
            cellStyle.Setters.Add(new Setter(ToolTipProperty, new Binding($"{path}.Detail")));
            cellStyle.Setters.Add(new Setter(ToolTipService.ShowsToolTipOnKeyboardFocusProperty, true));
            cellStyle.Setters.Add(new Setter(AutomationProperties.HelpTextProperty, new Binding($"{path}.Detail")));
            column.CellStyle = cellStyle;
            view.Table.Columns.Add(column);
        }
        view.Table.Language = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag);
        view.Table.ItemsSource = MonthNames.Select((month, index) =>
            new OptionalRow(month, cells.Select(city => city[index]).ToArray())).ToArray();
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private static readonly string[] TrendSeasons = ["Annual", "Winter (Dec–Feb)", "Spring (Mar–May)", "Summer (Jun–Aug)", "Autumn (Sep–Nov)"];
    private readonly LatestRequest trendRequest = new();
    private TrendSettings trendSettings = new(TemperatureMeasure.Mean, ClimateSeason.Annual, null);
    private (ClimateCity[] Cities, YearRange Years, TrendSettings Settings)? trendInput;
    private CityTrend[] trendResults = [];
    private YearRange? trendZoom;
    private int? trendCityId;

    private void InitializeTrends()
    {
        TrendMeasure.ItemsSource = TemperatureLabels;
        TrendSeason.ItemsSource = TrendSeasons;
        RestoreTrendSettings(null);
        TrendChart.RangeSelected += (start, end) =>
        {
            var first = (int)Math.Ceiling(start);
            var last = (int)Math.Floor(end);
            if (first >= last) return;
            trendZoom = new(first, last);
            RenderTrendChart();
        };
        AddAnalysisColumn(TrendSummary, "City.Location", "City", 2);
        NumericCells.AttachTemperature(AddAnalysisColumn(TrendSummary, nameof(CityTrend.Normal), "Normal", 1, "0.0"), nameof(CityTrend.Normal));
        AddAnalysisColumn(TrendSummary, nameof(TrendSummaryRow.Reference), "Ref. years", 1.1, tooltip: nameof(TrendSummaryRow.ReferenceDetails));
        AddAnalysisColumn(TrendSummary, nameof(CityTrend.TrendYears), "Fit years", .8, "0", nameof(TrendSummaryRow.TrendDetails));
        AddAnalysisColumn(TrendSummary, nameof(CityTrend.RegressionPerDecade), "OLS", 1.1, "+0.00;-0.00;0.00");
        AddAnalysisColumn(TrendSummary, nameof(CityTrend.SenPerDecade), "Sen", 1.1, "+0.00;-0.00;0.00");
        AddAnalysisColumn(TrendSummary, nameof(CityTrend.KendallTau), "MK τ", .8, "+0.00;-0.00;0.00", nameof(TrendSummaryRow.KendallDetails));
        AddAnalysisColumn(TrendTable, nameof(TrendPoint.Year), "Year", 1, "0");
        NumericCells.AttachTemperature(AddAnalysisColumn(TrendTable, nameof(TrendPoint.Temperature), "Temp. (°C)", 1.4, "0.0"),
            nameof(TrendPoint.Temperature));
        NumericCells.AttachDifference(AddAnalysisColumn(TrendTable, nameof(TrendPoint.Anomaly), "Anomaly (°C)", 1.4, "+0.0;-0.0;0.0"),
            nameof(TrendPoint.Anomaly));
        NumericCells.AttachDifference(AddAnalysisColumn(TrendTable, nameof(TrendPoint.RollingAnomaly), "Rolling anomaly (°C)", 1.6, "+0.0;-0.0;0.0"),
            nameof(TrendPoint.RollingAnomaly));
        AddAnalysisColumn(TrendTable, nameof(TrendTableRow.Days), "Valid / expected days", 2);
    }

    private void RestoreTrendSettings(TrendSettings? settings)
    {
        trendSettings = settings ?? new(TemperatureMeasure.Mean, ClimateSeason.Annual, null);
        TrendMeasure.SelectedIndex = (int)trendSettings.Measure;
        TrendSeason.SelectedIndex = (int)trendSettings.Season;
        TrendRolling.Text = trendSettings.RollingYears.ToString();
        SetReferenceInputs();
    }

    private void SetReferenceInputs()
    {
        var range = trendSettings.Reference ?? displayedRange;
        ReferenceFirst.Text = range?.First.ToString() ?? "";
        ReferenceLast.Text = range?.Last.ToString() ?? "";
    }

    private void TrendApplyClicked(object sender, RoutedEventArgs e)
    {
        if (displayedRange is not { } years) return;
        if (!int.TryParse(ReferenceFirst.Text, out var first) || !int.TryParse(ReferenceLast.Text, out var last) ||
            !int.TryParse(TrendRolling.Text, out var rolling))
        {
            TrendStatus.Text = "Enter the first and last reference years and a rolling length from 2 to 30. The results below use the last applied settings.";
            return;
        }
        var range = new YearRange(first, last);
        var settings = new TrendSettings(SelectedTemperature(TrendMeasure.SelectedIndex), (ClimateSeason)TrendSeason.SelectedIndex,
            range == years ? null : range, rolling);
        if (!settings.IsValid(years))
        {
            TrendStatus.Text = $"Choose reference years within {years.First}–{years.Last} and a rolling length from 2 to 30. The results below use the last applied settings.";
            return;
        }
        trendSettings = settings;
        RefreshTrends(force: true);
    }

    private async void RefreshTrends(bool force = false)
    {
        if (!ready || restoringAnalysis) return;
        if (displayedRange is not { } range || climate.Length == 0)
        {
            trendRequest.Cancel();
            trendInput = null;
            SetTrendResults([]);
            CancelTrend.Visibility = Visibility.Collapsed;
            TrendStatus.Text = "Analyse cities or open a saved analysis to view trends.";
            TrendApply.IsEnabled = false;
            return;
        }
        if (!trendSettings.IsValid(range))
        {
            trendSettings = trendSettings with { Reference = null };
            SetReferenceInputs();
        }
        var input = (climate, range, trendSettings);
        if (!force && trendInput == input)
        {
            if (TrendsModeButton.IsChecked == true) RenderTrendChart();
            return;
        }
        trendRequest.Cancel();
        if (trendInput?.Years != range || force) SetReferenceInputs();
        trendInput = null;
        trendZoom = null;
        SetTrendResults([]);
        TrendApply.IsEnabled = true;
        CancelTrend.Visibility = Visibility.Collapsed;
        if (TrendsModeButton.IsChecked != true) return;

        trendInput = input;
        using var request = trendRequest.Start(lifetime.Token);
        TrendStatus.Text = "Calculating trends…";
        CancelTrend.Visibility = Visibility.Visible;
        try
        {
            var result = await workflows.TrendsAsync(input.climate, range, trendSettings, request.Token);
            if (!trendRequest.CanPublish(request)) return;
            SetTrendResults(result);
            var reference = trendSettings.Reference ?? range;
            TrendStatus.Text = $"{TrendSeasons[(int)trendSettings.Season]} · {TemperatureLabels[(int)trendSettings.Measure]} · " +
                $"{displayedWindow} · Reference {reference.First}–{reference.Last} · {trendSettings.RollingYears}-year trailing mean.";
            if (result.Length > 1) TrendStatus.Text += " Normals and slopes use complete periods shared by all cities.";
            if (result.Any(city => !city.Normal.HasValue))
                TrendStatus.Text += $" A normal requires {ClimateTrends.MinimumReferenceYears} eligible reference periods. Choose Temperature to see available period values.";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (trendRequest.CanPublish(request)) EventFailed("Calculate trends", exception, TrendStatus);
        }
        finally
        {
            if (trendRequest.CanPublish(request)) CancelTrend.Visibility = Visibility.Collapsed;
            trendRequest.Finish(request);
        }
    }

    private void SetTrendResults(CityTrend[] results)
    {
        trendResults = results;
        TrendSummary.ItemsSource = results.Select(city => new TrendSummaryRow(city)).ToArray();
        TrendCity.ItemsSource = results;
        TrendCity.SelectedItem = results.FirstOrDefault(item => item.City.Id == trendCityId) ?? results.FirstOrDefault();
        TrendTable.Tag = Math.Max(1, results.SelectMany(city => city.Series)
            .SelectMany(point => new[] { Math.Abs(point.Anomaly ?? 0), Math.Abs(point.RollingAnomaly ?? 0) })
            .DefaultIfEmpty().Max());
        TrendTable.ToolTip = $"Anomaly color scale from −{TrendTable.Tag:0.0} to +{TrendTable.Tag:0.0} °C, shared across cities.";
        RenderTrendChart();
    }

    private void TrendCityChanged(object sender, SelectionChangedEventArgs e)
    {
        var city = TrendCity.SelectedItem as CityTrend;
        if (city is not null) trendCityId = city.City.Id;
        TrendTable.ItemsSource = city?.Series.Select(point => new TrendTableRow(point)).ToArray();
    }

    private void TrendPlotChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready) RenderTrendChart();
    }

    private void CancelTrendClicked(object sender, RoutedEventArgs e)
    {
        trendRequest.Cancel();
        CancelTrend.Visibility = Visibility.Collapsed;
        TrendStatus.Text = "Trend calculation canceled. Apply to run it again.";
    }

    private void ResetTrendZoomClicked(object sender, RoutedEventArgs e)
    {
        trendZoom = null;
        RenderTrendChart();
    }

    private void RenderTrendChart()
    {
        ResetTrendZoom.IsEnabled = trendZoom.HasValue;
        if (trendResults.Length == 0 || displayedRange is not { } available)
        {
            TrendChart.Model = null;
            return;
        }
        var years = trendZoom ?? available;
        var anomaly = TrendPlot.SelectedIndex == 0;
        var series = trendResults.SelectMany((city, index) => new[] { Series(city, index, false), Series(city, index, true) }).ToArray();
        var values = series.SelectMany(line => line.Points).Where(point => double.IsFinite(point.Y)).Select(point => point.Y).ToArray();
        if (values.Length == 0)
        {
            TrendChart.Model = null;
            return;
        }
        var low = anomaly ? Math.Min(0, values.Min()) : values.Min();
        var high = anomaly ? Math.Max(0, values.Max()) : values.Max();
        var pad = Math.Max(.25, (high - low) * .1);
        var step = Math.Max(1, (int)Math.Ceiling((years.Count - 1) / 8d));
        var ticks = Enumerable.Range(years.First, years.Count).Where(year => (year - years.First) % step == 0)
            .Select(year => ((double)year, year.ToString())).ToArray();
        TrendChart.Model = new(years.First - .5, years.Last + .5, low - pad, high + pad, series, "°C",
            Ticks: ticks, HorizontalGuide: anomaly ? 0 : null, Zoomable: years.Count > 1);

        ChartSeries Series(CityTrend city, int index, bool rolling) => new(CityColors[index], rolling ? 1 : 0, ChartKind.Line,
            city.Series.Where(point => point.Year >= years.First && point.Year <= years.Last).Select(point =>
            {
                var value = rolling ? (anomaly ? point.RollingAnomaly : point.RollingTemperature) :
                    (anomaly ? point.Anomaly : point.Temperature);
                var measure = rolling ? "Trailing mean" : anomaly ? "Anomaly" : "Temperature";
                return new ChartPoint(point.Year, value ?? double.NaN, $"{city.City.Location} · {point.Year}\n" +
                    $"{measure} {Format(value ?? double.NaN)} °C · {point.ValidDays}/{point.ExpectedDays} valid days");
            }).ToArray(), HighlightGroup: index);
    }

    private static DataGridTextColumn AddAnalysisColumn(DataGrid grid, string path, string title, double width,
        string? format = null, string? tooltip = null)
    {
        var binding = new Binding(path) { TargetNullValue = "—", Mode = BindingMode.OneWay };
        if (format is not null) binding.StringFormat = "{0:" + format + "}";
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(ToolTipProperty, tooltip is null
            ? new Binding(nameof(TextBlock.Text)) { RelativeSource = RelativeSource.Self }
            : new Binding(tooltip)));
        style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(4, 0, 8, 0)));
        style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        if (format is not null) style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        var column = new DataGridTextColumn
        {
            Header = title, Binding = binding, ElementStyle = style, Width = new(width, DataGridLengthUnitType.Star),
            MinWidth = path == "City.Location" ? 138 : Math.Max(62, title.Length * 7 + 22)
        };
        grid.Columns.Add(column);
        return column;
    }

    private sealed record TrendSummaryRow(CityTrend Trend)
    {
        public City City => Trend.City;
        public double? Normal => Trend.Normal;
        public string Reference => $"{Trend.ReferenceYears} / {Trend.ExpectedReferenceYears}";
        public string ReferenceDetails => Trend.ReferenceYears == 0 ? "No complete reference years." : string.Join(", ", Trend.ReferenceYearsUsed);
        public int TrendYears => Trend.TrendYears;
        public string TrendDetails => Trend.TrendYears == 0 ? "No complete trend years." : string.Join(", ", Trend.TrendYearsUsed);
        public double? RegressionPerDecade => Trend.RegressionPerDecade;
        public double? SenPerDecade => Trend.SenPerDecade;
        public double? KendallTau => Trend.KendallTau;
        public string KendallDetails => Trend.KendallScore is { } score ? $"Mann–Kendall S = {score}" : "Insufficient complete periods.";
    }

    private sealed record TrendTableRow(TrendPoint Point)
    {
        public int Year => Point.Year;
        public double? Temperature => Point.Temperature;
        public double? Anomaly => Point.Anomaly;
        public double? RollingAnomaly => Point.RollingAnomaly;
        public string Days => $"{Point.ValidDays} / {Point.ExpectedDays}";
    }
}

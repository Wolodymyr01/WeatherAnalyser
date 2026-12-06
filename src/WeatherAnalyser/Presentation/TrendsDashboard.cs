using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private static string[] TrendSeasons =>
        [UiText.Get("SeasonAnnual"), UiText.Get("SeasonWinter"), UiText.Get("SeasonSpring"), UiText.Get("SeasonSummer"), UiText.Get("SeasonAutumn")];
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
        AddAnalysisColumn(TrendSummary, "City.LocalizedLocation", UiText.Get("City"), 2);
        NumericCells.AttachTemperature(AddAnalysisColumn(TrendSummary, nameof(CityTrend.Normal), "Normal", 1, "0.0"), nameof(CityTrend.Normal));
        AddAnalysisColumn(TrendSummary, nameof(CityTrend.RegressionPerDecade), "OLS", 1.1, "+0.00;-0.00;0.00");
        AddAnalysisColumn(TrendSummary, nameof(CityTrend.SenPerDecade), "Sen", 1.1, "+0.00;-0.00;0.00");
        AddAnalysisColumn(TrendSummary, nameof(CityTrend.KendallTau), "MK τ", .8, "+0.00;-0.00;0.00", nameof(TrendSummaryRow.KendallDetails));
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
            TrendStatus.Text = UiText.Get("TrendEmptyStatus");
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
        TrendStatus.Text = UiText.Get("TrendCalculating");
        CancelTrend.Visibility = Visibility.Visible;
        try
        {
            var result = await workflows.TrendsAsync(input.climate, range, trendSettings, request.Token);
            if (!trendRequest.CanPublish(request)) return;
            SetTrendResults(result);
            var reference = trendSettings.Reference ?? range;
            TrendStatus.Text = UiText.Format("TrendStatusLine", TrendSeasons[(int)trendSettings.Season], TemperatureLabels[(int)trendSettings.Measure],
                FormatWindow(displayedWindow), reference.First, reference.Last, trendSettings.RollingYears);
            var coverage = result[0];
            TrendStatus.Text += $" Eligible years{(result.Length > 1 ? " shared by all cities" : "")}: {coverage.ReferenceYears}/{coverage.ExpectedReferenceYears} reference, {coverage.TrendYears}/{range.Count} fit.";
            TrendStatus.ToolTip = $"Reference: {string.Join(", ", coverage.ReferenceYearsUsed)}\nFit: {string.Join(", ", coverage.TrendYearsUsed)}";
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
        if (results.Length == 0) TrendStatus.ToolTip = null;
        trendResults = results;
        TrendSummary.ItemsSource = results.Select(city => new TrendSummaryRow(city)).ToArray();
        TrendCity.ItemsSource = results;
        TrendCity.SelectedItem = results.FirstOrDefault(item => item.City.Id == trendCityId) ?? results.FirstOrDefault();
        var limit = Math.Max(1, results.SelectMany(city => city.Series)
            .SelectMany(point => new[] { Math.Abs(point.Anomaly ?? 0), Math.Abs(point.RollingAnomaly ?? 0) })
            .DefaultIfEmpty().Max());
        TrendTable.Tag = limit;
        if (TrendLegendBar is not null) TrendLegendBar.Magnitude = limit;
        TrendTable.ToolTip = $"Anomaly color scale from −{limit:0.0} to +{limit:0.0} °C, shared across cities.";
        RenderTrendTable();
        RenderTrendChart();
    }

    private void TrendCityChanged(object sender, SelectionChangedEventArgs e)
    {
        var city = TrendCity.SelectedItem as CityTrend;
        if (city is not null) trendCityId = city.City.Id;
    }

    private void TrendPlotChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        RenderTrendTable();
        RenderTrendChart();
    }

    private void RenderTrendTable()
    {
        TrendTable.Columns.Clear();
        if (trendResults.Length == 0)
        {
            TrendTable.ItemsSource = null;
            return;
        }
        var anomaly = TrendPlot.SelectedIndex == 0;
        if (TrendLegendBar is not null) TrendLegendBar.Kind = anomaly ? ScaleLegendKind.Delta : ScaleLegendKind.Celsius;
        TrendTable.Columns.Add(new DataGridTextColumn
        {
            Header = UiText.Get("ExtremeYear"), Binding = new Binding(nameof(TrendMatrixRow.Year)),
            Width = new(.75, DataGridLengthUnitType.Star), MinWidth = 65
        });
        for (var ci = 0; ci < trendResults.Length; ci++)
        {
            var path = $"Cells[{ci}]";
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(0, 0, 8, 0)));
            style.Setters.Add(new Setter(ToolTipProperty, new Binding($"{path}.Detail")));
            var col = new DataGridTextColumn
            {
                Header = $"{trendResults[ci].City.Name} (°C)", Binding = new Binding($"{path}.Text"),
                ElementStyle = style, Width = new(1, DataGridLengthUnitType.Star), MinWidth = 85
            };
            if (anomaly) NumericCells.AttachDifference(col, $"{path}.Value");
            else NumericCells.AttachTemperaturePath(col, $"{path}.Value");
            TrendTable.Columns.Add(col);
        }
        var years = trendResults[0].Series.Select(p => p.Year).ToArray();
        var byCityYear = trendResults.Select(c => c.Series.ToDictionary(p => p.Year)).ToArray();
        TrendTable.ItemsSource = years.Select(year => new TrendMatrixRow(
            year,
            trendResults.Select((c, ci) =>
            {
                if (!byCityYear[ci].TryGetValue(year, out var pt))
                    return new MatrixCell(null, "—", $"{c.City.Location} · {year}");
                var val = anomaly ? pt.Anomaly : pt.Temperature;
                var text = val is double v ? (anomaly ? v.ToString("+0.0;-0.0;0.0") : v.ToString("0.0")) : "—";
                var rolling = anomaly ? pt.RollingAnomaly : pt.RollingTemperature;
                var detail = $"{c.City.Location} · {year}\n" +
                    $"Temp: {(pt.Temperature is double t ? $"{t:0.0} °C" : "—")} · Anomaly: {(pt.Anomaly is double a ? $"{a:+0.0;-0.0;0.0} °C" : "—")}" +
                    (rolling is double r ? $"\nRolling: {(anomaly ? $"{r:+0.0;-0.0;0.0}" : $"{r:0.0}")} °C" : "") +
                    $"\n{pt.ValidDays:N0} / {pt.ExpectedDays:N0} valid days";
                return new MatrixCell(val, text, detail);
            }).ToArray())).ToArray();
    }

    internal sealed record TrendMatrixRow(int Year, MatrixCell[] Cells);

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
        public double? RegressionPerDecade => Trend.RegressionPerDecade;
        public double? SenPerDecade => Trend.SenPerDecade;
        public double? KendallTau => Trend.KendallTau;
        public string KendallDetails => Trend.KendallScore is { } score ? $"Mann–Kendall S = {score}" : "Insufficient complete periods.";
    }

}

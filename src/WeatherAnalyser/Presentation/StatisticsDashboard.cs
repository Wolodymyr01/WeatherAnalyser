using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private City[] correlationCities = [];
    private int? correlationRefId;
    private int? scatterTargetId;
    private bool updatingCorrelationControls;
    private int? distributionFocusCityIndex;
    private Dictionary<(int RefId, int TargetId), CityPairCorrelation> correlationCache = [];
    private readonly LatestRequest correlationRequest = new();
    private readonly Dictionary<CorrelationOptions, Dictionary<(int, int), CityPairCorrelation>> correlationResults = [];
    private ClimateCity[]? correlationSnapshot;
    private CorrelationOptions? pendingCorrelation;

    private readonly record struct CorrelationOptions(TemperatureMeasure Measure, CorrelationScope Scope, int Month, CorrelationMethod Method);

    private void InitializeStatistics()
    {
        CorrelationMeasure.ItemsSource = TemperatureLabels;
        CorrelationMeasure.SelectedIndex = (int)TemperatureMeasure.Mean;
    }

    private void StatisticsModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || CorrelationPanel is null || DistributionsPanel is null || TrendsPanel is null) return;
        var correlation = CorrelationModeButton.IsChecked == true;
        CorrelationPanel.Visibility = correlation ? Visibility.Visible : Visibility.Collapsed;
        DistributionsPanel.Visibility = DistributionsModeButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TrendsPanel.Visibility = TrendsModeButton.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        SetCorrelation(Math.Max(0, MonthPicker.SelectedIndex));
        RefreshTrends();
        UpdateContextBar();
    }

    private void CorrelationOptionsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || restoringAnalysis || updatingCorrelationControls) return;
        if (CorrelationReference.SelectedItem is City selectedRef) correlationRefId = selectedRef.Id;
        UpdateContextBar();
        SetCorrelation(Math.Max(0, MonthPicker.SelectedIndex));
    }

    private void CorrelationMatrixModeChanged(object sender, RoutedEventArgs e)
    {
        if (!ready || updatingCorrelationControls) return;
        RenderCorrelationMatrix();
    }

    private void CorrelationScatterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || updatingCorrelationControls) return;
        if (ScatterTargetCity.SelectedItem is City target)
        {
            scatterTargetId = target.Id;
            // Snap lag slider to peak lag when switching target city.
            if (correlationRefId is int refId && correlationCache.TryGetValue((refId, target.Id), out var pair))
            {
                updatingCorrelationControls = true;
                try { ScatterLagSlider.Value = pair.Peak.LagDays; }
                finally { updatingCorrelationControls = false; }
            }
        }
        RenderCorrelationScatter(Math.Max(0, MonthPicker.SelectedIndex));
    }

    private void CorrelationScatterLagChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready || ScatterLagLabel is null) return;
        var lag = (int)Math.Round(ScatterLagSlider.Value);
        ScatterLagLabel.Text = UiText.Format("CorrLagValue", FormatLag(lag));
        if (!updatingCorrelationControls) RenderCorrelationScatter(Math.Max(0, MonthPicker.SelectedIndex));
    }

    private void SetStatistics(int monthIndex)
    {
        SetCorrelation(monthIndex);
        SetDistributions(monthIndex);
        RefreshTrends();
    }

    private async void SetCorrelation(int monthIndex)
    {
        if (!ReferenceEquals(correlationSnapshot, climate))
        {
            correlationSnapshot = climate;
            correlationResults.Clear();
            CancelCorrelation();
        }
        if (!ReferenceEquals(DashboardTabs.SelectedItem, StatisticsTab) || CorrelationModeButton.IsChecked != true)
        {
            CancelCorrelation();
            return;
        }
        var cities = climate.Select(item => item.City).ToArray();
        var reference = cities.FirstOrDefault(city => city.Id == correlationRefId)
            ?? cities.FirstOrDefault(city => city.Id == (Baseline.SelectedItem as City)?.Id)
            ?? cities.FirstOrDefault();

        updatingCorrelationControls = true;
        try
        {
            if (!correlationCities.SequenceEqual(cities))
            {
                correlationCities = cities;
                CorrelationReference.ItemsSource = correlationCities;
            }
            CorrelationReference.SelectedItem = reference;
            correlationRefId = reference?.Id;

            var targets = cities.Where(city => city.Id != reference?.Id).ToArray();
            ScatterTargetCity.ItemsSource = targets;
            var target = targets.FirstOrDefault(city => city.Id == scatterTargetId) ?? targets.FirstOrDefault();
            ScatterTargetCity.SelectedItem = target;
            scatterTargetId = target?.Id;
        }
        finally
        {
            updatingCorrelationControls = false;
        }

        if (climate.Length < 2 || reference is null || displayedRange is not { } range)
        {
            CancelCorrelation();
            ClearCorrelation(UiText.Get("CorrNeedTwoCities"));
            return;
        }

        var scope = (CorrelationScope)Math.Max(0, CorrelationScopePicker.SelectedIndex);
        var measure = SelectedTemperature(CorrelationMeasure.SelectedIndex);
        var method = CorrelationMethodPicker.SelectedIndex == 1 ? CorrelationMethod.Spearman : CorrelationMethod.Pearson;
        var options = new CorrelationOptions(measure, scope, scope == CorrelationScope.FullYear ? 1 : monthIndex + 1, method);
        if (correlationResults.TryGetValue(options, out var cached))
        {
            CancelCorrelation();
            correlationCache = cached;
            RenderCorrelation(reference, range, options);
            return;
        }
        if (pendingCorrelation == options) return;

        pendingCorrelation = options;
        using var request = correlationRequest.Start(lifetime.Token);
        ClearCorrelation(UiText.Format("CorrCalculating", CorrelationLabel(method)));
        try
        {
            var result = await workflows.CorrelationsAsync(climate, measure, scope, options.Month, method, request.Token);
            if (!correlationRequest.CanPublish(request)) return;
            if (correlationResults.Count == 8) correlationResults.Remove(correlationResults.Keys.First());
            correlationResults.Add(options, result);
            correlationCache = result;
            var activeReference = correlationCities.First(city => city.Id == correlationRefId);
            RenderCorrelation(activeReference, range, options);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception)
        {
            if (correlationRequest.CanPublish(request)) EventFailed("Calculate correlations", exception, CorrelationSummary);
        }
        finally
        {
            if (correlationRequest.CanPublish(request)) pendingCorrelation = null;
            correlationRequest.Finish(request);
        }
    }

    private void CancelCorrelation()
    {
        correlationRequest.Cancel();
        pendingCorrelation = null;
    }

    private void ClearCorrelation(string status)
    {
        correlationCache = [];
        CorrelationSummary.Text = status;
        KpiStrongestValue.Text = KpiLagValue.Text = KpiSameDayValue.Text = "—";
        KpiStrongestNote.Text = KpiLagNote.Text = KpiSameDayNote.Text = "";
        CorrelationLagChart.Model = CorrelationScatterChart.Model = null;
        CorrelationMatrix.Columns.Clear();
        CorrelationMatrix.ItemsSource = null;
        ScatterStatsNote.Text = "";
    }

    private static string CorrelationLabel(CorrelationMethod method) =>
        method == CorrelationMethod.Spearman ? "Spearman ρ" : "Pearson r";

    private static string LocalizedSeasonName(int month) => month switch
    {
        12 or 1 or 2 => UiText.Get("SeasonWinter"),
        3 or 4 or 5 => UiText.Get("SeasonSpring"),
        6 or 7 or 8 => UiText.Get("SeasonSummer"),
        _ => UiText.Get("SeasonAutumn")
    };

    private void RenderCorrelation(City reference, YearRange range, CorrelationOptions options)
    {
        var scopeText = options.Scope switch
        {
            CorrelationScope.FullYear => UiText.Get("CorrScopeFullYearDesc"),
            CorrelationScope.Season => LocalizedSeasonName(options.Month),
            _ => MonthNames[options.Month - 1]
        };
        var methodLabel = CorrelationLabel(options.Method);
        CorrelationSummary.Text = UiText.Format("CorrSummaryLine", scopeText, FormatYearRange(range),
            TemperatureLabels[(int)options.Measure], methodLabel, TemperatureCorrelation.DefaultMaxLag);

        // Build lag curves relative to reference city.
        var refPairs = climate.Select((city, cityIndex) => (city, cityIndex))
            .Where(item => item.city.City.Id != reference.Id)
            .Select(item => (item.city, item.cityIndex, Pair: correlationCache[(reference.Id, item.city.City.Id)]))
            .ToArray();

        var lagSeries = refPairs.Select(item => new ChartSeries(CityColors[item.cityIndex], item.cityIndex, ChartKind.Line,
            item.Pair.Lags.Select(point => new ChartPoint(
                point.LagDays,
                point.Correlation,
                UiText.Format("CorrLagPointTooltip", reference.LocalizedName, item.city.City.LocalizedName, FormatLag(point.LagDays),
                    methodLabel, Format(point.Correlation, "+0.00;-0.00;0.00"), point.Pairs) +
                (double.IsFinite(point.Low95) ? "\n" + UiText.Format("CorrCi95", point.Low95, point.High95) : ""),
                point.Low95, point.High95)).ToArray())).ToArray();

        var lagTicks = Enumerable.Range(-TemperatureCorrelation.DefaultMaxLag, TemperatureCorrelation.DefaultMaxLag * 2 + 1)
            .Select(lag => ((double)lag, lag == 0 ? "0" : $"{lag:+#;-#}")).ToArray();
        CorrelationLagChart.Model = new(-TemperatureCorrelation.DefaultMaxLag - .5, TemperatureCorrelation.DefaultMaxLag + .5,
            -1, 1, lagSeries, options.Method == CorrelationMethod.Spearman ? "ρ" : "r",
            XTitle: UiText.Format("CorrLagAxisTitle", reference.LocalizedName), YIntervals: 4,
            VerticalGuide: 0, Ticks: lagTicks, HorizontalGuide: 0);

        // Populate KPI cards.
        var validPeaks = refPairs.Where(item => double.IsFinite(item.Pair.Peak.Correlation)).ToArray();
        if (validPeaks.Length > 0)
        {
            var strongest = validPeaks.OrderByDescending(item => Math.Abs(item.Pair.Peak.Correlation)).First();
            KpiStrongestValue.Text = $"{strongest.city.City.LocalizedName} · {strongest.Pair.Peak.Correlation:+0.00;-0.00;0.00}";
            KpiStrongestNote.Text = UiText.Format("CorrPeakMatchedNote", FormatLag(strongest.Pair.Peak.LagDays), strongest.Pair.Peak.Pairs);

            var maxDelay = validPeaks.OrderByDescending(item => Math.Abs(item.Pair.Peak.LagDays))
                .ThenByDescending(item => Math.Abs(item.Pair.Peak.Correlation)).First();
            KpiLagValue.Text = FormatLag(maxDelay.Pair.Peak.LagDays);
            KpiLagNote.Text = maxDelay.Pair.Peak.LagDays == 0
                ? UiText.Format("CorrSameDayPeakWith", maxDelay.city.City.LocalizedName)
                : maxDelay.Pair.Peak.LagDays > 0
                    ? UiText.Format("CorrLeads", reference.LocalizedName, maxDelay.city.City.LocalizedName)
                    : UiText.Format("CorrLeads", maxDelay.city.City.LocalizedName, reference.LocalizedName);

            var sameDays = refPairs.Where(item => double.IsFinite(item.Pair.SameDay.Correlation)).ToArray();
            if (sameDays.Length > 0)
            {
                var avgSame = sameDays.Average(item => item.Pair.SameDay.Correlation);
                var minPairs = sameDays.Min(item => item.Pair.SameDay.Pairs);
                KpiSameDayValue.Text = $"{avgSame:+0.00;-0.00;0.00}";
                KpiSameDayNote.Text = UiText.Format("CorrAcrossPairs", sameDays.Length, minPairs);
            }
            else
            {
                KpiSameDayValue.Text = "—";
                KpiSameDayNote.Text = UiText.Get("CorrInsufficientDays");
            }
        }
        else
        {
            KpiStrongestValue.Text = KpiLagValue.Text = KpiSameDayValue.Text = "—";
            KpiStrongestNote.Text = KpiLagNote.Text = KpiSameDayNote.Text = UiText.Get("CorrNeed30Days");
        }

        // Sync scatter lag slider to active target's peak lag.
        if (scatterTargetId is int targetId && correlationCache.TryGetValue((reference.Id, targetId), out var activePair))
        {
            updatingCorrelationControls = true;
            try
            {
                ScatterLagSlider.Value = activePair.Peak.LagDays;
                ScatterLagLabel.Text = UiText.Format("CorrLagValue", FormatLag(activePair.Peak.LagDays));
            }
            finally { updatingCorrelationControls = false; }
        }

        RenderCorrelationMatrix();
        RenderCorrelationScatter(options.Month - 1);
    }

    private void RenderCorrelationMatrix()
    {
        CorrelationMatrix.Columns.Clear();
        CorrelationMatrix.CanUserSortColumns = false;
        if (climate.Length < 2 || correlationCache.Count == 0)
        {
            CorrelationMatrix.ItemsSource = null;
            return;
        }

        var usePeak = MatrixPeakMode.IsChecked == true;
        CorrelationMatrix.Columns.Add(new DataGridTextColumn
        {
            Header = UiText.Get("City"),
            Binding = new Binding(nameof(CorrelationMatrixRow.City)),
            Width = new DataGridLength(1.4, DataGridLengthUnitType.Star),
            MinWidth = 100
        });
        for (var col = 0; col < climate.Length; col++)
        {
            var path = $"Cells[{col}]";
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(0, 0, 8, 0)));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding($"{path}.Detail")));
            var column = new DataGridTextColumn
            {
                Header = climate[col].City.LocalizedName,
                Binding = new Binding($"{path}.Text"),
                ElementStyle = style,
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                MinWidth = 72
            };
            NumericCells.AttachCorrelationPath(column, $"{path}.Value");
            CorrelationMatrix.Columns.Add(column);
        }

        CorrelationMatrix.ItemsSource = climate.Select(rowCity => new CorrelationMatrixRow(
            rowCity.City.LocalizedName,
            climate.Select(colCity =>
            {
                if (rowCity.City.Id == colCity.City.Id)
                    return new MatrixCell(null, "—", UiText.Format("CorrMatrixSelf", rowCity.City.LocalizedLocation));
                var pair = correlationCache[(rowCity.City.Id, colCity.City.Id)];
                var stat = usePeak ? pair.Peak : pair.SameDay;
                var text = !double.IsFinite(stat.Correlation) ? "—"
                    : usePeak ? $"{stat.Correlation:+0.00;-0.00;0.00} ({FormatLag(stat.LagDays)})"
                    : $"{stat.Correlation:+0.00;-0.00;0.00}";
                var detail = UiText.Format("CorrMatrixTooltip", rowCity.City.LocalizedLocation, colCity.City.LocalizedLocation,
                    FormatLag(stat.LagDays), CorrelationMethodPicker.SelectedIndex == 1 ? "ρ" : "r",
                    Format(stat.Correlation, "+0.00;-0.00;0.00"), stat.Pairs) +
                    (double.IsFinite(stat.Low95) ? "\n" + UiText.Format("CorrCi95", stat.Low95, stat.High95) : "");
                return new MatrixCell(double.IsFinite(stat.Correlation) ? stat.Correlation : null, text, detail);
            }).ToArray())).ToArray();
    }

    private void RenderCorrelationScatter(int monthIndex)
    {
        if (climate.Length < 2 || correlationRefId is not int refId || scatterTargetId is not int targetId ||
            !correlationCache.TryGetValue((refId, targetId), out var activePair))
        {
            CorrelationScatterChart.Model = null;
            ScatterStatsNote.Text = "";
            return;
        }
        var reference = climate.FirstOrDefault(c => c.City.Id == refId);
        var target = climate.FirstOrDefault(c => c.City.Id == targetId);
        if (reference is null || target is null)
        {
            CorrelationScatterChart.Model = null;
            ScatterStatsNote.Text = "";
            return;
        }

        var scope = (CorrelationScope)Math.Max(0, CorrelationScopePicker.SelectedIndex);
        var measure = SelectedTemperature(CorrelationMeasure.SelectedIndex);
        var lag = (int)Math.Round(ScatterLagSlider.Value);
        var points = TemperatureCorrelation.Scatter(reference, target, measure, scope, monthIndex + 1, lag);
        if (points.Length < 2)
        {
            CorrelationScatterChart.Model = null;
            ScatterStatsNote.Text = UiText.Get("CorrScatterInsufficient");
            return;
        }

        // Subsample deterministically if there are thousands of points so rendering stays instantaneous.
        var stride = Math.Max(1, points.Length / 600);
        var plotted = new List<ChartPoint>(Math.Min(points.Length, 600));
        for (var i = 0; i < points.Length; i += stride)
        {
            var pt = points[i];
            plotted.Add(new(pt.ReferenceAnomaly, pt.TargetAnomaly,
                $"{pt.ReferenceDate:yyyy-MM-dd}\n{reference.City.LocalizedName}: {pt.ReferenceAnomaly:+0.0;-0.0;0.0} °C ({pt.ReferenceValue:0.0} °C)\n" +
                $"{target.City.LocalizedName} ({FormatLag(lag)}): {pt.TargetAnomaly:+0.0;-0.0;0.0} °C ({pt.TargetValue:0.0} °C)"));
        }

        var xAxis = AxisRange(points.Select(p => p.ReferenceAnomaly));
        var yAxis = AxisRange(points.Select(p => p.TargetAnomaly));
        var targetColorIndex = Array.FindIndex(climate, c => c.City.Id == targetId);
        var color = CityColors[Math.Max(0, targetColorIndex)];

        var meanX = points.Average(p => p.ReferenceAnomaly);
        var meanY = points.Average(p => p.TargetAnomaly);
        var cov = points.Sum(p => (p.ReferenceAnomaly - meanX) * (p.TargetAnomaly - meanY));
        var varX = points.Sum(p => (p.ReferenceAnomaly - meanX) * (p.ReferenceAnomaly - meanX));
        var seriesList = new List<ChartSeries> { new(color, Math.Max(0, targetColorIndex), ChartKind.Points, plotted) };
        if (varX > 0)
        {
            var slope = cov / varX;
            var intercept = meanY - slope * meanX;
            seriesList.Add(new(color, 1, ChartKind.Line,
                [new(xAxis.Min, intercept + slope * xAxis.Min, ""), new(xAxis.Max, intercept + slope * xAxis.Max, "")], Reference: true));
        }

        CorrelationScatterChart.Model = new(xAxis.Min, xAxis.Max, yAxis.Min, yAxis.Max, seriesList, "°C",
            XTitle: UiText.Format("CorrScatterXAxis", reference.City.LocalizedName), YIntervals: yAxis.Intervals, VerticalGuide: 0, HorizontalGuide: 0);

        var stat = activePair.Lags.Single(l => l.LagDays == lag);
        var r2 = double.IsFinite(stat.Correlation) ? stat.Correlation * stat.Correlation : double.NaN;
        var statistic = CorrelationMethodPicker.SelectedIndex == 1 ? $"ρ = {Format(stat.Correlation, "+0.00;-0.00;0.00")}" :
            $"r = {Format(stat.Correlation, "+0.00;-0.00;0.00")} · R² = {Format(r2, "0.00")}";
        ScatterStatsNote.Text = UiText.Format("CorrScatterStats", reference.City.LocalizedName, target.City.LocalizedName,
            FormatLag(lag), statistic, points.Length);
    }

    private static string FormatLag(int lag)
    {
        var d = UiText.Get("DayUnitShort");
        return lag == 0 ? $"0{d}" : $"{lag:+#;-#}{d}";
    }

    private void SetDistributions(int index)
    {
        var measure = (TemperatureMeasure)Math.Max(0, DistributionMeasure.SelectedIndex);
        DistributionTitle.Text = UiText.Format("DistTitleFormat", MonthNames[index], TemperatureLabels[(int)measure]);
        if (distributionFocusCityIndex >= climate.Length) distributionFocusCityIndex = null;

        DistributionFocusPanel.Children.Clear();
        var allBtn = new RadioButton
        {
            Content = UiText.Get("AllCities"),
            GroupName = "DistributionFocus",
            Style = (Style)FindResource("SegmentedRadio"),
            Padding = new Thickness(9, 3, 9, 3),
            FontSize = 12,
            IsChecked = distributionFocusCityIndex is null,
            Margin = new Thickness(0, 0, 5, 0)
        };
        allBtn.Checked += (_, _) =>
        {
            distributionFocusCityIndex = null;
            RenderDistributions(index, measure);
        };
        DistributionFocusPanel.Children.Add(allBtn);

        for (var i = 0; i < climate.Length; i++)
        {
            var captured = i;
            var btn = new RadioButton
            {
                Content = climate[i].City.LocalizedName,
                GroupName = "DistributionFocus",
                Style = (Style)FindResource("SegmentedRadio"),
                Padding = new Thickness(9, 3, 9, 3),
                FontSize = 12,
                IsChecked = distributionFocusCityIndex == i,
                Margin = new Thickness(0, 0, 5, 0)
            };
            btn.Checked += (_, _) =>
            {
                distributionFocusCityIndex = captured;
                RenderDistributions(index, measure);
            };
            DistributionFocusPanel.Children.Add(btn);
        }

        RenderDistributions(index, measure);
    }

    private void RenderDistributions(int index, TemperatureMeasure measure)
    {
        var series = climate.Select((city, cityIndex) =>
        {
            var values = city.Months[index].Days.Select(day => day.Get(measure)).Order().ToArray();
            return (city, cityIndex, values, stats: Summary.From(values), qq: NormalPlot.From(values));
        }).ToArray();

        var x = AxisRange(series.SelectMany(item => item.values));
        var y = AxisRange(series.SelectMany(item => new[] { item.stats.P10, item.stats.P90 }));

        var boxes = series.Where(item => item.values.Length > 0).Select(item => new ChartSeries(
            CityColors[item.cityIndex], item.cityIndex, ChartKind.Box, [new ChartPoint(item.cityIndex + 1, item.stats.Median,
                UiText.Format("DistBoxTooltip", item.city.City.LocalizedLocation, Format(item.stats.Median),
                    Format(Summary.Quantile(item.values, .75) - Summary.Quantile(item.values, .25)), item.stats.Count),
                item.stats.P10, item.stats.P90, Summary.Quantile(item.values, .25), Summary.Quantile(item.values, .75))])).ToArray();
        BoxChart.Model = new(.5, Math.Max(1, climate.Length) + .5, y.Min, y.Max, boxes, "°C",
            climate.Select(city => city.City.LocalizedName).ToArray(), YIntervals: y.Intervals);
        BoxChart.HighlightedSeriesIndex = distributionFocusCityIndex ?? highlightedCityIndex;

        var visibleSeries = distributionFocusCityIndex is int focus && focus < series.Length
            ? [series[focus]] : series;
        const int bins = 32;
        var step = (x.Max - x.Min) / bins;
        var histogram = new List<ChartSeries>();
        foreach (var item in visibleSeries.Where(item => item.values.Length > 0))
        {
            var frequencies = new int[bins];
            foreach (var value in item.values) frequencies[Math.Clamp((int)((value - x.Min) / step), 0, bins - 1)]++;
            var points = frequencies.Select((count, bin) =>
            {
                var low = x.Min + bin * step;
                var high = low + step;
                var share = 100d * count / item.values.Length;
                return new ChartPoint((low + high) / 2, share,
                    UiText.Format("DistHistTooltip", item.city.City.LocalizedLocation, Format(low), Format(high), Percent(share), count), low, high);
            }).ToArray();
            histogram.Add(new ChartSeries(CityColors[item.cityIndex], item.cityIndex,
                distributionFocusCityIndex.HasValue ? ChartKind.Bars : ChartKind.Histogram, points));

            // Add smooth Normal density overlay when focused on a single city.
            if (distributionFocusCityIndex.HasValue && item.stats.StandardDeviation > 0)
            {
                var mu = item.stats.Mean;
                var sd = item.stats.StandardDeviation;
                var curvePoints = Enumerable.Range(0, 65).Select(k =>
                {
                    var val = x.Min + (x.Max - x.Min) * k / 64d;
                    var z = (val - mu) / sd;
                    var pdf = Math.Exp(-.5 * z * z) / (sd * Math.Sqrt(2 * Math.PI));
                    return new ChartPoint(val, pdf * step * 100, "");
                }).ToArray();
                histogram.Add(new ChartSeries(CityColors[item.cityIndex], 1, ChartKind.Line, curvePoints, Reference: true));
            }
        }
        HistogramTitle.Text = distributionFocusCityIndex is int f && f < climate.Length
            ? UiText.Format("DistHistCityTitle", climate[f].City.LocalizedName)
            : UiText.Get("DistHistAllTitle");
        var histRange = AxisRange(histogram.SelectMany(item => item.Points).Select(point => point.Y), zero: true);
        HistogramChart.Model = new(x.Min, x.Max, 0, histRange.Max, histogram, "%", XTitle: UiText.Get("ObservedTempAxis"),
            YIntervals: histRange.Intervals);
        HistogramChart.HighlightedSeriesIndex = null;

        var qqSeries = new List<ChartSeries>();
        var zLimit = Math.Max(2, Math.Ceiling(visibleSeries.SelectMany(item => item.qq.Theoretical).DefaultIfEmpty().Max()));
        foreach (var item in visibleSeries.Where(item => item.qq.Theoretical.Length > 0))
        {
            var color = CityColors[item.cityIndex];
            var slope = (item.qq.UpperQuartile - item.qq.LowerQuartile) / (2 * .67448975);
            var intercept = (item.qq.UpperQuartile + item.qq.LowerQuartile) / 2;
            if (slope > 0)
                qqSeries.Add(new(color, 1, ChartKind.Line,
                    [new(-zLimit, intercept - zLimit * slope, ""), new(zLimit, intercept + zLimit * slope, "")], Reference: true));
            qqSeries.Add(new(color, item.cityIndex, ChartKind.Points, item.qq.Theoretical.Select((quantile, position) =>
                new ChartPoint(quantile, item.qq.Observed[position],
                    $"{item.city.City.LocalizedLocation} · {Format(item.qq.Observed[position])} °C · z = {quantile:F2}")).ToArray()));
        }
        QqChart.Model = new(-zLimit, zLimit, x.Min, x.Max, qqSeries, "°C", XTitle: UiText.Get("TheoreticalNormalAxis"),
            YIntervals: x.Intervals);

        DistributionTable.ItemsSource = series.Select(item => new NormalRow(
            item.city.City.LocalizedLocation,
            Format(item.stats.Mean),
            Format(item.stats.StandardDeviation),
            Format(item.stats.P10),
            Format(item.stats.Median),
            Format(item.stats.P90),
            Format(item.stats.Skewness, "+0.00;-0.00;0.00"),
            Format(item.qq.Correlation, "0.000"),
            Assessment(item.stats, item.qq))).ToArray();
    }

    private static string Assessment(Summary stats, NormalPlot plot)
    {
        if (stats.Count < 20) return UiText.Get("ShapeTooFewDays");
        if (!double.IsFinite(plot.Correlation)) return UiText.Get("ShapeConstant");
        if (plot.Correlation >= .99 && Math.Abs(stats.Skewness) <= .35) return UiText.Get("ShapeNormal");
        if (Math.Abs(stats.Skewness) > .35) return UiText.Get(stats.Skewness > 0 ? "ShapeWarmSkewed" : "ShapeColdSkewed");
        return UiText.Get("ShapeNonNormal");
    }

    internal sealed record CorrelationMatrixRow(string City, MatrixCell[] Cells);
}

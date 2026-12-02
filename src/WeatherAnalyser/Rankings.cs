using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private static readonly RankingMetric[] RankingMetrics =
    [
        new(nameof(RankingRow.MinTemp), "Daily minimum (°C)", "Min °C"),
        new(nameof(RankingRow.MeanTemp), "Daily mean (°C)", "Mean °C"),
        new(nameof(RankingRow.MaxTemp), "Daily maximum (°C)", "Max °C"),
        new(nameof(RankingRow.TempSpread), "Daily mean SD (°C)", "SD °C"),
        new(nameof(RankingRow.Rain), "Rain (mm)", "Rain mm"),
        new(nameof(RankingRow.Snow), "Snowfall (cm)", "Snow cm"),
        new(nameof(RankingRow.Clear), "Clear hours (%)", "Clear %")
    ];

    private CancellationTokenSource? ranking;
    private RankingRow[] rankingRows = [];
    private string? rankingCaption;

    private void InitializeRankings()
    {
        BulkRankMetric.ItemsSource = RankingMetrics;
        BulkRankMetric.DisplayMemberPath = nameof(RankingMetric.Label);
        BulkRankMetric.SelectedIndex = 1;
        BulkDirection.SelectedIndex = 0;
        foreach (var metric in RankingMetrics)
        {
            var check = new CheckBox { Content = metric.Label, Tag = metric, Margin = new Thickness(0, 4, 12, 4), IsChecked = true };
            check.Checked += BulkDisplayChanged;
            check.Unchecked += BulkDisplayChanged;
            BulkMetricChoices.Children.Add(check);
        }
        BulkStatus.Text = "Choose a month and run a ranking to compare your cache.";
    }

    private async void BulkRunClicked(object sender, RoutedEventArgs e)
    {
        if (ranking is not null || !TryReadWindow(out var localWindow)) return;
        var cities = cachedCities.ToArray();
        if (cities.Length == 0)
        {
            BulkStatus.Text = "Download at least one city to rank it.";
            return;
        }
        var month = Math.Max(0, MonthPicker.SelectedIndex);
        var range = RequestedPeriod();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        ranking = operation;
        BulkRunButton.IsEnabled = false;
        BulkCancelButton.Visibility = Visibility.Visible;
        BulkStatus.Text = $"Calculating cached metrics for {cities.Length} cities…";
        var progress = new Progress<int>(count =>
        {
            if (ReferenceEquals(ranking, operation)) BulkStatus.Text = $"Calculated {count} of {cities.Length} cached cities.";
        });
        try
        {
            var rows = await Task.Run(() =>
            {
                var results = new List<RankingRow>();
                foreach (var city in cities)
                {
                    operation.Token.ThrowIfCancellationRequested();
                    var plan = loader.Prepare([city], range, [], operation.Token);
                    results.Add(plan.CachedRange == range
                        ? RankingRow.From(ClimateAnalysis.Calculate(plan.Cached.Single(), range, localWindow, operation.Token), month)
                        : RankingRow.Missing(city));
                    ((IProgress<int>)progress).Report(results.Count);
                }
                return results.ToArray();
            }, operation.Token);
            if (operation.IsCancellationRequested) return;
            rankingRows = rows;
            var missing = rows.Count(row => row.Coverage != "Complete");
            rankingCaption = $"{MonthNames[month]} · {range} · Temperature {localWindow} · {cities.Length} cached cities." +
                (missing > 0 ? $" {missing} with incomplete period coverage are listed without a rank." : "");
            RenderRankings();
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            BulkStatus.Text = "Ranking cancelled." + (rankingCaption is null ? "" : $" Showing {rankingCaption}");
        }
        catch (Exception exception) when (IsCacheError(exception) || exception is InvalidOperationException or TimeZoneNotFoundException)
        {
            BulkStatus.Text = $"Could not rank the cached cities. {exception.Message}";
        }
        finally
        {
            ranking = null;
            BulkRunButton.IsEnabled = true;
            BulkCancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private void BulkCancelClicked(object sender, RoutedEventArgs e) => ranking?.Cancel();

    private void BulkDisplayChanged(object sender, RoutedEventArgs e)
    {
        if (ready && rankingCaption is not null && ranking is null) RenderRankings();
    }

    private void RenderRankings()
    {
        if (BulkRankMetric.SelectedItem is not RankingMetric sort) return;
        var metrics = BulkMetricChoices.Children.OfType<CheckBox>().Where(check => check.IsChecked == true)
            .Select(check => (RankingMetric)check.Tag).Append(sort).Distinct();
        BulkTable.Columns.Clear();
        Configure(BulkTable, RankingTempFields, new[] { (nameof(RankingRow.Rank), "Rank", .65), (nameof(RankingRow.City), "City", 2.4) }
            .Concat(metrics.Select(metric => (metric.Field, metric.Heading, 1d)))
            .Append((nameof(RankingRow.Coverage), "Coverage", 1.2)).ToArray());
        foreach (var column in BulkTable.Columns.OfType<DataGridTextColumn>().Skip(2).SkipLast(1))
            ((Binding)column.Binding).StringFormat = "0.00";
        var rows = rankingRows.Select(row => (Row: row, Value: NumericCells.Value(NumericCells.Field(row, sort.Field))));
        var ordered = rows.OrderByDescending(row => double.IsFinite(row.Value))
            .ThenBy(row => BulkDirection.SelectedIndex == 1 ? row.Value : -row.Value)
            .ThenBy(row => row.Row.City, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var previous = double.NaN;
        var rank = 0;
        BulkTable.ItemsSource = ordered.Select((row, index) =>
        {
            if (!double.IsFinite(row.Value)) return row.Row;
            if (row.Value != previous) rank = index + 1;
            previous = row.Value;
            return row.Row with { Rank = rank };
        }).ToArray();
        BulkStatus.Text = rankingCaption;
    }

    private sealed record RankingMetric(string Field, string Label, string Heading);

    private sealed record RankingRow(string City, string Coverage, double? MinTemp, double? MeanTemp, double? MaxTemp,
        double? TempSpread, double? Rain, double? Snow, double? Clear, int? Rank = null)
    {
        public static RankingRow Missing(City city) => new(city.Location, "Incomplete period", null, null, null, null, null, null, null);

        public static RankingRow From(ClimateCity city, int index)
        {
            var month = city.Months[index];
            var mean = month.Temperature(TemperatureMeasure.Mean);
            double? Publish(double value) => double.IsFinite(value) ? value : null;
            return new(city.City.Location, "Complete", Publish(month.Temperature(TemperatureMeasure.Minimum).Mean),
                Publish(mean.Mean), Publish(month.Temperature(TemperatureMeasure.Maximum).Mean), Publish(mean.StandardDeviation),
                Publish(month.PrecipitationStats(PrecipitationMeasure.Rain).Mean),
                Publish(month.PrecipitationStats(PrecipitationMeasure.Snowfall).Mean), Publish(month.WeatherShare(WeatherType.Clear)));
        }
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WeatherAnalyser.Core;
using System.Diagnostics;
using Microsoft.Extensions.Logging;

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
        try { await RunRankingAsync(); }
        catch (Exception exception) { EventFailed("BulkRunClicked", exception, BulkStatus); }
    }

    private async Task RunRankingAsync()
    {
        if (ranking is not null || !TryReadWindow(out var localWindow) || !TryRequestedPeriod(out var range)) return;
        var cities = cachedCities.ToArray();
        if (cities.Length == 0)
        {
            BulkStatus.Text = "Download at least one city to rank it.";
            return;
        }
        var month = Math.Max(0, MonthPicker.SelectedIndex);
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        ranking = operation;
        try
        {
            BulkRunButton.IsEnabled = false;
            BulkCancelButton.Visibility = Visibility.Visible;
            BulkStatus.Text = $"Calculating cached metrics for {cities.Length} cities…";
            var reported = 0;
            var progress = new Progress<int>(count =>
            {
                if (!ReferenceEquals(ranking, operation) || count <= reported) return;
                reported = count;
                BulkStatus.Text = $"Calculated {count} of {cities.Length} cached cities.";
            });
            var started = Stopwatch.GetTimestamp();
            var rows = await workflows.RankAsync(cities, range, localWindow, month, progress, operation.Token);
            if (operation.IsCancellationRequested || !ReferenceEquals(ranking, operation)) return;
            logger.LogInformation("Ranking completed for {Range} and {CityCount} cities in {ElapsedMs} ms", range,
                cities.Length, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            rankingRows = rows;
            var missing = rows.Count(row => row.Coverage != "Complete");
            rankingCaption = $"{MonthNames[month]} · {range} · Temperature {localWindow} · {cities.Length} cached cities." +
                (missing > 0 ? $" {missing} with incomplete period coverage are listed without a rank." : "");
            RenderRankings();
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            logger.LogInformation("Ranking cancelled for {Range}", range);
            if (lifetime.IsCancellationRequested) return;
            BulkStatus.Text = "Ranking cancelled." + (rankingCaption is null ? "" : $" Showing {rankingCaption}");
        }
        catch (Exception exception)
        {
            logger.RecordFailure("Rank cached cities", exception);
            if (!operation.IsCancellationRequested && ReferenceEquals(ranking, operation)) BulkStatus.Text = "Could not rank the cached cities. Try again.";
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
        Configure(BulkTable, RankingTempFields, RankingBoundedFields,
            [
                (nameof(RankingRow.Rank), "Rank", .65), (nameof(RankingRow.City), "City", 2.4),
                .. metrics.Select(metric => (metric.Field, metric.Heading, 1d)),
                (nameof(RankingRow.Coverage), "Coverage", 1.2),
            ]);
        BulkTable.CanUserSortColumns = true;
        foreach (var column in BulkTable.Columns.OfType<DataGridTextColumn>().Skip(2).SkipLast(1))
            ((Binding)column.Binding).StringFormat = "0.00";
        BulkTable.ItemsSource = RankingRow.Order(rankingRows, row => sort.Field switch
        {
            nameof(RankingRow.MinTemp) => row.MinTemp,
            nameof(RankingRow.MeanTemp) => row.MeanTemp,
            nameof(RankingRow.MaxTemp) => row.MaxTemp,
            nameof(RankingRow.TempSpread) => row.TempSpread,
            nameof(RankingRow.Rain) => row.Rain,
            nameof(RankingRow.Snow) => row.Snow,
            nameof(RankingRow.Clear) => row.Clear,
            _ => null
        }, BulkDirection.SelectedIndex == 1);
        BulkStatus.Text = rankingCaption;
    }

    private sealed record RankingMetric(string Field, string Label, string Heading);
}

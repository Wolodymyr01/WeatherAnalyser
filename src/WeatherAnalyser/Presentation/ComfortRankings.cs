using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.ComponentModel;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private readonly LatestRequest comfortRankRequest = new();
    private bool comfortRankingBusy;
    private bool comfortRankingStale;
    private ComfortRankDisplay[] comfortRankRows = [];
    private ComfortProfile? comfortRankProfile;
    private AnalysisManifest? comfortRankManifest;
    private YearRange? comfortRankPeriod;
    private bool comfortSortByDistance;
    private bool comfortSortAscending;

    private sealed class ComfortCriterionInput(ComfortLevel level)
    {
        public Guid Id => level.Id;
        public string Name => level.Name;
        public double Weight { get; set; } = 1;
        public double Low { get; set; }
        public double High { get; set; } = 100;
        public bool Higher { get; set; } = true;
        public double? Filter { get; set; }
        internal ComfortCriterion Read() => new(Id, Weight, Low, High, Higher, Filter);
    }

    private sealed record ComfortRankDisplay(int? Rank, string City, string Status, string Pareto, ComfortRankRow Row)
    {
        public double? Score => Row.Score;
        public double? Distance => Row.Distance;
        public int Matched => Row.MatchedDays;
    }

    private sealed record ComfortContribution(string Level, double Share, double Normalized, double Contribution);
    private sealed record ComfortMonthlyDistance(string Month, double Distance);

    private void InitializeComfortRanking()
    {
        SetColumns(ComfortCriteriaTable, ("ComfortRankLevel", nameof(ComfortCriterionInput.Name), null),
            ("ComfortRankWeight", nameof(ComfortCriterionInput.Weight), null), ("ComfortRankLow", nameof(ComfortCriterionInput.Low), null),
            ("ComfortRankHigh", nameof(ComfortCriterionInput.High), null), ("ComfortRankFilter", nameof(ComfortCriterionInput.Filter), null));
        ComfortCriteriaTable.Columns[0].IsReadOnly = true;
        ComfortCriteriaTable.Columns.Insert(4, new DataGridCheckBoxColumn
        {
            Header = WrappedHeader(UiText.Get("ComfortRankDirection")), Binding = new Binding(nameof(ComfortCriterionInput.Higher)),
            Width = new(1, DataGridLengthUnitType.Star), MinWidth = 100
        });
        SetColumns(ComfortRankTable, ("ComfortRankPosition", nameof(ComfortRankDisplay.Rank), null),
            ("City", nameof(ComfortRankDisplay.City), null),
            ("ComfortRankScore", nameof(ComfortRankDisplay.Score), "N1"), ("ComfortPareto", nameof(ComfortRankDisplay.Pareto), null),
            ("ComfortSimilarity", nameof(ComfortRankDisplay.Distance), "N1"), ("ComfortMatched", nameof(ComfortRankDisplay.Matched), "N0"),
            ("ComfortRankStatus", nameof(ComfortRankDisplay.Status), null));
        NumericCells.AttachBoundedPath(ComfortRankTable.Columns[2], nameof(ComfortRankDisplay.Score), 0, 100);
        SetColumns(ComfortScoreTable, ("ComfortRankLevel", nameof(ComfortContribution.Level), null),
            ("ComfortRankShare", nameof(ComfortContribution.Share), "N1"), ("ComfortRankNormalized", nameof(ComfortContribution.Normalized), "N1"),
            ("ComfortRankContribution", nameof(ComfortContribution.Contribution), "N1"));
        SetColumns(ComfortDistanceTable, ("Month", nameof(ComfortMonthlyDistance.Month), null),
            ("ComfortRankDifference", nameof(ComfortMonthlyDistance.Distance), "N1"));
        ComfortRankTable.Columns[0].Width = new(70);
        ComfortRankTable.Columns[0].MinWidth = 60;
        var cityColumn = (DataGridTextColumn)ComfortRankTable.Columns[1];
        cityColumn.MinWidth = 126;
        cityColumn.Width = new(1.7, DataGridLengthUnitType.Star);
        var cityStyle = new Style(typeof(TextBlock));
        cityStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cityStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(ComfortRankDisplay.City))));
        cityColumn.ElementStyle = cityStyle;
        foreach (var column in ComfortRankTable.Columns)
            column.CanUserSort = column.SortMemberPath is nameof(ComfortRankDisplay.Score) or nameof(ComfortRankDisplay.Distance);
        ComfortCriteriaTable.CellEditEnding += (_, e) =>
        {
            if (e.EditAction == DataGridEditAction.Commit) MarkComfortRankingSettingsChanged();
        };
        ComfortRankReference.SelectionChanged += (_, e) =>
        {
            if (e.AddedItems.Count > 0) MarkComfortRankingSettingsChanged();
        };
    }

    private void ResetComfortRanking()
    {
        ComfortCriteriaTable.ItemsSource = comfortProfile?.Levels.Select(level => new ComfortCriterionInput(level)).ToArray();
        comfortRankRows = [];
        comfortRankProfile = null;
        comfortRankPeriod = null;
        SetComfortRankingStale(false);
        comfortSortByDistance = comfortSortAscending = false;
        RenderComfortRanking();
        ComfortRankNotice.Text = UiText.Get("ComfortNoRankResults");
    }

    private void RefreshComfortReference()
    {
        if (ComfortRankReference is null) return;
        var old = (ComfortRankReference.SelectedItem as City)?.Id;
        var cities = cachedCities.OrderBy(city => city.Location, StringComparer.CurrentCultureIgnoreCase).ToArray();
        if (ComfortRankReference.ItemsSource is City[] previous && previous.SequenceEqual(cities)) return;
        ComfortRankReference.ItemsSource = cities;
        ComfortRankReference.SelectedItem = cities.FirstOrDefault(city => city.Id == old)
            ?? cities.FirstOrDefault(city => selected.Any(item => item.Id == city.Id)) ?? cities.FirstOrDefault();
    }

    private async void RunComfortRanking(object sender, RoutedEventArgs e)
    {
        if (comfortRankingBusy || comfortProfile is not { } profile || !TryRequestedPeriod(out var period)) return;
        if (!ComfortCriteriaTable.CommitEdit(DataGridEditingUnit.Cell, true) ||
            !ComfortCriteriaTable.CommitEdit(DataGridEditingUnit.Row, true) ||
            ComfortCriteriaTable.ItemsSource is not ComfortCriterionInput[] inputs)
        {
            ComfortRankNotice.Text = UiText.Get("ComfortRankBadCriteria");
            return;
        }
        var criteria = inputs.Select(input => input.Read()).ToArray();
        if (!ComfortComparison.ValidCriteria(profile, criteria))
        {
            ComfortRankNotice.Text = UiText.Get("ComfortRankBadCriteria");
            return;
        }
        var cities = cachedCities.ToArray();
        if (cities.Length == 0)
        {
            ComfortRankNotice.Text = UiText.Get("ComfortNoCities");
            return;
        }
        var reference = (ComfortRankReference.SelectedItem as City)?.Id;
        using var request = comfortRankRequest.Start(lifetime.Token);
        comfortRankingBusy = true;
        ComfortRankRun.IsEnabled = false;
        ComfortCriteriaTable.IsEnabled = ComfortRankReference.IsEnabled = false;
        ComfortRankCancel.Visibility = Visibility.Visible;
        var progress = ComfortProgress(cities.Length, ComfortRankNotice, () => comfortRankRequest.CanPublish(request));
        try
        {
            var result = await workflows.ComfortAsync(cities, period, profile, [], null, progress, request.Token);
            var rows = await Task.Run(() => ComfortComparison.Rank(result, criteria, reference, request.Token), request.Token);
            if (!comfortRankRequest.CanPublish(request) || !TryRequestedPeriod(out var active) || active != period) return;
            var labels = cities.ToDictionary(city => city.Id, city => city.Location);
            comfortRankProfile = profile;
            comfortRankPeriod = period;
            comfortRankManifest = AnalysisManifest.ForResult("comfort-rankings", period, profile.Window,
                cities.Zip(result.Cities, (city, data) => new AnalysisDataSource(city, data.Dataset,
                    data.SourceFingerprint, data.OptionalSources))) with
            {
                Comfort = new(profile.Name, profile.Levels.Length, false, Profile: profile,
                    Criteria: criteria, ReferenceCityId: reference)
            };
            int rank = 0;
            double? previous = null;
            comfortRankRows = rows.Select((row, index) =>
            {
                if (row.Score.HasValue && row.Score != previous) rank = index + 1;
                previous = row.Score;
                return new ComfortRankDisplay(row.Score.HasValue ? rank : null, labels[row.CityId], row.FailedCriterion is { } failed
                    ? UiText.Format("ComfortRankFailed", profile.Levels.First(exact => exact.Id == failed).Name)
                    : UiText.Get("Comfort" + row.Status), row.Pareto ? UiText.Get("ComfortYes") : "", row);
            }).ToArray();
            RenderComfortRanking();
            SetComfortRankingStale((ComfortRankReference.SelectedItem as City)?.Id != reference);
            UpdateComfortRankingStatus();
            UpdateAnalysisButtons();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.RecordFailure("Rank comfort profiles", exception);
            if (comfortRankRequest.CanPublish(request)) ComfortRankNotice.Text = UiText.Get("ComfortRunError");
        }
        finally
        {
            comfortRankRequest.Finish(request);
            comfortRankingBusy = false;
            ComfortRankRun.IsEnabled = comfortProfile is not null;
            ComfortCriteriaTable.IsEnabled = ComfortRankReference.IsEnabled = true;
            ComfortRankCancel.Visibility = Visibility.Collapsed;
            if (request.IsCancellationRequested) UpdateComfortRankingStatus();
        }
    }

    private void UpdateComfortRankingStatus()
    {
        if (comfortRankProfile is null || comfortRankPeriod is not { } period)
        {
            ComfortRankNotice.Text = UiText.Get("ComfortNoRankResults");
            return;
        }
        ComfortRankNotice.Text = UiText.Format("ComfortRankReady", comfortRankProfile.Name, period,
            comfortRankRows.Count(item => item.Row.Status == ComfortRankStatus.Ranked), comfortRankRows.Length);
        if (!TryRequestedPeriod(out var current) || current != period || comfortRankProfile != comfortProfile)
            SetComfortRankingStale(true);
    }

    private void CancelComfortRanking(object sender, RoutedEventArgs e) => comfortRankRequest.Cancel();
    private void ComfortRankFilterChanged(object sender, RoutedEventArgs e) => RenderComfortRanking();

    private void MarkComfortRankingSettingsChanged()
    {
        if (comfortRankRows.Length == 0 || comfortRankingBusy) return;
        SetComfortRankingStale(true);
    }

    private void SetComfortRankingStale(bool stale)
    {
        comfortRankingStale = stale;
        ComfortRankStale.Visibility = stale ? Visibility.Visible : Visibility.Collapsed;
        ComfortRankResultsPanel.IsEnabled = !stale;
    }

    private void RenderComfortRanking()
    {
        if (ComfortRankTable is null) return;
        var city = (ComfortRankTable.SelectedItem as ComfortRankDisplay)?.Row.CityId;
        var items = ComfortParetoOnly.IsChecked == true ? comfortRankRows.Where(row => row.Row.Pareto) : comfortRankRows.AsEnumerable();
        double? Value(ComfortRankDisplay row) => comfortSortByDistance ? row.Distance : row.Score;
        var shown = items.OrderByDescending(row => Value(row).HasValue)
            .ThenBy(row => comfortSortAscending ? Value(row) : -Value(row)).ToArray();
        ComfortRankTable.ItemsSource = shown;
        ComfortRankTable.SelectedItem = shown.FirstOrDefault(item => item.Row.CityId == city) ?? shown.FirstOrDefault();
    }

    private void SortComfortRanking(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (comfortRankingStale) return;
        var distance = e.Column.SortMemberPath == nameof(ComfortRankDisplay.Distance);
        comfortSortAscending = distance == comfortSortByDistance ? !comfortSortAscending : distance;
        comfortSortByDistance = distance;
        foreach (var col in ComfortRankTable.Columns) col.SortDirection = null;
        e.Column.SortDirection = comfortSortAscending ? ListSortDirection.Ascending : ListSortDirection.Descending;
        RenderComfortRanking();
    }

    private void ComfortRankCityChanged(object sender, SelectionChangedEventArgs e)
    {
        var row = (ComfortRankTable.SelectedItem as ComfortRankDisplay)?.Row;
        ComfortScoreTable.ItemsSource = row?.Criteria?.Select(score => new ComfortContribution(
            comfortRankProfile!.Levels.First(level => level.Id == score.Criterion.LevelId).Name, score.Percent,
            score.Normalized, score.Contribution)).ToArray();
        ComfortDistanceTable.ItemsSource = row?.MonthlyDifferences?.Select((distance, index) =>
            new ComfortMonthlyDistance(MonthNames[index], distance)).ToArray();
    }
}

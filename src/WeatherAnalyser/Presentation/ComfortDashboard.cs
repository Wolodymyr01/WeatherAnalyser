using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private readonly LatestRequest comfortRequest = new();
    private readonly LatestRequest comfortSummaryRequest = new();
    private ComfortProfile? comfortProfile;
    private ComfortResult? comfortResult;
    private ClimateCity[]? comfortBaseSnapshot;
    private City[] comfortCities = [];
    private ComfortPeriod[] comfortPeriods = [];
    private bool updatingComfort;
    private bool comfortBusy;

    private sealed record ComfortCell(double? Share, string Detail);
    private sealed record ComfortCalendarRow(string Period, ComfortCell[] Values);
    private sealed record ComfortDailyRow(DateOnly Date, string Level, string Coverage);

    private void InitializeComfort()
    {
        SetColumns(ComfortDailyTable, ("ComfortDate", nameof(ComfortDailyRow.Date), "d"),
            ("ComfortRankLevel", nameof(ComfortDailyRow.Level), null), ("ComfortCoverage", nameof(ComfortDailyRow.Coverage), null));
        InitializeComfortRanking();
        SetComfortProfile(null);
        ComfortSaveResultsButton.IsEnabled = false;
    }

    internal void SetComfortProfile(ComfortProfile? profile)
    {
        comfortRequest.Cancel();
        comfortRankRequest.Cancel();
        comfortProfile = profile;
        UpdateTravelComfortAvailability();
        ComfortEditButton.IsEnabled = ComfortCopyButton.IsEnabled = ComfortSaveButton.IsEnabled = profile is not null;
        ComfortRunButton.IsEnabled = profile is not null && !comfortBusy;
        ComfortRankRun.IsEnabled = profile is not null && !comfortRankingBusy;
        ComfortProfileName.Text = profile?.Name ?? "";
        var groups = profile is null ? [] : Comfort.RequiredGroups(profile);
        ComfortRequirements.Text = groups.Length == 0 ? "" : UiText.Format("ComfortMissingGroups",
            string.Join(", ", groups.Select(group => UiText.Get(group.ToString()))));
        ComfortRequirements.Visibility = groups.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (comfortResult is null) ComfortStatus.Text = UiText.Get("ComfortEmpty");
        else SetComfortResultStatus();
        ResetComfortRanking();
    }

    private void NewComfortProfile(object sender, RoutedEventArgs e) => ShowComfortEditor(null);
    private void EditComfortProfile(object sender, RoutedEventArgs e) => ShowComfortEditor(comfortProfile);
    private void CopyComfortProfile(object sender, RoutedEventArgs e)
    {
        if (comfortProfile is { } profile) ShowComfortEditor(profile with { Id = Guid.NewGuid(), Name = "" });
    }

    private void ShowComfortEditor(ComfortProfile? profile)
    {
        var editor = new ComfortProfileEditor(this, profile);
        if (editor.ShowDialog() == true) SetComfortProfile(editor.Profile);
    }

    private async void OpenComfortProfile(object sender, RoutedEventArgs e) => await ExchangeComfortProfile(save: false);
    private async void SaveComfortProfile(object sender, RoutedEventArgs e) => await ExchangeComfortProfile(save: true);

    private async Task ExchangeComfortProfile(bool save)
    {
        var profile = comfortProfile;
        if (save && profile is null) return;
        FileDialog dialog = save ? new SaveFileDialog { DefaultExt = ".weathercomfort" } : new OpenFileDialog();
        dialog.Filter = UiText.Get("ComfortFileFilter");
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (save) await Task.Run(() => ComfortStore.Save(dialog.FileName, profile!));
            else
            {
                var loaded = await Task.Run(() => ComfortStore.Read(dialog.FileName));
                if (!lifetime.IsCancellationRequested) SetComfortProfile(loaded);
            }
        }
        catch (Exception exception) when (IsCacheError(exception) || exception is InvalidDataException)
        {
            logger.RecordFailure("Comfort profile file", exception);
            (ComfortRankingMode.IsChecked == true ? ComfortRankNotice : ComfortStatus).Text = UiText.Get("ComfortProfileIO");
        }
    }

    private void ComfortModeChanged(object sender, RoutedEventArgs e)
    {
        if (ComfortComparisonPanel is null || ComfortRankingPanel is null) return;
        var isRanking = ComfortRankingMode.IsChecked == true;
        ComfortComparisonPanel.Visibility = isRanking ? Visibility.Collapsed : Visibility.Visible;
        ComfortRankingPanel.Visibility = isRanking ? Visibility.Visible : Visibility.Collapsed;
        if (isRanking) RefreshComfortReference();
    }

    private void OpenComfortRanking(object sender, RoutedEventArgs e)
    {
        DashboardTabs.SelectedItem = ComfortTab;
        ComfortRankingMode.IsChecked = true;
    }

    private async void RunComfortClicked(object sender, RoutedEventArgs e)
    {
        if (comfortBusy || comfortProfile is not { } profile || !TryRequestedPeriod(out var period)) return;
        var cities = selected.ToArray();
        if (cities.Length == 0)
        {
            ComfortStatus.Text = UiText.Get("ComfortNoCities");
            return;
        }
        var revision = analysisRevision;
        var pinned = displayedHistory is { } source && displayedRange == period &&
            source.Histories.Select(item => item.City.Id).SequenceEqual(cities.Select(city => city.Id)) ? source.Histories : null;
        var baseSnapshot = pinned is null ? null : climate;
        using var request = comfortRequest.Start(lifetime.Token);
        comfortBusy = true;
        ComfortRunButton.IsEnabled = false;
        ComfortCancelButton.Visibility = Visibility.Visible;
        var progress = ComfortProgress(cities.Length, ComfortStatus, comfortRequest, request);
        try
        {
            var result = await workflows.ComfortAsync(cities, period, profile, session, downloadedOptional, progress, request.Token, pinned);
            if (!comfortRequest.CanPublish(request) || revision != analysisRevision) return;
            SetComfortResult(result, baseSnapshot: baseSnapshot);
            RememberAnalysis();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.RecordFailure("Calculate comfort", exception);
            if (comfortRequest.CanPublish(request)) ComfortStatus.Text = UiText.Get("ComfortRunError");
        }
        finally
        {
            comfortRequest.Finish(request);
            comfortBusy = false;
            ComfortRunButton.IsEnabled = comfortProfile is not null;
            ComfortCancelButton.Visibility = Visibility.Collapsed;
            if (request.IsCancellationRequested || revision != analysisRevision) SetComfortResultStatus();
        }
    }

    private static IProgress<int> ComfortProgress(int total, TextBlock status, LatestRequest tracker, CancellationTokenSource request)
    {
        var largest = 0;
        status.Text = UiText.Format("ComfortCalculating", 0, total);
        return new Progress<int>(count =>
        {
            if (!tracker.CanPublish(request) || count <= largest) return;
            largest = count;
            status.Text = UiText.Format("ComfortCalculating", count, total);
        });
    }

    private void CancelComfortClicked(object sender, RoutedEventArgs e) => comfortRequest.Cancel();

    private void ComfortPeriodChanged()
    {
        comfortRequest.Cancel();
        comfortRankRequest.Cancel();
        SetComfortResultStatus();
        UpdateComfortRankingStatus();
    }

    private async void SaveComfortResults(object sender, RoutedEventArgs e) => await ExchangeComfortResults(save: true);
    private async void OpenComfortResults(object sender, RoutedEventArgs e) => await ExchangeComfortResults(save: false);

    private async Task ExchangeComfortResults(bool save)
    {
        var snapshot = comfortResult is { } result ? new ComfortSnapshot(comfortCities, result) : null;
        if (save && snapshot is null) return;
        FileDialog dialog = save ? new SaveFileDialog { DefaultExt = ".comfortresults" } : new OpenFileDialog();
        dialog.Filter = UiText.Get("ComfortResultsFile");
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (save) await Task.Run(() => ComfortStore.SaveSnapshot(dialog.FileName, snapshot!));
            else
            {
                var loaded = await Task.Run(() => ComfortStore.ReadSnapshot(dialog.FileName));
                if (lifetime.IsCancellationRequested) return;
                SetComfortProfile(loaded.Result.Profile);
                SetComfortResult(loaded.Result, loaded.Cities);
            }
        }
        catch (Exception exception) when (IsCacheError(exception) || exception is InvalidDataException)
        {
            logger.RecordFailure("Comfort results file", exception);
            ComfortStatus.Text = UiText.Get("ComfortResultsIO");
        }
    }

    private void ResetComfortComparison()
    {
        comfortRequest.Cancel();
        SetComfortResult(null);
    }

    private void SetComfortResult(ComfortResult? result, IReadOnlyList<City>? cities = null, ClimateCity[]? baseSnapshot = null)
    {
        comfortSummaryRequest.Cancel();
        comfortResult = result;
        comfortBaseSnapshot = baseSnapshot;
        comfortCities = result?.Cities.Select(city => (cities ?? selected).First(item => item.Id == city.CityId)).ToArray() ?? [];
        ComfortSaveResultsButton.IsEnabled = result is not null;
        comfortPeriods = [];
        updatingComfort = true;
        var oldLevel = (ComfortLevelPicker.SelectedItem as ComfortLevel)?.Id;
        var levels = result?.Profile.Levels ?? [];
        ComfortLevelPicker.ItemsSource = levels;
        ComfortLevelPicker.SelectedItem = levels.FirstOrDefault(level => level.Id == oldLevel) ?? levels.FirstOrDefault();
        ComfortDailyCity.ItemsSource = comfortCities;
        ComfortDailyCity.SelectedIndex = 0;
        updatingComfort = false;
        ComfortResultsPanel.Visibility = result is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateComfortCoverageStatus();
        SetComfortResultStatus();
        ShowDailyComfort();
        _ = RefreshComfortCalendarAsync();
    }

    private void SetComfortResultStatus()
    {
        if (comfortResult is not { } result)
        {
            ComfortStatus.Text = UiText.Get("ComfortEmpty");
            return;
        }
        var seasonal = ComfortCalendarPicker.SelectedIndex == 1;
        var text = result.Cities.Any(city => city.Days.Any(day => day.LevelNumber.HasValue))
            ? UiText.Format("ComfortReady", result.Profile.Name, result.Range, result.Profile.Window)
            : UiText.Get("ComfortNoData");
        if (seasonal) text += " " + UiText.Get("ComfortSeasonNote");
        if (comfortProfile != result.Profile || !comfortCities.Select(city => city.Id).SequenceEqual(selected.Select(city => city.Id)) ||
            !TryRequestedPeriod(out var period) || period != result.Range)
            text += " " + UiText.Get("ComfortResultStale");
        if (displayedRange is { } baseRange && ComfortForAnalysis(baseRange) is null)
            text += " " + UiText.Get("ComfortSeparateSnapshot");
        ComfortStatus.Text = text;
    }

    private ComfortResult? ComfortForAnalysis(YearRange range) => comfortResult is { } result &&
        ReferenceEquals(comfortBaseSnapshot, climate) && AnalysisStore.CanEmbedComfort(result, range, climate) ? result : null;

    private void UpdateComfortCoverageStatus()
    {
        var text = DashboardTabs.SelectedItem switch
        {
            var tab when ReferenceEquals(tab, ComfortTab) && comfortResult is { } comfort =>
                UiText.Format("ComfortWindowSummary", comfort.Range, comfort.Profile.Window),
            var tab when ReferenceEquals(tab, ExtremesTab) && extremeResults.Length > 0 =>
                UiText.Format("ExtremeHeader", extremePeriod),
            var tab when ReferenceEquals(tab, TravelPlannerTab) && travelResult is { } travel =>
                UiText.Format("TravelHeader", travel.StartYears, travel.Settings.Length),
            _ => null
        };
        CoverageStatus.Visibility = text is null ? Visibility.Visible : Visibility.Collapsed;
        ComfortCoverageStatus.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
        ComfortCoverageStatus.Text = text ?? "";
    }

    private async void ComfortDisplayChanged(object sender, RoutedEventArgs e)
    {
        if (!updatingComfort && comfortResult is not null) await RefreshComfortCalendarAsync();
    }

    private async Task RefreshComfortCalendarAsync()
    {
        if (comfortResult is not { } result || ComfortLevelPicker.SelectedIndex < 0) return;
        var level = ComfortLevelPicker.SelectedIndex + 1;
        var cumulative = ComfortCumulative.IsChecked == true;
        var seasonal = ComfortCalendarPicker.SelectedIndex == 1;
        using var request = comfortSummaryRequest.Start(lifetime.Token);
        try
        {
            var periods = await Task.Run(() => ComfortComparison.Calendar(result, level, cumulative, seasonal, request.Token), request.Token);
            if (!comfortSummaryRequest.CanPublish(request)) return;
            comfortPeriods = periods;
            SetComfortResultStatus();
            RenderComfortCalendar();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception exception)
        {
            logger.RecordFailure("Summarize comfort", exception);
            if (comfortSummaryRequest.CanPublish(request)) ComfortStatus.Text = UiText.Get("ComfortRunError");
        }
        finally { comfortSummaryRequest.Finish(request); }
    }

    private void RenderComfortCalendar()
    {
        if (comfortResult is not { } result || comfortPeriods.Length == 0) return;
        var seasonal = comfortPeriods.Length == 4;
        var names = seasonal ? new[] { "ComfortWinter", "ComfortSpring", "ComfortSummer", "ComfortAutumn" }.Select(UiText.Get).ToArray() : MonthNames;
        var cities = comfortCities;
        var rows = comfortPeriods.Select((period, index) => new ComfortCalendarRow(names[index],
            period.Cities.Select((share, city) =>
            {
                var value = share.Percent?.ToString("N1") ?? UiText.Get("Missing");
                var bounds = share.Low is double low ? UiText.Format("ComfortBetween", low, share.High) :
                    UiText.Get("ComfortInterval" + share.IntervalStatus);
                var notes = UiText.Format("ComfortShareDetail", cities[city].Location, names[index],
                    value, share.Qualified, share.Matched, share.Eligible, share.Expected, bounds, share.MatchedYears);
                if (share.Difference is double delta)
                    notes += "\n" + UiText.Format("ComfortDelta", cities[0].Name, delta,
                        share.DifferenceLow is double left ? UiText.Format("ComfortDeltaInterval", left, share.DifferenceHigh) :
                            UiText.Get("ComfortInterval" + share.DifferenceIntervalStatus));
                return new ComfortCell(share.Percent, notes);
            }).ToArray())).ToArray();
        var chartSeries = cities.Select((city, index) => new ChartSeries(CityColors[index], index, ChartKind.Line,
            comfortPeriods.Select((period, slot) => new ChartPoint(slot + 1, period.Cities[index].Percent ?? double.NaN,
                rows[slot].Values[index].Detail, period.Cities[index].Low ?? double.NaN, period.Cities[index].High ?? double.NaN)).ToArray(),
            HighlightGroup: index)).ToArray();
        ComfortChart.Model = new(.5, names.Length + .5, 0, 100, chartSeries, "%", seasonal ? names : ShortMonths);
        ComfortChart.HighlightedSeriesIndex = highlightedCityIndex;
        ComfortLegend.Children.Clear();
        for (var index = 0; index < cities.Length; index++)
        {
            var pen = ChartView.CreatePen(CityColors[index], index);
            var marker = new System.Windows.Shapes.Line
            {
                X2 = 18, Stroke = pen.Brush, StrokeThickness = pen.Thickness, StrokeDashArray = pen.DashStyle.Dashes,
                VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 4, 0)
            };
            ComfortLegend.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Margin = new(0, 0, 12, 3),
                ToolTip = cities[index].Location, Children = { marker, new TextBlock { Text = cities[index].Name } }
            });
        }
        SetColumns(ComfortCalendarTable, ("ComfortPerMonth", nameof(ComfortCalendarRow.Period), null));
        for (var index = 0; index < cities.Length; index++)
        {
            var path = $"Values[{index}]";
            var column = new DataGridTextColumn
            {
                Header = WrappedHeader(UiText.Format("ComfortCityValue", cities[index].Name)),
                MinWidth = 100, Width = new(1, DataGridLengthUnitType.Star), ElementStyle = AlignedCell(),
                Binding = new Binding($"{path}.Share") { StringFormat = "N1", TargetNullValue = UiText.Get("Missing") }
            };
            NumericCells.AttachBoundedPath(column, $"{path}.Share", 0, 100);
            var style = new Style(typeof(DataGridCell), column.CellStyle);
            style.Setters.Add(new Setter(ToolTipProperty, new Binding($"{path}.Detail")));
            style.Setters.Add(new Setter(ToolTipService.ShowsToolTipOnKeyboardFocusProperty, true));
            style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.HelpTextProperty, new Binding($"{path}.Detail")));
            column.CellStyle = style;
            ComfortCalendarTable.Columns.Add(column);
        }
        ComfortCalendarTable.ItemsSource = rows;
    }

    private void ComfortDailyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!updatingComfort) ShowDailyComfort();
    }

    private void ShowDailyComfort()
    {
        if (comfortResult is not { } result || ComfortDailyCity.SelectedItem is not City city)
        {
            if (ComfortDailyTable is not null) ComfortDailyTable.ItemsSource = null;
            return;
        }
        ComfortDailyTable.ItemsSource = result.Cities.First(item => item.CityId == city.Id).Days.Select(day => new ComfortDailyRow(
            day.Date, day.LevelNumber switch
            {
                null => UiText.Get("ComfortUnavailable"),
                0 => UiText.Get("ComfortNoMatch"),
                int match => result.Profile.Levels[match - 1].Name
            }, $"{day.ValidHours:N0} / {day.ExpectedHours:N0}")).ToArray();
    }

    private static void SetColumns(DataGrid grid, params (string Id, string Path, string? Format)[] columns)
    {
        grid.Columns.Clear();
        grid.AutoGenerateColumns = false;
        grid.Language = System.Windows.Markup.XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag);
        foreach (var column in columns)
            grid.Columns.Add(new DataGridTextColumn
            {
                Header = WrappedHeader(UiText.Get(column.Id)), Binding = new Binding(column.Path)
                {
                    StringFormat = column.Format, TargetNullValue = grid.IsReadOnly ? UiText.Get("Missing") : ""
                },
                MinWidth = 82, Width = new(1, DataGridLengthUnitType.Star), SortMemberPath = column.Path,
                ElementStyle = column.Format?.StartsWith("N", StringComparison.Ordinal) == true ? AlignedCell() : null
            });
    }

    private static TextBlock WrappedHeader(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, ToolTip = text };

    private static Style AlignedCell()
    {
        var style = new Style(typeof(TextBlock));
        style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(3, 0, 5, 0)));
        return style;
    }
}

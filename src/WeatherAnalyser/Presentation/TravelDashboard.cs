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
    private ComfortProfile? travelProfile => travelViewModel.Profile;
    private ComfortProfile? travelResultProfile => travelViewModel.ResultProfile;
    private TravelResult? travelResult => travelViewModel.Result;
    private City[] travelCities => travelViewModel.ResultCities;
    private bool travelBusy => travelViewModel.IsBusy;
    private bool travelUpdating;

    private sealed record TravelRankRow(int? Rank, string City, string Start, double? Percent, string Counts,
        int Eligible, string Interval, string VsTop = "", string VsTopDetail = "");

    private void InitializeTravel()
    {
        SetColumns(TravelRankTable, ("ComfortRankPosition", nameof(TravelRankRow.Rank), "N0"), ("City", nameof(TravelRankRow.City), null),
            ("TravelStart", nameof(TravelRankRow.Start), null), ("TravelFrequency", nameof(TravelRankRow.Percent), "N1"),
            ("TravelMatchedSuccesses", nameof(TravelRankRow.Counts), null), ("TravelEligible", nameof(TravelRankRow.Eligible), "N0"),
            ("TravelInterval", nameof(TravelRankRow.Interval), null));
        var vsTopStyle = new Style(typeof(TextBlock));
        vsTopStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        vsTopStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(TravelRankRow.VsTopDetail))));
        TravelRankTable.Columns.Add(new DataGridTextColumn
        {
            Header = "vs #1 (paired)",
            Binding = new Binding(nameof(TravelRankRow.VsTop)),
            ElementStyle = vsTopStyle,
            Width = new(1.4, DataGridLengthUnitType.Star),
            MinWidth = 115
        });
        TravelRankTable.Columns[0].MinWidth = 58;
        TravelRankTable.Columns[0].Width = new(58);
        var city = (DataGridTextColumn)TravelRankTable.Columns[1];
        city.MinWidth = 123;
        city.Width = new(1.7, DataGridLengthUnitType.Star);
        var cityStyle = new Style(typeof(TextBlock));
        cityStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cityStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(TravelRankRow.City))));
        city.ElementStyle = cityStyle;
        NumericCells.AttachBoundedPath(TravelRankTable.Columns[3], nameof(TravelRankRow.Percent), 0, 100);
        ((DataGridTextColumn)TravelRankTable.Columns[4]).ElementStyle = AlignedCell();
        UpdateTravelComfortAvailability();
        SetTravelProfile(null);
    }

    private void UpdateTravelComfortAvailability()
    {
        if (TravelUseComfortButton is not null) TravelUseComfortButton.IsEnabled = comfortProfile is not null;
    }

    private void SetTravelProfile(ComfortProfile? profile)
    {
        travelUpdating = true;
        travelViewModel.Profile = profile;
        TravelLevelPicker.ItemsSource = profile?.Levels;
        TravelLevelPicker.SelectedIndex = profile is null ? -1 : Math.Min(1, profile.Levels.Length - 1);
        TravelProfileLabel.Text = profile is null ? UiText.Get("TravelNoProfile") : UiText.Format("TravelProfileName", profile.Name);
        if (profile is not null)
        {
            var groups = Comfort.RequiredGroups(profile);
            if (groups.Length > 0) TravelProfileLabel.Text += " " + UiText.Format("ComfortMissingGroups",
                string.Join(", ", groups.Select(group => UiText.Get(group.ToString()))));
        }
        TravelRunButton.IsEnabled = profile is not null && !travelBusy;
        travelUpdating = false;
        InvalidateTravel();
    }

    private void UseTravelComfortProfile(object sender, RoutedEventArgs e)
    {
        if (comfortProfile is { } profile) SetTravelProfile(profile);
    }

    private async void OpenTravelProfile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = UiText.Get("ComfortFileFilter") };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var profile = await Task.Run(() => ComfortStore.Read(dialog.FileName));
            if (!lifetime.IsCancellationRequested) SetTravelProfile(profile);
        }
        catch (Exception exception) when (IsCacheError(exception) || exception is InvalidDataException)
        {
            logger.RecordFailure("Open travel profile", exception);
            TravelStatus.Text = UiText.Get("ComfortProfileIO");
        }
    }

    private void TravelEdited(object sender, RoutedEventArgs e)
    {
        if (!ready || travelUpdating) return;
        TravelRainInputs.Visibility = TravelRainEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        TravelHeatInputs.Visibility = TravelHeatEnabled.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        InvalidateTravel();
    }

    private void InvalidateTravel()
    {
        travelViewModel.Invalidate();
        if (travelResult is null) return;
        TravelResultsPanel.IsEnabled = false;
        TravelStatus.Text = UiText.Get("TravelStale");
    }

    private bool ReadTravelSettings(ComfortProfile profile, YearRange period, out TravelSettings settings)
    {
        settings = null!;
        if (!StartDate(TravelFirstStart.Text, out var first) || !StartDate(TravelLastStart.Text, out var last) ||
            !int.TryParse(TravelLength.Text, out var length) ||
            length > new DateOnly(HistoryLoader.LastCacheableYear, 12, 31).DayNumber - new DateOnly(period.First, 1, 1).DayNumber + 1 ||
            !int.TryParse(TravelMinimumDays.Text, out var minimum) ||
            !ReadLimit(TravelRainEnabled.IsChecked, TravelRainThreshold.Text, TravelRainDays.Text, out var rain) ||
            !ReadLimit(TravelHeatEnabled.IsChecked, TravelHeatThreshold.Text, TravelHeatDays.Text, out var hot)) return false;
        settings = new(length, first, last, TravelLevelPicker.SelectedIndex + 1, minimum, rain, hot);
        return settings.IsValid(profile);

        static bool StartDate(string text, out DateOnly date) => DateOnly.TryParseExact("2000-" + text.Trim(), "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
        static bool ReadLimit(bool? enabled, string threshold, string days, out TravelLimit? limit)
        {
            limit = null;
            if (enabled != true) return true;
            if (!TryEpicNumber(threshold, out var value) || !int.TryParse(days, out var count)) return false;
            limit = new(value, count);
            return true;
        }
    }

    private async void RunTravel(object sender, RoutedEventArgs e)
    {
        if (travelBusy || travelProfile is not { } profile) return;
        if (selected.Count == 0 || !TryRequestedPeriod(out var period))
        {
            TravelStatus.Text = UiText.Get("ExtremeNeedsCities");
            return;
        }
        if (!ReadTravelSettings(profile, period, out var settings))
        {
            TravelStatus.Text = UiText.Get("TravelInputs");
            return;
        }
        var cities = selected.ToArray();
        var archive = session;
        var extra = downloadedOptional;
        var workflow = workflows;
        TravelRunButton.IsEnabled = false;
        TravelCancelButton.Visibility = Visibility.Visible;
        TravelStatus.Text = UiText.Get("TravelPending");
        try
        {
            if (!await travelViewModel.RunAsync(cities, period, profile, settings, analysisRevision,
                () => analysisRevision, (chosen, range, activeProfile, query, token) =>
                    workflow.TravelAsync(chosen, range, activeProfile, query, archive, extra, token)) ||
                travelViewModel.Result is not { } result)
            {
                if (!lifetime.IsCancellationRequested && TravelStatus.Text == UiText.Get("TravelPending"))
                    TravelStatus.Text = UiText.Get("ComfortUnavailable");
                return;
            }
            UpdateComfortCoverageStatus();
            travelUpdating = true;
            var regular = result.Candidates.Any(item => !item.LeapOnly);
            var leap = result.Candidates.Any(item => item.LeapOnly);
            TravelLeapPicker.IsChecked = leap && !regular;
            TravelLeapPicker.Visibility = leap && regular ? Visibility.Visible : Visibility.Collapsed;
            travelUpdating = false;
            TravelResultsPanel.Visibility = Visibility.Visible;
            TravelResultsPanel.IsEnabled = true;
            RenderTravel();
            UpdateAnalysisButtons();
        }
        catch (Exception exception)
        {
            logger.RecordFailure("Plan historic travel windows", exception);
            if (!lifetime.IsCancellationRequested) TravelStatus.Text = UiText.Get("TravelFailed");
        }
        finally
        {
            TravelRunButton.IsEnabled = travelProfile is not null;
            TravelCancelButton.Visibility = Visibility.Collapsed;
        }
    }

    private void CancelTravel(object sender, RoutedEventArgs e) => travelViewModel.Cancel();

    private void TravelCalendarChanged(object sender, RoutedEventArgs e)
    {
        if (!travelUpdating) RenderTravel();
    }

    private void TravelViewChanged(object sender, RoutedEventArgs e)
    {
        if (TravelRankTable is null || TravelCalendarPanel is null) return;
        var chart = TravelCalendarView.IsChecked == true;
        TravelCalendarPanel.Visibility = chart ? Visibility.Visible : Visibility.Collapsed;
        TravelRankTable.Visibility = chart ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RenderTravel()
    {
        if (travelResult is not { } result) return;
        var leap = TravelLeapPicker.IsChecked == true;
        var results = result.Candidates.Where(item => item.LeapOnly == leap).ToArray();
        var dates = results.Where(item => item.CityId == travelCities[0].Id).Select(item => item.Start).ToArray();
        var byCity = travelCities.ToDictionary(city => city.Id);
        var byDate = dates.Select((date, index) => (date, index)).ToDictionary(item => item.date, item => item.index);
        string Format(DateOnly date) => date.ToString("M", CultureInfo.CurrentCulture);
        var ordered = results.OrderByDescending(row => row.Percent)
            .ThenBy(row => byDate[row.Start]).ThenBy(row => row.CityId)
            .ToArray();
        var topCandidate = ordered.FirstOrDefault(row => row.Percent.HasValue);
        var shortlistByKey = (result.ShortlistComparisons ?? [])
            .ToDictionary(c => (c.ReferenceCityId, c.ReferenceStart, c.CandidateCityId, c.CandidateStart));
        var rank = 0;
        double? prior = null;
        TravelRankTable.ItemsSource = ordered.Select((row, index) =>
        {
            if (row.Percent.HasValue && row.Percent != prior) rank = index + 1;
            prior = row.Percent;
            var vsTop = "";
            var vsTopDetail = "";
            if (topCandidate is not null && row.Percent.HasValue)
            {
                if (row.CityId == topCandidate.CityId && row.Start == topCandidate.Start)
                {
                    vsTop = "Reference (#1)";
                    vsTopDetail = $"Top-ranked departure ({row.Successes:N0}/{row.Matched:N0} matched years, {row.Eligible:N0} eligible).";
                }
                else if (shortlistByKey.TryGetValue((topCandidate.CityId, topCandidate.Start, row.CityId, row.Start), out var cmp))
                {
                    vsTop = cmp.Status switch
                    {
                        TravelComparisonStatus.Indistinguishable => cmp.DifferencePercent.HasValue
                            ? $"Indistinguishable ({cmp.DifferencePercent.Value:+0.0;-0.0;0.0} pp)"
                            : "Indistinguishable",
                        TravelComparisonStatus.Worse => cmp.DifferencePercent.HasValue
                            ? $"Lower ({cmp.DifferencePercent.Value:+0.0;-0.0;0.0} pp)"
                            : "Lower",
                        TravelComparisonStatus.Better => cmp.DifferencePercent.HasValue
                            ? $"Higher ({cmp.DifferencePercent.Value:+0.0;-0.0;0.0} pp)"
                            : "Higher",
                        _ => "Insufficient evidence"
                    };
                    vsTopDetail = $"{cmp.Summary}\nPaired years: {cmp.SharedYears} (ref eligible {cmp.ReferenceEligibleYears}, cand eligible {cmp.CandidateEligibleYears}) · Block {cmp.BlockYears}y · Seed {cmp.BootstrapSeed} ({cmp.BootstrapDraws} draws)";
                }
                else vsTopDetail = "Paired comparisons are available for the 12 highest-ranked starts in this group.";
            }
            return new TravelRankRow(row.Percent.HasValue ? rank : null, byCity[row.CityId].Location, Format(row.Start),
                row.Percent, $"{(row.Percent.HasValue ? row.Successes.ToString("N0") : UiText.Get("Missing"))} / {row.Matched:N0}",
                row.Eligible, row.Low is double minimum ? UiText.Format("ComfortBetween", minimum, row.High) : UiText.Get("Missing"),
                vsTop, vsTopDetail);
        }).ToArray();
        var hasData = results.Any(item => item.Percent.HasValue);
        var series = travelCities.Select((city, index) => new ChartSeries(CityColors[index], index, ChartKind.Line,
            results.Where(item => item.CityId == city.Id).Select(row => new ChartPoint(byDate[row.Start] + 1,
                row.Percent ?? double.NaN, UiText.Format("TravelPoint", city.Location, Format(row.Start), row.Successes, row.Matched, row.Eligible))).ToArray())).ToArray();
        var tickStep = Math.Max(1, (int)Math.Ceiling(dates.Length / 9d));
        TravelChart.Model = hasData ? new(.5, dates.Length + .5, 0, 100, series, "%",
            Ticks: dates.Select((date, index) => (date, index)).Where(item => item.index % tickStep == 0)
                .Select(item => ((double)item.index + 1, Format(item.date))).ToArray()) : null;
        // Chronological Date x City matrix (sampled every 10 days or all dates if <= 36)
        TravelMatrixTable.Columns.Clear();
        TravelMatrixTable.Columns.Add(new DataGridTextColumn
        {
            Header = UiText.Get("TravelStart"), Binding = new Binding(nameof(MonthlyMatrixRow.Month)),
            Width = new(1.2, DataGridLengthUnitType.Star), MinWidth = 95
        });
        for (var ci = 0; ci < travelCities.Length; ci++)
        {
            var path = $"Cells[{ci}]";
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(0, 0, 8, 0)));
            style.Setters.Add(new Setter(ToolTipProperty, new Binding($"{path}.Detail")));
            var col = new DataGridTextColumn
            {
                Header = travelCities[ci].Name, Binding = new Binding($"{path}.Text"),
                ElementStyle = style, Width = new(1, DataGridLengthUnitType.Star), MinWidth = 80
            };
            NumericCells.AttachBoundedPath(col, $"{path}.Value", 0, 100);
            TravelMatrixTable.Columns.Add(col);
        }
        var byCityDate = results.ToDictionary(r => (r.CityId, r.Start));
        var matrixStep = dates.Length > 45 ? 10 : 1;
        TravelMatrixTable.ItemsSource = dates.Where((_, idx) => idx % matrixStep == 0).Select(date => new MonthlyMatrixRow(
            Format(date),
            travelCities.Select(c =>
            {
                if (!byCityDate.TryGetValue((c.Id, date), out var r) || !r.Percent.HasValue)
                    return new MatrixCell(null, UiText.Get("Missing"), $"{c.Location} · {Format(date)}");
                var interval = r.Low is double lo ? $" · 95% CI {lo:0.0}–{r.High:0.0}%" : "";
                return new MatrixCell(r.Percent, $"{r.Percent:0.0}%",
                    $"{c.Location} · {Format(date)}\n{r.Percent:0.0}% ({r.Successes:N0}/{r.Matched:N0} matched, {r.Eligible:N0} eligible){interval}");
            }).ToArray())).ToArray();
        SetLegend(TravelLegend, travelCities);
        if (TravelResultsPanel.IsEnabled)
        {
            TravelStatus.Text = UiText.Format("TravelReport", result.StartYears, result.Settings.Length, travelResultProfile!.Name);
            if (leap) TravelStatus.Text += " · " + UiText.Get("TravelLeapOnly");
            if (!hasData) TravelStatus.Text += ". " + UiText.Get("TravelEmpty");
        }
    }

    private void InvalidateExtremeTravel()
    {
        InvalidateExtremes();
        InvalidateTravel();
    }

    private void CancelExtremeTravel()
    {
        extremeRequest.Cancel();
        extremeFitRequest.Cancel();
        travelViewModel.Cancel();
    }
}

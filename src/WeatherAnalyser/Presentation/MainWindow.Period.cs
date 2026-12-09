using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private void SetCustomYears(YearRange range)
    {
        FirstYear.Text = range.First.ToString(CultureInfo.InvariantCulture);
        LastYear.Text = range.Last.ToString(CultureInfo.InvariantCulture);
    }

    private void RestorePeriod(SavedAnalysis analysis)
    {
        var years = analysis.Requested.Count;
        var now = DateTimeOffset.UtcNow;
        SetCustomYears(analysis.Requested);
        Period.SelectedIndex = !analysis.CustomPeriod && years is 20 or 30 &&
            analysis.Requested == HistoryLoader.RequestedRange(years, now) ? (years == 20 ? 1 : 0) : 2;
        CustomPeriodPanel.Visibility = Period.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool TryRequestedPeriod(out YearRange range)
    {
        var now = DateTimeOffset.UtcNow;
        if (Period.SelectedIndex != 2)
        {
            PeriodError.Text = "";
            range = HistoryLoader.RequestedRange(Period.SelectedIndex == 1 ? 20 : 30, now);
            return true;
        }

        var firstSupported = ArchiveProviderSpec.For(activeProvider).FirstSupportedAnalysisYear;
        var lastSupported = HistoryLoader.LatestSupportedYear(now);
        if (!int.TryParse(FirstYear.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var first) ||
            !int.TryParse(LastYear.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var last) ||
            first < firstSupported || last > lastSupported || last < first)
        {
            PeriodError.Text = $"Enter an ordered range between {firstSupported} and {lastSupported}.";
            range = default;
            return false;
        }
        PeriodError.Text = "";
        range = new YearRange(first, last);
        return true;
    }

    private async void PeriodChanged(object sender, SelectionChangedEventArgs e)
    {
        try { await ChangePeriodAsync(); }
        catch (Exception exception) { EventFailed("PeriodChanged", exception, ArchiveEstimate); }
    }

    private Task ChangePeriodAsync()
    {
        if (!ready || restoringAnalysis) return Task.CompletedTask;
        analysisRevision++;
        RankingParametersChanged();
        ComfortPeriodChanged();
        InvalidateExtremeTravel();
        CustomPeriodPanel.Visibility = Period.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        return RefreshPlanAsync();
    }

    private void CustomYearsChanged(object sender, TextChangedEventArgs e)
    {
        if (!ready || restoringAnalysis || Period.SelectedIndex != 2) return;
        analysisRevision++;
        RankingParametersChanged();
        ComfortPeriodChanged();
        InvalidateExtremeTravel();
        InvalidatePlan();
        PeriodError.Text = "";
        ArchiveEstimate.Text = "Apply the years to preview cache coverage and download cost.";
    }

    private async void ApplyYearsClicked(object sender, RoutedEventArgs e)
    {
        try { await RefreshPlanAsync(); }
        catch (Exception exception) { EventFailed("ApplyYearsClicked", exception, ArchiveEstimate); }
    }

    private async void YearsKeyDown(object sender, KeyEventArgs e)
    {
        try { await ApplyYearsFromKeyboardAsync(e); }
        catch (Exception exception) { EventFailed("YearsKeyDown", exception, ArchiveEstimate); }
    }

    private Task ApplyYearsFromKeyboardAsync(KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return Task.CompletedTask;
        e.Handled = true;
        return RefreshPlanAsync();
    }

    private void InvalidatePlan()
    {
        checkingPlan.Cancel();
        preparedPlan = null;
        UpdateAvailability();
        UpdateActionBanner();
    }
}

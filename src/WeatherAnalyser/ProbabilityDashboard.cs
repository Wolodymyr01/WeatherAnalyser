using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private static readonly Brush LightFifthThreshold = ChartView.FrozenBrush("#8A6900");
    private static readonly Brush DarkFifthThreshold = ChartView.FrozenBrush("#F2D575");
    private double[] probabilityThresholds = [20];
    private double? probabilityTableThreshold;
    private PeriodProbability[] probabilityResults = [];
    private int? probabilityCityId;
    private City[] probabilityCities = [];
    private bool updatingProbabilityCities;

    private TextBox[] ProbabilityInputs =>
        [ProbabilityThreshold1, ProbabilityThreshold2, ProbabilityThreshold3, ProbabilityThreshold4, ProbabilityThreshold5];

    private void InitializeProbability()
    {
        ProbabilityMeasure.ItemsSource = TemperatureLabels;
        RestoreProbabilitySettings(null);
    }

    private void RestoreProbabilitySettings(ProbabilitySettings? settings)
    {
        probabilityThresholds = settings?.Thresholds ?? [20];
        probabilityCityId = settings?.CityId;
        ProbabilityMeasure.SelectedIndex = (int)(settings?.Measure ?? TemperatureMeasure.Mean);
        ProbabilityDirection.SelectedIndex = (int)(settings?.Direction ?? ThresholdDirection.AtOrAbove);
        var inputs = ProbabilityInputs;
        for (var index = 0; index < inputs.Length; index++)
            inputs[index].Text = index < probabilityThresholds.Length
                ? probabilityThresholds[index].ToString("G", CultureInfo.CurrentCulture) : "";
        ProbabilityError.Text = "";
    }

    private ProbabilitySettings CurrentProbabilitySettings() => new(probabilityThresholds,
        SelectedTemperature(ProbabilityMeasure.SelectedIndex),
        ProbabilityDirection.SelectedIndex == 1 ? ThresholdDirection.AtOrBelow : ThresholdDirection.AtOrAbove,
        probabilityCityId);

    private void ProbabilityApplyClicked(object sender, RoutedEventArgs e) => ApplyProbabilityThresholds();

    private void ProbabilityThresholdKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyProbabilityThresholds();
        e.Handled = true;
    }

    private void ApplyProbabilityThresholds()
    {
        var thresholds = new List<double>();
        foreach (var input in ProbabilityInputs)
        {
            var text = input.Text.Trim();
            if (text.Length == 0) continue;
            if ((!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) &&
                 !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) || !double.IsFinite(value))
            {
                ProbabilityError.Text = "Enter a temperature in °C or leave the field blank.";
                input.Focus();
                return;
            }
            if (thresholds.Contains(value))
            {
                ProbabilityError.Text = "Enter a different value for each threshold.";
                input.Focus();
                return;
            }
            thresholds.Add(value);
        }
        if (thresholds.Count == 0)
        {
            ProbabilityError.Text = "Enter at least one threshold.";
            return;
        }
        probabilityThresholds = thresholds.ToArray();
        ProbabilityError.Text = "";
        SetProbability(Math.Max(0, MonthPicker.SelectedIndex));
    }

    private void ProbabilityCityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingProbabilityCities || restoringAnalysis || !ready || ProbabilityCity.SelectedItem is not City city) return;
        probabilityCityId = city.Id;
        SetProbability(Math.Max(0, MonthPicker.SelectedIndex));
    }

    private void ProbabilityOptionsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready && !restoringAnalysis) SetProbability(Math.Max(0, MonthPicker.SelectedIndex));
    }

    private void SetProbability(int monthIndex)
    {
        var cities = climate.Select(city => city.City).ToArray();
        var city = cities.FirstOrDefault(item => item.Id == probabilityCityId) ??
            cities.FirstOrDefault(item => item.Id == (Baseline.SelectedItem as City)?.Id) ?? cities.FirstOrDefault();
        updatingProbabilityCities = true;
        try
        {
            if (!probabilityCities.SequenceEqual(cities))
            {
                probabilityCities = cities;
                ProbabilityCity.ItemsSource = probabilityCities;
            }
            ProbabilityCity.SelectedItem = city;
        }
        finally
        {
            updatingProbabilityCities = false;
        }

        ProbabilityLegend.Children.Clear();
        ProbabilityTableThresholds.Children.Clear();
        if (city is null || displayedRange is not { } range)
        {
            probabilityResults = [];
            ProbabilityContext.Text = "Analyse cities or open a saved analysis to view threshold probabilities.";
            ProbabilityTableNote.Text = "";
            ProbabilityTable.ItemsSource = null;
            ProbabilityDayChart.Model = ProbabilityAnyChart.Model = ProbabilityAllChart.Model = null;
            RefreshAdvancedProbability();
            return;
        }
        probabilityCityId = city.Id;
        var settings = CurrentProbabilitySettings();
        var sign = settings.Direction == ThresholdDirection.AtOrAbove ? "≥" : "≤";
        var direction = settings.Direction == ThresholdDirection.AtOrAbove ? "at or above" : "at or below";
        ProbabilityContext.Text = $"{city.Location} · {range} · {TemperatureLabels[(int)settings.Measure]} · {displayedWindow}";
        ProbabilityTableNote.Text = $"{city.Name} · {direction} threshold ({sign})";
        var results = TemperatureProbability.Calculate(climate.Single(item => item.City.Id == city.Id), range, settings);
        probabilityResults = results;
        var selectedThreshold = probabilityTableThreshold is { } current && settings.Thresholds.Contains(current)
            ? current : settings.Thresholds[0];
        probabilityTableThreshold = selectedThreshold;

        foreach (var thresholdValue in settings.Thresholds)
        {
            var radio = new RadioButton
            {
                Content = $"{sign} {thresholdValue:G} °C",
                GroupName = "ProbabilityTableThreshold",
                Style = (Style)FindResource("SegmentedRadio"),
                Tag = thresholdValue,
                IsChecked = thresholdValue == selectedThreshold,
                Margin = new Thickness(0, 0, 6, 4)
            };
            radio.Checked += (_, _) =>
            {
                probabilityTableThreshold = thresholdValue;
                UpdateProbabilityTable();
            };
            ProbabilityTableThresholds.Children.Add(radio);
        }
        UpdateProbabilityTable();

        Brush ThresholdColor(int index) => index < CityColors.Length ? CityColors[index]
            : preferences.Dark ? DarkFifthThreshold : LightFifthThreshold;

        var thresholdResults = results.ToLookup(row => row.Threshold);
        for (var index = 0; index < settings.Thresholds.Length; index++)
        {
            var legend = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 13, 0) };
            var pen = ChartView.CreatePen(ThresholdColor(index), index % 4);
            legend.Children.Add(new Line
            {
                X1 = 0, X2 = 22, Y1 = 8, Y2 = 8, Stroke = pen.Brush, StrokeThickness = 2,
                StrokeDashArray = pen.DashStyle.Dashes, Width = 24, Height = 16, Margin = new Thickness(0, 0, 4, 0)
            });
            legend.Children.Add(new TextBlock { Text = $"{sign} {settings.Thresholds[index]:G} °C", VerticalAlignment = VerticalAlignment.Center });
            ProbabilityLegend.Children.Add(legend);
        }

        ChartModel BuildChart(Func<PeriodProbability, double> percent, Func<PeriodProbability, string> detail)
        {
            var series = settings.Thresholds.Select((thresholdValue, index) => new ChartSeries(ThresholdColor(index), index % 4,
                ChartKind.Line, thresholdResults[thresholdValue].Select(row => new ChartPoint(
                    (row.Month - 1) * 3 + row.Segment + 1, percent(row),
                    $"{PeriodLabel(row)} · {sign} {thresholdValue:G} °C\n{ProbabilityPercent(percent(row))} · {detail(row)}")).ToArray())).ToArray();
            var ticks = ShortMonths.Select((name, index) => ((double)(index * 3 + 2), name)).ToArray();
            return new ChartModel(.5, 36.5, 0, 100, series, "%", Highlight: monthIndex + 1, Ticks: ticks, PointsPerMonth: 3);
        }

        ProbabilityDayChart.Model = BuildChart(row => row.DayPercent,
            row => double.IsFinite(row.Mean) ? $"Mean {Format(row.Mean)} °C · SD {Format(row.StandardDeviation)} °C" : "Not enough data");
        ProbabilityAnyChart.Model = BuildChart(row => row.AnyPercent,
            row => double.IsFinite(row.Correlation) ? $"Mean {Format(row.Mean)} °C · SD {Format(row.StandardDeviation)} °C · r = {Format(row.Correlation, "0.00")}" : "Not enough complete years");
        ProbabilityAllChart.Model = BuildChart(row => row.AllPercent,
            row => double.IsFinite(row.Correlation) ? $"Mean {Format(row.Mean)} °C · SD {Format(row.StandardDeviation)} °C · r = {Format(row.Correlation, "0.00")}" : "Not enough complete years");
        RefreshAdvancedProbability();
    }

    private void UpdateProbabilityTable()
    {
        if (probabilityTableThreshold is not { } selectedThreshold)
        {
            ProbabilityTable.ItemsSource = null;
            return;
        }
        ProbabilityTable.ItemsSource = probabilityResults.Where(row => row.Threshold == selectedThreshold)
            .Select(row => new ProbabilityRow(PeriodLabel(row), Format(row.Mean), Format(row.StandardDeviation),
                ProbabilityPercent(row.DayPercent), ProbabilityPercent(row.AnyPercent), ProbabilityPercent(row.AllPercent)))
            .ToArray();
    }

    private static string ProbabilityPercent(double value) => !double.IsFinite(value) ? "—"
        : value <= 0 ? $"{0d:0.0}%"
        : value < .05 ? $"<{.1:0.0}%"
        : value >= 99.95 && value < 100 ? $">{99.9:0.0}%"
        : $"{value:0.0}%";

    private static string PeriodLabel(PeriodProbability row) => $"{ShortMonths[row.Month - 1]} {SegmentLabels[row.Segment]}";

    private sealed record ProbabilityRow(string Period, string Mean, string Sd, string Day, string Any, string All);
}

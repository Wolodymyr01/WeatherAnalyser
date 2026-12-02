using System.Globalization;
using System.Windows;
using System.Windows.Input;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private double threshold = 20;

    private void ThresholdClicked(object sender, RoutedEventArgs e) => ApplyThreshold();

    private void ThresholdKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        ApplyThreshold();
        e.Handled = true;
    }

    private void ApplyThreshold()
    {
        const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
        var text = ThresholdValue.Text.Trim();
        if ((!double.TryParse(text, style, CultureInfo.CurrentCulture, out var value) &&
             !double.TryParse(text, style, CultureInfo.InvariantCulture, out value)) || !double.IsFinite(value))
        {
            ThresholdError.Text = "Enter a temperature in °C, such as 20 or -5.";
            return;
        }
        threshold = value;
        ThresholdError.Text = "";
        SetThreshold(Math.Max(0, MonthPicker.SelectedIndex));
    }

    private void SetThreshold(int monthIndex)
    {
        var measure = (TemperatureMeasure)Math.Max(0, ThresholdMeasure.SelectedIndex);
        var thresholdLabel = threshold.ToString("0.##########", CultureInfo.CurrentCulture);
        ThresholdTitle.Text = $"{WholeMonthLabel(monthIndex)} · {TemperatureLabels[(int)measure].ToLowerInvariant()} vs {thresholdLabel} °C";
        ThresholdDescription.Text = $"Counts use {(displayedRange.HasValue ? displayedWindow : window)}. Days equal to the threshold appear separately. " +
            "The histograms pool all years and use the same temperature bins and day scale.";
        if (climate.Length == 0 || displayedRange is not { } range)
        {
            ThresholdTable.ItemsSource = MonthlyThresholdTable.ItemsSource = null;
            BelowThresholdChart.Model = AboveThresholdChart.Model = MonthlyThresholdChart.Model = null;
            return;
        }

        var results = climate.Select(city =>
        {
            var month = city.Months[monthIndex];
            return (city.City, Annual: month.ThresholdByYear(range, measure, threshold),
                Values: month.Days.Select(day => day.Get(measure)).ToArray());
        }).ToArray();
        ThresholdTable.ItemsSource = results.Select(result =>
        {
            var total = new ThresholdYear(0, result.Annual.Sum(year => year.Above), result.Annual.Sum(year => year.Below),
                result.Annual.Sum(year => year.Equal), result.Annual.Sum(year => year.Sampled));
            return ThresholdRow.From(result.City, total);
        }).ToArray();
        SetMonthlyThreshold(monthIndex, range, measure);

        var axis = AxisRange(results.SelectMany(result => result.Values));
        var width = (axis.Max - axis.Min) / 12;
        var guideInside = threshold >= axis.Min && threshold <= axis.Max;
        var first = guideInside ? threshold - Math.Ceiling((threshold - axis.Min) / width) * width : axis.Min;
        var bins = (int)Math.Ceiling((axis.Max - first) / width - 0.00000001);
        var last = first + bins * width;
        var below = new List<ChartSeries>();
        var above = new List<ChartSeries>();
        for (var cityIndex = 0; cityIndex < results.Length; cityIndex++)
        {
            var (city, _, values) = results[cityIndex];
            var lowCounts = new int[bins];
            var highCounts = new int[bins];
            foreach (var value in values)
            {
                var relation = ClimateMonth.CompareToThreshold(value, threshold);
                var bin = Math.Clamp((int)((value - first) / width), 0, bins - 1);
                if (relation < 0) lowCounts[bin]++;
                if (relation > 0) highCounts[bin]++;
            }

            ChartSeries BuildBars(IEnumerable<int> counts)
            {
                var points = counts.Select((count, bin) =>
                {
                    var start = first + bin * width;
                    var groupWidth = width * .9 / results.Length;
                    var barStart = start + width * .05 + cityIndex * groupWidth;
                    return new ChartPoint(barStart + groupWidth / 2, values.Length == 0 ? double.NaN : count,
                        $"{city.Location} · {Format(start)} to {Format(start + width)} °C\n{count:N0} days",
                        barStart, barStart + groupWidth * .92);
                }).ToArray();
                return new(CityColors[cityIndex], cityIndex, ChartKind.Bars, points);
            }

            below.Add(BuildBars(lowCounts));
            above.Add(BuildBars(highCounts));
        }
        var countsAxis = CountAxis(below.Concat(above).SelectMany(series => series.Points).Select(point => point.Y)
            .Where(double.IsFinite).DefaultIfEmpty().Max());
        BelowThresholdChart.Model = new(first, last, 0, countsAxis.Max, below, "Days", XTitle: "Temperature (°C)",
            YIntervals: countsAxis.Intervals, VerticalGuide: threshold);
        AboveThresholdChart.Model = new(first, last, 0, countsAxis.Max, above, "Days", XTitle: "Temperature (°C)",
            YIntervals: countsAxis.Intervals, VerticalGuide: threshold);
    }

    private void SetMonthlyThreshold(int monthIndex, YearRange range, TemperatureMeasure measure)
    {
        var statistics = climate.Select(city => city.Months.Select(month =>
            month.MonthlyAboveThreshold(range, measure, threshold)).ToArray()).ToArray();
        var series = climate.Select((city, cityIndex) =>
        {
            var offset = (cityIndex - (climate.Length - 1) / 2d) * .075;
            var points = statistics[cityIndex].Select((stats, index) => new ChartPoint(index + 1 + offset, stats.Mean,
                $"{city.City.Location} · {WholeMonthLabel(index)}\nMean {Format(stats.Mean)} days · " +
                $"Min {Format(stats.Minimum, "0")} · Max {Format(stats.Maximum, "0")}\n{stats.Count} of {range.Count} years used",
                stats.Minimum, stats.Maximum)).ToArray();
            return new ChartSeries(CityColors[cityIndex], cityIndex, ChartKind.Line, points);
        }).ToArray();
        SetSeasonal(MonthlyThresholdChart, series, CountAxis(31), "Days", monthIndex);
        MonthlyThresholdTable.ItemsSource = MonthNames.SelectMany((_, index) => climate.Select((city, cityIndex) =>
        {
            var stats = statistics[cityIndex][index];
            return new MonthlyThresholdRow(WholeMonthLabel(index), city.City.Location, Format(stats.Mean), Format(stats.Minimum, "0"),
                Format(stats.Maximum, "0"), $"{stats.Count} / {range.Count}");
        })).ToArray();
    }

    private static string WholeMonthLabel(int monthIndex) => monthIndex == 1
        ? $"{MonthNames[monthIndex]} 1–28/29"
        : $"{MonthNames[monthIndex]} 1–{DateTime.DaysInMonth(2025, monthIndex + 1)}";

    private static Axis CountAxis(double maximum)
    {
        var step = Math.Max(1, Math.Ceiling(maximum / 5));
        var intervals = Math.Max(1, (int)Math.Ceiling(maximum / step));
        return new(0, step * intervals, intervals);
    }

    private sealed record ThresholdRow(string City, int Below, int Equal, int Above, string Coverage)
    {
        public static ThresholdRow From(City city, ThresholdYear year) =>
            new(city.Location, year.Below, year.Equal, year.Above, $"{year.Valid:N0} / {year.Sampled:N0}");
    }

    private sealed record MonthlyThresholdRow(string Month, string City, string Mean, string Minimum, string Maximum, string Coverage);
}

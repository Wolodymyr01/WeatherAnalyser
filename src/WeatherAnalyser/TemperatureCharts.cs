using System.Windows;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private static readonly string[] SegmentLabels = ["1–10", "11–20", "21+"];
    private int firstSegment = 1;
    private int lastSegment = 36;

    internal void SelectTemperatureRange(double start, double end)
    {
        firstSegment = Math.Clamp((int)Math.Floor(start + .5), 1, 36);
        lastSegment = Math.Clamp((int)Math.Floor(end + .5), firstSegment, 36);
        SetTemperatureCharts(Math.Max(0, MonthPicker.SelectedIndex));
    }

    private void ResetTemperatureRangeClicked(object sender, RoutedEventArgs e) => SelectTemperatureRange(1, 36);

    private static Summary[] SummarizeTemperatureSegments(ClimateCity city, TemperatureMeasure measure) =>
        city.Months.SelectMany(month =>
        {
            var groups = month.Days.ToLookup(day => TemperatureProbability.SegmentForDay(day.Date.Day));
            return Enumerable.Range(0, 3).Select(segment => Summary.From(groups[segment].Select(day => day.Get(measure))));
        }).ToArray();

    private void SetTemperatureCharts(int monthIndex)
    {
        var charts = new[] { MinChart, MeanChart, MaxChart };
        var series = Enum.GetValues<TemperatureMeasure>().Select(measure => climate.Select((city, cityIndex) =>
        {
            var offset = (cityIndex - (climate.Length - 1) / 2d) * .075;
            var points = SummarizeTemperatureSegments(city, measure).Select((stats, segment) =>
                new ChartPoint(segment + 1 + offset, stats.Mean,
                    $"{city.City.LocalizedLocation} · {MonthNames[segment / 3]} {SegmentLabels[segment % 3]}\n" +
                    UiText.Format("SeasonalTooltipStats", Format(stats.Mean), "°C", Format(stats.StandardDeviation),
                        Format(stats.P10), Format(stats.P90), stats.Count, UiText.Get("AxisDays").ToLowerInvariant()),
                    stats.P10, stats.P90))
                .Where(point => point.X >= firstSegment - .5 && point.X <= lastSegment + .5).ToArray();
            return new ChartSeries(CityColors[cityIndex], cityIndex, ChartKind.Line, points);
        }).ToArray()).ToArray();

        static int Month(int segment) => (segment - 1) / 3;
        static int Part(int segment) => (segment - 1) % 3;
        var count = lastSegment - firstSegment + 1;
        var ticks = count <= 9
            ? Enumerable.Range(firstSegment, count).Select(segment =>
                ((double)segment, $"{ShortMonths[Month(segment)]} {SegmentLabels[Part(segment)]}")).ToArray()
            : Enumerable.Range(Month(firstSegment), Month(lastSegment) - Month(firstSegment) + 1).Select(month =>
                ((double)(Math.Max(firstSegment, month * 3 + 1) + Math.Min(lastSegment, month * 3 + 3)) / 2, ShortMonths[month])).ToArray();
        var axis = AxisRange(series.SelectMany(lines => lines).SelectMany(line => line.Points)
            .SelectMany(point => new[] { point.Low, point.High }));
        for (var i = 0; i < charts.Length; i++)
            charts[i].Model = new(firstSegment - .5, lastSegment + .5, axis.Min, axis.Max, series[i], "°C",
                Highlight: monthIndex + 1, SelectMonth: true, YIntervals: axis.Intervals, Ticks: ticks, PointsPerMonth: 3);
        ResetTemperatureRange.IsEnabled = count < 36;
        TemperatureRangeLabel.Text = count == 36 ? $"{MonthNames[0]}–{MonthNames[11]}"
            : $"{ShortMonths[Month(firstSegment)]} {SegmentLabels[Part(firstSegment)]} – {ShortMonths[Month(lastSegment)]} {SegmentLabels[Part(lastSegment)]}";
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private static void ConfigureSegmentDifferenceTable(DataGrid grid, int start)
    {
        var cityStyle = new Style(typeof(TextBlock));
        cityStyle.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
        cityStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(SegmentDifferenceRow.City))));
        grid.Columns.Add(new DataGridTextColumn
        {
            Header = UiText.Get("City"),
            Binding = new Binding(nameof(SegmentDifferenceRow.City)),
            ElementStyle = cityStyle,
            MinWidth = 180,
            Width = 180
        });
        for (var index = start; index < start + 18; index++)
        {
            var path = $"Segments[{index}]";
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));
            textStyle.Setters.Add(new Setter(ToolTipProperty, new Binding($"{path}.Detail")));
            var column = new DataGridTextColumn
            {
                Header = new TextBlock
                {
                    Text = $"{ShortMonths[index / 3]}\n{SegmentLabels[index % 3]}",
                    TextAlignment = TextAlignment.Center
                },
                Binding = new Binding($"{path}.Value") { StringFormat = "+0.0;-0.0;0.0", TargetNullValue = "—" },
                ElementStyle = textStyle,
                MinWidth = 66,
                Width = new DataGridLength(1, DataGridLengthUnitType.Star)
            };
            NumericCells.AttachDifference(column, $"{path}.Value");
            grid.Columns.Add(column);
        }
    }

    private void SetSegmentDifferences(int? baselineId)
    {
        var baseline = climate.FirstOrDefault(city => city.City.Id == baselineId);
        if (baseline is null)
        {
            MeanDifferenceFirstHalf.ItemsSource = MeanDifferenceSecondHalf.ItemsSource = null;
            MeanDifferenceBaseline.Text = UiText.Get("MeanDiffEmpty");
            return;
        }

        var baselineSegments = SummarizeTemperatureSegments(baseline, TemperatureMeasure.Mean);
        var rows = climate.Select(city =>
        {
            var isBaseline = city.City.Id == baseline.City.Id;
            var segments = isBaseline ? baselineSegments : SummarizeTemperatureSegments(city, TemperatureMeasure.Mean);
            return new SegmentDifferenceRow(
                isBaseline ? UiText.Format("CityBaselineSuffix", city.City.LocalizedLocation) : city.City.LocalizedLocation,
                segments.Select((segment, index) => CompareSegmentMeans(segment, baselineSegments[index], index)).ToArray());
        }).ToArray();
        var limit = rows.SelectMany(row => row.Segments).Where(segment => segment.Value.HasValue)
            .Select(segment => Math.Abs(segment.Value!.Value)).DefaultIfEmpty().Max();
        MeanDifferenceFirstHalf.Tag = MeanDifferenceSecondHalf.Tag = limit;
        DeltaLegend.Magnitude = limit;
        MeanDifferenceFirstHalf.ItemsSource = MeanDifferenceSecondHalf.ItemsSource = rows;
        MeanDifferenceBaseline.Text = UiText.Format("MeanDiffBaselineNote", baseline.City.LocalizedLocation);
    }

    private static SegmentDifference CompareSegmentMeans(Summary city, Summary baseline, int index)
    {
        var period = $"{MonthNames[index / 3]} {SegmentLabels[index % 3]}";
        if (city.Count == 0 || baseline.Count == 0)
            return new(null, $"{period} · unavailable. City: {city.Count:N0} days. Baseline: {baseline.Count:N0} days.");
        var value = city.Mean - baseline.Mean;
        return new(value, $"{period} · {value:+0.00;-0.00;0.00} °C\n" +
            $"City mean {city.Mean:0.00} °C ({city.Count:N0} days)\nBaseline mean {baseline.Mean:0.00} °C ({baseline.Count:N0} days)");
    }

    private sealed record SegmentDifferenceRow(string City, SegmentDifference[] Segments);
    internal sealed record SegmentDifference(double? Value, string Detail);
}

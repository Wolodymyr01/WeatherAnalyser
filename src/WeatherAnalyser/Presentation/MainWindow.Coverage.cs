using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private void ShowObservationCoverage(int month)
    {
        ObservationCoverage.Visibility = climate.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ObservationCoverageNote.Text = $"{MonthNames[month]} · {displayedRange}. {UiText.Get("ObservationCoverageNote")}";
        ObservationTable.Columns.Clear();
        ObservationTable.CanUserSortColumns = false;
        ObservationTable.Columns.Add(new DataGridTextColumn
        {
            Header = UiText.Get("Variable"),
            Binding = new Binding(nameof(ObservationMatrixRow.Variable)),
            Width = new DataGridLength(1.5, DataGridLengthUnitType.Star),
            MinWidth = 135
        });
        for (var cityIndex = 0; cityIndex < climate.Length; cityIndex++)
        {
            var path = $"Cells[{cityIndex}]";
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            textStyle.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(0, 0, 8, 0)));
            textStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding($"{path}.Detail")));
            var column = new DataGridTextColumn
            {
                Header = climate[cityIndex].City.Name,
                Binding = new Binding($"{path}.Text"),
                ElementStyle = textStyle,
                Width = new DataGridLength(1, DataGridLengthUnitType.Star),
                MinWidth = 85
            };
            NumericCells.AttachBoundedPath(column, $"{path}.Value", 0, 100);
            ObservationTable.Columns.Add(column);
        }

        var specs = new (string Label, Func<ObservationCoverage, ObservationCount> Pick)[]
        {
            (UiText.Get("TabTemperature"), c => c.Temperature),
            (UiText.Get("TotalPrecipLabel"), c => c.TotalPrecipitation),
            (UiText.Get("RainLabel"), c => c.Rain),
            (UiText.Get("SnowLabel"), c => c.Snowfall),
            (UiText.Get("SubWeatherTypes"), c => c.WeatherCode)
        };
        ObservationTable.ItemsSource = specs.Select(spec => new ObservationMatrixRow(
            spec.Label,
            climate.Select(city =>
            {
                var years = city.Months[month].Coverage;
                if (years is null) return new MatrixCell(null, "—", $"{city.City.Location} · {spec.Label}: —");
                var counts = years.Select(y => spec.Pick(y.Observations)).ToArray();
                var expected = counts.Sum(c => c.Expected);
                var present = counts.Sum(c => c.Present);
                var valid = counts.Sum(c => c.Valid);
                var pct = expected > 0 ? 100d * valid / expected : double.NaN;
                var detail = $"{city.City.Location} · {spec.Label}\nValid: {valid:N0} · Present: {present:N0} · Expected: {expected:N0}";
                return new MatrixCell(double.IsFinite(pct) ? pct : null, Percent(pct), detail);
            }).ToArray())).ToArray();
    }

    internal sealed record ObservationMatrixRow(string Variable, MatrixCell[] Cells);
}

using System.Windows;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class MainWindow
{
    private void ShowObservationCoverage(int month)
    {
        ObservationCoverage.Visibility = climate.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ObservationCoverageNote.Text = $"{MonthNames[month]} across {displayedRange}. Temperature uses the selected local window. " +
            "Other variables use all local hours. A dash means the saved analysis has no coverage counts.";
        ObservationTable.ItemsSource = climate.SelectMany(city =>
        {
            var years = city.Months[month].Coverage;
            return new[]
            {
                MakeRow("Temperature", coverage => coverage.Temperature),
                MakeRow("Total precipitation", coverage => coverage.TotalPrecipitation),
                MakeRow("Rain", coverage => coverage.Rain),
                MakeRow("Snowfall", coverage => coverage.Snowfall),
                MakeRow("Weather code", coverage => coverage.WeatherCode)
            };

            ObservationRow MakeRow(string variable, Func<ObservationCoverage, ObservationCount> pick)
            {
                if (years is null) return new(city.City.Location, variable, null, null, null);
                var counts = years.Select(year => pick(year.Observations)).ToArray();
                return new(city.City.Location, variable, counts.Sum(count => count.Expected),
                    counts.Sum(count => count.Present), counts.Sum(count => count.Valid));
            }
        }).ToArray();
    }

    private sealed record ObservationRow(string City, string Variable, int? Expected, int? Present, int? Valid);
}

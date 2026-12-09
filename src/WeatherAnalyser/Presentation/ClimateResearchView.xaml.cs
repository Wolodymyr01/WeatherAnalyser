using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class ClimateResearchView : UserControl
{
    private sealed record Mode(string Id, string Label, string Instructions);
    private sealed record ResultRow(object?[] Values, City? City);
    private sealed record CriterionRow(string Label, SimilarityFeatureKind? Feature, DiscoveryCriterionKind? Criterion,
        double Low, double High, bool HigherIsBetter, string? InitialWeight)
    {
        public string? Weight { get; set; } = InitialWeight;
        public string? Minimum { get; set; }
        public string? Maximum { get; set; }
        public bool PreferHigher { get; set; } = HigherIsBetter;
        public string Scale => Feature is { } feature
            ? $"{Low:g} {ClimateSimilarity.UnitOf(feature)}"
            : $"{Low:g} to {High:g}";
    }

    internal sealed record Query(string View, City? City, ClimateSeason Season, SimilarityFeatureWeight[] Weights,
        DiscoveryConstraint[] Constraints, DiscoveryCriterion[] Criteria);

    private readonly Mode[] modes =
    [
        new("passport", "Climate passport", "Summarize the selected comparison using its displayed period and local time window."),
        new("stability", "Climate stability", "Compare seasonal variability across the cities in the displayed comparison."),
        new("analogues", "Climate analogues", "Find cached cities with similar climates. Lower distances mean closer matches. Optional weather and stability measures use complete data from the displayed comparison."),
        new("discovery", "Multi-criteria discovery", "Rank cached cities against your weights and limits. Optional weather, stability, and comfort measures use complete data from the displayed comparison."),
        new("provider-diagnostics", "Provider comparison", "Compare the same city in the ERA5 and ERA5-Land caches. Differences are ERA5-Land minus ERA5.")
    ];

    private readonly CriterionRow[] analogueCriteria = Enum.GetValues<SimilarityFeatureKind>()
        .Select(feature => new CriterionRow(FeatureLabel(feature), feature, null, ClimateSimilarity.PhysicalScale(feature), 0, true,
            ClimateSimilarity.DefaultWeights.FirstOrDefault(weight => weight.Feature == feature)?.Weight.ToString(CultureInfo.CurrentCulture)))
        .ToArray();

    private readonly CriterionRow[] discoveryCriteria =
    [
        new("Winter mean temperature (°C)", null, DiscoveryCriterionKind.WinterMeanTemp, -15, 20, true, "1"),
        new("Summer mean temperature (°C)", null, DiscoveryCriterionKind.SummerMeanTemp, 10, 35, false, "1"),
        new("Annual mean temperature (°C)", null, DiscoveryCriterionKind.AnnualMeanTemp, -5, 28, true, null),
        new("Annual rain (mm)", null, DiscoveryCriterionKind.AnnualRainMm, 0, 2000, false, null),
        new("Summer clear sky (%)", null, DiscoveryCriterionKind.SummerClearPercent, 0, 100, true, "1"),
        new("Annual sunshine (hours/day)", null, DiscoveryCriterionKind.AnnualSunshineHours, 0, 12, true, null),
        new("Annual mean humidity (%)", null, DiscoveryCriterionKind.AnnualHumidityPercent, 20, 100, false, null),
        new("Comfort days (% of eligible days)", null, DiscoveryCriterionKind.AnnualComfortPercent, 0, 100, true, null),
        new("Interannual temperature SD (°C)", null, DiscoveryCriterionKind.AnnualInterannualSdC, 0, 5, false, null),
        new("Mean day-to-day change (°C/day)", null, DiscoveryCriterionKind.AnnualDayToDayChangeC, 0, 8, false, null)
    ];

    private City[] cities = [];
    private ExportContext? context;
    private ExportTable? mainTable;
    private ExportTable? seasonalTable;
    private bool ready;
    private bool busy;

    internal event Action? InputsChanged;
    internal event Action<Query>? RunRequested;
    internal event Action? CancelRequested;
    internal event Action<City>? AddCityRequested;
    internal string ViewId => ((Mode)ResearchMode.SelectedItem).Id;
    internal bool HasResult => mainTable is not null;

    public ClimateResearchView()
    {
        InitializeComponent();
        ResearchSeason.ItemsSource = Enum.GetValues<ClimateSeason>();
        ResearchSeason.SelectedIndex = 0;
        ResearchMode.ItemsSource = modes;
        ResearchMap.CitySelected += id => ResearchResults.SelectedItem =
            ResearchResults.Items.OfType<ResultRow>().FirstOrDefault(row => row.City?.Id == id);
        ready = true;
        ResearchMode.SelectedIndex = 0;
    }

    internal void SetCities(City[] available)
    {
        if (cities.SequenceEqual(available)) return;
        var previousId = (ResearchCity.SelectedItem as City)?.Id;
        cities = available;
        ResearchCity.ItemsSource = cities;
        ResearchCity.SelectedItem = cities.FirstOrDefault(city => city.Id == previousId) ?? cities.FirstOrDefault();
        UpdateRunButton();
    }

    internal void Open(string id) => ResearchMode.SelectedItem = modes.FirstOrDefault(mode => mode.Id == id) ?? modes[0];

    internal void SetBusy(bool value)
    {
        busy = value;
        ResearchCancel.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        UpdateRunButton();
    }

    private void UpdateRunButton() => ResearchRun.IsEnabled = !busy &&
        (ViewId is not ("analogues" or "provider-diagnostics") || ResearchCity.SelectedItem is City);

    internal void SetResult(ExportContext? result, string status = "")
    {
        context = result;
        ResearchStatus.Text = status;
        mainTable = result is null ? null : ExportPipeline.Default.FindExporter(result.ActiveViewId)?.BuildCurrentView(result).FirstOrDefault();
        seasonalTable = result?.ActiveViewId is "passport" or "stability" ? mainTable : null;
        ResearchMetricFields.Visibility = seasonalTable is null ? Visibility.Collapsed : Visibility.Visible;
        ResearchChartPanel.Visibility = seasonalTable is null ? Visibility.Collapsed : Visibility.Visible;
        ResearchChart.Model = null;
        ResearchMetric.ItemsSource = seasonalTable?.Columns.Skip(2).ToArray();
        if (seasonalTable is not null)
            ResearchMetric.SelectedIndex = Array.FindIndex(seasonalTable.Columns.Skip(2).ToArray(), column =>
                column.Header == (result!.ActiveViewId == "passport" ? "Mean Temp" : "Interannual SD"));
        if (result?.ProviderDiagnostics is not null && mainTable is not null)
            mainTable = SelectColumns(mainTable, "Variable", "Unit", "Matched Pairs", "Expected Pairs", "Mean Bias", "MAE");
        var resultCities = result?.Analogues?.Matches.Select(row => row.City)
            ?? result?.Discovery?.Candidates.Select(row => row.City);
        if (seasonalTable is null) SetTable(ResearchResults, mainTable, resultCities?.ToArray());
        SetTable(ResearchDetail, null);
        ResearchMapPanel.Visibility = resultCities is null ? Visibility.Collapsed : Visibility.Visible;
        if (result?.Analogues is { } analogues)
            SetMap(analogues.Matches.Select(row => Point(row.City, row.Dataset, row.Distance, row.Rank, row.StatusReason)),
                "Distance", "Climate distance", "", null);
        if (result?.Discovery is { } discovery)
            SetMap(discovery.Candidates.Select(row => Point(row.City, row.Dataset, row.WeightedScore, row.Rank, row.StatusReason)),
                nameof(RankingRow.Clear), "Weighted score", "/ 100", 100);
        if (resultCities is not null && ResearchResults.Items.Count > 0) ResearchResults.SelectedIndex = 0;
        if (result?.Passports is { } passports && passports.Any(item => item.RecordHighTXxC.HasValue ||
            item.RecordLowTNnC.HasValue || item.MaxOneDayPrecipMm.HasValue))
            SetTable(ResearchDetail, new("Recorded extremes",
                [new("City"), new("Record high", "°C", true), new("Record low", "°C", true), new("Heaviest daily precipitation", "mm", true)],
                passports.Select(item => new object?[] { item.City.Location, item.RecordHighTXxC, item.RecordLowTNnC, item.MaxOneDayPrecipMm }).ToArray()));
        if (result?.ProviderDiagnostics is { } diagnostic)
        {
            var diagnostics = ProviderComparison.BuildExportTable(diagnostic);
            SetTable(ResearchDetail, SelectColumns(diagnostics, "Variable", "P10 Diff", "Median Diff", "P90 Diff",
                "Bias CI Low 95%", "Bias CI High 95%"));
        }

        static MapCityPoint Point(City city, DatasetIdentity? source, double? value, int? rank, string status) =>
            new(city.Id, city.Name, city.LocalizedLocation, city.Country, city.Latitude, city.Longitude, value, rank,
                value.HasValue, false, source?.Latitude, source?.Longitude, source?.Elevation, source?.Model, status);
    }

    private void MetricChanged(object sender, SelectionChangedEventArgs e)
    {
        if (seasonalTable is null || ResearchMetric.SelectedItem is not ExportColumn measure) return;
        var index = ResearchMetric.SelectedIndex + 2;
        var cities = seasonalTable.Rows.Select(row => (string)row[0]!).Distinct().ToArray();
        var seasons = seasonalTable.Rows.Select(row => (string)row[1]!).Distinct().ToArray();
        var byCitySeason = seasonalTable.Rows.ToDictionary(row => ((string)row[0]!, (string)row[1]!));
        var rows = seasons.Select(season => new object?[] { season }
            .Concat(cities.Select(city => byCitySeason[(city, season)][index])).ToArray()).ToArray();
        mainTable = new($"{measure.Header} by season",
            [new("Season"), .. cities.Select(city => new ExportColumn(city, measure.Unit, true))], rows);
        var shortNames = (context?.Passports?.Select(item => item.City.Name) ??
            context?.Stability?.Select(item => item.City.Name))?.ToArray();
        SetTable(ResearchResults, mainTable, absoluteTemperature: measure.Header is "Min Temp" or "Mean Temp" or "Max Temp",
            shortNames: shortNames);
        ResearchResults.FrozenColumnCount = 1;
        RenderSeasonalChart(rows, cities, measure);
    }

    private void RenderSeasonalChart(object?[][] rows, string[] cities, ExportColumn measure)
    {
        if (Window.GetWindow(this) is not MainWindow owner) return;
        var grouped = rows.Skip(1).ToArray(); // The annual summary is a separate table row.
        var series = cities.Select((city, c) => new ChartSeries(owner.CityColors[c], c, ChartKind.Line,
            grouped.Select((row, i) => new ChartPoint(i + 1, NumericCells.Value(row[c + 1]), $"{city} · {row[0]} · {row[c + 1]:0.##} {measure.Unit}")).ToArray()))
            .ToArray();
        var values = series.SelectMany(item => item.Points).Select(point => point.Y).Where(double.IsFinite).ToArray();
        if (values.Length == 0)
        {
            ResearchChart.Model = null;
            ResearchChartPanel.Visibility = Visibility.Collapsed;
            return;
        }
        ResearchChartPanel.Visibility = Visibility.Visible;
        var min = values.Min();
        var max = values.Max();
        var padding = Math.Max((max - min) * .1, .1);
        ResearchChart.Model = new(.8, grouped.Length + .2, min - padding, max + padding, series, measure.Unit,
            Ticks: grouped.Select((row, i) => ((double)i + 1, (string)row[0]!)).ToArray());
    }

    private static ExportTable SelectColumns(ExportTable table, params string[] labels)
    {
        var selected = labels.Select(label => Enumerable.Range(0, table.Columns.Count)
            .First(index => table.Columns[index].Header == label)).ToArray();
        return new(table.SheetName, selected.Select(index => table.Columns[index]).ToArray(),
            table.Rows.Select(row => selected.Select(index => row[index]).ToArray()).ToArray());
    }

    private void SetMap(IEnumerable<MapCityPoint> points, string field, string label, string unit, double? maximum)
    {
        var items = points.ToArray();
        var scale = maximum ?? items.Select(point => point.Value ?? 0).DefaultIfEmpty(0).Max();
        ResearchMap.SetData(items, field, label, unit, 0, Math.Max(.01, scale), ResearchStatus.Text, null, autoFit: true);
    }

    internal ExportContext? CaptureExport()
    {
        if (context is null || mainTable is null) return null;
        var table = CaptureTable(ResearchResults, mainTable);
        return context with { DisplayedTables = ResearchDetail.IsVisible && detailTable is { } detail
            ? [table, CaptureTable(ResearchDetail, detail)]
            : [table] };

        static ExportTable CaptureTable(DataGrid grid, ExportTable source)
        {
            var order = grid.Columns.Where(column => column.Visibility == Visibility.Visible)
                .OrderBy(column => column.DisplayIndex).Select(column => (int)column.GetValue(TagProperty)).ToArray();
            return new(source.SheetName, order.Select(index => source.Columns[index]).ToArray(),
                grid.Items.OfType<ResultRow>().Select(row => order.Select(index => row.Values[index]).ToArray()).ToArray());
        }
    }

    private ExportTable? detailTable;

    private void SetTable(DataGrid grid, ExportTable? table, City[]? rowCities = null, bool absoluteTemperature = false,
        string[]? shortNames = null)
    {
        if (ReferenceEquals(grid, ResearchDetail)) detailTable = table;
        grid.FrozenColumnCount = 0;
        grid.Columns.Clear();
        grid.ItemsSource = null;
        grid.Visibility = table is null ? Visibility.Collapsed : Visibility.Visible;
        if (table is null) return;
        for (var index = 0; index < table.Columns.Count; index++)
        {
            var column = table.Columns[index];
            var path = $"Values[{index}]";
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(5, 0, 5, 0)));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,
                new Binding(nameof(TextBlock.Text)) { RelativeSource = RelativeSource.Self }));
            if (column.IsNumeric) style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            var cell = new DataGridTextColumn
            {
                Header = shortNames is not null && index > 0 && shortNames.Length == table.Columns.Count - 1
                    ? new TextBlock { Text = shortNames[index - 1], ToolTip = column.FullHeader, TextTrimming = TextTrimming.CharacterEllipsis }
                    : column.FullHeader,
                Binding = new Binding(path)
                {
                    Mode = BindingMode.OneWay, TargetNullValue = "—", StringFormat = column.IsNumeric ? "0.##" : null
                },
                ElementStyle = style,
                MinWidth = column.IsNumeric ? 78 : 100,
                Width = shortNames is null ? DataGridLength.Auto : new DataGridLength(1, DataGridLengthUnitType.Star)
            };
            cell.SetValue(TagProperty, index);
            if (column.IsNumeric && absoluteTemperature) NumericCells.AttachTemperaturePath(cell, path);
            grid.Columns.Add(cell);
        }
        grid.ItemsSource = table.Rows.Select((row, index) => new ResultRow(row, rowCities?[index])).ToArray();
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || ResearchMode.SelectedItem is not Mode selected) return;
        ResearchInstructions.Text = selected.Instructions;
        ResearchCityFields.Visibility = selected.Id is "analogues" or "provider-diagnostics" ? Visibility.Visible : Visibility.Collapsed;
        ResearchCityLabel.Content = selected.Id == "analogues" ? "Reference city" : "City";
        ResearchSeasonFields.Visibility = selected.Id == "analogues" ? Visibility.Visible : Visibility.Collapsed;
        ResearchCriteria.Visibility = selected.Id is "analogues" or "discovery" ? Visibility.Visible : Visibility.Collapsed;
        ResearchCriteria.Header = selected.Id == "analogues" ? "Feature weights" : "Weights and constraints";
        ResearchWeights.ItemsSource = selected.Id == "analogues" ? analogueCriteria : discoveryCriteria;
        ResearchWeights.Columns.Clear();
        Add(nameof(CriterionRow.Label), "Measure", readOnly: true);
        Add(nameof(CriterionRow.Scale), selected.Id == "analogues" ? "Distance scale" : "Scoring range", readOnly: true);
        Add(nameof(CriterionRow.Weight), "Weight");
        if (selected.Id == "discovery")
        {
            ResearchWeights.Columns.Add(new DataGridCheckBoxColumn
            {
                Header = "Prefer higher", Binding = new Binding(nameof(CriterionRow.PreferHigher))
            });
            Add(nameof(CriterionRow.Minimum), "Minimum");
            Add(nameof(CriterionRow.Maximum), "Maximum");
        }
        OptionChanged(sender, args);

        void Add(string property, string caption, bool readOnly = false) => ResearchWeights.Columns.Add(new DataGridTextColumn
        {
            Header = caption, Binding = new Binding(property), IsReadOnly = readOnly, MinWidth = 72
        });
    }

    private void OptionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || ResearchMode.SelectedItem is null) return;
        UpdateRunButton();
        InputsChanged?.Invoke();
    }

    private void WeightsChanged(object sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction == DataGridEditAction.Commit) InputsChanged?.Invoke();
    }

    private void RunClicked(object sender, RoutedEventArgs e)
    {
        var mode = ViewId;
        ResearchWeights.CommitEdit(DataGridEditingUnit.Cell, true);
        ResearchWeights.CommitEdit(DataGridEditingUnit.Row, true);
        try
        {
            var weights = mode == "analogues" ? analogueCriteria.Select(row =>
                new SimilarityFeatureWeight(row.Feature!.Value, Number(row.Weight) ?? 0)).ToArray() : [];
            var criteria = new List<DiscoveryCriterion>();
            var constraints = new List<DiscoveryConstraint>();
            if (mode == "analogues" && (!weights.All(weight => weight.IsValid) || !weights.Any(weight => weight.Weight > 0)))
                throw new FormatException("Enter non-negative weights with at least one positive feature weight.");
            if (mode == "discovery")
            {
                foreach (var row in discoveryCriteria)
                {
                    var weight = Number(row.Weight) ?? 0;
                    var minimum = Number(row.Minimum);
                    var maximum = Number(row.Maximum);
                    if (weight < 0 || minimum > maximum) throw new FormatException($"Check the weight and limits for {row.Label}.");
                    if (weight > 0) criteria.Add(new(row.Criterion!.Value, weight, row.Low, row.High, row.PreferHigher));
                    if (minimum.HasValue || maximum.HasValue) constraints.Add(new(row.Criterion!.Value, minimum, maximum));
                }
                if (criteria.Count == 0) throw new FormatException("Enter a positive weight for at least one criterion.");
            }
            RunRequested?.Invoke(new(mode, ResearchCity.SelectedItem as City,
                (ClimateSeason)ResearchSeason.SelectedItem, weights, constraints.ToArray(), criteria.ToArray()));
        }
        catch (FormatException error)
        {
            ResearchStatus.Text = error.Message;
        }

        static double? Number(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) && double.IsFinite(value)) return value;
            throw new FormatException("Enter finite numbers for weights and limits.");
        }
    }

    private void CancelClicked(object sender, RoutedEventArgs e) => CancelRequested?.Invoke();
    private void FitMapClicked(object sender, RoutedEventArgs e) => ResearchMap.FitToCities();
    private void AddCityClicked(object sender, RoutedEventArgs e)
    {
        if ((ResearchResults.SelectedItem as ResultRow)?.City is { } city) AddCityRequested?.Invoke(city);
    }

    private void ResultSelected(object sender, SelectionChangedEventArgs e)
    {
        var city = (ResearchResults.SelectedItem as ResultRow)?.City;
        if (ResearchMap is null) return;
        ResearchMap.SetSelectedCity(city?.Id);
        ResearchAddCity.IsEnabled = city is not null;
        ExportTable? detail = null;
        if (city is not null && context?.Analogues?.Matches.FirstOrDefault(row => row.City.Id == city.Id) is { } analogue &&
            analogue.Contributions.Length > 0)
            detail = new("Distance contributions",
                [new("Measure"), new("Unit"), new("Reference", IsNumeric: true), new("Selected city", IsNumeric: true),
                    new("Difference", IsNumeric: true), new("Share of squared distance", "%", true)],
                analogue.Contributions.Select(row => new object?[] { FeatureLabel(row.Feature), row.Unit, row.ReferenceValue,
                    row.CandidateValue, row.Delta, row.ContributionSharePercent }).ToArray());
        if (city is not null && context?.Discovery is { } discovery &&
            discovery.Candidates.FirstOrDefault(row => row.City.Id == city.Id) is { RawValues.Count: > 0 } candidate)
            detail = new("Criterion scores", [new("Measure"), new("Value", IsNumeric: true), new("Score", "0–100", true)],
                candidate.RawValues.Select(row => new object?[]
                {
                    discoveryCriteria.First(item => item.Criterion == row.Key).Label, row.Value,
                    candidate.NormalizedScores.TryGetValue(row.Key, out var score) ? score : null
                }).ToArray());
        if (context?.ActiveViewId is "analogues" or "discovery") SetTable(ResearchDetail, detail);
    }

    private static string FeatureLabel(SimilarityFeatureKind feature) => feature switch
    {
        SimilarityFeatureKind.MinTemp => "Daily minimum temperature",
        SimilarityFeatureKind.MeanTemp => "Daily mean temperature",
        SimilarityFeatureKind.MaxTemp => "Daily maximum temperature",
        SimilarityFeatureKind.TempSpread => "Daily mean temperature spread",
        SimilarityFeatureKind.Rain => "Rain",
        SimilarityFeatureKind.Snow => "Snowfall",
        SimilarityFeatureKind.Clear => "Clear sky share",
        SimilarityFeatureKind.InterannualSd => "Interannual temperature spread",
        SimilarityFeatureKind.DayToDayChange => "Mean day-to-day temperature change",
        SimilarityFeatureKind.Humidity => "Humidity",
        SimilarityFeatureKind.WindSpeed => "Wind speed",
        SimilarityFeatureKind.Sunshine => "Sunshine duration",
        _ => feature.ToString()
    };
}

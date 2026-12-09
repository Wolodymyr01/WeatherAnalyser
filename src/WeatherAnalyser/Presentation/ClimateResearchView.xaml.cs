using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using WeatherAnalyser.Core;

namespace WeatherAnalyser;

public partial class ClimateResearchView : UserControl
{
    private sealed record Mode(string Id, string LabelKey, string InstructionsKey)
    {
        public string Label => UiText.Get(LabelKey);
        public string Instructions => UiText.Get(InstructionsKey);
    }

    private sealed record SeasonOption(ClimateSeason Value)
    {
        public string Label => LocalizeSeason(Value);
    }

    private sealed record MetricOption(ExportColumn Column)
    {
        public string DisplayLabel => LocalizeColumnHeader(Column);
    }

    private sealed record ResultRow(object?[] Values, object?[] DisplayValues, City? City);
    private sealed record CriterionRow(string LabelKey, SimilarityFeatureKind? Feature, DiscoveryCriterionKind? Criterion,
        double Low, double High, bool HigherIsBetter, string? InitialWeight)
    {
        public string Label => UiText.Get(LabelKey);
        public string? Weight { get; set; } = InitialWeight;
        public string? Minimum { get; set; }
        public string? Maximum { get; set; }
        public bool PreferHigher { get; set; } = HigherIsBetter;
        public string Scale => Feature is { } feature
            ? $"{Low:g} {ClimateSimilarity.UnitOf(feature)}"
            : $"{Low:g}–{High:g}";
    }

    internal sealed record Query(string View, City? City, ClimateSeason Season, SimilarityFeatureWeight[] Weights,
        DiscoveryConstraint[] Constraints, DiscoveryCriterion[] Criteria);

    private readonly Mode[] modes =
    [
        new("passport", "ResearchModePassport", "ResearchModePassportDesc"),
        new("stability", "ResearchModeStability", "ResearchModeStabilityDesc"),
        new("analogues", "ResearchModeAnalogues", "ResearchModeAnaloguesDesc"),
        new("discovery", "ResearchModeDiscovery", "ResearchModeDiscoveryDesc"),
        new("provider-diagnostics", "ResearchModeProvider", "ResearchModeProviderDesc")
    ];

    private readonly SeasonOption[] seasons = Enum.GetValues<ClimateSeason>().Select(s => new SeasonOption(s)).ToArray();

    private readonly CriterionRow[] analogueCriteria = Enum.GetValues<SimilarityFeatureKind>()
        .Select(feature => new CriterionRow(FeatureLabelKey(feature), feature, null, ClimateSimilarity.PhysicalScale(feature), 0, true,
            ClimateSimilarity.DefaultWeights.FirstOrDefault(weight => weight.Feature == feature)?.Weight.ToString(CultureInfo.CurrentCulture)))
        .ToArray();

    private readonly CriterionRow[] discoveryCriteria =
    [
        new("DiscWinterMeanTemp", null, DiscoveryCriterionKind.WinterMeanTemp, -15, 20, true, "1"),
        new("DiscSummerMeanTemp", null, DiscoveryCriterionKind.SummerMeanTemp, 10, 35, false, "1"),
        new("DiscAnnualMeanTemp", null, DiscoveryCriterionKind.AnnualMeanTemp, -5, 28, true, null),
        new("DiscAnnualRainMm", null, DiscoveryCriterionKind.AnnualRainMm, 0, 2000, false, null),
        new("DiscSummerClearPct", null, DiscoveryCriterionKind.SummerClearPercent, 0, 100, true, "1"),
        new("DiscAnnualSunshine", null, DiscoveryCriterionKind.AnnualSunshineHours, 0, 12, true, null),
        new("DiscAnnualHumidity", null, DiscoveryCriterionKind.AnnualHumidityPercent, 20, 100, false, null),
        new("DiscAnnualComfort", null, DiscoveryCriterionKind.AnnualComfortPercent, 0, 100, true, null),
        new("DiscInterannualSd", null, DiscoveryCriterionKind.AnnualInterannualSdC, 0, 5, false, null),
        new("DiscDayToDayChange", null, DiscoveryCriterionKind.AnnualDayToDayChangeC, 0, 8, false, null)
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
        ResearchSeason.ItemsSource = seasons;
        ResearchSeason.SelectedIndex = 0;
        ResearchMode.ItemsSource = modes;
        ResearchMap.CitySelected += id => ResearchResults.SelectedItem =
            ResearchResults.Items.OfType<ResultRow>().FirstOrDefault(row => row.City?.Id == id);
        ready = true;
        ResearchMode.SelectedIndex = 0;
    }

    internal void RefreshLocalization()
    {
        if (!ready) return;
        ResearchMode.Items.Refresh();
        ResearchSeason.Items.Refresh();
        ResearchCity.Items.Refresh();
        ApplyModeChrome();
        ResearchWeights.Items.Refresh();
        if (context is { } current)
        {
            var selectedMetric = ResearchMetric.SelectedIndex;
            SetResult(current, FormatStatus(current) ?? ResearchStatus.Text);
            if (seasonalTable is not null && selectedMetric >= 0 && selectedMetric < ResearchMetric.Items.Count)
            {
                ResearchMetric.SelectedIndex = selectedMetric;
                RenderSelectedMetric();
            }
        }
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
        var metricOptions = seasonalTable?.Columns.Skip(2).Select(c => new MetricOption(c)).ToArray();
        ResearchMetric.ItemsSource = metricOptions;
        if (seasonalTable is not null && metricOptions is not null)
        {
            ResearchMetric.SelectedIndex = Array.FindIndex(metricOptions, option =>
                option.Column.Header == (result!.ActiveViewId == "passport" ? "Mean Temp" : "Interannual SD"));
            RenderSelectedMetric();
        }
        if (result?.ProviderDiagnostics is not null && mainTable is not null)
            mainTable = SelectColumns(mainTable, "Variable", "Unit", "Matched Pairs", "Expected Pairs", "Mean Bias", "MAE");
        var resultCities = result?.Analogues?.Matches.Select(row => row.City)
            ?? result?.Discovery?.Candidates.Select(row => row.City);
        if (seasonalTable is null) SetTable(ResearchResults, mainTable, resultCities?.ToArray());
        SetTable(ResearchDetail, null);
        ResearchMapPanel.Visibility = resultCities is null ? Visibility.Collapsed : Visibility.Visible;
        if (result?.Analogues is { } analogues)
            SetMap(analogues.Matches.Select(row => Point(row.City, row.Dataset, row.Distance, row.Rank, row.StatusReason)),
                "Distance", UiText.Get("ResearchClimateDistance"), "", null);
        if (result?.Discovery is { } discovery)
            SetMap(discovery.Candidates.Select(row => Point(row.City, row.Dataset, row.WeightedScore, row.Rank, row.StatusReason)),
                nameof(RankingRow.Clear), UiText.Get("ResearchWeightedScore"), "/ 100", 100);
        if (resultCities is not null && ResearchResults.Items.Count > 0) ResearchResults.SelectedIndex = 0;
        if (result?.Passports is { } passports && passports.Any(item => item.RecordHighTXxC.HasValue ||
            item.RecordLowTNnC.HasValue || item.MaxOneDayPrecipMm.HasValue))
            SetTable(ResearchDetail, new("Recorded extremes",
                [new("City"), new("Record high", "°C", true), new("Record low", "°C", true), new("Heaviest daily precipitation", "mm", true)],
                passports.Select(item => new object?[] { item.City.LocalizedLocation, item.RecordHighTXxC, item.RecordLowTNnC, item.MaxOneDayPrecipMm }).ToArray()));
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

    private void MetricChanged(object sender, SelectionChangedEventArgs e) => RenderSelectedMetric();

    private void RenderSelectedMetric()
    {
        if (seasonalTable is null || ResearchMetric.SelectedItem is not MetricOption selectedOption) return;
        var measure = selectedOption.Column;
        var index = ResearchMetric.SelectedIndex + 2;
        var cities = seasonalTable.Rows.Select(row => (string)row[0]!).Distinct().ToArray();
        var seasonNames = seasonalTable.Rows.Select(row => (string)row[1]!).Distinct().ToArray();
        var byCitySeason = seasonalTable.Rows.ToDictionary(row => ((string)row[0]!, (string)row[1]!));
        var rows = seasonNames.Select(season => new object?[] { season }
            .Concat(cities.Select(city => byCitySeason[(city, season)][index])).ToArray()).ToArray();
        mainTable = new($"{measure.Header} by season",
            [new("Season"), .. cities.Select(city => new ExportColumn(city, measure.Unit, true))], rows);
        var shortNames = (context?.Passports?.Select(item => item.City.LocalizedName) ??
            context?.Stability?.Select(item => item.City.LocalizedName))?.ToArray();
        SetTable(ResearchResults, mainTable, absoluteTemperature: measure.Header is "Min Temp" or "Mean Temp" or "Max Temp",
            shortNames: shortNames);
        ResearchResults.FrozenColumnCount = 1;
        RenderSeasonalChart(rows, shortNames ?? cities, measure);
    }

    private void RenderSeasonalChart(object?[][] rows, string[] cities, ExportColumn measure)
    {
        if (Window.GetWindow(this) is not MainWindow owner) return;
        var grouped = rows.Skip(1).ToArray(); // The annual summary is a separate table row.
        var series = cities.Select((city, c) => new ChartSeries(owner.CityColors[c], c, ChartKind.Line,
            grouped.Select((row, i) => new ChartPoint(i + 1, NumericCells.Value(row[c + 1]),
                $"{city} · {LocalizeSeasonName(row[0]?.ToString())} · {row[c + 1]:0.00} {measure.Unit}")).ToArray()))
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
            Ticks: grouped.Select((row, i) => ((double)i + 1, LocalizeSeasonName(row[0]?.ToString()))).ToArray());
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
            var path = $"DisplayValues[{index}]";
            var style = new Style(typeof(TextBlock));
            style.Setters.Add(new Setter(TextBlock.MarginProperty, new Thickness(5, 0, 5, 0)));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,
                new Binding(nameof(TextBlock.Text)) { RelativeSource = RelativeSource.Self }));
            if (column.IsNumeric) style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
            var localizedHeader = LocalizeColumnHeader(column);
            var cell = new DataGridTextColumn
            {
                Header = shortNames is not null && index > 0 && shortNames.Length == table.Columns.Count - 1
                    ? new TextBlock { Text = shortNames[index - 1], ToolTip = localizedHeader, TextTrimming = TextTrimming.CharacterEllipsis }
                    : localizedHeader,
                Binding = new Binding(path)
                {
                    Mode = BindingMode.OneWay,
                    TargetNullValue = "—",
                    StringFormat = column.IsNumeric ? (IsIntegerColumn(column.Header) ? "0" : "0.00") : null
                },
                ElementStyle = style,
                MinWidth = column.IsNumeric ? 78 : 100,
                Width = shortNames is null ? DataGridLength.Auto : new DataGridLength(1, DataGridLengthUnitType.Star)
            };
            cell.SetValue(TagProperty, index);
            if (column.IsNumeric && absoluteTemperature) NumericCells.AttachTemperaturePath(cell, $"Values[{index}]");
            grid.Columns.Add(cell);
        }
        grid.ItemsSource = table.Rows.Select((row, rowIndex) =>
        {
            var display = new object?[row.Length];
            for (var c = 0; c < row.Length; c++)
            {
                var header = table.Columns[c].Header;
                display[c] = header == "Season"
                    ? LocalizeSeasonName(row[c]?.ToString())
                    : header == "City" && rowCities is not null && rowIndex < rowCities.Length
                        ? rowCities[rowIndex].LocalizedLocation
                        : row[c];
            }
            return new ResultRow(row, display, rowCities?[rowIndex]);
        }).ToArray();
    }

    private void ApplyModeChrome()
    {
        if (ResearchMode.SelectedItem is not Mode selected) return;
        ResearchInstructions.Text = selected.Instructions;
        ResearchCityFields.Visibility = selected.Id is "analogues" or "provider-diagnostics" ? Visibility.Visible : Visibility.Collapsed;
        ResearchCityLabel.Content = selected.Id == "analogues" ? UiText.Get("ResearchReferenceCity") : UiText.Get("City");
        ResearchSeasonFields.Visibility = selected.Id == "analogues" ? Visibility.Visible : Visibility.Collapsed;
        ResearchCriteria.Visibility = selected.Id is "analogues" or "discovery" ? Visibility.Visible : Visibility.Collapsed;
        ResearchCriteria.Header = selected.Id == "analogues" ? UiText.Get("ResearchFeatureWeights") : UiText.Get("ResearchWeightsAndConstraints");
        ResearchWeights.ItemsSource = selected.Id == "analogues" ? analogueCriteria : discoveryCriteria;
        ResearchWeights.Columns.Clear();
        Add(nameof(CriterionRow.Label), UiText.Get("Metric"), readOnly: true);
        Add(nameof(CriterionRow.Scale), selected.Id == "analogues" ? UiText.Get("ResearchDistanceScale") : UiText.Get("ResearchScoringRange"), readOnly: true);
        Add(nameof(CriterionRow.Weight), UiText.Get("ResearchWeight"));
        if (selected.Id == "discovery")
        {
            ResearchWeights.Columns.Add(new DataGridCheckBoxColumn
            {
                Header = UiText.Get("ResearchPreferHigher"), Binding = new Binding(nameof(CriterionRow.PreferHigher))
            });
            Add(nameof(CriterionRow.Minimum), UiText.Get("Minimum"));
            Add(nameof(CriterionRow.Maximum), UiText.Get("Maximum"));
        }

        void Add(string property, string caption, bool readOnly = false) => ResearchWeights.Columns.Add(new DataGridTextColumn
        {
            Header = caption, Binding = new Binding(property), IsReadOnly = readOnly, MinWidth = 72
        });
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!ready || ResearchMode.SelectedItem is not Mode) return;
        ApplyModeChrome();
        OptionChanged(sender, args);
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
                throw new FormatException(UiText.Get("ResearchErrNonNegativeWeights"));
            if (mode == "discovery")
            {
                foreach (var row in discoveryCriteria)
                {
                    var weight = Number(row.Weight) ?? 0;
                    var minimum = Number(row.Minimum);
                    var maximum = Number(row.Maximum);
                    if (weight < 0 || minimum > maximum) throw new FormatException(UiText.Format("ResearchErrCriterionLimits", row.Label));
                    if (weight > 0) criteria.Add(new(row.Criterion!.Value, weight, row.Low, row.High, row.PreferHigher));
                    if (minimum.HasValue || maximum.HasValue) constraints.Add(new(row.Criterion!.Value, minimum, maximum));
                }
                if (criteria.Count == 0) throw new FormatException(UiText.Get("ResearchErrOnePositiveCriterion"));
            }
            var selectedSeason = (ResearchSeason.SelectedItem as SeasonOption)?.Value ?? ClimateSeason.Annual;
            RunRequested?.Invoke(new(mode, ResearchCity.SelectedItem as City,
                selectedSeason, weights, constraints.ToArray(), criteria.ToArray()));
        }
        catch (FormatException error)
        {
            ResearchStatus.Text = error.Message;
        }

        static double? Number(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var value) && double.IsFinite(value)) return value;
            throw new FormatException(UiText.Get("ResearchErrFiniteNumbers"));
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

    internal static string? FormatStatus(ExportContext result, string? fallbackModel = null)
    {
        if (result.ResultManifest is not { } manifest) return null;
        var source = manifest.Cities.Select(city => city.Dataset?.Model).OfType<string>().Distinct().ToArray();
        var model = source.Length > 0 ? string.Join(" / ", source) : (fallbackModel ?? "ERA5");
        var rangeText = manifest.AvailableRange.First == manifest.AvailableRange.Last
            ? UiText.Format("YearRangeSingle", manifest.AvailableRange.First)
            : UiText.Format("YearRangeMulti", manifest.AvailableRange.First, manifest.AvailableRange.Last, manifest.AvailableRange.Count);
        var windowText = manifest.Window.AllDay
            ? UiText.Get("WindowAllDay")
            : manifest.Window.CrossesMidnight
                ? UiText.Format("WindowOvernight", manifest.Window.Start, manifest.Window.End)
                : UiText.Format("WindowLocal", manifest.Window.Start, manifest.Window.End);
        var caption = $"{model} · {rangeText} · {windowText}";
        var detail = result.ProviderDiagnostics is { } report
            ? UiText.Format("ResearchDetailProvider", report.City.LocalizedLocation, report.GridDistanceKm, report.ElevationDeltaMeters, report.InterpretationNote)
            : (result.Discovery is { } discovery
                ? UiText.Format("ResearchDetailDiscovery", discovery.EligibleCount, discovery.ParetoCount, discovery.MatchedYears?.Length ?? 0)
                : result.Analogues is { } analogues
                    ? UiText.Format("ResearchDetailAnalogues", LocalizeSeason(analogues.Season),
                        analogues.Matches.Count(row => row.IsComparable), analogues.MatchedYears?.Length ?? 0)
                    : null);
        return detail is null ? caption : $"{caption} · {detail}";
    }

    internal static string LocalizeSeason(ClimateSeason season) => season switch
    {
        ClimateSeason.Annual => UiText.Get("SeasonAnnualShort"),
        ClimateSeason.Winter => UiText.Get("SeasonWinterShort"),
        ClimateSeason.Spring => UiText.Get("SeasonSpringShort"),
        ClimateSeason.Summer => UiText.Get("SeasonSummerShort"),
        ClimateSeason.Autumn => UiText.Get("SeasonAutumnShort"),
        _ => season.ToString()
    };

    private static string LocalizeSeasonName(string? name) => name switch
    {
        "Annual" => UiText.Get("SeasonAnnualShort"),
        "Winter" => UiText.Get("SeasonWinterShort"),
        "Spring" => UiText.Get("SeasonSpringShort"),
        "Summer" => UiText.Get("SeasonSummerShort"),
        "Autumn" => UiText.Get("SeasonAutumnShort"),
        _ => name ?? ""
    };

    private static bool IsIntegerColumn(string header) => header is
        "Rank" or "Eligible Years" or "Expected Years" or "Valid Days" or "Expected Days" or
        "Matched Days" or "Consecutive Pairs" or "Uncertain Spells" or "Comfort days" or
        "Matched comfort days" or "Matched Pairs" or "Expected Pairs";

    private static string LocalizeColumnHeader(ExportColumn column)
    {
        var label = column.Header switch
        {
            "Rank" => UiText.Get("ComfortRankPosition"),
            "City" => UiText.Get("City"),
            "Reference City" => UiText.Get("ResearchReferenceCity"),
            "Season" => UiText.Get("ColSeason"),
            "Measure" => UiText.Get("Metric"),
            "Min Temp" => UiText.Get("ColMinTemp"),
            "Mean Temp" => UiText.Get("ColMeanTemp"),
            "Max Temp" => UiText.Get("ColMaxTemp"),
            "Rain" => UiText.Get("Rain"),
            "Snowfall" => UiText.Get("Snowfall"),
            "Clear Sky" => UiText.Get("ColClearSky"),
            "Humidity" => UiText.Get("Humidity"),
            "Sunshine" => UiText.Get("Sunshine"),
            "Trend" => UiText.Get("ColTrend"),
            "Interannual SD" => UiText.Get("ColInterannualSd"),
            "Mean |ΔT|" => UiText.Get("ColMeanAbsDeltaT"),
            "Median |ΔT|" => UiText.Get("ColMedianAbsDeltaT"),
            "P90 |ΔT|" => UiText.Get("ColP90AbsDeltaT"),
            "Abrupt Change Share" => UiText.Get("ColAbruptChangeShare"),
            "Mean Stable Spell" => UiText.Get("ColMeanStableSpell"),
            "Max Stable Spell" => UiText.Get("ColMaxStableSpell"),
            "Uncertain Spells" => UiText.Get("ColUncertainSpells"),
            "Large Anomaly Share" => UiText.Get("ColLargeAnomalyShare"),
            "Comfort days" => UiText.Get("ColComfortDays"),
            "Matched comfort days" => UiText.Get("ColMatchedComfortDays"),
            "Eligible Years" => UiText.Get("ColEligibleYears"),
            "Expected Years" => UiText.Get("ColExpectedYears"),
            "Valid Days" => UiText.Get("ColValidDays"),
            "Expected Days" => UiText.Get("ColExpectedDays"),
            "Matched Days" => UiText.Get("ColMatchedDays"),
            "Consecutive Pairs" => UiText.Get("ColConsecutivePairs"),
            "Distance" => UiText.Get("ColDistance"),
            "Comparable" => UiText.Get("ColComparable"),
            "Status" => UiText.Get("ColStatus"),
            "Weighted Score" => UiText.Get("ColWeightedScore"),
            "Pareto Optimal" => UiText.Get("ColParetoOptimal"),
            "Passed Constraints" => UiText.Get("ColPassedConstraints"),
            "Variable" => UiText.Get("ColVariable"),
            "Unit" => UiText.Get("ColUnit"),
            "Matched Pairs" => UiText.Get("ColMatchedPairs"),
            "Expected Pairs" => UiText.Get("ColExpectedPairs"),
            "Mean Bias" => UiText.Get("ColMeanBias"),
            "MAE" => UiText.Get("ColMae"),
            "P10 Diff" => UiText.Get("ColP10Diff"),
            "Median Diff" => UiText.Get("ColMedianDiff"),
            "P90 Diff" => UiText.Get("ColP90Diff"),
            "Bias CI Low 95%" => UiText.Get("ColBiasCiLow"),
            "Bias CI High 95%" => UiText.Get("ColBiasCiHigh"),
            "Record high" => UiText.Get("ColRecordHigh"),
            "Record low" => UiText.Get("ColRecordLow"),
            "Heaviest daily precipitation" => UiText.Get("ColHeaviestDailyPrecip"),
            "Reference" => UiText.Get("ColReference"),
            "Selected city" => UiText.Get("ColSelectedCity"),
            "Difference" => UiText.Get("ColDifference"),
            "Share of squared distance" => UiText.Get("ColShareSqDistance"),
            "Value" => UiText.Get("ColValue"),
            "Score" => UiText.Get("ColScore"),
            _ => column.Header
        };
        return string.IsNullOrEmpty(column.Unit) ? label : $"{label} ({column.Unit})";
    }

    private static string FeatureLabelKey(SimilarityFeatureKind feature) => feature switch
    {
        SimilarityFeatureKind.MinTemp => "FeatMinTemp",
        SimilarityFeatureKind.MeanTemp => "FeatMeanTemp",
        SimilarityFeatureKind.MaxTemp => "FeatMaxTemp",
        SimilarityFeatureKind.TempSpread => "FeatTempSpread",
        SimilarityFeatureKind.Rain => "Rain",
        SimilarityFeatureKind.Snow => "Snowfall",
        SimilarityFeatureKind.Clear => "FeatClearSkyShare",
        SimilarityFeatureKind.InterannualSd => "FeatInterannualSd",
        SimilarityFeatureKind.DayToDayChange => "FeatDayToDayChange",
        SimilarityFeatureKind.Humidity => "Humidity",
        SimilarityFeatureKind.WindSpeed => "WindSpeed",
        SimilarityFeatureKind.Sunshine => "FeatSunshineDuration",
        _ => "Metric"
    };

    private static string FeatureLabel(SimilarityFeatureKind feature) => UiText.Get(FeatureLabelKey(feature));
}

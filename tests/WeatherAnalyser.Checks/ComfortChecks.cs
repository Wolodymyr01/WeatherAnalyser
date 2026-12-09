using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WeatherAnalyser;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static ComfortProfile ComfortFixtureProfile(ComfortWindowMode mode = ComfortWindowMode.EveryHour) =>
        new(new("8b2f6d5f-b32d-450d-8710-72f6ec325191"), "Afternoon", new(new(12, 0), new(14, 0)), mode, 50,
        [
            Level("Ideal", "01", 18, 27), Level("Good", "02", 14, 35),
            Level("Moderate", "03", 10, null), Level("Tolerable", "04", 5, null)
        ]);

    private static ComfortLevel Level(string label, string suffix, double low, double? high) =>
        new(new Guid("00000000-0000-0000-0000-0000000000" + suffix), label,
            [new([new(ComfortVariable.Temperature, low, high)])]);

    private static void ComfortCoreChecks()
    {
        var range = new YearRange(2024, 2024);
        var profile = ComfortFixtureProfile();
        var history = Fixture(London, range, utc => Sample(utc) with
        {
            Temperature = utc == Utc(2024, 1, 1, 12) ? 18 : utc == Utc(2024, 1, 1, 13) ? 33 :
                utc == Utc(2024, 1, 2, 12) ? float.NaN : 27
        });
        ComfortCity Evaluate(ComfortProfile value) => Comfort.Evaluate(history, range, value, (_, _) => null);
        var every = Evaluate(profile);
        Equal<int?>(2, every.Days[0].LevelNumber, "Every hour qualifies only for good");
        Equal<int?>(1, Evaluate(profile with { Mode = ComfortWindowMode.Fraction }).Days[0].LevelNumber,
            "Exactly half the hours qualifies for ideal");
        Equal<int?>(1, Evaluate(profile with { Mode = ComfortWindowMode.AnyHour }).Days[0].LevelNumber,
            "Best matching tier wins");
        Equal<int?>(null, every.Days[1].LevelNumber, "Incomplete hours cannot qualify");
        Equal(2, every.Days[1].ExpectedHours, "Expected and valid coverage are distinct");
        Equal(1, every.Days[1].ValidHours, "Missing sample excluded from valid coverage");
        Equal<int?>(1, every.Days[2].LevelNumber, "Inclusive upper threshold counts");
        Equal(366, every.Days.Length, "Leap day kept");
        True(!Comfort.Qualifies(every.Days[2], 2, false) && Comfort.Qualifies(every.Days[2], 2, true),
            "Exact and at-least tiers use separate counts");

        var and = new ComfortClause([new(ComfortVariable.Temperature, null, 20), new(ComfortVariable.Humidity, 70, null)]);
        var dry = new ComfortClause([new(ComfortVariable.Rain, 0, 0)]);
        var joint = profile with { Mode = ComfortWindowMode.AnyHour, Levels = [profile.Levels[0] with { Alternatives = [and] }] };
        ComfortCity Joint(ComfortProfile value, bool wrongGrid = false, float humidity = 80) => Comfort.Evaluate(history, range, value, (group, year) =>
        {
            var chunk = history.Chunks[year];
            var optional = OptionalFixture(history.City, group, chunk.StartUtc, chunk.EndUtc,
                (metric, time) => metric == WeatherMetric.Humidity && time == Utc(2024, 1, 1, 13) ? humidity : 30);
            return wrongGrid ? optional with { Dataset = optional.Dataset with { Latitude = 0 } } : optional;
        });
        var jointResult = Joint(joint);
        Equal<int?>(0, jointResult.Days[0].LevelNumber, "Matches at separate hours do not satisfy AND");
        var changedOptional = Joint(joint, humidity: 90);
        Equal(jointResult.SourceFingerprint, changedOptional.SourceFingerprint, "Changing humidity does not change the base source");
        True(jointResult.OptionalSources!.Single(source => source.UtcYear == 2024).Sha256 !=
            changedOptional.OptionalSources!.Single(source => source.UtcYear == 2024).Sha256,
            "Optional provenance identifies changed data even if the derived comfort result is unchanged");
        var dryHistory = Fixture(London, range, utc => Sample(utc) with { Rain = 0 });
        var or = joint with { Levels = [joint.Levels[0] with { Alternatives = [and, dry] }] };
        Equal<int?>(null, Comfort.Evaluate(dryHistory, range, or, (_, _) => null).Days[0].LevelNumber,
            "An OR branch cannot bypass missing data in a referenced variable");
        Equal<int?>(1, Comfort.Evaluate(dryHistory, range, or with { Levels = [or.Levels[0] with { Alternatives = [dry] }] },
            (_, _) => null).Days[0].LevelNumber, "Valid zero rainfall meets the inclusive range");
        Equal<int?>(null, Joint(joint, wrongGrid: true).Days[0].LevelNumber, "Incompatible optional grid rejected");
        Equal(WeatherGroup.HumidityAndWind, Comfort.RequiredGroups(joint).Single(), "Required groups reflect the rules");

        var overnight = profile with { Window = new(new(22, 0), new(3, 0)) };
        var warsaw = Comfort.Evaluate(Fixture(Warsaw, range), range, overnight, (_, _) => null);
        Equal(4, warsaw.Days.Single(day => day.Date == new DateOnly(2024, 3, 30)).ExpectedHours,
            "Spring gap changes an overnight window started the previous day");
        Equal(6, warsaw.Days.Single(day => day.Date == new DateOnly(2024, 10, 26)).ExpectedHours,
            "Both fall-back timestamps count");
        Equal(5, warsaw.Days[^1].ValidHours, "December window uses next year's cached UTC boundary");
        var fractional = Comfort.Evaluate(Fixture(Kolkata, range), range,
            profile with { Window = new(new(12, 15), new(12, 45)) }, (_, _) => null);
        Equal(1, fractional.Days[0].ExpectedHours, "Fractional offset samples use actual local time");

        var comparisonRange = new YearRange(2015, 2024);
        var first = new DateOnly(comparisonRange.First, 1, 1);
        var count = new DateOnly(comparisonRange.Last + 1, 1, 1).DayNumber - first.DayNumber;
        var days = Enumerable.Range(0, count).Select(i => first.AddDays(i)).ToArray();
        ComfortCity CitySeries(City city, Func<DateOnly, int?> tier) => new(city.Id, days.Select(date =>
        {
            var value = tier(date);
            return new ComfortDay(date, value, 2, value.HasValue ? 2 : 1);
        }).ToArray());
        var cities = new[]
        {
            CitySeries(Warsaw, day => day.Day == 1 ? null : day.Day < 22 ? 1 : 0),
            CitySeries(London, day => day.Day == 2 ? null : day.Day < 16 + day.Year % 2 ? 1 : 2),
            CitySeries(Oslo, _ => 0)
        };
        var result = new ComfortResult(profile, comparisonRange, cities);
        var january = ComfortComparison.Calendar(result, 1, false, false)[0];
        Equal(290, january.Cities[0].Matched, "City comparisons use identical valid dates");
        True(january.Cities[1].Difference < 0 && january.Cities[1].DifferenceLow.HasValue,
            "Paired comparison supplies deterministic intervals");
        Equal(january.Cities[1], ComfortComparison.Calendar(result, 1, false, false)[0].Cities[1], "Bootstrap is reproducible");
        Equal(ComfortIntervalStatus.ConstantOutcome, january.Cities[2].IntervalStatus, "Observed zero has a distinct interval explanation");
        var sparse = new[]
        {
            CitySeries(Warsaw, day => day.Month == 1 && day.Day == 1 ? day.Year % 2 : null),
            CitySeries(London, day => day.Month != 1 ? null : day.Year is 2017 or 2021
                ? (day.Day == 2 ? 1 : null) : day.Day == 1 ? 1 : null)
        };
        var interrupted = ComfortComparison.Calendar(result with { Cities = sparse }, 1, false, false)[0];
        Equal(8, interrupted.Cities[1].MatchedYears, "Only matched years contribute under interrupted coverage");
        Equal(8, interrupted.Cities[1].Matched, "Sparse years can supply one valid date each");
        Near(62.5, interrupted.Cities[1].Difference!.Value, "Paired bootstrap uses the same dates after skipping interior years");
        Equal(ComfortIntervalStatus.ConstantOutcome, interrupted.Cities[1].IntervalStatus,
            "Observed 100% is distinct from too few years");
        Equal(ComfortIntervalStatus.Available, interrupted.Cities[1].DifferenceIntervalStatus,
            "A constant marginal rate can still have a varying paired difference");
        True(interrupted.Cities[1].DifferenceLow is double left && double.IsFinite(left) &&
            interrupted.Cities[1].DifferenceHigh is double right && double.IsFinite(right), "Sparse paired draws have positive denominators");
        sparse[1] = CitySeries(London, day => day.Month == 1 && day.Day == 1 && day.Year >= 2018 ? 1 : null);
        var sevenYears = ComfortComparison.Calendar(result with { Cities = sparse }, 1, false, false)[0].Cities[1];
        Equal(7, sevenYears.MatchedYears, "Interrupted coverage can fall below the year minimum");
        Equal(ComfortIntervalStatus.TooFewYears, sevenYears.IntervalStatus, "Too few years explains an unavailable interval");
        var noDates = ComfortComparison.Calendar(result with { Cities =
            [sparse[0], CitySeries(Oslo, day => day.Month == 1 && day.Day == 2 ? 1 : null)] }, 1, false, false)[0].Cities[1];
        Equal(ComfortIntervalStatus.NoMatchedDays, noDates.IntervalStatus, "Disjoint dates are distinct from constant outcomes");
        var winter = ComfortComparison.Calendar(result, 1, false, true)[0];
        Equal(813, winter.Cities[0].Expected, "Winter keeps complete December–February seasons including leap days");

        var criteria = profile.Levels.Take(2).Select(level => new ComfortCriterion(level.Id, 1, 0, 100, true, null)).ToArray();
        var rows = ComfortComparison.Rank(result, criteria, Warsaw.Id);
        Equal(London.Id, rows[0].CityId, "Weighted ranking favours stronger combined shares");
        True(rows[0].Pareto && rows[1].Pareto && !rows[2].Pareto, "Pareto includes trade-offs and excludes the dominated city");
        Near(0, rows.Single(row => row.CityId == Warsaw.Id).Distance!.Value, "Reference has zero distance to itself");
        True(rows[0].Distance > 0 && rows[0].MonthlyDifferences?.Length == 12, "Similarity reports distinct monthly signatures");
        var filtered = ComfortComparison.Rank(result, [criteria[0], criteria[1] with { MinimumShare = 95 }], Warsaw.Id);
        Equal(ComfortRankStatus.Filtered, filtered.Single(row => row.CityId == Warsaw.Id).Status, "Hard filter excludes a city from ranking");
        True(!ComfortComparison.ValidCriteria(profile, criteria.Select(item => item with { Weight = 0 }).ToArray()),
            "Zero total weight is invalid");
        var competingCoverage = new[]
        {
            CitySeries(Warsaw, _ => 1),
            CitySeries(London, day => day.Day <= 4 ? null : 1),
            CitySeries(Oslo, day => day.Day is >= 5 and <= 8 ? null : 1)
        };
        var cohort = ComfortComparison.Rank(result with { Cities = competingCoverage }, criteria, Oslo.Id);
        Equal(ComfortRankStatus.NoCommonCoverage, cohort.Single(row => row.CityId == London.Id).Status,
            "Coverage exclusion protects an otherwise eligible reference");
        var kept = cohort.Where(row => row.Status == ComfortRankStatus.Ranked).ToArray();
        Equal(2, kept.Length, "Poor coverage overlap no longer makes every candidate unavailable");
        Equal(days.Length - comparisonRange.Count * 48, kept[0].MatchedDays, "Excluded city cannot change the denominator");
        Equal(kept[0].MatchedDays, kept[1].MatchedDays, "Remaining cities use one fair denominator");
        Equal(string.Join(",", cohort.Select(row => row.CityId)), string.Join(",", ComfortComparison.Rank(
            result with { Cities = competingCoverage.Reverse().ToArray() }, criteria, Oslo.Id).Select(row => row.CityId)),
            "Cohort selection is deterministic across cache order");
    }

    private static void ComfortFiles(string root)
    {
        Directory.CreateDirectory(root);
        var profile = ComfortFixtureProfile();
        var path = Path.Combine(root, "preference.weathercomfort");
        ComfortStore.Save(path, profile);
        var restored = ComfortStore.Read(path);
        Equal(profile.Id, restored.Id, "Profile ID round-trips");
        Equal(profile.Levels[2].Id, restored.Levels[2].Id, "Tier ID and ordering round-trip");
        Equal<double?>(null, restored.Levels[2].Alternatives[0].Rules[0].Maximum, "Open-ended bounds round-trip");
        var range = new YearRange(2024, 2024);
        var outcomes = Comfort.Evaluate(Fixture(Warsaw, range), range, restored, (_, _) => null);
        var snapshot = Path.Combine(root, "comparison.comfortresults");
        ComfortStore.SaveSnapshot(snapshot, new([Warsaw], new(restored, range, [outcomes])));
        Equal(outcomes.Days[0], ComfortStore.ReadSnapshot(snapshot).Result.Cities[0].Days[0], "Offline outcomes round-trip");
        var weather = ClimateAnalysis.Calculate(Fixture(Warsaw, range), range, new(default, default, true));
        var comfort = new ComfortResult(restored, range, [outcomes]);
        var comparison = new SavedAnalysis(range, range, new(default, default, true), [weather], 0, Warsaw.Id, 0,
            TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 1, 36,
            Comfort: comfort, ComfortSharesBaseSnapshot: true);
        var combined = Path.Combine(root, "comparison.weatheranalysis");
        AnalysisStore.Save(combined, comparison);
        True(AnalysisStore.Read(combined).Comfort is not null, "Compatible comfort results are embedded");
        AnalysisStore.Save(combined, comparison with { ComfortSharesBaseSnapshot = false });
        True(AnalysisStore.Read(combined).Comfort is null, "Matching metadata alone does not prove a shared base snapshot");
        AnalysisStore.Save(combined, comparison with { Comfort = comfort with { Range = new(2023, 2024) } });
        True(AnalysisStore.Read(combined).Comfort is null, "Different ranges cannot be saved together");
        AnalysisStore.Save(combined, comparison with { Comfort = comfort with
        {
            Cities = [outcomes with { Dataset = outcomes.Dataset! with { Longitude = 0 } }]
        } });
        True(AnalysisStore.Read(combined).Comfort is null, "Matching city IDs cannot override different grid provenance");
    }

    private static void CheckComfortDashboard(string root, string screenshots)
    {
        var cache = new WeatherCache(root);
        var range = new YearRange(2024, 2024);
        var cities = new[] { Warsaw, London, Lisbon, Oslo };
        foreach (var (city, index) in cities.Select((city, index) => (city, index)))
            foreach (var (year, chunk) in Fixture(city, range, utc => Sample(utc) with
            {
                Temperature = 8 + (utc / 86400 % 21) + index
            }).Chunks) cache.Store(city, year, chunk, 100);
        var window = new MainWindow(root, new UnexpectedArchive()) { Width = 1250, Height = 880, ShowInTaskbar = false };
        window.Show();
        try
        {
            ChooseCachedCitiesFromSearch(window);
            Control<ComboBox>(window, "Period").SelectedIndex = 2;
            Control<TextBox>(window, "FirstYear").Text = "2024";
            Control<TextBox>(window, "LastYear").Text = "2024";
            RaiseApplyYears(window);
            Pump(() => Control<Button>(window, "AnalyseButton").IsEnabled);
            Click(window, "AnalyseButton");
            Pump(() => Control<Button>(window, "SaveAnalysisButton").IsEnabled);
            Control<TabControl>(window, "DashboardTabs").SelectedItem = Control<TabItem>(window, "TravelComfortTab");
            Control<RadioButton>(window, "ComfortComparisonMode").IsChecked = true;
            window.SetComfortProfile(ComfortFixtureProfile());
            var editor = new ComfortProfileEditor(window, ComfortFixtureProfile());
            editor.Show();
            Snapshot(editor, Path.Combine(screenshots, "comfort-profile-editor-light.png"));
            editor.Close();
            Click(window, "ComfortRunButton");
            var chart = Control<ChartView>(window, "ComfortChart");
            Pump(() => chart.Model?.Series.Count == 4);
            Equal(100d, chart.Model!.YMax, "Comparison uses a fixed percentage scale");
            Snapshot(window, Path.Combine(screenshots, "comfort-comparison-light.png"));
            Click(window, "ThemeButton");
            window.Width = 1000;
            Snapshot(window, Path.Combine(screenshots, "comfort-comparison-dark.png"));
            var darkEditor = new ComfortProfileEditor(window, ComfortFixtureProfile());
            darkEditor.Show();
            Snapshot(darkEditor, Path.Combine(screenshots, "comfort-profile-editor-dark.png"));
            darkEditor.Close();
            Control<TabControl>(window, "DashboardTabs").SelectedItem = Control<TabItem>(window, "RankingsTab");
            Control<RadioButton>(window, "ComfortRankingMode").IsChecked = true;
            var criteria = Control<DataGrid>(window, "ComfortCriteriaTable");
            var item = criteria.Items[0];
            var weight = criteria.Columns[1];
            criteria.ScrollIntoView(item, weight);
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
            DependencyObject? cell = weight.GetCellContent(item);
            while (cell is not null and not DataGridCell) cell = VisualTreeHelper.GetParent(cell);
            True(cell is DataGridCell, "Editable weight cell is realized");
            ((DataGridCell)cell!).Focus();
            criteria.CurrentCell = new DataGridCellInfo(item, weight);
            True(criteria.BeginEdit(), "Ranking weights can be edited in the normal UI");
            ((TextBox)weight.GetCellContent(item)).Text = "2";
            True(criteria.CommitEdit(DataGridEditingUnit.Row, true), "Updated weight is committed");
            Click(window, "ComfortRankRun");
            var rankings = Control<DataGrid>(window, "ComfortRankTable");
            Pump(() => rankings.Items.Count == 4, () => Control<TextBlock>(window, "ComfortRankNotice").Text);
            var stale = Control<TextBlock>(window, "ComfortRankStale");
            var reference = Control<ComboBox>(window, "ComfortRankReference");
            reference.SelectedIndex = (reference.SelectedIndex + 1) % reference.Items.Count;
            Equal(Visibility.Visible, stale.Visibility, "Changing the reference marks displayed ranks as outdated");
            True(!rankings.IsEnabled, "Outdated ranking interactions are disabled");
            Snapshot(window, Path.Combine(screenshots, "comfort-ranking-stale-dark.png"));
            Click(window, "ComfortRankRun");
            Pump(() => stale.Visibility == Visibility.Collapsed && rankings.IsEnabled);
            Snapshot(window, Path.Combine(screenshots, "comfort-ranking-dark.png"));
            Click(window, "ThemeButton");
            Snapshot(window, Path.Combine(screenshots, "comfort-ranking-light.png"));
            Click(window, "WindowButton");
            Pump(() => Control<TextBlock>(window, "ComfortStatus").Text.Contains(UiText.Get("ComfortSeparateSnapshot")));
        }
        finally { window.Close(); }
        True(AnalysisStore.Read(Path.Combine(root, "last-analysis.weatheranalysis")).Comfort is null,
            "Recalculating the base comparison invalidates comfort embedding even with the same period and grid");
    }
}

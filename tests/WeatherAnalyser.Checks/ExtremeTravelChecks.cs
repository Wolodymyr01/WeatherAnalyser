using System.IO;
using System.Windows;
using System.Windows.Controls;
using WeatherAnalyser;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static void ExtremeAndTravelChecks()
    {
        var year = new YearRange(2024, 2024);
        var kolkata = Fixture(Kolkata, year, utc => Sample(utc) with { Precipitation = utc == Utc(2024, 1, 31, 19) ? 2 : 0 });
        var split = DailyWeatherSeries.Read(kolkata, new(2024, 1, 31), new(2024, 2, 1));
        Near(1, split.Days[0].Precipitation!.Value, "Previous-hour precipitation allocated before local midnight");
        Near(1, split.Days[1].Precipitation!.Value, "Precipitation conserved after local midnight");
        Equal(25, split.Days[0].PrecipitationCoverage.Valid, "Partial intervals each count in coverage");
        var warsaw = Fixture(Warsaw, year, utc => Sample(utc) with { Precipitation = utc == Utc(2024, 3, 31, 9) ? float.NaN : 0 });
        var spring = DailyWeatherSeries.Read(warsaw, new(2024, 3, 31), new(2024, 3, 31)).Days.Single();
        Equal(23, spring.TemperatureCoverage.Expected, "Spring local day has 23 expected observations");
        Equal(23, spring.PrecipitationCoverage.Present, "Missing variable does not remove its UTC timestamp");
        Equal(22, spring.PrecipitationCoverage.Valid, "Missing rain is visible in per-variable coverage");
        Equal<double?>(null, spring.Precipitation, "Missing precipitation is not a dry zero");
        var autumn = DailyWeatherSeries.Read(warsaw, new(2024, 10, 27), new(2024, 10, 27)).Days.Single();
        Equal(25, autumn.TemperatureCoverage.Valid, "Autumn keeps both repeated samples");
        Near(0, autumn.Precipitation!.Value, "Zero is a valid dry-day accumulation");

        var days = Dates(new(2023, 12, 27), new(2025, 1, 2)).Select(date =>
        {
            var heat = date >= new DateOnly(2023, 12, 28) && date <= new DateOnly(2024, 1, 2);
            var minimum = date.Month == 1 ? date.Day switch { 3 => 0, 4 => -1, 5 => 20, 6 => 21, _ => 5 } : 5;
            return ObservedDay(date, minimum, heat ? 31 : 30, heat ? 10 : date is { Month: 1, Day: >= 12 and <= 15 } ? 0 : 1);
        }).ToArray();
        var weather = new DailyWeather(Warsaw, null, days);
        var indices = ClimateExtremes.Calculate(weather, year, 30, 3);
        var annual = indices.Years.Single();
        Equal(366, annual.ExpectedDays, "Leap year has one additional expected day");
        Near(31, annual.Get(ExtremeMetric.TXx)!.Value, "Hottest daily maximum");
        Near(-1, annual.Get(ExtremeMetric.TNn)!.Value, "Coldest daily minimum");
        Near(1, annual.Get(ExtremeMetric.FrostDays)!.Value, "Zero is excluded by the strict frost rule");
        Near(1, annual.Get(ExtremeMetric.TropicalNights)!.Value, "20 degrees is not a tropical night");
        Near(4, annual.Get(ExtremeMetric.CDD)!.Value, "Exactly one millimetre breaks a dry spell");
        Near(10, annual.Get(ExtremeMetric.Rx1day)!.Value, "Daily precipitation maximum");
        Near(50, annual.Get(ExtremeMetric.Rx5day)!.Value, "Five-day amount uses the year of its fifth day");
        Near(2, annual.Get(ExtremeMetric.HeatwaveDays)!.Value, "Cross-year heatwave days count in their own year");
        Equal(6, indices.Events.Single(item => item.Kind == ExtremeEventKind.Heatwave).Days, "Event retains its full cross-year length");
        var interrupted = days.Select(day => day.Date == new DateOnly(2024, 1, 13) ? day with { Precipitation = null } : day).ToArray();
        var uncertain = ClimateExtremes.Calculate(weather with { Days = interrupted }, year, 30, 3);
        Equal<double?>(null, uncertain.Years[0].Get(ExtremeMetric.CDD), "Missing data cannot imply a complete annual dry-spell maximum");
        True(uncertain.Events.Any(item => item.Kind == ExtremeEventKind.Dry && item.StartUncertain), "Gaps censor spell boundaries");
        ExtremeFitChecks();
        TravelChecks();
    }

    private static void ExtremeFitChecks()
    {
        const int count = 36;
        var annual = Enumerable.Range(0, count).Select(i =>
        {
            var values = new double?[Enum.GetValues<ExtremeMetric>().Length];
            values[(int)ExtremeMetric.TXx] = 28 - 2 * Math.Log(-Math.Log((i + .5) / count));
            return new ExtremeAnnual(1990 + i, values, 365, 365, 365, 365);
        }).ToArray();
        var empty = new DailyWeather(Warsaw, null, []);
        var fit = ExtremeValue.Calculate(empty, new(annual, []), ExtremeMetric.TXx, ExtremeFitMethod.Gev);
        Equal(ExtremeFitStatus.Available, fit.Status, "Known Gumbel-shaped annual quantiles support a GEV fit");
        var decade = fit.Levels.Single(level => level.Years == 10);
        True(decade.Estimate is > 30 and < 35 && decade.Low < decade.Estimate && decade.High > decade.Estimate,
            "GEV estimate and uncertainty plausibly recover the known tail");
        True(fit.Levels.Single(level => level.Years == 20).Estimate is null, "Extrapolation cap blocks the unsupported horizon");
        Equal(ExtremeFitStatus.TooFewSamples, ExtremeValue.Calculate(empty, new(annual[..20], []),
            ExtremeMetric.TXx, ExtremeFitMethod.Gev).Status, "Small samples withhold fitted levels");
        var constant = annual.Select(item =>
        {
            var values = item.Values.ToArray();
            values[(int)ExtremeMetric.TXx] = 30;
            return item with { Values = values };
        }).ToArray();
        Equal(ExtremeFitStatus.Unstable, ExtremeValue.Calculate(empty, new(constant, []), ExtremeMetric.TXx,
            ExtremeFitMethod.Gev).Status, "Constant annual maxima are rejected");

        var range = new YearRange(1986, 2025);
        var random = new Random(52125);
        var days = Dates(new(range.First, 1, 1), new(range.Last, 12, 31)).Select((date, i) => ObservedDay(date, 5, 20,
            i % 11 is 2 or 3 ? 1 - 5 * Math.Log(1 - random.NextDouble()) : 0)).ToArray();
        var wet = new DailyWeather(Warsaw, null, days);
        var gpd = ExtremeValue.Calculate(wet, ClimateExtremes.Calculate(wet, range, 30, 3), ExtremeMetric.Rx1day, ExtremeFitMethod.Gpd);
        Equal(3, gpd.Thresholds.Length, "GPD reports threshold sensitivity");
        True(gpd.Samples >= ExtremeValue.MinimumClusters && gpd.Samples < days.Count(day => day.Precipitation > gpd.Thresholds[1].Value),
            "Cluster counts remove dependent peaks");
        Equal(ExtremeFitStatus.Available, gpd.Status, "Synthetic exponential excesses support the threshold model");
        True(gpd.Levels.Any(level => level.Estimate.HasValue && level.Low.HasValue && level.High.HasValue), "GPD publishes uncertainty");
        var horizon = gpd.Levels.Last(level => level.Estimate.HasValue);
        Equal(horizon.Years, gpd.Sensitivity!.Years, "Sensitivity assesses the longest published horizon");
        Near(horizon.Estimate!.Value, gpd.Thresholds.Single(item => item.Percentile == .95).ReturnLevel!.Value,
            "Sensitivity table reproduces the primary estimate at the same horizon");
        var alternatives = gpd.Thresholds.Where(item => item.Percentile != .95).Select(item => item.ReturnLevel).ToArray();
        Equal(alternatives.Any(level => level < horizon.Low || level > horizon.High) ? ThresholdSensitivity.OutsideInterval :
            alternatives.Any(level => level is null) ? ThresholdSensitivity.Inconclusive : ThresholdSensitivity.WithinInterval,
            gpd.Sensitivity.Status, "Sensitivity is judged in return-level units against the main interval");

        GpdBoundaryChecks();
    }

    private static void GpdBoundaryChecks()
    {
        var before = new DateOnly(2020, 12, 31);
        var first = new DateOnly(2021, 1, 1);
        var second = new DateOnly(2021, 1, 5);
        var last = new DateOnly(2021, 12, 31);
        var gap = new DateOnly(2022, 1, 2);
        var days = Dates(before.AddDays(-5), last.AddDays(5)).Select(date =>
            ObservedDay(date, 0, date == before ? 8 : date == first ? 12 : date == second ? 10 : date == last ? 11 : 0, 0)).ToArray();
        var weather = new DailyWeather(Warsaw, null, days);
        var annual = ClimateExtremes.Calculate(weather, new(2021, 2021), 30, 3);
        ExtremeThreshold Fit(WeatherDay[] observations) =>
            ExtremeValue.Calculate(weather with { Days = observations }, annual, ExtremeMetric.TXx,
                ExtremeFitMethod.Gpd).Thresholds.Single(item => item.Percentile == .95);
        var full = Fit(days);
        Near(0, full.Value, "Observations outside eligible years do not set the threshold");
        Equal(3, full.Clusters, "Adjacent years confirm peaks and exactly three quiet days separate clusters");
        Equal(2, Fit(days.Where(day => day.Date <= last).ToArray()).Clusters, "End cluster requires observed confirmation");
        Equal(2, Fit(days.Select(day => day.Date == gap ? day with { Maximum = null } : day).ToArray()).Clusters,
            "A missing external day breaks confirmation");
        Equal(2, Fit(days.Select(day => day.Date == before ? day with { Maximum = 20 } : day).ToArray()).Clusters,
            "A cluster whose maximum precedes the eligible year is excluded");
        Equal(2, Fit(days.Where(day => day.Date >= first).ToArray()).Clusters, "Missing leading context cannot confirm the first cluster");
    }

    private static void TravelChecks()
    {
        var profile = ComfortFixtureProfile();
        var range = new YearRange(2008, 2020);
        var dates = Dates(new(range.First, 1, 1), new(2021, 1, 4)).ToArray();
        var weather = new DailyWeather(Warsaw, null, dates.Select(date => ObservedDay(date, 15, 25,
            date == new DateOnly(2020, 1, 1) ? 10 : 0)).ToArray());
        var comfort = new ComfortCity(Warsaw.Id, dates.Select(date => new ComfortDay(date,
            date == new DateOnly(2017, 1, 2) ? null : 1, 24, 24)).ToArray());
        var settings = new TravelSettings(2, new(2000, 12, 31), new(2000, 1, 1), 2, 2, new(10, 0));
        var result = TravelPlanner.Calculate(range, profile, settings, [(weather, comfort)]);
        Equal(2, result.Candidates.Length, "Wrapped calendar searches include December and January starts");
        var december = result.Candidates[0];
        var january = result.Candidates[1];
        Equal(13, december.Eligible, "Ending-year buffer makes the final December trip eligible");
        Equal(12, january.Eligible, "Interrupted trip counts as missing");
        Equal(13, december.Matched, "January coverage cannot remove another departure date's eligible years");
        Equal(12, january.Matched, "Only the interrupted January trip is excluded");
        Equal(12, december.Successes, "December trip includes heavy rain from the following year");
        Equal(11, january.Successes, "Exactly the rain threshold counts against the joint rule");
        var clipped = TravelPlanner.Calculate(range, profile, settings,
            [(weather with { Days = weather.Days[..^4] }, comfort with { Days = comfort.Days[..^4] })]);
        Equal(12, clipped.Candidates[0].Eligible, "Trip extending beyond the archive is ineligible");
        var leap = TravelPlanner.Calculate(range, profile, settings with
        {
            FirstStart = new(2000, 2, 28), LastStart = new(2000, 3, 1)
        }, [(weather, comfort)]);
        Equal(4, leap.Candidates.Single(item => item.LeapOnly).Matched, "February 29 compares across leap years only");
        Equal(13, leap.Candidates.First(item => !item.LeapOnly).Matched, "Other dates retain the regular cohort");
        var longTrip = TravelPlanner.Calculate(new(2008, 2010), profile, settings with
        {
            Length = 400, LastStart = settings.FirstStart
        }, [(weather, comfort)]);
        Equal(3, longTrip.Candidates.Single().Matched, "Trip duration can exceed a calendar year");
        var summerGaps = comfort.Days.Select(day => day.Date.Month == 7 &&
            day.Date.Year is >= 2008 and <= 2018 && day.Date.Day == day.Date.Year - 2007
            ? day with { LevelNumber = null } : day).ToArray();
        var secondCityGaps = comfort.Days.Select(day => day.Date == new DateOnly(2020, 7, 1)
            ? day with { LevelNumber = null } : day).ToArray();
        var broad = TravelPlanner.Calculate(range, profile, settings with
        {
            Length = 1, MinimumComfortDays = 1, FirstStart = new(2000, 1, 1), LastStart = new(2000, 7, 11)
        }, [(weather, comfort with { Days = summerGaps }), (weather with { City = London }, new(London.Id, secondCityGaps))]);
        var winter = broad.Candidates.Where(item => item.Start.Month == 1 && item.Start.Day == 1).ToArray();
        True(winter.All(item => item.Matched == 13 && item.Percent.HasValue),
            "Scattered losses across many July dates do not suppress a supported January comparison");
        var july = broad.Candidates.Where(item => item.Start.Month == 7 && item.Start.Day == 1).ToArray();
        True(july.All(item => item.Eligible == 12 && item.Matched == 11 && item.Percent.HasValue),
            "Cities share the same date-specific years when both pass the minimum coverage");
        var tooSparse = TravelPlanner.Calculate(range, profile, settings with { Length = 1, MinimumComfortDays = 1,
            FirstStart = new(2000, 7, 1), LastStart = new(2000, 7, 1) },
            [(weather, comfort with { Days = summerGaps }), (weather with { City = London }, new(London.Id,
                comfort.Days.Select(day => day.Date is { Month: 7, Day: 1, Year: <= 2012 } ? day with { LevelNumber = null } : day).ToArray()))]);
        True(tooSparse.Candidates[0].Percent.HasValue && tooSparse.Candidates[1].Percent is null,
            "An individually under-covered city does not suppress the same date for another city");
        TravelPairwiseUncertaintyChecks();
    }

    private static void TravelPairwiseUncertaintyChecks()
    {
        var range = new YearRange(2005, 2024); // 20 consecutive years -> circular 2-year block bootstrap
        var profile = ComfortFixtureProfile();
        var allDates = Dates(new(2005, 1, 1), new(2025, 1, 10)).ToArray();

        // Construct correlated overlapping windows in June (June 1-7 vs June 2-8) + clearly worse city in June + Dec 28 cross-year
        var warsawWeather = new DailyWeather(Warsaw, DatasetIdentity.OpenMeteoEra5(Warsaw.Latitude, Warsaw.Longitude, 100),
            allDates.Select(d => ObservedDay(d, 14, 24, 0)).ToArray());
        var warsawComfort = new ComfortCity(Warsaw.Id, allDates.Select(d =>
        {
            // June 1-7 succeeds in 16/20 years (all except y%5==0); June 2-8 succeeds in 15/20 years (same years minus 2006)
            // -> strongly correlated overlapping windows with tiny 5pp difference (Indistinguishable!)
            int? level = 1;
            if (d.Month == 6 && d.Year % 5 == 0) level = 0;
            if (d == new DateOnly(2006, 6, 8)) level = 0;
            // Missing data in 2010 Dec 30 for cross-year gap check
            if (d == new DateOnly(2010, 12, 30)) level = null;
            return new ComfortDay(d, level, 24, level.HasValue ? 24 : 0);
        }).ToArray(), warsawWeather.Dataset);

        var osloWeather = new DailyWeather(Oslo, DatasetIdentity.OpenMeteoEra5(Oslo.Latitude, Oslo.Longitude, 50),
            allDates.Select(d => ObservedDay(d, 8, 16, 0)).ToArray());
        var osloComfort = new ComfortCity(Oslo.Id, allDates.Select(d =>
        {
            // Oslo succeeds in only 4/20 years in June (y%5==1) -> clearly worse than Warsaw (80% vs 20%)
            int? level = d.Month == 6 && d.Year % 5 != 1 ? 0 : 1;
            return new ComfortDay(d, level, 24, 24);
        }).ToArray(), osloWeather.Dataset);

        var juneSettings = new TravelSettings(7, new(2000, 6, 1), new(2000, 6, 2), 1, 7);
        var juneResult = TravelPlanner.Calculate(range, profile, juneSettings, [(warsawWeather, warsawComfort), (osloWeather, osloComfort)]);
        True(juneResult.ShortlistComparisons is { Length: >= 1 }, "TravelResult computes shortlist pairwise comparisons");

        // 1. Correlated overlapping windows (June 1 vs June 2 in Warsaw): 80% vs 75% -> Indistinguishable with 2-year blocks
        var overlapCmp = TravelPlanner.ComparePair(juneResult, Warsaw.Id, new(2000, 6, 1), Warsaw.Id, new(2000, 6, 2));
        Equal(20, overlapCmp.SharedYears, "Overlapping windows share all 20 years");
        Equal(2, overlapCmp.BlockYears, "20 consecutive shared years use circular 2-year block bootstrap");
        Equal(TravelPlanner.BootstrapSeed, overlapCmp.BootstrapSeed, "Pairwise comparison records exact bootstrap seed");
        Equal(TravelPlanner.BootstrapDraws, overlapCmp.BootstrapDraws, "Pairwise comparison records exact draw count");
        Equal(TravelComparisonStatus.Indistinguishable, overlapCmp.Status,
            "Strongly correlated overlapping windows with 5pp gap are statistically indistinguishable");
        True(overlapCmp.Low95 <= 0 && overlapCmp.High95 >= 0, "Indistinguishable 95% paired CI brackets 0");

        // Determinism check
        var overlapRepeat = TravelPlanner.ComparePair(juneResult, Warsaw.Id, new(2000, 6, 1), Warsaw.Id, new(2000, 6, 2));
        Equal(overlapCmp, overlapRepeat, "Pairwise travel comparison is bit-for-bit deterministic");

        // 2. Clearly worse city on exact same shared years (Oslo 20% vs Warsaw 80%) -> Worse with CI strictly < 0
        var cityCmp = TravelPlanner.ComparePair(juneResult, Warsaw.Id, new(2000, 6, 1), Oslo.Id, new(2000, 6, 1));
        Equal(20, cityCmp.SharedYears, "City comparison uses exact 20 shared years");
        Equal(TravelComparisonStatus.Worse, cityCmp.Status, "Oslo (20%) is statistically worse than Warsaw (80%)");
        True(cityCmp.High95 < 0, "Significantly worse candidate has paired 95% CI strictly below 0");

        // 3. Leap day Feb 29 (only 5 leap years in 2005-2024 < 8 min interval years) -> InsufficientEvidence
        var leapSettings = new TravelSettings(5, new(2000, 2, 28), new(2000, 2, 29), 1, 5);
        var leapResult = TravelPlanner.Calculate(range, profile, leapSettings, [(warsawWeather, warsawComfort)]);
        var leapCmp = TravelPlanner.ComparePair(leapResult, Warsaw.Id, new(2000, 2, 28), Warsaw.Id, new(2000, 2, 29));
        Equal(5, leapCmp.SharedYears, "Feb 29 comparison shares only the 5 leap years");
        Equal(TravelComparisonStatus.InsufficientEvidence, leapCmp.Status,
            "Leap-day comparison with < 8 shared years reports InsufficientEvidence");
        Equal(null, leapCmp.Low95, "InsufficientEvidence omits CI rather than fabricating precision");

        // 4. Cross-year trip (Dec 28 -> Jan 3) with missing Dec 30 in 2010 preserves 19/20 eligible/shared denominator
        var crossSettings = new TravelSettings(7, new(2000, 12, 28), new(2000, 12, 28), 1, 7);
        var crossResult = TravelPlanner.Calculate(range, profile, crossSettings, [(warsawWeather, warsawComfort), (osloWeather, osloComfort)]);
        var crossCmp = TravelPlanner.ComparePair(crossResult, Warsaw.Id, new(2000, 12, 28), Oslo.Id, new(2000, 12, 28));
        Equal(19, crossCmp.SharedYears, "Cross-year missing day excludes 2010 from shared denominator");
        Equal(19, crossCmp.ReferenceEligibleYears, "Reference eligible denominator discloses 19 years");
        Equal(20, crossCmp.CandidateEligibleYears, "Candidate eligible denominator discloses 20 years");

        // 5. Export table preserves denominators, CI, seed, and draws
        var names = new Dictionary<int, string> { [Warsaw.Id] = Warsaw.Location, [Oslo.Id] = Oslo.Location };
        var exportTable = TabularExport.BuildTravelPairwiseTable([overlapCmp, cityCmp], names);
        Equal(2, exportTable.Rows.Count, "Travel pairwise export table contains all comparisons");
        Equal(16, exportTable.Columns.Count, "Travel pairwise export table includes denominators, CI, block, seed, draws, and status");
    }

    private static IEnumerable<DateOnly> Dates(DateOnly first, DateOnly last) =>
        Enumerable.Range(0, last.DayNumber - first.DayNumber + 1).Select(first.AddDays);

    private static WeatherDay ObservedDay(DateOnly date, double minimum, double maximum, double precipitation) =>
        new(date, minimum, maximum, precipitation, new(24, 24, 24), new(24, 24, 24));

    private static void CheckExtremeTravelDashboard(string root, string screenshots)
    {
        var cache = new WeatherCache(root);
        var range = new YearRange(2020, 2024);
        foreach (var city in new[] { Warsaw, London, Lisbon, Oslo })
            foreach (var (year, chunk) in Fixture(city, range, utc => Sample(utc) with
            {
                Temperature = 9 + (utc / 86400 + city.Id) % 19 + (DateTimeOffset.FromUnixTimeSeconds(utc).Year + city.Id) % 4,
                Precipitation = utc / 86400 % 6 == 0 ? 2 : 0
            }).Chunks) cache.Store(city, year, chunk, 100);
        var window = new MainWindow(root, new UnexpectedArchive()) { Width = 1250, Height = 880, ShowInTaskbar = false };
        window.Show();
        try
        {
            ChooseCachedCitiesFromSearch(window);
            Control<ComboBox>(window, "Period").SelectedIndex = 2;
            Control<TextBox>(window, "FirstYear").Text = "2020";
            Control<TextBox>(window, "LastYear").Text = "2024";
            RaiseApplyYears(window);
            var tabs = Control<TabControl>(window, "DashboardTabs");
            tabs.SelectedItem = Control<TabItem>(window, "RiskTab");
            Control<RadioButton>(window, "RiskExtremesMode").IsChecked = true;
            Click(window, "ExtremeRunButton");
            var chart = Control<ChartView>(window, "ExtremeChart");
            Pump(() => chart.Model?.Series.Count == 4, () => Control<TextBlock>(window, "ExtremeStatus").Text);
            Equal(5, Control<DataGrid>(window, "ExtremeTable").Items.Count, "Annual table follows the requested chronological period");
            Snapshot(window, Path.Combine(screenshots, "extremes-light.png"));
            Control<Expander>(window, "ExtremeFitPanel").IsExpanded = true;
            Click(window, "ExtremeFitRunButton");
            Pump(() => Control<TextBlock>(window, "ExtremeFitStatus").Text.Contains(UiText.Get("ExtremeFitTooFewSamples")));
            Equal(4, Control<DataGrid>(window, "ExtremeReturnTable").Items.Count, "Short data still show empirical rows");
            Control<ComboBox>(window, "ExtremeFitMethodPicker").SelectedIndex = 1;
            Click(window, "ExtremeFitRunButton");
            Pump(() => Control<TextBlock>(window, "ExtremeFitStatus").Text.Contains(UiText.Get("ExtremeGpdIntervalNote")));
            Control<Expander>(window, "ExtremeFitPanel").BringIntoView();
            Click(window, "ThemeButton");
            Snapshot(window, Path.Combine(screenshots, "extremes-dark.png"));
            window.SetComfortProfile(ComfortFixtureProfile());
            tabs.SelectedItem = Control<TabItem>(window, "TravelComfortTab");
            Control<RadioButton>(window, "TravelPlannerMode").IsChecked = true;
            Click(window, "TravelUseComfortButton");
            Control<TextBox>(window, "TravelFirstStart").Text = "06-01";
            Control<TextBox>(window, "TravelLastStart").Text = "06-10";
            Click(window, "TravelRunButton");
            var ranks = Control<DataGrid>(window, "TravelRankTable");
            Pump(() => ranks.Items.Count == 40, () => Control<TextBlock>(window, "TravelStatus").Text);
            True(Control<Button>(window, "ExportAnalysisButton").IsEnabled, "Travel-only results enable export");
            var export = window.CaptureExportContext();
            Equal("travel", export.ResultManifest?.ManifestKind, "Travel-only export owns its manifest");
            Equal(new YearRange(2020, 2024), export.ResultManifest?.AvailableRange, "Travel export retains its actual starting years");
            Equal(40, export.DisplayedTables?.Single().Rows.Count, "Travel export captures the ranked table");
            Equal(100d, Control<ChartView>(window, "TravelChart").Model!.YMax, "Travel uses a common percentage scale");
            Snapshot(window, Path.Combine(screenshots, "travel-planner-dark.png"));
            window.Width = 1000;
            Click(window, "ThemeButton");
            Snapshot(window, Path.Combine(screenshots, "travel-planner-light.png"));
            Control<RadioButton>(window, "TravelCalendarView").IsChecked = true;
            Equal(Visibility.Visible, Control<FrameworkElement>(window, "TravelCalendarPanel").Visibility,
                "The chronological view is reachable from ranked starts");
            Snapshot(window, Path.Combine(screenshots, "travel-chronology-light.png"));
            Control<TextBox>(window, "TravelLength").Text = "8";
            True(!ranks.IsEnabled, "Changing the trip disables stale rankings");
        }
        finally { window.Close(); }
    }
}

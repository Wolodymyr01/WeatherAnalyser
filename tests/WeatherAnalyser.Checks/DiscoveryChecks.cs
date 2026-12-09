using System.IO;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static void ClimateDiscoveryAndPassportChecks(string root)
    {
        Directory.CreateDirectory(root);
        var range = new YearRange(2021, 2025);
        var window = new LocalWindow(new(17, 0), new(19, 0));

        // Build 3 distinct synthetic cities:
        // Warsaw: temperate (Winter 0 C, Summer 20 C, Rain 40 mm/mo, Clear 50%)
        // Lisbon: warm/dry (Winter 12 C, Summer 26 C, Rain 15 mm/mo, Clear 80%)
        // Oslo: cool/wet (Winter -5 C, Summer 15 C, Rain 80 mm/mo, Clear 35%)
        // ExtremeOutlier: scorching desert (Winter 25 C, Summer 42 C, Rain 0 mm/mo, Clear 95%)
        var warsawClimate = SyntheticSeasonalClimate(Warsaw, range, 0, 20, 40, 50);
        var lisbonClimate = SyntheticSeasonalClimate(Lisbon, range, 12, 26, 15, 80);
        var osloClimate = SyntheticSeasonalClimate(Oslo, range, -5, 15, 80, 35);
        var outlierCity = new City(9100, "SaharaRef", null, "Testland", "TL", 25, 10, "UTC");
        var outlierClimate = SyntheticSeasonalClimate(outlierCity, range, 25, 42, 0, 95);

        BulkRankingCity ToBulk(ClimateCity c) => new(c.City, true, c.Months.Select(MonthlyRankingAggregate.From).ToArray(), c.Dataset, false, c.SourceFingerprint);
        var warsawBulk = ToBulk(warsawClimate);
        var lisbonBulk = ToBulk(lisbonClimate);
        var osloBulk = ToBulk(osloClimate);
        var outlierBulk = ToBulk(outlierClimate);
        var incompleteBulk = new BulkRankingCity(London, false, null, null, false);

        // 1. #59 ClimateSimilarity: identical = 0, fixed physical scale invariance, missing exclusion, export
        var analoguesBase = ClimateSimilarity.FindAnalogues(warsawBulk, [warsawBulk, lisbonBulk, osloBulk, incompleteBulk], range);
        Equal(0.0, analoguesBase.Matches[0].Distance, "Identical reference city has distance 0.0");
        Equal(Warsaw.Id, analoguesBase.Matches[0].City.Id, "Reference city ranks #1");
        Equal(1, analoguesBase.Matches[0].Rank, "Reference city rank is 1");
        var incMatch = analoguesBase.Matches.Single(m => m.City.Id == London.Id);
        True(!incMatch.IsComparable && incMatch.Rank is null, "Incomplete city is marked noncomparable with null rank");

        // Adding extreme outlier MUST NOT change distance between Warsaw and Lisbon (fixed physical scales!)
        var analoguesWithOutlier = ClimateSimilarity.FindAnalogues(warsawBulk, [warsawBulk, lisbonBulk, osloBulk, outlierBulk], range);
        var dBase = analoguesBase.Matches.Single(m => m.City.Id == Lisbon.Id).Distance!.Value;
        var dWithOutlier = analoguesWithOutlier.Matches.Single(m => m.City.Id == Lisbon.Id).Distance!.Value;
        True(Math.Abs(dBase - dWithOutlier) < 1e-12, "Fixed physical scales keep pairwise distance invariant when extreme outlier is added");
        True(analoguesWithOutlier.Matches.Single(m => m.City.Id == Lisbon.Id).Contributions.Sum(c => c.ContributionSharePercent) is > 99.9 and < 100.1,
            "Per-feature contribution shares sum to 100%");

        var analoguesCsv = Path.Combine(root, "analogues.csv");
        ExportPipeline.Default.Execute(analoguesCsv, ExportScope.CurrentView, ExportFormat.Csv,
            new ExportContext("analogues", Analogues: analoguesBase));
        Equal(4, TabularExport.ReadCsv(analoguesCsv).Rows.Count, "Climate analogues export emits all matches");

        // 2. #60 ClimatePassport: exact parity with Core results, unavailable optional groups disclosed without redownload
        var stability = ClimateStability.Calculate(warsawClimate, range);
        var annualTrend = ClimateTrends.Calculate(warsawClimate, range, new TrendSettings(TemperatureMeasure.Mean, ClimateSeason.Annual, null, 3));
        var passport = ClimatePassport.Build(warsawClimate, range, window,
            optional: null,
            trendsBySeason: new Dictionary<ClimateSeason, CityTrend> { [ClimateSeason.Annual] = annualTrend },
            stability: stability);
        Equal(5, passport.Seasons.Length, "Passport covers Annual + 4 seasons");
        Equal(2, passport.UnavailableOptionalGroups.Length, "Passport explicitly discloses uncached optional groups");
        Equal(stability.Annual.InterannualSdC, passport.Seasons.Single(s => s.Season == ClimateSeason.Annual).InterannualSdC,
            "Passport stability matches shared Core ClimateStability exactly");
        True(Math.Abs(passport.Seasons.Single(s => s.Season == ClimateSeason.Summer).MeanTempC!.Value - 20.0) < 1e-9,
            "Passport summer mean temperature matches ClimateCity exactly");

        var passportCsv = Path.Combine(root, "passport.csv");
        ExportPipeline.Default.Execute(passportCsv, ExportScope.CurrentView, ExportFormat.Csv,
            new ExportContext("passport", Passports: [passport]));
        Equal(5, TabularExport.ReadCsv(passportCsv).Rows.Count, "Passport export emits 5 seasonal rows");

        // 3. #61 ClimateDiscovery: hard constraints, Pareto frontier, incompatible filters, weight sensitivity, export
        DiscoveryCriterion[] criteria =
        [
            new(DiscoveryCriterionKind.WinterMeanTemp, Weight: 1.0, LowBound: -5, HighBound: 15, HigherIsBetter: true),
            new(DiscoveryCriterionKind.SummerMeanTemp, Weight: 1.0, LowBound: 15, HighBound: 30, HigherIsBetter: false) // prefer cooler summers
        ];
        // Warsaw (Winter 0, Summer 20) vs Lisbon (Winter 12, Summer 26) vs Oslo (Winter -5, Summer 15):
        // All three sit on the Pareto frontier (tradeoff between warm winter and cool summer)!
        var disc = ClimateDiscovery.Rank([warsawBulk, lisbonBulk, osloBulk, incompleteBulk], range, [], criteria);
        Equal(3, disc.EligibleCount, "3 complete cities are eligible for discovery");
        Equal(3, disc.ParetoCount, "All 3 tradeoff cities sit on the Pareto frontier");
        True(disc.Candidates.Single(c => c.City.Id == London.Id) is { PassedConstraints: false, Rank: null },
            "Incomplete city fails discovery without hidden imputation");

        // Hard constraint excludes Oslo (WinterMeanTemp < -2 C)
        var constrained = ClimateDiscovery.Rank([warsawBulk, lisbonBulk, osloBulk], range,
            [new DiscoveryConstraint(DiscoveryCriterionKind.WinterMeanTemp, Minimum: -2.0)], criteria);
        Equal(2, constrained.EligibleCount, "Hard winter constraint excludes Oslo (-5 C)");
        True(!constrained.Candidates.Single(c => c.City.Id == Oslo.Id).PassedConstraints,
            "Oslo marked failed constraint with reason");

        // Incompatible hard constraints yield 0 eligible cleanly
        var emptyDisc = ClimateDiscovery.Rank([warsawBulk, lisbonBulk, osloBulk], range,
            [new DiscoveryConstraint(DiscoveryCriterionKind.WinterMeanTemp, Minimum: 30.0)], criteria);
        Equal(0, emptyDisc.EligibleCount, "Incompatible hard filter produces 0 eligible candidates");
        Equal(0, emptyDisc.ParetoCount, "Incompatible hard filter produces 0 Pareto alternatives");

        var discCsv = Path.Combine(root, "discovery.csv");
        ExportPipeline.Default.Execute(discCsv, ExportScope.CurrentView, ExportFormat.Csv,
            new ExportContext("discovery", Discovery: constrained));
        Equal(3, TabularExport.ReadCsv(discCsv).Rows.Count, "Discovery export emits all candidates with status");
    }

    private static ClimateCity SyntheticSeasonalClimate(City city, YearRange range, double winterTemp, double summerTemp,
        double monthlyRain, double clearPct)
    {
        var months = Enumerable.Range(1, 12).Select(month =>
        {
            var isWinter = month is 12 or 1 or 2;
            var isSummer = month is 6 or 7 or 8;
            var temp = isWinter ? winterTemp : isSummer ? summerTemp : (winterTemp + summerTemp) / 2.0;
            var windowsByYear = new Dictionary<int, int>();
            var days = new List<TemperatureDay>();
            for (var y = range.First; y <= range.Last; y++)
            {
                var dim = DateTime.DaysInMonth(y, month);
                windowsByYear[y] = dim;
                for (var d = 1; d <= dim; d++)
                    days.Add(new TemperatureDay(new DateOnly(y, month, d), temp - 2, temp, temp + 2));
            }
            var precip = Enumerable.Range(range.First, range.Count).Select(y => new PrecipitationMonth(y, monthlyRain, 0, monthlyRain)).ToArray();
            var clearHours = (int)Math.Round(720 * clearPct / 100.0);
            var weather = Enumerable.Range(range.First, range.Count).Select(y =>
            {
                var counts = new int[Enum.GetValues<WeatherType>().Length];
                counts[(int)WeatherType.Clear] = clearHours;
                counts[(int)WeatherType.Overcast] = 720 - clearHours;
                return new WeatherMonth(y, counts, 720);
            }).ToArray();
            return new ClimateMonth(month, windowsByYear, days.ToArray(), precip, weather);
        }).ToArray();
        return new ClimateCity(city, months, "Synthetic", DatasetIdentity.OpenMeteoEra5(city.Latitude, city.Longitude, 100), $"fp-{city.Id}");
    }
}

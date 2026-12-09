using System.IO;
using WeatherAnalyser;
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

        // 4. Finding 1 (P1): Adding a partially covered unrelated city C (2022–2025) must NOT invalidate
        // established valid comparisons between A (2021–2025) and B (2021–2024) on 2021–2025 (min 4 years).
        var cityA = new City(9201, "CohortA", null, "Testland", "TL", 50, 10, "UTC");
        var cityB = new City(9202, "CohortB", null, "Testland", "TL", 51, 11, "UTC");
        var cityC = new City(9203, "CohortC", null, "Testland", "TL", 52, 12, "UTC");
        var bulkA = ToBulk(SyntheticSeasonalClimateWithYears(cityA, [2021, 2022, 2023, 2024, 2025], 2, 22, 40, 60));
        var bulkB = ToBulk(SyntheticSeasonalClimateWithYears(cityB, [2021, 2022, 2023, 2024], 4, 24, 30, 65));
        var bulkC = ToBulk(SyntheticSeasonalClimateWithYears(cityC, [2022, 2023, 2024, 2025], -2, 18, 70, 45));

        var analoguesAB = ClimateSimilarity.FindAnalogues(bulkA, [bulkA, bulkB], range);
        var analoguesABC = ClimateSimilarity.FindAnalogues(bulkA, [bulkA, bulkB, bulkC], range);
        var bWithoutC = analoguesAB.Matches.Single(m => m.City.Id == cityB.Id);
        var bWithC = analoguesABC.Matches.Single(m => m.City.Id == cityB.Id);
        var cMatch = analoguesABC.Matches.Single(m => m.City.Id == cityC.Id);
        True(bWithoutC.IsComparable && bWithC.IsComparable, "Adding partially covered city C keeps A vs B comparable in analogues");
        True(Math.Abs(bWithoutC.Distance!.Value - bWithC.Distance!.Value) < 1e-12,
            "Pairwise matched-year analogue distance for A vs B is invariant when C is added");
        Equal(4, bWithC.MatchedYears?.Length, "A vs B uses its 4 matched years (2021–2024)");
        True(cMatch.IsComparable && cMatch.MatchedYears?.Length == 4, "A vs C is also independently comparable on its 4 matched years (2022–2025)");

        DiscoveryCriterion[] annualCriteria = [new(DiscoveryCriterionKind.AnnualMeanTemp, 1.0, 0, 25, true)];
        var discAB = ClimateDiscovery.Rank([bulkA, bulkB], range, [], annualCriteria);
        var discABC = ClimateDiscovery.Rank([bulkA, bulkB, bulkC], range, [], annualCriteria);
        Equal(2, discAB.EligibleCount, "A and B form a valid 4-year cohort before C is added");
        Equal(2, discABC.EligibleCount, "Adding partially covered C does not invalidate the valid A+B cohort in discovery");
        Equal(4, discABC.MatchedYears?.Length, "Discovery retains 4 shared years for the comparable cohort");
        var scoreBWithoutC = discAB.Candidates.Single(c => c.City.Id == cityB.Id).WeightedScore!.Value;
        var scoreBWithC = discABC.Candidates.Single(c => c.City.Id == cityB.Id).WeightedScore!.Value;
        True(Math.Abs(scoreBWithoutC - scoreBWithC) < 1e-12, "Adding C preserves B's exact discovery score");
        True(!discABC.Candidates.Single(c => c.City.Id == cityC.Id).PassedConstraints, "Disruptive candidate C is explicitly excluded from the cohort");

        // 5. Finding 2 (P1) & Finding 3 (P2): Offline stability + optional metrics for cached cities outside
        // the active comparison, AND Winter optional-variable similarity using per-year optional aggregates.
        var cacheDir = Path.Combine(root, "offline-research-cache");
        var cache = new WeatherCache(cacheDir);
        var seedArchive = new OptionalFixtureArchive();
        var seedBase = new HistoryLoader(seedArchive, cache);
        var seedOpt = new OptionalWeatherLoader(seedArchive, cache);
        var seedPlan = seedBase.Prepare([Warsaw, Lisbon], range, []);
        var seedHistory = seedBase.LoadAsync(seedPlan, 100, null, default).GetAwaiter().GetResult();
        var optPlan = seedOpt.Prepare(seedBase.Prepare([Warsaw, Lisbon], range, []),
            [WeatherGroup.HumidityAndWind, WeatherGroup.SolarAndCloud], default);
        seedOpt.LoadAsync(optPlan, seedHistory, 100, null, default).GetAwaiter().GetResult();

        var offlineArchive = new FakeArchive { FailAfter = 0 }; // Zero downloads allowed!
        var loader = new HistoryLoader(offlineArchive, cache);
        var optLoader = new OptionalWeatherLoader(null, cache);
        var workflows = new WeatherWorkflows(loader, optLoader, new RankingEngine(cache, loader, new AnalyticalCache(cacheDir)));
        var rankedCached = workflows.RankAllMonthsAsync([Warsaw, Lisbon], range, window, null, default).GetAwaiter().GetResult();
        // Only Warsaw is in the active comparison; Lisbon is ONLY in cache!
        var activeWarsaw = ClimateAnalysis.Calculate(loader.Prepare([Warsaw], range, [], default).Cached.Single(), range, window);
        var (offlineStability, offlineOptional, _) = workflows.PrepareResearchMetricsAsync(
            rankedCached, range, window, needStability: true,
            [WeatherGroup.HumidityAndWind, WeatherGroup.SolarAndCloud],
            comfortProfile: null, existingComparison: [activeWarsaw], existingOptional: [],
            existingComfort: null, session: null, optionalSession: null, default).GetAwaiter().GetResult();

        Equal(0, offlineArchive.Calls.Count, "Offline research metric preparation performs zero HTTP requests");
        True(offlineStability is not null && offlineStability.ContainsKey(Warsaw.Id) && offlineStability.ContainsKey(Lisbon.Id),
            "Stability metrics are calculated offline for cached cities outside the active comparison");
        var discOffline = ClimateDiscovery.Rank(rankedCached, range, [],
            [
                new(DiscoveryCriterionKind.AnnualInterannualSdC, 1.0, 0, 5, false),
                new(DiscoveryCriterionKind.AnnualHumidityPercent, 1.0, 20, 100, false),
                new(DiscoveryCriterionKind.AnnualSunshineHours, 1.0, 0, 12, true)
            ], offlineStability, offlineOptional);
        Equal(2, discOffline.EligibleCount, "Discovery scores both active and cache-only cities on stability and optional criteria");

        // Finding 3: Winter similarity with optional features (Humidity, WindSpeed, Sunshine) works!
        var winterAnalogues = ClimateSimilarity.FindAnalogues(
            rankedCached.Single(c => c.City.Id == Warsaw.Id),
            rankedCached, range, ClimateSeason.Winter,
            [
                new(SimilarityFeatureKind.Humidity, 1.0),
                new(SimilarityFeatureKind.WindSpeed, 1.0),
                new(SimilarityFeatureKind.Sunshine, 1.0)
            ],
            offlineStability, offlineOptional);
        var lisbonWinter = winterAnalogues.Matches.Single(m => m.City.Id == Lisbon.Id);
        True(lisbonWinter.IsComparable && lisbonWinter.Distance is > 0 and < 100,
            "Winter optional-variable similarity (Humidity, WindSpeed, Sunshine) produces comparable finite distances");
        Equal(3, lisbonWinter.Contributions.Length, "Winter optional similarity reports all 3 feature contributions");
    }

    private static ClimateCity SyntheticSeasonalClimateWithYears(City city, int[] years, double winterTemp, double summerTemp,
        double monthlyRain, double clearPct)
    {
        var months = Enumerable.Range(1, 12).Select(month =>
        {
            var isWinter = month is 12 or 1 or 2;
            var isSummer = month is 6 or 7 or 8;
            var temp = isWinter ? winterTemp : isSummer ? summerTemp : (winterTemp + summerTemp) / 2.0;
            var windowsByYear = new Dictionary<int, int>();
            var days = new List<TemperatureDay>();
            foreach (var y in years)
            {
                var dim = DateTime.DaysInMonth(y, month);
                windowsByYear[y] = dim;
                for (var d = 1; d <= dim; d++)
                    days.Add(new TemperatureDay(new DateOnly(y, month, d), temp - 2, temp, temp + 2));
            }
            var precip = years.Select(y => new PrecipitationMonth(y, monthlyRain, 0, monthlyRain)).ToArray();
            var clearHours = (int)Math.Round(720 * clearPct / 100.0);
            var weather = years.Select(y =>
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

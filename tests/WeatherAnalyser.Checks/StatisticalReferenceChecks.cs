using System.IO;
using System.Text.Json;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private const int StatReferenceFixtureVersion = 2;

    private static void StatisticalReferenceFixtureChecks()
    {
        var payload = BuildStatisticalReferencePayload();

        // 1. Summary & quantiles (constant, single-element, skewed)
        Equal(0.0, payload.SummaryConstant.Sd, "Constant series has 0 standard deviation");
        Equal(null, payload.SummaryConstant.Skewness, "Constant series skewness is undefined (NaN -> null)");
        Equal(1, payload.SummarySingle.Count, "Single-element series count is 1");
        Equal(null, payload.SummarySingle.Sd, "Single-element sample SD is undefined");
        True(Math.Abs(payload.SummaryStandard.Mean!.Value - 14.2) < 1e-12, "Known-answer mean matches exact 14.2");
        True(Math.Abs(payload.SummaryStandard.Median!.Value - 13.5) < 1e-12, "Known-answer Type-7 median matches 13.5");

        // 2. Trends (linear, tied Kendall/Sen, constant, small 2-year)
        True(Math.Abs(payload.TrendLinear.RegressionPerDecade!.Value - 5.0) < 1e-9,
            "Linear +0.5 C/yr series produces +5.0 C/decade OLS slope");
        True(Math.Abs(payload.TrendLinear.SenPerDecade!.Value - 5.0) < 1e-9,
            "Linear +0.5 C/yr series produces +5.0 C/decade Sen slope");
        True(Math.Abs(payload.TrendLinear.KendallTau!.Value - 1.0) < 1e-12,
            "Strictly increasing series produces Kendall tau = +1.0");
        True(payload.TrendTies.KendallTau is > 0 and < 1, "Tied trend series produces tie-adjusted Kendall tau in (0, 1)");
        Equal(0.0, payload.TrendConstant.RegressionPerDecade, "Constant series produces 0 OLS slope");
        Equal(0.0, payload.TrendConstant.SenPerDecade, "Constant series produces 0 Sen slope");
        Equal(null, payload.TrendSmallTwoYears.RegressionPerDecade, "2-year series (< 3 min) produces null trend");

        // 3. Normal & joint probability (exact normal CDF accounting for 1e-5 C boundary tolerance, monotonicity, constant SD = 0)
        True(Math.Abs(payload.NormalStandard.DayPercent - 50.0) < 0.01,
            "Normal probability at exact mean equals 50% (within 1e-5 C boundary tolerance)");
        True(payload.NormalStandard.AllPercent <= payload.NormalStandard.DayPercent &&
             payload.NormalStandard.DayPercent <= payload.NormalStandard.AnyPercent,
            "Joint probabilities satisfy All <= Day <= Any");
        Equal(100.0, payload.NormalConstantAbove.DayPercent, "Constant series above threshold yields 100%");
        Equal(0.0, payload.NormalConstantBelow.DayPercent, "Constant series below threshold yields 0%");

        // 4. Empirical autocorrelation & block resampling
        Equal(2, payload.EmpiricalPersistent.BlockYears,
            "Strongly autocorrelated 24-year series activates 2-year circular block bootstrap");
        True(payload.EmpiricalPersistent.Low95 is double lo && payload.EmpiricalPersistent.High95 is double hi &&
             lo <= payload.EmpiricalPersistent.Percent && payload.EmpiricalPersistent.Percent <= hi,
            "Bootstrap 95% interval brackets observed empirical frequency");
        Equal(null, payload.EmpiricalShortFiveYears.Low95,
            "Short 5-year series (< 8 min) leaves bootstrap interval unavailable");

        // 5. Extreme Value Theory (GEV & GPD fits + < 30 year guard)
        Equal(ExtremeFitStatus.Available.ToString(), payload.EvtGev35Years.Status,
            "35-year synthetic annual maxima yields Available GEV fit");
        True(payload.EvtGev35Years.ReturnLevel10Y is double rl10 && double.IsFinite(rl10),
            "GEV 10-year return level is finite");
        Equal(ExtremeFitStatus.TooFewSamples.ToString(), payload.EvtShort20Years.Status,
            "20-year series (< 30 min) returns TooFewSamples");

        // 6. Backtesting proper scores & calibration
        True(payload.BacktestSummary.ScoredYears >= 5, "Backtest scores >= 5 held-out years");
        True(payload.BacktestSummary.NormalBrier is >= 0 and <= 1, "Brier score lies in [0, 1]");
        True(payload.BacktestSummary.NormalLogLoss > 0 && double.IsFinite(payload.BacktestSummary.NormalLogLoss),
            "Clipped log loss is finite and positive");
        True(payload.BacktestSummary.CalibrationTotalCount > 0, "Calibration bins record held-out outcomes");

        NonstationaryBacktestChecks();
    }

    private static void NonstationaryBacktestChecks()
    {
        var settings = new ProbabilitySettings([20.0], TemperatureMeasure.Mean, ThresholdDirection.AtOrAbove, Warsaw.Id);

        // 1. Regime-shift synthetic series (25 years: 2001-2011 cool ~15 C, 2012-2025 warm ~23 C)
        var shiftRange = new YearRange(2001, 2025);
        var shiftCity = SyntheticAllMonthCity(Warsaw, shiftRange, (y, m, d) =>
        {
            var baseTemp = y < 2012 ? 15.0 : 23.0;
            return baseTemp + (d % 5 - 2) * 0.6 + (y % 3 - 1) * 0.4 + (m - 6) * 0.2;
        });
        var shiftBt = ProbabilityBacktest.Calculate(shiftCity, shiftRange, settings);
        var shiftEmp = shiftBt.Comparisons.Single(c => c.Model == ProbabilityModel.Empirical && c.Event == ProbabilityEvent.Day);
        var shiftRoll5 = shiftBt.Comparisons.Single(c => c.Model == ProbabilityModel.RollingEmpirical5 && c.Event == ProbabilityEvent.Day);
        var shiftRecency = shiftBt.Comparisons.Single(c => c.Model == ProbabilityModel.RecencyWeightedEmpirical && c.Event == ProbabilityEvent.Day);
        var shiftTrend = shiftBt.Comparisons.Single(c => c.Model == ProbabilityModel.TrendAdjustedNormal && c.Event == ProbabilityEvent.Day);
        True(shiftRoll5.Candidate.Brier < shiftEmp.Candidate.Brier && shiftRoll5.Candidate.LogLoss < shiftEmp.Candidate.LogLoss,
            "Rolling 5y empirical beats long-term empirical on regime-shift series");
        True(shiftRecency.Candidate.Brier < shiftEmp.Candidate.Brier && shiftRecency.Candidate.LogLoss < shiftEmp.Candidate.LogLoss,
            "Recency-weighted empirical beats long-term empirical on regime-shift series");
        True(shiftTrend.Candidate.Brier < shiftEmp.Candidate.Brier,
            "Trend-adjusted normal beats long-term empirical on warming regime-shift series");
        var laterCandidate = shiftBt.Comparisons.Single(c => c.Model == ProbabilityModel.RollingEmpirical15 && c.Event == ProbabilityEvent.Day);
        True(laterCandidate.Candidate.Count < shiftEmp.Candidate.Count, "A 15-year model has fewer eligible holdouts");
        Equal(laterCandidate.Candidate.Count, laterCandidate.MatchedEmpirical?.Count,
            "The long-term empirical comparator uses exactly the 15-year candidate's holdouts");
        True(laterCandidate.EmpiricalDifference is { BlockYears: 2, BrierLow: var low, BrierHigh: var high } && low <= high,
            "Ten consecutive candidate holdout years support reproducible paired intervals");
        var shiftRec = shiftBt.RecommendedFor(ProbabilityEvent.Day);
        True(shiftRec.PromotesNonstationary && BacktestResult.IsNonstationary(shiftRec.Model),
            "Backtest recommendation promotes evidence-backed nonstationary candidate on regime shift");

        // Multi-day joint events (AnyDay & EveryDay) are evaluated for nonstationary models
        True(shiftBt.Comparisons.Any(c => c.Model == ProbabilityModel.RollingEmpirical5 && c.Event == ProbabilityEvent.AnyDay),
            "Nonstationary rolling window preserves AnyDay joint event evaluation");
        True(shiftBt.Comparisons.Any(c => c.Model == ProbabilityModel.TrendAdjustedNormal && c.Event == ProbabilityEvent.EveryDay),
            "Trend-adjusted normal preserves EveryDay joint event evaluation");

        // 2. Stationary synthetic series (25 years identical alternating cycle around 20 C)
        var statCity = SyntheticJulyCity(Warsaw, shiftRange, (y, d) =>
            20.0 + ((y % 2 == 0) ? 2.0 : -2.0) + (d % 4 - 1.5) * 0.5);
        var statBt = ProbabilityBacktest.Calculate(statCity, shiftRange, settings);
        var statRec = statBt.RecommendedFor(ProbabilityEvent.Day);
        True(!statRec.PromotesNonstationary && statRec.Model == ProbabilityModel.Empirical,
            "Stationary series does not promote nonstationary alternative; falls back to historical Empirical baseline");

        // 3. Short history (8 years < 10-year initial training) produces empty comparisons & clean fallback
        var shortRange = new YearRange(2018, 2025);
        var shortCity = SyntheticJulyCity(Warsaw, shortRange, (y, d) => 18.0 + (y - 2018) * 0.5 + d * 0.05);
        var shortBt = ProbabilityBacktest.Calculate(shortCity, shortRange, settings);
        Equal(0, shortBt.Comparisons.Length, "Short 8-year history (< 10 min training) produces no held-out comparisons");
        var shortRec = shortBt.RecommendedFor(ProbabilityEvent.Day);
        True(!shortRec.PromotesNonstationary && shortRec.Model == ProbabilityModel.Empirical,
            "Short history cleanly falls back to historical Empirical baseline");
    }

    private static void ExportStatisticalReferenceFixture(string path)
    {
        var payload = BuildStatisticalReferencePayload();
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var options = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(full, JsonSerializer.Serialize(payload, options));
        Console.WriteLine($"Exported statistical reference fixture v{StatReferenceFixtureVersion} -> {full}");
    }

    private static StatReferencePayload BuildStatisticalReferencePayload()
    {
        static double? Clean(double v) => double.IsFinite(v) ? v : null;

        // 1. Summary & Quantiles
        double[] stdSample = [5.0, 8.0, 10.0, 12.0, 13.0, 14.0, 16.0, 18.0, 21.0, 25.0];
        double[] constSample = [15.0, 15.0, 15.0, 15.0, 15.0];
        double[] singleSample = [19.5];
        var sStd = Summary.From(stdSample);
        var sConst = Summary.From(constSample);
        var sSingle = Summary.From(singleSample);

        // 2. Pearson & Spearman correlation via TemperatureCorrelation
        var corrRange = new YearRange(2020, 2022);
        var winAll = new LocalWindow(default, default, AllDay: true);
        var corrRefHistory = Fixture(Warsaw, corrRange, utc =>
        {
            var day = (int)((utc - CityHistory.UtcJanuary(2020)) / 86400);
            var t = (float)(12.0 + 10.0 * Math.Sin(2 * Math.PI * day / 365.0) + 2.5 * Math.Sin(day * 0.37));
            return new Hour(t, 0f, 0f, 0f, 0);
        });
        var corrTargetHistory = Fixture(Lisbon, corrRange, utc =>
        {
            var day = (int)((utc - CityHistory.UtcJanuary(2020)) / 86400);
            var t = (float)(16.0 + 8.0 * Math.Sin(2 * Math.PI * day / 365.0) + 2.0 * Math.Sin(day * 0.37) + 0.5 * Math.Cos(day * 0.91));
            return new Hour(t, 0f, 0f, 0f, 0);
        });
        var corrRef = ClimateAnalysis.Calculate(corrRefHistory, corrRange, winAll);
        var corrTarget = ClimateAnalysis.Calculate(corrTargetHistory, corrRange, winAll);
        var scatter = TemperatureCorrelation.Scatter(corrRef, corrTarget, TemperatureMeasure.Mean, CorrelationScope.FullYear, 7, 0);
        var pearson = TemperatureCorrelation.CalculatePair(corrRef, corrTarget, TemperatureMeasure.Mean,
            CorrelationScope.FullYear, 7, CorrelationMethod.Pearson, maxLag: 0);
        var spearman = TemperatureCorrelation.CalculatePair(corrRef, corrTarget, TemperatureMeasure.Mean,
            CorrelationScope.FullYear, 7, CorrelationMethod.Spearman, maxLag: 0);

        // 3. Trends (Linear +0.5/yr, Tied, Constant, Small 2-year)
        var trendRange = new YearRange(2015, 2024);
        var linearCity = SyntheticAnnualCity(Warsaw, trendRange, y => 10.0 + 0.5 * (y - 2015));
        var linearTrend = ClimateTrends.Calculate(linearCity, trendRange, new TrendSettings(TemperatureMeasure.Mean, ClimateSeason.Annual, null, 5));

        double[] tiedValues = [10.0, 11.0, 11.0, 12.0, 12.0, 12.0, 14.0, 15.0, 15.0, 17.0];
        var tiedCity = SyntheticAnnualCity(Warsaw, trendRange, y => tiedValues[y - 2015]);
        var tiedTrend = ClimateTrends.Calculate(tiedCity, trendRange, new TrendSettings(TemperatureMeasure.Mean, ClimateSeason.Annual, null, 5));

        var constCity = SyntheticAnnualCity(Warsaw, trendRange, _ => 14.0);
        var constTrend = ClimateTrends.Calculate(constCity, trendRange, new TrendSettings(TemperatureMeasure.Mean, ClimateSeason.Annual, null, 5));

        var smallRange = new YearRange(2023, 2024);
        var smallCity = SyntheticAnnualCity(Warsaw, smallRange, y => 10.0 + (y - 2023));
        var smallTrend = ClimateTrends.Calculate(smallCity, smallRange, new TrendSettings(TemperatureMeasure.Mean, ClimateSeason.Annual, null, 2));

        // 4. Normal & Joint Probability (July days 1-10)
        var probRange = new YearRange(2006, 2025);
        var probCity = SyntheticJulyCity(Warsaw, probRange, (y, d) =>
        {
            // Mean = 20.0 across 20 years x 10 days with symmetric variation
            var yearOffset = ((y - 2006) - 9.5) * 0.25;
            var dayOffset = (d - 5.5) * 0.15;
            return 20.0 + yearOffset + dayOffset;
        });
        var probSettings = new ProbabilitySettings([20.0], TemperatureMeasure.Mean, ThresholdDirection.AtOrAbove, Warsaw.Id);
        var normalPeriod = TemperatureProbability.Calculate(probCity, probRange, probSettings)
            .Single(p => p.Month == 7 && p.Segment == 0);

        var constProbCity = SyntheticJulyCity(Warsaw, new YearRange(2021, 2025), (_, _) => 22.0);
        var normalConstAbove = TemperatureProbability.Calculate(constProbCity, new YearRange(2021, 2025),
            new ProbabilitySettings([20.0], TemperatureMeasure.Mean, ThresholdDirection.AtOrAbove, Warsaw.Id))
            .Single(p => p.Month == 7 && p.Segment == 0);
        var normalConstBelow = TemperatureProbability.Calculate(constProbCity, new YearRange(2021, 2025),
            new ProbabilitySettings([25.0], TemperatureMeasure.Mean, ThresholdDirection.AtOrAbove, Warsaw.Id))
            .Single(p => p.Month == 7 && p.Segment == 0);

        // 5. Empirical autocorrelation & block bootstrap (24-year persistent AR-like vs 5-year short)
        var empRange = new YearRange(2002, 2025);
        var empCity = SyntheticJulyCity(Warsaw, empRange, (y, d) =>
        {
            // Strong positive lag-1 autocorrelation across years (slow sine wave)
            var regime = 4.0 * Math.Sin(2 * Math.PI * (y - 2002) / 24.0);
            return 20.0 + regime + (d % 3 - 1) * 0.5;
        });
        var empPersistent = EmpiricalProbability.Calculate(empCity, empRange, probSettings)
            .Single(p => p.Month == 7 && p.Segment == 0);

        var shortEmpRange = new YearRange(2021, 2025);
        var shortEmpCity = SyntheticJulyCity(Warsaw, shortEmpRange, (y, _) => 18.0 + (y - 2021));
        var empShort = EmpiricalProbability.Calculate(shortEmpCity, shortEmpRange, probSettings)
            .Single(p => p.Month == 7 && p.Segment == 0);

        // 6. Extreme Value Theory (35-year synthetic GEV TXx vs 20-year TooFewSamples)
        var evtRange35 = new YearRange(1991, 2025);
        var evtDaily35 = SyntheticDailyWeather(evtRange35, (y, doy) =>
        {
            // Deterministic Gumbel-like annual maxima peaking on day 200
            var u = ((y - 1991 + 0.5) / 35.0);
            var peak = 30.0 - 2.5 * Math.Log(-Math.Log(u));
            var tMax = doy == 200 ? peak : 15.0 + 8.0 * Math.Sin(2 * Math.PI * doy / 365.0);
            return (tMax - 6.0, tMax, doy % 15 == 0 ? 5.0 : 0.0);
        });
        var evtSummary35 = ClimateExtremes.Calculate(evtDaily35, evtRange35, 30.0, 3);
        var evtGev35 = ExtremeValue.Calculate(evtDaily35, evtSummary35, ExtremeMetric.TXx, ExtremeFitMethod.Gev);
        var evtMaxima35 = evtSummary35.Years.Select(y => y.Get(ExtremeMetric.TXx)!.Value).ToArray();

        var evtRange20 = new YearRange(2006, 2025);
        var evtSummary20 = ClimateExtremes.Calculate(evtDaily35, evtRange20, 30.0, 3);
        var evtShort20 = ExtremeValue.Calculate(evtDaily35, evtSummary20, ExtremeMetric.TXx, ExtremeFitMethod.Gev);
        var gpdWeather = SyntheticDailyWeather(evtRange35, (year, day) =>
        {
            var ordinal = (year - evtRange35.First) * 19 + day / 19;
            var quantile = ((ordinal * 83 % 665) + 0.5) / 665;
            var peak = day % 19 == 10 ? 22 - Math.Log(1 - quantile) : 18d;
            return (peak - 5, peak, 0);
        });
        var gpdSummary = ClimateExtremes.Calculate(gpdWeather, evtRange35, 30, 3);
        var gpdFit = ExtremeValue.Calculate(gpdWeather, gpdSummary, ExtremeMetric.TXx, ExtremeFitMethod.Gpd);
        var gpdThreshold = gpdFit.Thresholds.Single(item => item.Percentile == .95);

        // 7. Backtest proper scores & calibration
        var backtest = ProbabilityBacktest.Calculate(probCity, probRange, probSettings);
        var empiricalDay = backtest.Comparisons.First(c => c.Model == ProbabilityModel.Empirical && c.Event == ProbabilityEvent.Day);

        return new StatReferencePayload(
            FixtureVersion: StatReferenceFixtureVersion,
            AppVersion: ProductVersion.PublicVersion,
            SummaryStandard: new SummaryFixture(stdSample, sStd.Count, Clean(sStd.Mean), Clean(sStd.StandardDeviation),
                Clean(sStd.P10), Clean(sStd.Median), Clean(sStd.P90), Clean(sStd.Skewness)),
            SummaryConstant: new SummaryFixture(constSample, sConst.Count, Clean(sConst.Mean), Clean(sConst.StandardDeviation),
                Clean(sConst.P10), Clean(sConst.Median), Clean(sConst.P90), Clean(sConst.Skewness)),
            SummarySingle: new SummaryFixture(singleSample, sSingle.Count, Clean(sSingle.Mean), Clean(sSingle.StandardDeviation),
                Clean(sSingle.P10), Clean(sSingle.Median), Clean(sSingle.P90), Clean(sSingle.Skewness)),
            CorrelationPair: new CorrelationFixture(
                scatter.Select(p => p.ReferenceAnomaly).ToArray(),
                scatter.Select(p => p.TargetAnomaly).ToArray(),
                pearson.SameDay.Pairs,
                Clean(pearson.SameDay.Correlation),
                Clean(spearman.SameDay.Correlation)),
            TrendLinear: new TrendFixture(
                Enumerable.Range(2015, 10).ToArray(),
                linearTrend.Series.Select(p => p.Temperature!.Value).ToArray(),
                linearTrend.RegressionPerDecade, linearTrend.SenPerDecade, linearTrend.KendallTau, linearTrend.KendallScore),
            TrendTies: new TrendFixture(
                Enumerable.Range(2015, 10).ToArray(),
                tiedValues,
                tiedTrend.RegressionPerDecade, tiedTrend.SenPerDecade, tiedTrend.KendallTau, tiedTrend.KendallScore),
            TrendConstant: new TrendFixture(
                Enumerable.Range(2015, 10).ToArray(),
                Enumerable.Repeat(14.0, 10).ToArray(),
                constTrend.RegressionPerDecade, constTrend.SenPerDecade, constTrend.KendallTau, constTrend.KendallScore),
            TrendSmallTwoYears: new TrendFixture(
                [2023, 2024], [10.0, 11.0],
                smallTrend.RegressionPerDecade, smallTrend.SenPerDecade, smallTrend.KendallTau, smallTrend.KendallScore),
            NormalStandard: new NormalProbFixture(
                normalPeriod.Threshold, normalPeriod.Mean, normalPeriod.StandardDeviation, normalPeriod.Correlation,
                normalPeriod.DayPercent, normalPeriod.AnyPercent, normalPeriod.AllPercent),
            NormalConstantAbove: new NormalProbFixture(
                normalConstAbove.Threshold, normalConstAbove.Mean, normalConstAbove.StandardDeviation, Clean(normalConstAbove.Correlation) ?? 0,
                normalConstAbove.DayPercent, normalConstAbove.AnyPercent, normalConstAbove.AllPercent),
            NormalConstantBelow: new NormalProbFixture(
                normalConstBelow.Threshold, normalConstBelow.Mean, normalConstBelow.StandardDeviation, Clean(normalConstBelow.Correlation) ?? 0,
                normalConstBelow.DayPercent, normalConstBelow.AnyPercent, normalConstBelow.AllPercent),
            EmpiricalPersistent: new EmpiricalFixture(
                empPersistent.Day.Events, empPersistent.Day.Observations, empPersistent.BlockYears,
                empPersistent.Day.Percent, empPersistent.Day.Low95, empPersistent.Day.High95),
            EmpiricalShortFiveYears: new EmpiricalFixture(
                empShort.Day.Events, empShort.Day.Observations, empShort.BlockYears,
                empShort.Day.Percent, empShort.Day.Low95, empShort.Day.High95),
            EvtGev35Years: new EvtFixture(
                evtGev35.Status.ToString(), evtGev35.Years, evtGev35.Shape, evtGev35.Agreement,
                evtMaxima35,
                evtGev35.Levels.FirstOrDefault(l => l.Years == 10)?.Estimate),
            EvtShort20Years: new EvtFixture(
                evtShort20.Status.ToString(), evtShort20.Years, evtShort20.Shape, evtShort20.Agreement, [], null),
            Gpd: new GpdFixture(gpdFit.Status.ToString(), gpdFit.Years, gpdThreshold.Value, gpdThreshold.Clusters,
                gpdThreshold.Shape, gpdThreshold.Scale, gpdFit.Levels.FirstOrDefault(level => level.Years == 10)?.Estimate,
                gpdWeather.Days.Select(day => day.Maximum!.Value).ToArray()),
            PersistentSamples: empCity.Months[6].Days.Where(day => day.Date.Day <= 10).GroupBy(day => day.Date.Year)
                .Select(days => days.Select(day => day.Mean).ToArray()).ToArray(),
            BacktestInput: probCity.Months.SelectMany(month => month.Days).Select(day =>
                new BacktestObservation(day.Date.Year, day.Date.Month, day.Date.Day, day.Mean)).ToArray(),
            BacktestSummary: new BacktestFixture(
                empiricalDay.Years.Length,
                empiricalDay.Normal.Brier,
                empiricalDay.Normal.LogLoss,
                empiricalDay.Normal.Calibration.Sum(b => b.Count),
                empiricalDay.Candidate.Brier, empiricalDay.Candidate.LogLoss,
                empiricalDay.Candidate.Calibration.Select(bin =>
                    new CalibrationFixture(bin.Count, Clean(bin.Prediction), Clean(bin.Observed))).ToArray()));
    }

    private static ClimateCity SyntheticAnnualCity(City city, YearRange range, Func<int, double> valueForYear)
    {
        var months = Enumerable.Range(1, 12).Select(month =>
        {
            var windowsByYear = new Dictionary<int, int>();
            var days = new List<TemperatureDay>();
            for (var year = range.First; year <= range.Last; year++)
            {
                var dim = DateTime.DaysInMonth(year, month);
                windowsByYear[year] = dim;
                var v = valueForYear(year);
                for (var d = 1; d <= dim; d++) days.Add(new TemperatureDay(new DateOnly(year, month, d), v - 1, v, v + 1));
            }
            var precip = Enumerable.Range(range.First, range.Count).Select(y => new PrecipitationMonth(y, 0, 0, 0)).ToArray();
            var weather = Enumerable.Range(range.First, range.Count).Select(y => new WeatherMonth(y, new int[9], 720)).ToArray();
            return new ClimateMonth(month, windowsByYear, days.ToArray(), precip, weather);
        }).ToArray();
        return new ClimateCity(city, months, "Synthetic", DatasetIdentity.OpenMeteoEra5(city.Latitude, city.Longitude, 100));
    }

    private static ClimateCity SyntheticAllMonthCity(City city, YearRange range, Func<int, int, int, double> tempForYearMonthDay)
    {
        var months = Enumerable.Range(1, 12).Select(month =>
        {
            var windowsByYear = new Dictionary<int, int>();
            var days = new List<TemperatureDay>();
            for (var year = range.First; year <= range.Last; year++)
            {
                var dim = DateTime.DaysInMonth(year, month);
                windowsByYear[year] = dim;
                for (var d = 1; d <= dim; d++)
                {
                    var v = tempForYearMonthDay(year, month, d);
                    days.Add(new TemperatureDay(new DateOnly(year, month, d), v - 1, v, v + 1));
                }
            }
            var precip = Enumerable.Range(range.First, range.Count).Select(y => new PrecipitationMonth(y, 0, 0, 0)).ToArray();
            var weather = Enumerable.Range(range.First, range.Count).Select(y => new WeatherMonth(y, new int[9], 720)).ToArray();
            return new ClimateMonth(month, windowsByYear, days.ToArray(), precip, weather);
        }).ToArray();
        return new ClimateCity(city, months, "Synthetic", DatasetIdentity.OpenMeteoEra5(city.Latitude, city.Longitude, 100));
    }

    private static ClimateCity SyntheticJulyCity(City city, YearRange range, Func<int, int, double> tempForYearDay) =>
        SyntheticAllMonthCity(city, range, (y, m, d) => m == 7 ? tempForYearDay(y, d) : 10.0);

    private static DailyWeather SyntheticDailyWeather(YearRange range, Func<int, int, (double Min, double Max, double Precip)> gen)
    {
        var fullDay = new ObservationCount(24, 24, 24);
        var days = new List<WeatherDay>();
        for (var y = range.First; y <= range.Last; y++)
        {
            var start = new DateOnly(y, 1, 1);
            var end = new DateOnly(y, 12, 31);
            for (var d = start; d <= end; d = d.AddDays(1))
            {
                var (min, max, precip) = gen(y, d.DayOfYear);
                days.Add(new WeatherDay(d, min, max, precip, fullDay, fullDay));
            }
        }
        return new DailyWeather(Warsaw, DatasetIdentity.OpenMeteoEra5(Warsaw.Latitude, Warsaw.Longitude, 100), days.ToArray());
    }

    private sealed record SummaryFixture(double[] Values, int Count, double? Mean, double? Sd,
        double? P10, double? Median, double? P90, double? Skewness);
    private sealed record CorrelationFixture(double[] X, double[] Y, int Pairs, double? Pearson, double? Spearman);
    private sealed record TrendFixture(int[] Years, double[] Values, double? RegressionPerDecade,
        double? SenPerDecade, double? KendallTau, int? KendallScore);
    private sealed record NormalProbFixture(double Threshold, double Mean, double Sd, double Correlation,
        double DayPercent, double AnyPercent, double AllPercent);
    private sealed record EmpiricalFixture(int Events, int Observations, int BlockYears,
        double? Percent, double? Low95, double? High95);
    private sealed record EvtFixture(string Status, int Years, double? Shape, double? Agreement,
        double[] AnnualMaxima, double? ReturnLevel10Y);
    private sealed record GpdFixture(string Status, int Years, double Threshold, int Clusters, double? Shape, double? Scale,
        double? ReturnLevel10Y, double[] DailyMaxima);
    private sealed record BacktestObservation(int Year, int Month, int Day, double Value);
    private sealed record CalibrationFixture(int Count, double? MeanPrediction, double? Observed);
    private sealed record BacktestFixture(int ScoredYears, double NormalBrier, double NormalLogLoss, int CalibrationTotalCount,
        double CandidateBrier, double CandidateLogLoss, CalibrationFixture[] CandidateCalibration);
    private sealed record StatReferencePayload(
        int FixtureVersion,
        string AppVersion,
        SummaryFixture SummaryStandard,
        SummaryFixture SummaryConstant,
        SummaryFixture SummarySingle,
        CorrelationFixture CorrelationPair,
        TrendFixture TrendLinear,
        TrendFixture TrendTies,
        TrendFixture TrendConstant,
        TrendFixture TrendSmallTwoYears,
        NormalProbFixture NormalStandard,
        NormalProbFixture NormalConstantAbove,
        NormalProbFixture NormalConstantBelow,
        EmpiricalFixture EmpiricalPersistent,
        EmpiricalFixture EmpiricalShortFiveYears,
        EvtFixture EvtGev35Years,
        EvtFixture EvtShort20Years,
        GpdFixture Gpd,
        double[][] PersistentSamples,
        BacktestObservation[] BacktestInput,
        BacktestFixture BacktestSummary);
}

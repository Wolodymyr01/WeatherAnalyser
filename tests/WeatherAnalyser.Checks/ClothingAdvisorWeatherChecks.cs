using System.IO;
using System.Text.Json;
using WeatherAnalyser.Core;
using WeatherAnalyser.Core.ClothingAdvisor;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;
using WeatherAnalyser.Core.ClothingAdvisor.Weather;

internal static partial class Program
{
    private static void ClothingAdvisorWeatherChecks()
    {
        // =====================================================================
        // #128 CA-07.01: Weather adapter (timestamps, DST, missingness, SI, provenance)
        // =====================================================================
        var year = new YearRange(2025, 2025);
        var warsawHist = MakeWeatherArchive(Warsaw, year, (utc, _) => new Hour(10f, 0.5f, 0.5f, 0f, 61));
        var warsawHw = MakeOptionalChunks(Warsaw, year, WeatherGroup.HumidityAndWind,
            (utc, _) => [65f, 4f, 18f, 36f, 8f]); // 18 km/h = 5.0 m/s, 36 km/h = 10.0 m/s
        var warsawSc = MakeOptionalChunks(Warsaw, year, WeatherGroup.SolarAndCloud,
            (utc, _) => [40f, 350f, 1800f]);

        var evening = new LocalWindow(new TimeOnly(17, 0), new TimeOnly(20, 0));
        var slice = WeatherExposureAdapter.FromCityHistory(
            warsawHist,
            new DateOnly(2025, 7, 1),
            new DateOnly(2025, 7, 2),
            evening,
            warsawHw,
            warsawSc);

        Equal(WeatherSourceKind.HistoricalReanalysis, slice.SourceKind, "Adapter tags reanalysis source kind");
        Equal(WeatherExposureVersions.ExposureVersion, slice.ExposureVersion, "Adapter stamps exposure version");
        Equal(6, slice.Points.Count, "Two days x 3 local evening hours = 6 exposure points");
        True(Math.Abs(slice.Points[0].WindSpeed10mMs!.Value - 5.0) < 1e-6, "18 km/h wind converts exactly to 5.0 m/s");
        True(Math.Abs(slice.Points[0].WindGust10mMs!.Value - 10.0) < 1e-6, "36 km/h gust converts exactly to 10.0 m/s");
        Equal(6, slice.VariableCoverage[WeatherVariableKind.AirTemperature].ValidCount, "AirTemperature valid count matches expected");
        Equal(0, slice.MissingVariables.Count, "Full ERA5 + optional chunks report zero missing variables");

        var baseStamp = ClothingAdvisorVersionStamp.DefaultV1("catalog-v1", "physics-v1", "jos3-v1");
        var stamped = slice.AttachToVersionStamp(baseStamp);
        True(!string.IsNullOrWhiteSpace(stamped.WeatherDatasetIdentity) && stamped.WeatherDatasetIdentity.Contains("ERA5", StringComparison.Ordinal),
            "Slice attaches provenance identity to ClothingAdvisorVersionStamp");

        // DST spring-forward skip and autumn fold
        var springSlice = WeatherExposureAdapter.FromCityHistory(
            warsawHist, new DateOnly(2025, 3, 30), new DateOnly(2025, 3, 30), new LocalWindow(new TimeOnly(1, 0), new TimeOnly(4, 0)));
        Equal(2, springSlice.Points.Count, "Spring DST transition skips 02:00 local hour (2 valid hours in 01:00-04:00)");
        var autumnSlice = WeatherExposureAdapter.FromCityHistory(
            warsawHist, new DateOnly(2025, 10, 26), new DateOnly(2025, 10, 26), new LocalWindow(new TimeOnly(2, 0), new TimeOnly(3, 0)));
        Equal(2, autumnSlice.Points.Count, "Autumn DST fold preserves both distinct UTC hours at 02:00 local");

        // Fractional timezone offset (Asia/Kolkata UTC+5:30) and overnight window
        var kolkataHist = MakeWeatherArchive(Kolkata, year, (_, _) => new Hour(28f, 0f, 0f, 0f, 0));
        var kolkataOvernight = WeatherExposureAdapter.FromCityHistory(
            kolkataHist, new DateOnly(2025, 7, 1), new DateOnly(2025, 7, 1), new LocalWindow(new TimeOnly(23, 0), new TimeOnly(2, 0)));
        Equal(3, kolkataOvernight.Points.Count, "Overnight window on fractional-offset timezone extracts 3 contiguous hours");
        True(kolkataOvernight.Points.All(p => p.AnalysisDate == new DateOnly(2025, 7, 1)),
            "Overnight hours stay attributed to the starting local AnalysisDate");

        // Missing vs zero precipitation & ERA5-Land optional unavailability
        var missingUtc = Utc(2025, 7, 1, 16);
        var partialHist = MakeWeatherArchive(Warsaw, year, (utc, _) =>
            utc == missingUtc
                ? new Hour(float.NaN, float.NaN, float.NaN, float.NaN, -1)
                : new Hour(12f, 0f, 0f, 0f, 0));
        var partialSlice = WeatherExposureAdapter.FromCityHistory(
            partialHist, new DateOnly(2025, 7, 1), new DateOnly(2025, 7, 1), evening);
        Equal(3, partialSlice.Points.Count, "Timestamp coverage stays 3 even when one hour has NaN readings");
        Equal(2, partialSlice.VariableCoverage[WeatherVariableKind.AirTemperature].ValidCount, "Missing temperature excluded from valid denominator");
        Equal(2, partialSlice.VariableCoverage[WeatherVariableKind.Precipitation].ValidCount, "Missing precipitation distinct from zero precipitation");
        True(partialSlice.Points.Any(p => p.PrecipitationMmPerHr is null) && partialSlice.Points.Any(p => p.PrecipitationMmPerHr == 0.0),
            "Zero precipitation and null missing precipitation remain distinct");
        var partialChunk = warsawHist.Chunks[2025] with
        {
            StartUtc = Utc(2025, 7, 1, 16), Hours = [new Hour(12, 0, 0, 0, 0), new Hour(13, 0, 0, 0, 0)]
        };
        var truncated = WeatherExposureAdapter.FromCityHistory(
            new CityHistory(Warsaw, new Dictionary<int, ArchiveChunk> { [2025] = partialChunk }),
            new DateOnly(2025, 7, 1), new DateOnly(2025, 7, 1), evening);
        Equal(2, truncated.Points.Count, "Truncated history retains the two observed timestamps");
        Equal(3, truncated.ExpectedTimestampCount, "Coverage denominator counts the requested local hours");
        True(!truncated.HasCompleteTimestampCoverage && !truncated.VariableCoverage[WeatherVariableKind.AirTemperature].IsComplete,
            "The missing timestamp cannot be reported as complete variable coverage");
        Equal(2, springSlice.ExpectedTimestampCount, "The skipped DST hour is not expected");
        Equal(2, autumnSlice.ExpectedTimestampCount, "Both occurrences of the repeated DST hour are expected");
        var newYearChunk = warsawHist.Chunks[2025] with
        {
            StartUtc = Utc(2025, 12, 31, 22), Hours = [new Hour(0, 0, 0, 0, 0), new Hour(0, 0, 0, 0, 0)]
        };
        var newYear = new DateOnly(2025, 12, 31);
        var overnight = WeatherExposureAdapter.FromCityHistory(
            new CityHistory(Warsaw, new Dictionary<int, ArchiveChunk> { [2025] = newYearChunk }),
            newYear, newYear, new LocalWindow(new TimeOnly(23, 0), new TimeOnly(2, 0)));
        Equal(3, overnight.ExpectedTimestampCount, "Overnight expected coverage extends into the next UTC year");
        True(overnight.Points.Count == 2 && !overnight.HasCompleteTimestampCoverage &&
             overnight.Points.All(p => p.AnalysisDate == newYear), "Missing January boundary data does not silently shorten the December exposure");

        // ERA5-Land dataset with mismatched ERA5 optional chunk must throw
        var era5LandHist = MakeWeatherArchive(Warsaw, year, (_, _) => new Hour(10f, 0f, 0f, 0f, 0), ArchiveProviderId.OpenMeteoEra5Land);
        var mismatchRejected = false;
        try
        {
            WeatherExposureAdapter.FromCityHistory(era5LandHist, new DateOnly(2025, 7, 1), new DateOnly(2025, 7, 1), evening, warsawHw);
        }
        catch (InvalidDataException) { mismatchRejected = true; }
        True(mismatchRejected, "Adapter rejects mismatched ERA5 optional chunks against ERA5-Land base archive");

        var era5LandSlice = WeatherExposureAdapter.FromCityHistory(era5LandHist, new DateOnly(2025, 7, 1), new DateOnly(2025, 7, 1), evening);
        True(era5LandSlice.MissingVariables.Contains("RelativeHumidity") && era5LandSlice.Limitations.Any(l => l.Contains("ERA5-Land", StringComparison.Ordinal)),
            "ERA5-Land explicitly reports unavailable optional groups and limitations");

        // =====================================================================
        // #129 CA-07.02: Radiation and shade (reference fixture, shade monotonicity, missing solar)
        // =====================================================================
        var fixturePath = Path.Combine(RepoRoot(), "tests", "fixtures", "clothing-advisor", "weather-v1", "exposure-reference-cases.json");
        True(File.Exists(fixturePath), $"CA-07 reference fixture exists at {fixturePath}");
        using var fixtureDoc = JsonDocument.Parse(File.ReadAllText(fixturePath));

        foreach (var radCase in fixtureDoc.RootElement.GetProperty("radiationCases").EnumerateArray())
        {
            var id = radCase.GetProperty("id").GetString()!;
            var lat = radCase.GetProperty("latitudeDeg").GetDouble();
            var lon = radCase.GetProperty("longitudeDeg").GetDouble();
            var utcSec = DateTimeOffset.Parse(radCase.GetProperty("utcIso").GetString()!).ToUnixTimeSeconds();
            var tAir = radCase.GetProperty("airTempC").GetDouble();
            var sw = radCase.GetProperty("shortwaveWm2").GetDouble();
            var cloud = radCase.GetProperty("cloudCoverPct").GetDouble();
            var shade = radCase.GetProperty("shadeProfile").GetString() switch
            {
                "DeepShade" => ShadeExposure.DeepShade,
                "PartialShade" => ShadeExposure.PartialShade,
                "Indoor" => ShadeExposure.Indoor,
                _ => ShadeExposure.OpenSky
            };
            var surface = Enum.Parse<GroundSurfaceType>(radCase.GetProperty("groundSurface").GetString()!);

            var pt = new WeatherExposurePoint(utcSec, DateTimeOffset.FromUnixTimeSeconds(utcSec).UtcDateTime,
                DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeSeconds(utcSec).UtcDateTime),
                tAir, 50.0, null, 2.0, null, sw, cloud, null, 0.0, 0.0, 0.0, 0);
            var res = RadiationAndShadeModel.Evaluate(pt, lat, lon, shade, BodyPosture.Standing, surface);
            Equal(ExposureApplicabilityStatus.ResearchOnly, res.Applicability, $"Fixture radiation case '{id}' is ResearchOnly");
            Equal(UncertaintyKind.EngineeringSensitivityRange, res.UncertaintyKind, $"Fixture '{id}' labels MRT bounds as EngineeringSensitivityRange");
            True(res.MeanRadiantTemperatureBoundsC.Min <= res.MeanRadiantTemperatureC &&
                 res.MeanRadiantTemperatureC <= res.MeanRadiantTemperatureBoundsC.Max,
                $"Fixture '{id}' MRT bounds bracket nominal");

            if (radCase.TryGetProperty("expectedSolarElevMinDeg", out var minEl))
                True(res.SolarElevationDeg >= minEl.GetDouble(), $"Fixture '{id}' solar elevation >= {minEl.GetDouble()}");
            if (radCase.TryGetProperty("expectedSolarElevMaxDeg", out var maxEl))
                True(res.SolarElevationDeg <= maxEl.GetDouble(), $"Fixture '{id}' solar elevation <= {maxEl.GetDouble()}");
            True(res.MeanRadiantTemperatureC >= radCase.GetProperty("expectedMrtMinC").GetDouble() &&
                 res.MeanRadiantTemperatureC <= radCase.GetProperty("expectedMrtMaxC").GetDouble(),
                $"Fixture '{id}' MRT ({res.MeanRadiantTemperatureC:F1} C) within expected physical range");
        }

        // Shade monotonicity & snow albedo > pavement albedo in sun
        var noonUtc = Utc(2025, 6, 21, 10);
        var sunnyPt = new WeatherExposurePoint(noonUtc, new DateTime(2025, 6, 21, 12, 0, 0), new DateOnly(2025, 6, 21),
            20.0, 50.0, null, 2.0, null, 750.0, 10.0, null, 0.0, 0.0, 0.0, 0);
        var openSun = RadiationAndShadeModel.Evaluate(sunnyPt, Warsaw.Latitude, Warsaw.Longitude, ShadeExposure.OpenSky);
        var partShade = RadiationAndShadeModel.Evaluate(sunnyPt, Warsaw.Latitude, Warsaw.Longitude, ShadeExposure.PartialShade);
        var deepShade = RadiationAndShadeModel.Evaluate(sunnyPt, Warsaw.Latitude, Warsaw.Longitude, ShadeExposure.DeepShade);
        True(openSun.MeanRadiantTemperatureC > partShade.MeanRadiantTemperatureC &&
             partShade.MeanRadiantTemperatureC > deepShade.MeanRadiantTemperatureC,
            "OpenSky MRT > PartialShade MRT > DeepShade MRT in bright sun");

        var snowSun = RadiationAndShadeModel.Evaluate(sunnyPt, Warsaw.Latitude, Warsaw.Longitude, ShadeExposure.OpenSky, groundSurface: GroundSurfaceType.PackedSnow, groundTemperatureC: 0.0);
        True(snowSun.AbsorbedShortwaveWPerM2 > openSun.AbsorbedShortwaveWPerM2,
            "High-albedo snow increases reflected shortwave absorption over dry pavement");

        var indoorRad = RadiationAndShadeModel.Evaluate(sunnyPt, Warsaw.Latitude, Warsaw.Longitude, ShadeExposure.Indoor);
        Equal(20.0, indoorRad.MeanRadiantTemperatureC, "Indoor shade bypasses solar and sets MRT = Ta");

        // Missing daytime shortwave radiation policy
        var noSolarDay = new WeatherExposurePoint(noonUtc, new DateTime(2025, 6, 21, 12, 0, 0), new DateOnly(2025, 6, 21),
            20.0, 50.0, null, 2.0, null, null, 20.0, null, 0.0, 0.0, 0.0, 0);
        var failRes = RadiationAndShadeModel.Evaluate(noSolarDay, Warsaw.Latitude, Warsaw.Longitude, ShadeExposure.OpenSky, fallbackPolicy: RadiationFallbackPolicy.FailUnsupported);
        Equal(ExposureApplicabilityStatus.Unsupported, failRes.Applicability, "Default FailUnsupported rejects daytime outdoor missing shortwave");
        var proxyRes = RadiationAndShadeModel.Evaluate(noSolarDay, Warsaw.Latitude, Warsaw.Longitude, ShadeExposure.OpenSky, fallbackPolicy: RadiationFallbackPolicy.AirTemperatureProxyWithWarning);
        Equal(ExposureApplicabilityStatus.ResearchOnly, proxyRes.Applicability, "Opt-in proxy fallback returns ResearchOnly");
        True(proxyRes.Warnings.Any(w => w.Contains("MissingSolarRadiation", StringComparison.Ordinal)),
            "Proxy fallback emits explicit MissingSolarRadiation warning");

        // =====================================================================
        // #130 CA-07.03: Relative wind, microclimate, and no-double-counting into CA-04
        // =====================================================================
        var activities = ActivityCatalog.DefaultV1;
        var briskWalk = activities.Get("act.brisk_walk");
        var cycling = activities.Get("act.commute_cycling");

        var openFactor = RelativeWindAndMicroclimateModel.HeightReductionFactor(TerrainRoughnessClass.OpenFlat);
        var urbanFactor = RelativeWindAndMicroclimateModel.HeightReductionFactor(TerrainRoughnessClass.UrbanStreet);
        True(openFactor > urbanFactor && urbanFactor > 0.1, "OpenFlat height reduction factor exceeds UrbanStreet");

        var (headV, _) = RelativeWindAndMicroclimateModel.CombineWindAndMotion(4.0, 2.0, 0.0);
        var (crossV, _) = RelativeWindAndMicroclimateModel.CombineWindAndMotion(4.0, 2.0, 90.0);
        var (tailV, _) = RelativeWindAndMicroclimateModel.CombineWindAndMotion(4.0, 2.0, 180.0);
        var (unkV, unkBounds) = RelativeWindAndMicroclimateModel.CombineWindAndMotion(4.0, 2.0, null);
        True(Math.Abs(headV - 6.0) < 1e-9 && Math.Abs(tailV - 2.0) < 1e-9 && Math.Abs(crossV - Math.Sqrt(20.0)) < 1e-9,
            "Headwind=6, crosswind=sqrt(20), tailwind=2 m/s");
        True(Math.Abs(unkBounds.Min - 2.0) < 1e-9 && Math.Abs(unkBounds.Max - 6.0) < 1e-9 && Math.Abs(unkV - Math.Sqrt(20.0)) < 1e-9,
            "Unknown heading produces RMS nominal with [|v_amb - v_body|, v_amb + v_body] bounds");

        var windyPt = new WeatherExposurePoint(noonUtc, new DateTime(2025, 6, 21, 12, 0, 0), new DateOnly(2025, 6, 21),
            8.0, 75.0, null, 6.0, 12.0, 400.0, 50.0, null, 2.0, 2.0, 0.0, 61);
        var walkRes = RelativeWindAndMicroclimateModel.Evaluate(windyPt, briskWalk, MicroclimateProfile.ExposedOpen, headingDeg: 0.0);
        Equal(ExposureApplicabilityStatus.ResearchOnly, walkRes.Applicability, "Brisk walk exposure is ResearchOnly");
        True(!walkRes.UsesMotionInAirSpeedInsteadOfWalkingPumping, "Walking keeps ambient air speed separate from walking speed");
        Equal(walkRes.PedestrianAmbientAirSpeedMs, walkRes.PhysicsEnvironmentAirSpeedMs, "Walking passes pedestrian ambient air speed to CA-04");
        Equal(briskWalk.NominalWalkingSpeedMs, walkRes.PhysicsEnvironmentWalkingSpeedMs, "Walking passes NominalWalkingSpeedMs once to CA-04");
        True(walkRes.PedestrianGustMs > walkRes.PedestrianAmbientAirSpeedMs && walkRes.Warnings.Any(w => w.Contains("gusts", StringComparison.OrdinalIgnoreCase)),
            "Gusts remain separate diagnostic and emit warning when elevated");
        Equal(GroundSurfaceType.WetPavement, walkRes.GroundContact.SurfaceType, "Rainy weather maps to WetPavement ground contact");

        var cycleRes = RelativeWindAndMicroclimateModel.Evaluate(windyPt, cycling, MicroclimateProfile.UrbanStreet, headingDeg: 0.0);
        True(cycleRes.UsesMotionInAirSpeedInsteadOfWalkingPumping, "Cycling passes vector-combined relative air speed instead of walking pumping");
        Equal(cycleRes.RelativeAirSpeedMs, cycleRes.PhysicsEnvironmentAirSpeedMs, "Cycling AirSpeedMs equals vector-combined RelativeAirSpeedMs");
        Equal(0.0, cycleRes.PhysicsEnvironmentWalkingSpeedMs, "Cycling sets WalkingSpeedMs to 0");

        var boundary = RelativeWindAndMicroclimateModel.BuildBoundaryEnvironment(
            windyPt, Warsaw.Latitude, Warsaw.Longitude, briskWalk, ShadeExposure.OpenSky, MicroclimateProfile.Suburban);
        Equal(ExposureApplicabilityStatus.ResearchOnly, boundary.Applicability, "Composed #128-#130 boundary environment succeeds");
        True(boundary.Environment is not null && boundary.Environment.AirSpeedMs == boundary.WindAndMicroclimate!.PhysicsEnvironmentAirSpeedMs,
            "Boundary environment carries non-double-counted air speed into ClothingPhysicsEnvironment");
        WeatherExposurePoint Precipitation(double? total, double? rain, double? snow, short code) =>
            new(noonUtc, windyPt.LocalTime, windyPt.AnalysisDate, 8, 75, null, 6, 12, 400, 50, null, total, rain, snow, code);
        BoundaryEnvironmentResult Boundary(WeatherExposurePoint point) =>
            RelativeWindAndMicroclimateModel.BuildBoundaryEnvironment(point, Warsaw.Latitude, Warsaw.Longitude, briskWalk);
        var snowBoundary = Boundary(Precipitation(2, 0, 1, 71));
        Equal(0.0, snowBoundary.Environment!.PrecipitationRateMmPerHr, "Snowfall does not become liquid garment rain");
        Equal(GroundSurfaceType.PackedSnow, snowBoundary.Environment.GroundContact!.SurfaceType, "Snow remains relevant to ground contact");
        Equal(2.0, boundary.Environment!.PrecipitationRateMmPerHr, "Measured rain drives liquid wetting");
        True(Boundary(Precipitation(null, null, null, 0)).Environment is null &&
             Boundary(Precipitation(2, null, null, 0)).Environment is null,
            "Unknown rain cannot be silently assumed dry or approximated using total precipitation");
        Equal(0.0, Boundary(Precipitation(0, null, null, 0)).Environment!.PrecipitationRateMmPerHr, "Known zero total establishes a dry interval");
        var explicitSnow = WeatherExposureAdapter.FromExplicitPoints("snow", WeatherSourceKind.SyntheticFixture, Warsaw, evening,
            [Precipitation(2, 0, 1, 71)]);
        var explicitRain = WeatherExposureAdapter.FromExplicitPoints("rain", WeatherSourceKind.SyntheticFixture, Warsaw, evening,
            [Precipitation(2, 2, 0, 61)]);
        True(explicitRain.SourceFingerprint != explicitSnow.SourceFingerprint,
            "Weather fingerprints distinguish rain from snow even when total precipitation matches");

        // =====================================================================
        // #131 CA-07.04: Historical scenarios (dependence preservation, exclusions, determinism)
        // =====================================================================
        var multiYears = new YearRange(2015, 2024);
        // Synthetic coupled climate: even years are cold & windy (-4 C, 9 m/s); odd years are mild & calm (+8 C, 2 m/s)
        var coupledHist = MakeWeatherArchive(Warsaw, multiYears, (utc, y) =>
            new Hour(y % 2 == 0 ? -4f : 8f, y % 2 == 0 ? 1.0f : 0f, y % 2 == 0 ? 1.0f : 0f, 0f, y % 2 == 0 ? (short)61 : (short)0));
        var coupledHw = MakeOptionalChunks(Warsaw, multiYears, WeatherGroup.HumidityAndWind, (utc, y) =>
            [70f, 0f, y % 2 == 0 ? 32.4f : 7.2f, y % 2 == 0 ? 45f : 10f, 0f]); // 9 m/s vs 2 m/s

        var blockSet = HistoricalScenarioGenerator.GenerateAllBlocks(
            coupledHist, multiYears, 1, 15, durationDays: 2,
            new LocalWindow(new TimeOnly(9, 0), new TimeOnly(12, 0)),
            coupledHw, requiredVariables: ScenarioRequiredVariables.CoreThermal);

        Equal(WeatherSourceKind.HistoricalReanalysis, blockSet.SourceKind, "HistoricalScenarioSet stamped HistoricalReanalysis");
        Equal(10, blockSet.TotalCandidateBlocks, "10 candidate years evaluated");
        Equal(10, blockSet.EligibleBlocks, "All 10 complete blocks eligible");
        True(blockSet.Scenarios.All(s => (s.MeanAirTemperatureC < 0 && s.MeanWindSpeed10mMs > 8) || (s.MeanAirTemperatureC > 5 && s.MeanWindSpeed10mMs < 3)),
            "Multivariate historical blocks strictly preserve exact cross-variable (cold+windy vs mild+calm) dependence");

        var repSet = HistoricalScenarioGenerator.SelectRepresentativeScenarios(blockSet, includeWetWindyStress: true);
        Equal(WeatherSourceKind.HistoricalRepresentativeSubset, repSet.SourceKind, "Representative weights cannot be used as empirical frequency weights");
        True(Math.Abs(repSet.Scenarios.Sum(s => s.Weight) - 1.0) < 1e-9, "Representative scenario weights sum to 1.0");
        True(repSet.Scenarios.Count >= 2 && repSet.Scenarios.Count <= 4, "Representative reduction selects compact deterministic subset");

        var bootA = HistoricalScenarioGenerator.BootstrapBlocks(blockSet, 25, seed: 42);
        var bootB = HistoricalScenarioGenerator.BootstrapBlocks(blockSet, 25, seed: 42);
        Equal(bootA.Scenarios.Select(s => s.SourceYear).ToArray().SequenceEqual(bootB.Scenarios.Select(s => s.SourceYear)), true,
            "Seeded block-bootstrap is bit-for-bit reproducible");

        // Feb 29 handling across non-leap years
        var leapSet = HistoricalScenarioGenerator.GenerateAllBlocks(
            coupledHist, new YearRange(2019, 2024), 2, 29, durationDays: 1,
            new LocalWindow(new TimeOnly(9, 0), new TimeOnly(12, 0)),
            coupledHw, requiredVariables: ScenarioRequiredVariables.CoreThermal);
        Equal(2, leapSet.EligibleBlocks, "Only 2020 and 2024 have Feb 29");
        Equal(4, leapSet.ExcludedBlocksByReason["NonExistentCalendarDate"], "Four non-leap years explicitly counted in ExcludedBlocksByReason");

        // =====================================================================
        // #132 CA-07.05: Forecast uncertainty (separation from reanalysis, ensemble & calibrated error)
        // =====================================================================
        var issueUtc = Utc(2025, 11, 1, 0);
        var detPoints = Enumerable.Range(1, 12).Select(h =>
        {
            var u = issueUtc + h * 3600L;
            var loc = DateTimeOffset.FromUnixTimeSeconds(u).UtcDateTime;
            return new WeatherExposurePoint(u, loc, DateOnly.FromDateTime(loc), 6.0, 70.0, null, 4.0, null, 100.0, 50.0, null, 0.0, 0.0, 0.0, 3, leadTimeHours: h);
        }).ToArray();

        var detId = new ForecastIdentity("Open-Meteo", "IFS-Det", issueUtc, Warsaw.Latitude, Warsaw.Longitude, 110, 0.1, 1, isEnsemble: false);
        var detSlice = new DeterministicForecastSlice(detId, Warsaw, new LocalWindow(default, default, true), detPoints);

        var climRef = new ClimatologyReference("clim:warsaw:nov", DatasetIdentity.OpenMeteoEra5(Warsaw.Latitude, Warsaw.Longitude, 110),
            new YearRange(1995, 2024), MeanAirTemperatureC: 4.0, StdDevAirTemperatureC: 4.5, MeanWindSpeed10mMs: 3.8, SampleDays: 900);

        var uncalSet = ForecastUncertaintyModel.FromDeterministic(detSlice, calibratedErrorProfile: null, climatologyBaseline: climRef);
        Equal(ForecastUncertaintyBasis.DeterministicPointOnly, uncalSet.UncertaintyBasis, "Without calibrated error profile, returns DeterministicPointOnly");
        True(uncalSet.Warnings.Any(w => w.Contains("UncalibratedDeterministicOnly", StringComparison.Ordinal)),
            "Refuses to fabricate uncertainty bounds without calibrated error profile");

        var errProfile = new LeadTimeErrorProfile(
            "err-profile-v1",
            "synthetic-calibration-fixture",
            [1.0, 6.0, 12.0],
            [0.6, 1.4, 2.4],
            [4.0, 8.0, 12.0],
            [0.4, 0.9, 1.5],
            temporalAr1Phi: 0.85,
            tempRhCorrelation: -0.40,
            tempWindCorrelation: 0.10,
            rhWindCorrelation: 0.0);
        var calSet = ForecastUncertaintyModel.FromDeterministic(detSlice, errProfile, memberCount: 64, seed: 7405, climatologyBaseline: climRef);
        Equal(ForecastUncertaintyBasis.CalibratedErrorModel, calSet.UncertaintyBasis, "Calibrated error profile produces CalibratedErrorModel");
        Equal(64, calSet.Members.Count, "64 correlated perturbation members generated");
        True(calSet.LeadSummaries[^1].AirTempSpreadSdC > calSet.LeadSummaries[0].AirTempSpreadSdC,
            "Forecast temperature spread grows with lead time");

        var reanalysisRejected = false;
        try { ForecastUncertaintyModel.EnsureForecastSource(WeatherSourceKind.HistoricalReanalysis); }
        catch (InvalidOperationException) { reanalysisRejected = true; }
        True(reanalysisRejected, "Forecast pipeline rejects HistoricalReanalysis source kind");
        var twoMemberId = new ForecastIdentity("fixture", "weighted", issueUtc, 52.2, 21, 100, 0.25, 2, isEnsemble: true);
        WeatherExposurePoint ForecastPoint(double temp, double lead) =>
            new(issueUtc, detPoints[0].LocalTime, detPoints[0].AnalysisDate, temp, leadTimeHours: lead);
        var weightedForecast = new EnsembleForecastSlice(twoMemberId, Warsaw, detSlice.Window,
            [new("warm", 0.9, [ForecastPoint(10, 0)]), new("cold", 0.1, [ForecastPoint(-10, 0)])]);
        var weightedSet = ForecastUncertaintyModel.FromEnsemble(weightedForecast);
        Equal(10.0, weightedSet.LeadSummaries[0].AirTempP50C, "A 90% warm member controls the weighted median");
        var weightedVerification = WeatherUncertaintyValidator.ValidateForecastEnsemble(
            [new("weighted", weightedSet, 0, 10, ObservedValidTimeUtc: issueUtc),
             new("wrong-time", weightedSet, 0, 10, ObservedValidTimeUtc: issueUtc + 3600)], 0);
        AssertWithin(0.2, weightedVerification.MeanCrpsC, 1e-10, "Weighted empirical CRPS");
        AssertWithin(0.01, weightedVerification.BinaryThresholdScore!.BrierScore, 1e-10, "Weighted cold-event Brier score");
        Equal(1, weightedVerification.ExcludedCases, "An observation at the wrong valid time is excluded");
        var leadCoverage = weightedVerification.LeadCoverage!.Single();
        Equal(new ForecastLeadVerificationCoverage(0, 1, 1), leadCoverage, "Valid and excluded denominators are reported by lead");
        ExpectClothingException<ArgumentException>(() => ForecastUncertaintyModel.FromEnsemble(weightedForecast with
        {
            Members = [new("bad-lead", 0.9, [ForecastPoint(10, 24)]), weightedForecast.Members[1]]
        }), "Reported lead time must agree with the forecast run and valid time");

        // =====================================================================
        // #133 CA-07.06: Garment uncertainty propagation (no probability distributions from engineering ranges)
        // =====================================================================
        var catalog = DefaultModularCatalog.V1;
        static GarmentInstance MakeGarment(ModularGarmentCatalog cat, string instId, string archId)
        {
            var entry = cat.GetEntry(archId);
            var res = VariantGeometryResolver.TryResolve(cat, archId);
            return new GarmentInstance(instId, res.Variant!, entry.Archetype.DefaultSlot, 0);
        }

        var outfit = new[]
        {
            MakeGarment(catalog, "g-tee", "top.tshirt_crew"),
            MakeGarment(catalog, "g-sweater", "mid.sweater_crew_fine"),
            MakeGarment(catalog, "g-chinos", "trousers.chinos")
        };
        var garmentReport = GarmentUncertaintyPropagator.Propagate(
            catalog, outfit, null, boundary.Environment!, stamped);

        Equal(PhysicsApplicabilityStatus.ResearchOnly, garmentReport.Applicability, "Garment uncertainty propagation succeeds");
        True(garmentReport.HasEngineeringSensitivityBounds, "Catalog garments report EngineeringSensitivityBounds");
        True(!garmentReport.IsStatisticalConfidenceInterval, "Engineering ranges are never labeled as statistical confidence intervals");
        Equal(UncertaintyKind.EngineeringSensitivityRange, garmentReport.EffectiveUncertaintyKind, "Effective uncertainty kind is EngineeringSensitivityRange");
        Equal(3, garmentReport.Attributions.Count, "Per-garment sensitivity attribution covers all 3 worn garments");
        True(garmentReport.Attributions[0].WeightedDryContributionM2KPerW >= garmentReport.Attributions[^1].WeightedDryContributionM2KPerW,
            "Garment attributions are sorted descending by weighted dry resistance contribution");

        var samplingBlocked = false;
        try { GarmentUncertaintyPropagator.EnsureProbabilisticSamplingAllowed(UncertaintyKind.EngineeringSensitivityRange); }
        catch (InvalidOperationException) { samplingBlocked = true; }
        True(samplingBlocked, "Guard blocks probabilistic sampling over EngineeringSensitivityRange");

        var weightedBlocks = blockSet.Scenarios.Select(s => (s, s.Weight)).ToArray();
        var composed = GarmentUncertaintyPropagator.ComposeWithWeatherScenarios(
            "Cold stress event",
            blockSet.SourceKind,
            weightedBlocks,
            garmentReport,
            (scenario, corner) =>
            {
                var threshold = corner switch
                {
                    GarmentSensitivityCorner.LowDryResistance => 10.0,
                    GarmentSensitivityCorner.HighDryResistance => -6.0,
                    _ => 0.0
                };
                return scenario.MeanAirTemperatureC < threshold;
            });
        True(composed.SensitivityMinProbability <= composed.NominalProbability &&
             composed.NominalProbability <= composed.SensitivityMaxProbability,
            "Outer garment sensitivity envelope brackets nominal weather scenario probability");
        True(!composed.IsGarmentBoundStatisticalCi, "Composed outer envelope explicitly marks IsGarmentBoundStatisticalCi=false");
        ExpectClothingException<ArgumentException>(() => GarmentUncertaintyPropagator.ComposeWithWeatherScenarios(
            "Invalid weights", blockSet.SourceKind, new[] { (blockSet.Scenarios[0], -1.0), (blockSet.Scenarios[1], 2.0) },
            garmentReport, (_, _) => true), "Positive total weight cannot hide a negative scenario weight");
        ExpectClothingException<ArgumentException>(() => GarmentUncertaintyPropagator.ComposeWithWeatherScenarios(
            "Representative picks", repSet.SourceKind, repSet.Scenarios.Select(s => (s, s.Weight)).ToArray(),
            garmentReport, (_, _) => true), "Representative selection weights cannot be used for probabilities");

        // =====================================================================
        // #134 CA-07.07: Statistical validation (chronological backtest, CRPS, coverage, honesty audit)
        // =====================================================================
        var backtest = WeatherUncertaintyValidator.BacktestHistoricalScenarios(
            coupledHist,
            multiYears,
            targetStartMonth: 1,
            targetStartDay: 15,
            durationDays: 1,
            window: new LocalWindow(new TimeOnly(9, 0), new TimeOnly(12, 0)),
            eventPredicate: s => s.Points.Average(p => p.AirTemperatureC!.Value) < 0.0 && s.Points.Average(p => p.WindSpeed10mMs!.Value) > 6.0,
            marginalJointPredicate: (t, w) => t < 0.0 && w > 6.0,
            humidityAndWindChunks: coupledHw,
            requiredVariables: ScenarioRequiredVariables.CoreThermal,
            minimumTrainingYears: 4,
            seed: 7407,
            eventDescription: "Joint cold (<0 C) and windy (>6 m/s) exposure");

        Equal(6, backtest.ValidTestYears, "Expanding chronological holdout evaluates 2019..2024 (6 years)");
        Equal(0, backtest.ExcludedTestYears, "No incomplete years excluded in clean coupled fixture");
        True(backtest.IsSampleSufficient, "6 valid test years satisfies minimum sample threshold");
        True(backtest.BlockPreservesDependenceBetter,
            $"Multivariate block Brier ({backtest.MultivariateBlockScore.BrierScore:F4}) <= marginal-independent shuffled Brier ({backtest.MarginalIndependentScore.BrierScore:F4})");
        var noComparator = WeatherUncertaintyValidator.BacktestHistoricalScenarios(
            coupledHist, multiYears, 1, 15, 1, new LocalWindow(new TimeOnly(9, 0), new TimeOnly(12, 0)),
            s => s.Points[0].AirTemperatureC < 0, humidityAndWindChunks: coupledHw, minimumTrainingYears: 4);
        True(noComparator.MultivariateBlockScore.BrierSkillScore is null && noComparator.MarginalIndependentScore.EvaluatedCases == 0,
            "No same-event comparator means no comparative skill score");

        // Forecast ensemble validation (CRPS, 80% coverage, Brier vs climatology)
        var verifCases = new List<ForecastVerificationCase>();
        var verifRng = new Random(74070);
        for (var i = 0; i < 20; i++)
        {
            var obs = 6.0 + (verifRng.NextDouble() * 2.0 - 1.0) * 1.5; // well-calibrated around 6 C within +/-1.5 C
            verifCases.Add(new ForecastVerificationCase($"fc-{i}", calSet, PointIndex: 5, ObservedAirTemperatureC: obs));
        }
        var fcVal = WeatherUncertaintyValidator.ValidateForecastEnsemble(verifCases, coldThresholdC: 5.5, minimumRequiredCases: 10);
        Equal(20, fcVal.ValidCases, "All 20 forecast verification cases valid");
        True(fcVal.IsSampleSufficient, "Forecast validation meets sample sufficiency");
        True(double.IsFinite(fcVal.MeanCrpsC) && fcVal.MeanCrpsC >= 0.0 && fcVal.MeanCrpsC < 2.0,
            $"Calibrated ensemble achieves low empirical CRPS ({fcVal.MeanCrpsC:F3} C)");
        True(fcVal.Nominal80IntervalCoverageRate >= 0.5 && fcVal.Nominal80IntervalCoverageRate <= 1.0,
            $"Nominal 80% interval coverage is well-behaved ({fcVal.Nominal80IntervalCoverageRate:P0})");
        True(fcVal.BinaryThresholdScore is not null && fcVal.BinaryThresholdScore.BaselineBrierScore.HasValue,
            "Forecast binary verification scores against ClimatologyReference baseline");

        // Honesty audit passes on genuine report and fails on fabricated statistical CI claim
        var auditPass = WeatherUncertaintyValidator.AuditGarmentUncertaintyHonesty(garmentReport);
        True(auditPass.Passed, "Honesty audit passes for valid GarmentUncertaintyReport");
        var tamperedReport = garmentReport with { IsStatisticalConfidenceInterval = true };
        var auditFail = WeatherUncertaintyValidator.AuditGarmentUncertaintyHonesty(tamperedReport);
        True(!auditFail.Passed && auditFail.Violations.Count > 0,
            "Honesty audit catches fabricated IsStatisticalConfidenceInterval=true on EngineeringSensitivityRange");
    }

    private static CityHistory MakeWeatherArchive(
        City city,
        YearRange range,
        Func<long, int, Hour> sample,
        ArchiveProviderId provider = ArchiveProviderId.OpenMeteoEra5)
    {
        var chunks = new Dictionary<int, ArchiveChunk>();
        var ds = DatasetIdentity.ForProvider(provider, city.Latitude, city.Longitude, 110);
        for (var y = range.First - 1; y <= range.Last + 1; y++)
        {
            var start = CityHistory.UtcJanuary(y);
            var end = CityHistory.UtcJanuary(y + 1);
            var count = (int)((end - start) / 3600L);
            var hours = new Hour[count];
            for (var i = 0; i < count; i++)
                hours[i] = sample(start + i * 3600L, y);
            chunks[y] = new ArchiveChunk(start, hours, city.Latitude, city.Longitude, 110, ds);
        }
        return new CityHistory(city, chunks);
    }

    private static Dictionary<int, OptionalChunk> MakeOptionalChunks(
        City city,
        YearRange range,
        WeatherGroup group,
        Func<long, int, float[]> sample)
    {
        var chunks = new Dictionary<int, OptionalChunk>();
        var ds = OptionalWeather.Identity(group, city.Latitude, city.Longitude, 110, ArchiveProviderId.OpenMeteoEra5);
        var colCount = OptionalWeather.Fields(group).Count;
        for (var y = range.First - 1; y <= range.Last + 1; y++)
        {
            var start = CityHistory.UtcJanuary(y);
            var end = CityHistory.UtcJanuary(y + 1);
            var count = (int)((end - start) / 3600L);
            var cols = Enumerable.Range(0, colCount).Select(_ => new float[count]).ToArray();
            for (var i = 0; i < count; i++)
            {
                var vals = sample(start + i * 3600L, y);
                for (var c = 0; c < colCount; c++)
                    cols[c][i] = vals[c];
            }
            chunks[y] = new OptionalChunk(group, ds, start, cols);
        }
        return chunks;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "WeatherAnalyser.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }
}

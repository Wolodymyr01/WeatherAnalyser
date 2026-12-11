using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.Weather;

/// <summary>
/// Explicit local microclimate adjustment parameters (#130).
/// Offsets carry ProvenanceTier.D and never silently replace gridded reanalysis metadata.
/// </summary>
public sealed record MicroclimateProfile
{
    public string ProfileId { get; }
    public MicroclimateKind Kind { get; }
    public TerrainRoughnessClass Roughness { get; }
    public double ShelterFactor { get; }
    public double TemperatureOffsetC { get; }
    public double HumidityOffsetPct { get; }
    public double IndoorAirSpeedMs { get; }
    public double GroundTempOffsetC { get; }

    public MicroclimateProfile(
        string profileId,
        MicroclimateKind kind,
        TerrainRoughnessClass roughness,
        double shelterFactor = 1.0,
        double temperatureOffsetC = 0.0,
        double humidityOffsetPct = 0.0,
        double indoorAirSpeedMs = 0.15,
        double groundTempOffsetC = 0.0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (!Enum.IsDefined(roughness))
            throw new ArgumentOutOfRangeException(nameof(roughness));
        if (!double.IsFinite(shelterFactor) || shelterFactor <= 0.0 || shelterFactor > 1.5)
            throw new ArgumentOutOfRangeException(nameof(shelterFactor), "ShelterFactor must be finite in (0, 1.5].");
        if (!double.IsFinite(temperatureOffsetC) || temperatureOffsetC < -10.0 || temperatureOffsetC > 10.0)
            throw new ArgumentOutOfRangeException(nameof(temperatureOffsetC));
        if (!double.IsFinite(humidityOffsetPct) || humidityOffsetPct < -30.0 || humidityOffsetPct > 30.0)
            throw new ArgumentOutOfRangeException(nameof(humidityOffsetPct));
        if (!double.IsFinite(indoorAirSpeedMs) || indoorAirSpeedMs < 0.0 || indoorAirSpeedMs > 2.0)
            throw new ArgumentOutOfRangeException(nameof(indoorAirSpeedMs));
        if (!double.IsFinite(groundTempOffsetC) || groundTempOffsetC < -15.0 || groundTempOffsetC > 15.0)
            throw new ArgumentOutOfRangeException(nameof(groundTempOffsetC));

        ProfileId = profileId;
        Kind = kind;
        Roughness = roughness;
        ShelterFactor = shelterFactor;
        TemperatureOffsetC = temperatureOffsetC;
        HumidityOffsetPct = humidityOffsetPct;
        IndoorAirSpeedMs = indoorAirSpeedMs;
        GroundTempOffsetC = groundTempOffsetC;
    }

    public static MicroclimateProfile ExposedOpen { get; } = new("micro.exposed_open", MicroclimateKind.ExposedOpen, TerrainRoughnessClass.OpenFlat, 1.0, 0.0, 0.0);
    public static MicroclimateProfile Suburban { get; } = new("micro.suburban", MicroclimateKind.Suburban, TerrainRoughnessClass.Suburban, 0.90, 0.3, 0.0);
    public static MicroclimateProfile UrbanStreet { get; } = new("micro.urban_street", MicroclimateKind.UrbanOpen, TerrainRoughnessClass.UrbanStreet, 0.85, 1.0, -2.0);
    public static MicroclimateProfile UrbanShaded { get; } = new("micro.urban_shaded", MicroclimateKind.UrbanShaded, TerrainRoughnessClass.ShelteredCourtyard, 0.65, 0.5, 0.0);
    public static MicroclimateProfile Indoor { get; } = new("micro.indoor", MicroclimateKind.Indoor, TerrainRoughnessClass.ShelteredCourtyard, 1.0, 0.0, 0.0, indoorAirSpeedMs: 0.15);
}

/// <summary>
/// Output of CA-07.03 (#130) relative wind and microclimate transform.
/// Keeps pedestrian ambient wind, motion-combined relative air speed, gust diagnostics,
/// and walking pumping speed structurally separate to prevent double-counting with CA-04.
/// </summary>
public sealed record RelativeWindAndMicroclimateResult(
    ExposureApplicabilityStatus Applicability,
    double LocalAirTemperatureC,
    double LocalRelativeHumidityPct,
    double PedestrianAmbientAirSpeedMs,
    double RelativeAirSpeedMs,
    SensitivityInterval RelativeAirSpeedBoundsMs,
    double? PedestrianGustMs,
    double PhysicsEnvironmentAirSpeedMs,
    double PhysicsEnvironmentWalkingSpeedMs,
    bool UsesMotionInAirSpeedInsteadOfWalkingPumping,
    GroundContactCondition GroundContact,
    ProvenanceTier ProvenanceTier,
    IReadOnlyList<string> Assumptions,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> UnsupportedReasons);

/// <summary>
/// CA-07.03 (#130): Logarithmic 10 m -> pedestrian wind reduction, vector-combined relative wind
/// with ActivityCatalog (#115), microclimate offsets, and non-double-counted boundary mapping
/// into ClothingPhysicsEnvironment (#105/#108).
/// </summary>
public static class RelativeWindAndMicroclimateModel
{
    public const double ReferenceWindHeightM = 10.0;
    public const double DefaultPedestrianHeightM = 1.2;
    public const double OutdoorStillAirFloorMs = 0.10;
    public const double OuterMaxAirSpeedMs = 25.0;

    public static double RoughnessLengthM(TerrainRoughnessClass roughness) => roughness switch
    {
        TerrainRoughnessClass.OpenFlat => 0.03,
        TerrainRoughnessClass.Suburban => 0.30,
        TerrainRoughnessClass.UrbanStreet => 0.80,
        TerrainRoughnessClass.ShelteredCourtyard => 0.80,
        _ => throw new ArgumentOutOfRangeException(nameof(roughness))
    };

    /// <summary>
    /// Logarithmic wind-profile reduction factor from 10 m to pedestrian height z (m),
    /// scaled by explicit shelter factor.
    /// </summary>
    public static double HeightReductionFactor(
        TerrainRoughnessClass roughness,
        double shelterFactor = 1.0,
        double pedestrianHeightM = DefaultPedestrianHeightM)
    {
        if (!double.IsFinite(shelterFactor) || shelterFactor <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(shelterFactor));
        if (!double.IsFinite(pedestrianHeightM) || pedestrianHeightM <= 0.1 || pedestrianHeightM > ReferenceWindHeightM)
            throw new ArgumentOutOfRangeException(nameof(pedestrianHeightM));

        var z0 = RoughnessLengthM(roughness);
        // Clamp ratio to prevent z <= z0 singularity in dense urban canopies.
        var effectiveZ = Math.Max(pedestrianHeightM, z0 * 1.5);
        var ratio = Math.Log(effectiveZ / z0) / Math.Log(ReferenceWindHeightM / z0);
        return Math.Clamp(ratio * shelterFactor, 0.10, 1.50);
    }

    /// <summary>
    /// Vector combination of pedestrian ambient wind and body travel speed.
    /// HeadingDeg = 0 is direct headwind, 90 is crosswind, 180 is direct tailwind.
    /// When headingDeg is null, returns RMS nominal with [|v_amb - v_body|, v_amb + v_body] bounds.
    /// </summary>
    public static (double NominalMs, SensitivityInterval DirectionalBoundsMs) CombineWindAndMotion(
        double ambientAirSpeedMs,
        double bodyTravelSpeedMs,
        double? headingDeg = null)
    {
        if (!double.IsFinite(ambientAirSpeedMs) || ambientAirSpeedMs < 0.0)
            throw new ArgumentOutOfRangeException(nameof(ambientAirSpeedMs));
        if (!double.IsFinite(bodyTravelSpeedMs) || bodyTravelSpeedMs < 0.0)
            throw new ArgumentOutOfRangeException(nameof(bodyTravelSpeedMs));

        var minRel = Math.Abs(ambientAirSpeedMs - bodyTravelSpeedMs);
        var maxRel = ambientAirSpeedMs + bodyTravelSpeedMs;

        if (headingDeg is double theta)
        {
            if (!double.IsFinite(theta))
                throw new ArgumentOutOfRangeException(nameof(headingDeg));
            var rad = theta * Math.PI / 180.0;
            var squared = Math.Max(0.0,
                ambientAirSpeedMs * ambientAirSpeedMs
                + bodyTravelSpeedMs * bodyTravelSpeedMs
                + 2.0 * ambientAirSpeedMs * bodyTravelSpeedMs * Math.Cos(rad));
            var exact = Math.Sqrt(squared);
            return (exact, SensitivityInterval.CreateOrdered(exact, exact, exact));
        }

        var rms = Math.Sqrt(ambientAirSpeedMs * ambientAirSpeedMs + bodyTravelSpeedMs * bodyTravelSpeedMs);
        return (rms, SensitivityInterval.CreateOrdered(minRel, rms, maxRel));
    }

    public static RelativeWindAndMicroclimateResult Evaluate(
        WeatherExposurePoint point,
        ActivityDefinition activity,
        MicroclimateProfile? microclimate = null,
        double? headingDeg = null,
        double? bodyTravelSpeedOverrideMs = null,
        double pedestrianHeightM = DefaultPedestrianHeightM)
    {
        ArgumentNullException.ThrowIfNull(point);
        ArgumentNullException.ThrowIfNull(activity);

        var profile = microclimate ?? MicroclimateProfile.Suburban;
        var warnings = new List<string>();
        var unsupported = new List<string>();
        var assumptions = new List<string>
        {
            $"Microclimate '{profile.ProfileId}' ({profile.Kind}, roughness={profile.Roughness}, shelter={profile.ShelterFactor:0.##}).",
            $"Activity '{activity.Id}' (posture={activity.DefaultPosture}, nominalSpeed={activity.NominalWalkingSpeedMs:0.##} m/s)."
        };

        if (point.AirTemperatureC is not { } rawTempC || !double.IsFinite(rawTempC))
            unsupported.Add("Valid AirTemperatureC is required.");
        if (point.RelativeHumidityPct is not { } rawRhPct || !double.IsFinite(rawRhPct))
            unsupported.Add("Valid RelativeHumidityPct is required.");

        var isIndoor = profile.Kind == MicroclimateKind.Indoor;
        if (!isIndoor && (point.WindSpeed10mMs is not { } rawWind || !double.IsFinite(rawWind)))
            unsupported.Add("Valid WindSpeed10mMs is required for outdoor wind transform.");

        var bodySpeedMs = bodyTravelSpeedOverrideMs ?? activity.NominalWalkingSpeedMs;
        if (!double.IsFinite(bodySpeedMs) || bodySpeedMs < 0.0 || bodySpeedMs > 20.0)
            unsupported.Add($"Body travel speed ({bodySpeedMs}) must be finite in [0, 20] m/s.");

        if (headingDeg is double h && !double.IsFinite(h))
            unsupported.Add("HeadingDeg must be finite when supplied.");

        if (unsupported.Count > 0)
            return Unsupported(assumptions, warnings, unsupported);

        var localTempC = point.AirTemperatureC!.Value + profile.TemperatureOffsetC;
        var localRhPct = Math.Clamp(point.RelativeHumidityPct!.Value + profile.HumidityOffsetPct, 0.0, 100.0);

        if (localTempC < -40.0 || localTempC > 55.0)
            unsupported.Add($"LocalAirTemperatureC ({localTempC:F1} degC) is outside sci-spec-v1 outer bounds [-40, 55] degC.");

        double pedAmbientMs;
        double? pedGustMs = null;

        if (isIndoor)
        {
            pedAmbientMs = profile.IndoorAirSpeedMs;
            assumptions.Add($"Indoor mode overrides gridded 10 m wind with still-air speed {pedAmbientMs:0.##} m/s.");
        }
        else
        {
            var factor = HeightReductionFactor(profile.Roughness, profile.ShelterFactor, pedestrianHeightM);
            pedAmbientMs = Math.Max(OutdoorStillAirFloorMs, point.WindSpeed10mMs!.Value * factor);
            if (point.WindGust10mMs is double gust10m)
                pedGustMs = Math.Max(pedAmbientMs, gust10m * factor);
            assumptions.Add($"Logarithmic 10 m -> {pedestrianHeightM:0.##} m wind reduction factor={factor:0.###} (gridded ERA5 wind does not resolve street-level channeling).");
        }

        var (relNominalMs, relBoundsMs) = CombineWindAndMotion(pedAmbientMs, bodySpeedMs, headingDeg);
        if (headingDeg is null && bodySpeedMs > 0.0 && pedAmbientMs > OutdoorStillAirFloorMs)
            assumptions.Add("Wind heading unknown: relative air speed uses RMS nominal with [|v_amb - v_body|, v_amb + v_body] EngineeringSensitivityRange.");

        // Prevent double-counting with CA-04 WindAndVentilationModel & LocalThermalResistanceModel:
        // - Walking/running (Standing posture with walking speed <= 4 m/s): pass ambient air speed and WalkingSpeedMs separately.
        // - Seated forward motion (e.g., cycling) or speed > 4 m/s: pass vector-combined RelativeAirSpeedMs as AirSpeedMs and WalkingSpeedMs = 0.
        var usesMotionInAirSpeed = (activity.DefaultPosture == BodyPosture.Sitting && bodySpeedMs > 0.0) || bodySpeedMs > 4.0;
        var envAirSpeedMs = usesMotionInAirSpeed ? relNominalMs : pedAmbientMs;
        var envWalkSpeedMs = usesMotionInAirSpeed ? 0.0 : bodySpeedMs;

        if (usesMotionInAirSpeed)
            assumptions.Add("Non-walking forward motion (e.g. cycling): passed vector-combined RelativeAirSpeedMs to AirSpeedMs with WalkingSpeedMs=0 to avoid walking-pumping distortion.");
        else
            assumptions.Add("Walking/standing motion: passed PedestrianAmbientAirSpeedMs to AirSpeedMs and body speed to WalkingSpeedMs so CA-04 applies pumping once.");

        if (envAirSpeedMs > OuterMaxAirSpeedMs || relNominalMs > OuterMaxAirSpeedMs)
            unsupported.Add($"Effective air speed ({Math.Max(envAirSpeedMs, relNominalMs):F1} m/s) exceeds sci-spec-v1 outer bound {OuterMaxAirSpeedMs} m/s.");

        if (pedGustMs is double g && g > pedAmbientMs * 1.6)
            warnings.Add($"Peak pedestrian wind gusts ({g:F1} m/s) substantially exceed mean pedestrian wind ({pedAmbientMs:F1} m/s); gusts are reported separately and not averaged into AirSpeedMs.");

        if (unsupported.Count > 0)
            return Unsupported(assumptions, warnings, unsupported);

        var ground = DeriveGroundContact(point, localTempC, activity, profile, isIndoor);

        return new RelativeWindAndMicroclimateResult(
            ExposureApplicabilityStatus.ResearchOnly,
            localTempC,
            localRhPct,
            pedAmbientMs,
            relNominalMs,
            relBoundsMs,
            pedGustMs,
            envAirSpeedMs,
            envWalkSpeedMs,
            usesMotionInAirSpeed,
            ground,
            ProvenanceTier.D,
            new ReadOnlyCollection<string>(assumptions),
            new ReadOnlyCollection<string>(warnings),
            new ReadOnlyCollection<string>(unsupported));
    }

    /// <summary>
    /// Composes #128, #129, and #130 into a standalone, non-double-counted ClothingPhysicsEnvironment
    /// boundary input without running physiology (composed transient replay belongs to #195).
    /// </summary>
    public static BoundaryEnvironmentResult BuildBoundaryEnvironment(
        WeatherExposurePoint point,
        double latitudeDeg,
        double longitudeDeg,
        ActivityDefinition activity,
        ShadeExposure? shade = null,
        MicroclimateProfile? microclimate = null,
        double? headingDeg = null,
        RadiationFallbackPolicy radiationFallback = RadiationFallbackPolicy.FailUnsupported)
    {
        ArgumentNullException.ThrowIfNull(point);
        ArgumentNullException.ThrowIfNull(activity);

        var effectiveShade = shade ?? (microclimate?.Kind == MicroclimateKind.Indoor ? ShadeExposure.Indoor : ShadeExposure.OpenSky);
        var effectiveMicroclimate = microclimate ?? (effectiveShade.IsIndoor ? MicroclimateProfile.Indoor : MicroclimateProfile.Suburban);
        var wind = Evaluate(point, activity, effectiveMicroclimate, headingDeg);

        // Pass microclimate-adjusted air temp into radiation model via a point copy if wind succeeded.
        var radPoint = wind.Applicability == ExposureApplicabilityStatus.ResearchOnly
            ? new WeatherExposurePoint(
                point.UtcSeconds,
                point.LocalTime,
                point.AnalysisDate,
                wind.LocalAirTemperatureC,
                wind.LocalRelativeHumidityPct,
                point.DewPointC,
                point.WindSpeed10mMs,
                point.WindGust10mMs,
                point.ShortwaveRadiationWPerM2,
                point.CloudCoverPct,
                point.SunshineDurationSec,
                point.PrecipitationMmPerHr,
                point.RainMmPerHr,
                point.SnowfallCmPerHr,
                point.WeatherCode,
                point.LeadTimeHours)
            : point;

        var rad = RadiationAndShadeModel.Evaluate(
            radPoint,
            latitudeDeg,
            longitudeDeg,
            effectiveShade,
            activity.DefaultPosture,
            wind.GroundContact.SurfaceType,
            wind.GroundContact.GroundTemperatureC,
            fallbackPolicy: radiationFallback);

        var warnings = new List<string>();
        warnings.AddRange(wind.Warnings);
        warnings.AddRange(rad.Warnings);

        var unsupported = new List<string>();
        unsupported.AddRange(wind.UnsupportedReasons);
        unsupported.AddRange(rad.UnsupportedReasons);
        if (effectiveShade.IsIndoor != (effectiveMicroclimate.Kind == MicroclimateKind.Indoor))
            unsupported.Add("Shade and microclimate must agree on indoor exposure.");
        double? rainRate = effectiveShade.IsIndoor ? 0.0 : point.RainMmPerHr ??
            (point.PrecipitationMmPerHr == 0.0 ? 0.0 : null);
        if (rainRate is null)
            unsupported.Add("Outdoor garment wetting requires liquid rain or a known zero total precipitation interval.");

        var worstTier = (ProvenanceTier)Math.Max((int)wind.ProvenanceTier, (int)rad.ProvenanceTier);

        if (unsupported.Count > 0)
        {
            return new BoundaryEnvironmentResult(
                ExposureApplicabilityStatus.Unsupported,
                null,
                rad,
                wind,
                worstTier,
                new ReadOnlyCollection<string>(warnings),
                new ReadOnlyCollection<string>(unsupported));
        }

        var env = new ClothingPhysicsEnvironment(
            AirTemperatureC: wind.LocalAirTemperatureC,
            MeanRadiantTemperatureC: rad.MeanRadiantTemperatureC,
            RelativeHumidityPct: wind.LocalRelativeHumidityPct,
            AirSpeedMs: wind.PhysicsEnvironmentAirSpeedMs,
            WalkingSpeedMs: wind.PhysicsEnvironmentWalkingSpeedMs,
            PrecipitationRateMmPerHr: rainRate!.Value,
            GroundContact: wind.GroundContact);

        return new BoundaryEnvironmentResult(
            ExposureApplicabilityStatus.ResearchOnly,
            env,
            rad,
            wind,
            worstTier,
            new ReadOnlyCollection<string>(warnings),
            new ReadOnlyCollection<string>(unsupported));
    }

    private static GroundContactCondition DeriveGroundContact(
        WeatherExposurePoint point,
        double localTempC,
        ActivityDefinition activity,
        MicroclimateProfile profile,
        bool isIndoor)
    {
        var footMode = activity.DefaultPosture switch
        {
            BodyPosture.Sitting => FootActivityMode.Seated,
            _ when activity.NominalWalkingSpeedMs > 0.25 => FootActivityMode.Walking,
            _ => FootActivityMode.Standing
        };

        if (isIndoor)
            return new GroundContactCondition(localTempC + profile.GroundTempOffsetC, GroundSurfaceType.IndoorFloor, footMode, 0.0);

        var weatherType = point.WeatherCode is short c ? ClimateAnalysis.Classify(c) : WeatherType.Other;
        GroundSurfaceType surface;
        double standingWaterM = 0.0;

        if (weatherType == WeatherType.FreezingPrecipitation)
            surface = GroundSurfaceType.Ice;
        else if (weatherType == WeatherType.Snow || (point.SnowfallCmPerHr ?? 0.0) > 0.05)
            surface = GroundSurfaceType.PackedSnow;
        else if (point.RainMmPerHr is > 0.2 || weatherType is WeatherType.Rain or WeatherType.Thunderstorm)
        {
            surface = GroundSurfaceType.WetPavement;
            standingWaterM = point.RainMmPerHr is >= 5.0 ? 0.005 : 0.001;
        }
        else if (profile.Kind == MicroclimateKind.ExposedOpen)
            surface = GroundSurfaceType.DrySoilOrGrass;
        else
            surface = GroundSurfaceType.DryPavement;

        var groundTempC = Math.Clamp(localTempC + profile.GroundTempOffsetC, -50.0, 75.0);
        if (surface is GroundSurfaceType.PackedSnow or GroundSurfaceType.Ice)
            groundTempC = Math.Min(groundTempC, 0.0);

        return new GroundContactCondition(groundTempC, surface, footMode, standingWaterM);
    }

    private static RelativeWindAndMicroclimateResult Unsupported(
        List<string> assumptions,
        List<string> warnings,
        List<string> unsupported) =>
        new(
            ExposureApplicabilityStatus.Unsupported,
            double.NaN,
            double.NaN,
            double.NaN,
            double.NaN,
            new SensitivityInterval(double.NaN, double.NaN, double.NaN),
            null,
            double.NaN,
            double.NaN,
            false,
            new GroundContactCondition(),
            ProvenanceTier.D,
            new ReadOnlyCollection<string>(assumptions),
            new ReadOnlyCollection<string>(warnings),
            new ReadOnlyCollection<string>(unsupported));
}

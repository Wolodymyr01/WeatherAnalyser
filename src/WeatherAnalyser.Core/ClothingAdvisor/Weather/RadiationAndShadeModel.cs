using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.Weather;

/// <summary>
/// Explicit shade and urban-canopy radiative modifier (#129).
/// </summary>
public sealed record ShadeExposure
{
    public string ProfileId { get; }
    public double SkyViewFactor { get; }
    public double DirectSolarTransmittance { get; }
    public double SurroundingSurfaceTempOffsetC { get; }
    public bool IsIndoor { get; }

    public ShadeExposure(
        string profileId,
        double skyViewFactor,
        double directSolarTransmittance,
        double surroundingSurfaceTempOffsetC = 0.0,
        bool isIndoor = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);
        if (!double.IsFinite(skyViewFactor) || skyViewFactor < 0.0 || skyViewFactor > 1.0)
            throw new ArgumentOutOfRangeException(nameof(skyViewFactor), "SkyViewFactor must be finite in [0, 1].");
        if (!double.IsFinite(directSolarTransmittance) || directSolarTransmittance < 0.0 || directSolarTransmittance > 1.0)
            throw new ArgumentOutOfRangeException(nameof(directSolarTransmittance), "DirectSolarTransmittance must be finite in [0, 1].");
        if (!double.IsFinite(surroundingSurfaceTempOffsetC) || surroundingSurfaceTempOffsetC < -15.0 || surroundingSurfaceTempOffsetC > 25.0)
            throw new ArgumentOutOfRangeException(nameof(surroundingSurfaceTempOffsetC), "SurroundingSurfaceTempOffsetC must be finite in [-15, 25] degC.");

        ProfileId = profileId;
        SkyViewFactor = skyViewFactor;
        DirectSolarTransmittance = directSolarTransmittance;
        SurroundingSurfaceTempOffsetC = surroundingSurfaceTempOffsetC;
        IsIndoor = isIndoor;
    }

    public static ShadeExposure OpenSky { get; } = new("shade.open_sky", 1.0, 1.0, 0.0, false);
    public static ShadeExposure PartialShade { get; } = new("shade.partial_canopy", 0.55, 0.35, 0.5, false);
    public static ShadeExposure DeepShade { get; } = new("shade.deep_urban", 0.25, 0.0, 1.0, false);
    public static ShadeExposure Indoor { get; } = new("shade.indoor", 0.0, 0.0, 0.0, true);
}

/// <summary>
/// Output of CA-07.02 (#129) radiation and shade evaluation with explicit MRT sensitivity bounds
/// (EngineeringSensitivityRange, never a statistical confidence interval).
/// </summary>
public sealed record RadiantExposureResult(
    ExposureApplicabilityStatus Applicability,
    double MeanRadiantTemperatureC,
    SensitivityInterval MeanRadiantTemperatureBoundsC,
    double SolarElevationDeg,
    double DirectNormalIrradianceWPerM2,
    double DiffuseHorizontalIrradianceWPerM2,
    double LongwaveSkyWPerM2,
    double AbsorbedShortwaveWPerM2,
    double GroundAlbedo,
    ProvenanceTier ProvenanceTier,
    UncertaintyKind UncertaintyKind,
    IReadOnlyList<string> Assumptions,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> UnsupportedReasons);

/// <summary>
/// CA-07.02 (#129): Deterministic solar geometry, direct/diffuse shortwave partition,
/// sky/ground/canopy longwave exchange, and shade-adjusted Mean Radiant Temperature (MRT) model.
/// </summary>
public static class RadiationAndShadeModel
{
    public const double StefanBoltzmann = 5.670374419e-8;
    public const double SolarConstantWPerM2 = 1361.0;
    public const double DefaultClothingShortwaveAbsorptance = 0.70;
    public const double HumanLongwaveEmissivity = 0.97;
    public const double GroundLongwaveEmissivity = 0.95;

    // sci-spec-v1 outer research bounds for MRT
    public const double OuterMinMrtC = -45.0;
    public const double OuterMaxMrtC = 80.0;

    /// <summary>
    /// Computes deterministic solar elevation angle (degrees) using NOAA/Spencer equations.
    /// </summary>
    public static double ComputeSolarElevationDeg(long utcSeconds, double latitudeDeg, double longitudeDeg)
    {
        if (!double.IsFinite(latitudeDeg) || latitudeDeg < -90.0 || latitudeDeg > 90.0)
            throw new ArgumentOutOfRangeException(nameof(latitudeDeg));
        if (!double.IsFinite(longitudeDeg) || longitudeDeg < -180.0 || longitudeDeg > 180.0)
            throw new ArgumentOutOfRangeException(nameof(longitudeDeg));

        var utc = DateTimeOffset.FromUnixTimeSeconds(utcSeconds).UtcDateTime;
        var dayOfYear = utc.DayOfYear;
        var hourUtc = utc.Hour + utc.Minute / 60.0 + utc.Second / 3600.0;
        var gamma = 2.0 * Math.PI / 365.0 * (dayOfYear - 1 + (hourUtc - 12.0) / 24.0);

        var eqTimeMin = 229.18 * (
            0.000075
            + 0.001868 * Math.Cos(gamma)
            - 0.032077 * Math.Sin(gamma)
            - 0.014615 * Math.Cos(2.0 * gamma)
            - 0.040849 * Math.Sin(2.0 * gamma));

        var declRad = 0.006918
            - 0.399912 * Math.Cos(gamma)
            + 0.070257 * Math.Sin(gamma)
            - 0.006758 * Math.Cos(2.0 * gamma)
            + 0.000907 * Math.Sin(2.0 * gamma)
            - 0.002697 * Math.Cos(3.0 * gamma)
            + 0.001480 * Math.Sin(3.0 * gamma);

        var trueSolarTimeMin = hourUtc * 60.0 + eqTimeMin + 4.0 * longitudeDeg;
        var hourAngleDeg = trueSolarTimeMin / 4.0 - 180.0;
        var hourAngleRad = hourAngleDeg * Math.PI / 180.0;
        var latRad = latitudeDeg * Math.PI / 180.0;

        var sinElev = Math.Clamp(
            Math.Sin(latRad) * Math.Sin(declRad) + Math.Cos(latRad) * Math.Cos(declRad) * Math.Cos(hourAngleRad),
            -1.0,
            1.0);
        return Math.Asin(sinElev) * 180.0 / Math.PI;
    }

    public static double GroundAlbedoFor(GroundSurfaceType surfaceType) => surfaceType switch
    {
        GroundSurfaceType.DryPavement => 0.15,
        GroundSurfaceType.WetPavement => 0.10,
        GroundSurfaceType.DrySoilOrGrass => 0.22,
        GroundSurfaceType.PackedSnow => 0.70,
        GroundSurfaceType.Ice => 0.45,
        GroundSurfaceType.IndoorFloor => 0.20,
        _ => 0.18
    };

    /// <summary>
    /// Evaluates Mean Radiant Temperature (MRT) and radiative components for a single exposure point.
    /// </summary>
    public static RadiantExposureResult Evaluate(
        WeatherExposurePoint point,
        double latitudeDeg,
        double longitudeDeg,
        ShadeExposure? shade = null,
        BodyPosture posture = BodyPosture.Standing,
        GroundSurfaceType groundSurface = GroundSurfaceType.DryPavement,
        double? groundTemperatureC = null,
        double clothingShortwaveAbsorptance = DefaultClothingShortwaveAbsorptance,
        RadiationFallbackPolicy fallbackPolicy = RadiationFallbackPolicy.FailUnsupported)
    {
        ArgumentNullException.ThrowIfNull(point);
        if (!Enum.IsDefined(posture))
            throw new ArgumentOutOfRangeException(nameof(posture));
        if (!Enum.IsDefined(groundSurface))
            throw new ArgumentOutOfRangeException(nameof(groundSurface));
        if (!Enum.IsDefined(fallbackPolicy))
            throw new ArgumentOutOfRangeException(nameof(fallbackPolicy));
        if (!double.IsFinite(clothingShortwaveAbsorptance) || clothingShortwaveAbsorptance is <= 0.0 or > 1.0)
            throw new ArgumentOutOfRangeException(nameof(clothingShortwaveAbsorptance), "Shortwave absorptance must be finite in (0, 1].");

        var effectiveShade = shade ?? ShadeExposure.OpenSky;
        var warnings = new List<string>();
        var unsupported = new List<string>();
        var assumptions = new List<string>
        {
            $"Shade profile '{effectiveShade.ProfileId}' (SVF={effectiveShade.SkyViewFactor:0.##}, directTransmittance={effectiveShade.DirectSolarTransmittance:0.##}, indoor={effectiveShade.IsIndoor}).",
            $"Clothing shortwave absorptance alpha_k={clothingShortwaveAbsorptance:0.##} (ProvenanceTier.D engineering estimate; bounds are EngineeringSensitivityRange, not confidence intervals)."
        };

        if (point.AirTemperatureC is not { } airTempC || !double.IsFinite(airTempC) || airTempC < -40.0 || airTempC > 55.0)
        {
            unsupported.Add("Valid AirTemperatureC within [-40, 55] degC is required for radiative exposure.");
            return Unsupported(0.0, GroundAlbedoFor(groundSurface), assumptions, warnings, unsupported);
        }

        double solarElevDeg;
        try
        {
            // Archive shortwave is the mean over the hour ending at the sample timestamp.
            solarElevDeg = ComputeSolarElevationDeg(checked(point.UtcSeconds - 1800), latitudeDeg, longitudeDeg);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
        {
            unsupported.Add(ex.Message);
            return Unsupported(0.0, GroundAlbedoFor(groundSurface), assumptions, warnings, unsupported);
        }

        var albedo = GroundAlbedoFor(groundSurface);

        if (effectiveShade.IsIndoor)
        {
            var indoorMrt = airTempC + effectiveShade.SurroundingSurfaceTempOffsetC;
            var indoorBounds = SensitivityInterval.CreateOrdered(indoorMrt - 1.0, indoorMrt, indoorMrt + 1.0);
            assumptions.Add("Indoor radiant exchange assumes enclosure surface temperature equals AirTemperatureC plus SurroundingSurfaceTempOffsetC.");
            if (indoorMrt < OuterMinMrtC || indoorMrt > OuterMaxMrtC)
            {
                unsupported.Add($"Indoor MRT ({indoorMrt:F1} degC) is outside sci-spec-v1 outer bounds [{OuterMinMrtC}, {OuterMaxMrtC}] degC.");
                return Unsupported(solarElevDeg, albedo, assumptions, warnings, unsupported);
            }
            return new RadiantExposureResult(
                ExposureApplicabilityStatus.ResearchOnly,
                indoorMrt,
                indoorBounds,
                solarElevDeg,
                0.0,
                0.0,
                0.0,
                0.0,
                albedo,
                ProvenanceTier.C,
                UncertaintyKind.EngineeringSensitivityRange,
                new ReadOnlyCollection<string>(assumptions),
                new ReadOnlyCollection<string>(warnings),
                new ReadOnlyCollection<string>(unsupported));
        }

        var isDaytime = solarElevDeg > 0.0;
        var hasSolar = point.ShortwaveRadiationWPerM2.HasValue;
        var hasCloud = point.CloudCoverPct.HasValue;

        if (isDaytime && !hasSolar)
        {
            if (fallbackPolicy == RadiationFallbackPolicy.FailUnsupported)
            {
                unsupported.Add("Daytime outdoor shortwave radiation is missing; refusing to invent solar irradiance under FailUnsupported policy.");
                return Unsupported(solarElevDeg, albedo, assumptions, warnings, unsupported);
            }

            warnings.Add("MissingSolarRadiation: daytime shortwave radiation unavailable; using AirTemperatureC proxy with wide EngineeringSensitivityRange.");
            var proxyBounds = SensitivityInterval.CreateOrdered(airTempC - 4.0, airTempC, airTempC + 18.0 * effectiveShade.DirectSolarTransmittance + 4.0);
            return new RadiantExposureResult(
                ExposureApplicabilityStatus.ResearchOnly,
                airTempC,
                proxyBounds,
                solarElevDeg,
                0.0,
                0.0,
                ComputeSkyLongwaveWPerM2(airTempC, hasCloud ? point.CloudCoverPct!.Value / 100.0 : 0.5),
                0.0,
                albedo,
                ProvenanceTier.D,
                UncertaintyKind.EngineeringSensitivityRange,
                new ReadOnlyCollection<string>(assumptions),
                new ReadOnlyCollection<string>(warnings),
                new ReadOnlyCollection<string>(unsupported));
        }

        var cloudFrac = hasCloud ? Math.Clamp(point.CloudCoverPct!.Value / 100.0, 0.0, 1.0) : 0.5;
        if (!hasCloud)
        {
            warnings.Add("CloudCoverPct is missing; longwave sky emissivity uses neutral 50% cloud fallback with widened EngineeringSensitivityRange.");
            assumptions.Add("Sky longwave emissivity defaulted to 50% cloud cover due to missing CloudCoverPct.");
        }
        else
        {
            assumptions.Add($"Sky longwave emissivity uses Swinbank clear-sky + cloud-cover correction (cloud={point.CloudCoverPct!.Value:0.#}%).");
        }

        var gSurfaceTempC = groundTemperatureC is double gt && double.IsFinite(gt)
            ? gt
            : airTempC + (isDaytime && hasSolar ? Math.Min(8.0, 0.01 * point.ShortwaveRadiationWPerM2!.Value * (1.0 - albedo)) : -1.0);
        assumptions.Add($"Ground surface '{groundSurface}' albedo={albedo:0.##}, T_ground={gSurfaceTempC:F1} degC.");

        var (dni, dhi) = isDaytime && hasSolar
            ? PartitionShortwave(point.ShortwaveRadiationWPerM2!.Value, solarElevDeg)
            : (0.0, 0.0);

        var fp = ProjectedAreaFactor(solarElevDeg, posture);
        var (mrtNom, lwSkyNom, qSwNom) = ComputeMrt(
            airTempC, gSurfaceTempC, effectiveShade.SurroundingSurfaceTempOffsetC,
            cloudFrac, effectiveShade.SkyViewFactor, effectiveShade.DirectSolarTransmittance,
            dni, dhi, fp, albedo, clothingShortwaveAbsorptance, solarElevDeg);

        // Engineering sensitivity bounds (never statistical CI)
        var lowAbs = Math.Max(0.45, clothingShortwaveAbsorptance - 0.15);
        var highAbs = Math.Min(0.95, clothingShortwaveAbsorptance + 0.15);
        var lowCloud = hasCloud ? Math.Max(0.0, cloudFrac - 0.15) : 0.0;
        var highCloud = hasCloud ? Math.Min(1.0, cloudFrac + 0.15) : 1.0;
        var lowSvf = Math.Clamp(effectiveShade.SkyViewFactor * 0.90, 0.0, 1.0);
        var highSvf = Math.Clamp(effectiveShade.SkyViewFactor * 1.10, 0.0, 1.0);

        var (mrtLow, _, _) = ComputeMrt(
            airTempC, gSurfaceTempC - 2.0, effectiveShade.SurroundingSurfaceTempOffsetC - 1.5,
            lowCloud, highSvf, effectiveShade.DirectSolarTransmittance * 0.85,
            dni, dhi, fp, albedo, lowAbs, solarElevDeg);
        var (mrtHigh, _, _) = ComputeMrt(
            airTempC, gSurfaceTempC + 2.0, effectiveShade.SurroundingSurfaceTempOffsetC + 1.5,
            highCloud, lowSvf, Math.Min(1.0, effectiveShade.DirectSolarTransmittance * 1.10),
            dni, dhi, fp, albedo, highAbs, solarElevDeg);

        if (!double.IsFinite(mrtNom) || mrtNom < OuterMinMrtC || mrtNom > OuterMaxMrtC)
        {
            unsupported.Add($"Computed MRT ({mrtNom:F1} degC) is outside sci-spec-v1 outer research bounds [{OuterMinMrtC}, {OuterMaxMrtC}] degC.");
            return Unsupported(solarElevDeg, albedo, assumptions, warnings, unsupported);
        }

        var bounds = SensitivityInterval.CreateOrdered(
            Math.Clamp(mrtLow, OuterMinMrtC, OuterMaxMrtC),
            mrtNom,
            Math.Clamp(mrtHigh, OuterMinMrtC, OuterMaxMrtC));

        return new RadiantExposureResult(
            ExposureApplicabilityStatus.ResearchOnly,
            mrtNom,
            bounds,
            solarElevDeg,
            dni,
            dhi,
            lwSkyNom,
            qSwNom,
            albedo,
            hasCloud ? ProvenanceTier.C : ProvenanceTier.D,
            UncertaintyKind.EngineeringSensitivityRange,
            new ReadOnlyCollection<string>(assumptions),
            new ReadOnlyCollection<string>(warnings),
            new ReadOnlyCollection<string>(unsupported));
    }

    private static (double Dni, double Dhi) PartitionShortwave(double ghi, double solarElevDeg)
    {
        if (ghi <= 0.0 || solarElevDeg <= 0.0)
            return (0.0, 0.0);

        var sinAlpha = Math.Sin(solarElevDeg * Math.PI / 180.0);
        if (sinAlpha <= 0.01)
            return (0.0, ghi);

        var extraterrestrialHoriz = SolarConstantWPerM2 * sinAlpha;
        var kt = Math.Clamp(ghi / extraterrestrialHoriz, 0.0, 1.2);

        double diffuseFrac;
        if (kt <= 0.22)
            diffuseFrac = 1.0 - 0.09 * kt;
        else if (kt <= 0.80)
            diffuseFrac = 0.9511 - 0.1604 * kt + 4.388 * kt * kt - 16.638 * kt * kt * kt + 12.336 * kt * kt * kt * kt;
        else
            diffuseFrac = 0.165;

        diffuseFrac = Math.Clamp(diffuseFrac, 0.10, 1.0);
        var dhi = diffuseFrac * ghi;
        var dirHoriz = Math.Max(0.0, ghi - dhi);
        // Cap grazing-angle amplification below 5 deg solar elevation to prevent numerical blow-up.
        var effectiveSin = Math.Max(sinAlpha, 0.08715574274765817);
        var dni = Math.Min(dirHoriz / effectiveSin, SolarConstantWPerM2);
        return (dni, dhi);
    }

    private static double ProjectedAreaFactor(double solarElevDeg, BodyPosture posture)
    {
        var elev = Math.Clamp(solarElevDeg, 0.0, 90.0);
        var rad = elev * Math.PI / 180.0;
        var standingFp = 0.308 * Math.Cos(rad * (0.998 - elev * elev / 50000.0));
        return posture switch
        {
            BodyPosture.Sitting => Math.Clamp(standingFp + 0.02 * Math.Sin(rad), 0.08, 0.35),
            BodyPosture.Lying => Math.Clamp(0.28 + 0.08 * Math.Sin(rad), 0.15, 0.38),
            _ => Math.Clamp(standingFp, 0.06, 0.32)
        };
    }

    private static double ComputeSkyLongwaveWPerM2(double airTempC, double cloudFraction)
    {
        var taK = airTempC + 273.15;
        var epsClear = Math.Clamp(9.2e-6 * taK * taK, 0.65, 0.98);
        var c = Math.Clamp(cloudFraction, 0.0, 1.0);
        var epsSky = Math.Clamp(epsClear + (1.0 - epsClear) * 0.8 * c * c, 0.65, 1.0);
        return epsSky * StefanBoltzmann * taK * taK * taK * taK;
    }

    private static (double MrtC, double LwSkyWPerM2, double QSwWPerM2) ComputeMrt(
        double airTempC,
        double groundTempC,
        double surroundingOffsetC,
        double cloudFrac,
        double svf,
        double directTransmittance,
        double dni,
        double dhi,
        double fp,
        double albedo,
        double absorptance,
        double solarElevDeg)
    {
        var sinAlpha = solarElevDeg > 0.0 ? Math.Sin(solarElevDeg * Math.PI / 180.0) : 0.0;
        var dirHorizOnGround = dni * sinAlpha * directTransmittance;
        var diffOnGround = dhi * svf;
        var reflectedShortwave = albedo * (dirHorizOnGround + diffOnGround);

        var qSw = absorptance * (
            fp * directTransmittance * dni
            + 0.5 * svf * dhi
            + 0.5 * reflectedShortwave);

        var lwSky = ComputeSkyLongwaveWPerM2(airTempC, cloudFrac);
        var tgK = groundTempC + 273.15;
        var lwGround = GroundLongwaveEmissivity * StefanBoltzmann * tgK * tgK * tgK * tgK;
        var tsK = airTempC + surroundingOffsetC + 273.15;
        var lwSurr = GroundLongwaveEmissivity * StefanBoltzmann * tsK * tsK * tsK * tsK;

        var sStr = qSw + HumanLongwaveEmissivity * (
            0.5 * svf * lwSky
            + 0.5 * (1.0 - svf) * lwSurr
            + 0.5 * lwGround);

        var mrtK = Math.Pow(Math.Max(sStr / (HumanLongwaveEmissivity * StefanBoltzmann), 1.0), 0.25);
        return (mrtK - 273.15, lwSky, qSw);
    }

    private static RadiantExposureResult Unsupported(
        double solarElevDeg,
        double albedo,
        List<string> assumptions,
        List<string> warnings,
        List<string> unsupported) =>
        new(
            ExposureApplicabilityStatus.Unsupported,
            double.NaN,
            new SensitivityInterval(double.NaN, double.NaN, double.NaN),
            solarElevDeg,
            0.0,
            0.0,
            0.0,
            0.0,
            albedo,
            ProvenanceTier.D,
            UncertaintyKind.EngineeringSensitivityRange,
            new ReadOnlyCollection<string>(assumptions),
            new ReadOnlyCollection<string>(warnings),
            new ReadOnlyCollection<string>(unsupported));
}

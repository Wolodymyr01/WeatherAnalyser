using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physics;

public sealed record EvaporativeLimitsResult(
    double AmbientVapourPressurePa,
    double SkinSaturatedVapourPressurePa,
    double MaxEvaporativeCoolingWPerM2,
    double PotentialDryingRateKgPerM2S,
    bool IsCondensationOrBlockedEvapWarning);

/// <summary>
/// CA-04.05 (#109): Fiber-aware wet insulation degradation, rain attenuation by outer
/// WaterResistanceClass, drying rate, and evaporative cooling ceiling (E_max).
/// Tier D engineering estimates with explicit wide sensitivity ranges per ca-01-04.
/// </summary>
public static class MoistureAndEvaporationModel
{
    public const double LatentHeatVaporizationJPerKg = 2_430_000.0;

    /// <summary>
    /// Estimates fractional moisture saturation in [0, 1] from rain rate and outer barrier class
    /// over a characteristic 1-hour exposure window (when explicit saturation is not supplied).
    /// </summary>
    public static double EstimateRainSaturation(
        double precipitationRateMmPerHr,
        WaterResistanceClass shieldingWaterResistance,
        double exposureHours = 1.0)
    {
        if (precipitationRateMmPerHr <= 0.0 || exposureHours <= 0.0)
            return 0.0;

        var ingressTransmission = shieldingWaterResistance switch
        {
            WaterResistanceClass.WaterproofImpermeable => 0.01,
            WaterResistanceClass.WaterproofBreathable => 0.03,
            WaterResistanceClass.WaterResistant => 0.20,
            WaterResistanceClass.WaterRepellent => 0.50,
            _ => 1.00
        };

        // 10 mm/h unshielded rain for 1 h drives saturation close to ~0.86 (1 - exp(-2))
        var effectiveRainMm = precipitationRateMmPerHr * exposureHours * ingressTransmission;
        return Math.Clamp(1.0 - Math.Exp(-0.20 * effectiveRainMm), 0.0, 1.0);
    }

    /// <summary>
    /// Computes fiber-weighted dry-insulation retention factor in [0.22, 1.0] as a function
    /// of moisture saturation w_sat in [0, 1]. Down collapses rapidly; synthetic/merino retain more loft.
    /// </summary>
    public static SensitivityInterval ComputeWetDryInsulationRetention(
        MaterialRegistry materials,
        string assemblyId,
        double saturationFraction)
    {
        ArgumentNullException.ThrowIfNull(materials);
        var sat = Math.Clamp(saturationFraction, 0.0, 1.0);
        if (sat <= 1e-6)
            return SensitivityInterval.Exact(1.0);

        var assembly = materials.GetAssembly(assemblyId);
        double weightedMinFloor = 0.0;
        double weightSum = 0.0;

        foreach (var layer in assembly.Layers)
        {
            var fabric = materials.GetFabric(layer.FabricId);
            var layerWeight = layer.Role == MaterialLayerRole.Insulation ? 3.0 : 1.0;

            double fabricFloor = 0.0;
            foreach (var comp in fabric.FiberBlend)
            {
                var fiberFloor = comp.FiberId switch
                {
                    "fiber.down_goose" => 0.22,
                    "fiber.cotton" or "fiber.linen" or "fiber.viscose" => 0.45,
                    "fiber.silk" => 0.55,
                    "fiber.merino_wool" or "fiber.wool_coarse" => 0.68,
                    "fiber.synthetic_loft" or "fiber.polyester" or "fiber.nylon" or "fiber.elastane" => 0.76,
                    "fiber.leather" => 0.72,
                    _ => 0.85
                };
                fabricFloor += comp.MassFraction * fiberFloor;
            }

            weightedMinFloor += layerWeight * fabricFloor;
            weightSum += layerWeight;
        }

        var floor = weightSum > 0.0 ? weightedMinFloor / weightSum : 0.60;
        var nom = 1.0 - (1.0 - floor) * Math.Pow(sat, 0.85);
        // Wide Tier D uncertainty band for wet-clothing heat loss
        var lo = Math.Clamp(nom - 0.12 * sat, 0.15, nom);
        var hi = Math.Clamp(nom + 0.12 * sat, nom, 1.0);
        return SensitivityInterval.CreateOrdered(lo, nom, hi);
    }

    public static EvaporativeLimitsResult ComputeEvaporativeLimits(
        double referenceSkinTempC,
        double airTempC,
        double relativeHumidityPct,
        double totalEvaporativeResistanceM2PaPerW)
    {
        var rhFrac = Math.Clamp(relativeHumidityPct / 100.0, 0.0, 1.0);
        var pAir = rhFrac * LocalThermalResistanceModel.SaturatedVapourPressurePa(airTempC);
        var pSkinSat = LocalThermalResistanceModel.SaturatedVapourPressurePa(referenceSkinTempC);

        var deltaP = Math.Max(0.0, pSkinSat - pAir);
        var rEvap = Math.Max(SeriesParallelHeatPaths.MinResistanceFloor, totalEvaporativeResistanceM2PaPerW);
        var eMax = deltaP / rEvap;
        var dryingRate = eMax / LatentHeatVaporizationJPerKg;

        var isBlocked = eMax < 15.0 || deltaP <= 10.0;
        return new EvaporativeLimitsResult(pAir, pSkinSat, eMax, dryingRate, isBlocked);
    }
}

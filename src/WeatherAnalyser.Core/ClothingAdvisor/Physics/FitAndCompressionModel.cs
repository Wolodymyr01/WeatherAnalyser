using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physics;

/// <summary>
/// CA-04.03 (#107): Microclimate air-gap insulation by FitEaseClass and bounded loft
/// compression when tighter outer layers compress compressible inner layers.
/// </summary>
public static class FitAndCompressionModel
{
    public const double StillAirThermalConductivityWPerMK = 0.026;
    public const double MaxEffectiveAirGapMeters = 0.012; // Natural convection onset plateau (~12 mm)
    public const double MinCompressionRetentionFloor = 0.35; // Solid-fiber baseline floor
    public const double VapourDiffusionResistancePerMeter = 2280.0; // R_v*T / (D_v * h_fg) in still air

    public static FitEaseClass ResolveEffectiveFitEase(
        GarmentConstructionProfile construction,
        GarmentVariant variant)
    {
        ArgumentNullException.ThrowIfNull(construction);
        ArgumentNullException.ThrowIfNull(variant);

        if (variant.Modifiers.TryGetValue(GarmentModifierKind.FitEase, out var modFit))
        {
            return modFit switch
            {
                "compression" => FitEaseClass.Compression,
                "close" => FitEaseClass.Close,
                "regular" => FitEaseClass.Regular,
                "relaxed" => FitEaseClass.Relaxed,
                "oversized" => FitEaseClass.Oversized,
                _ => construction.DefaultFitEase
            };
        }

        return construction.DefaultFitEase;
    }

    public static double GetNominalAirGapMeters(FitEaseClass fitEase) => fitEase switch
    {
        FitEaseClass.Compression => 0.0,
        FitEaseClass.Close => 0.002,
        FitEaseClass.Regular => 0.005,
        FitEaseClass.Relaxed => 0.009,
        FitEaseClass.Oversized => MaxEffectiveAirGapMeters,
        _ => 0.004
    };

    /// <summary>
    /// Computes dry and evaporative resistance of an enclosed microclimate air gap using
    /// parallel air conduction + thermal radiation: I_gap = 1 / (k_air / d + h_r).
    /// </summary>
    public static (SensitivityInterval DryGapM2KPerW, SensitivityInterval EvapGapM2PaPerW) ComputeAirGapResistance(
        double gapMeters,
        double radiativeCoeffHr)
    {
        var d = Math.Clamp(gapMeters, 0.0, MaxEffectiveAirGapMeters);
        if (d <= 1e-6)
            return (SensitivityInterval.Exact(0.0), SensitivityInterval.Exact(0.0));

        var hr = Math.Max(1.0, radiativeCoeffHr);
        double DryForThickness(double thicknessM) => 1.0 / (StillAirThermalConductivityWPerMK / thicknessM + hr);

        var dryNom = DryForThickness(d);
        var dryMin = DryForThickness(Math.Max(1e-4, d * 0.75));
        var dryMax = DryForThickness(Math.Min(MaxEffectiveAirGapMeters, d * 1.25));

        var evapNom = d * VapourDiffusionResistancePerMeter;
        var evapMin = evapNom * 0.75;
        var evapMax = evapNom * 1.25;

        return (
            SensitivityInterval.CreateOrdered(dryMin, dryNom, dryMax),
            SensitivityInterval.CreateOrdered(evapMin, evapNom, evapMax));
    }

    /// <summary>
    /// Computes bounded loft-retention factor in [MinCompressionRetentionFloor, 1.0] for an inner
    /// garment compressed by a tighter outer layer.
    /// </summary>
    public static double ComputeCompressionRetention(
        GarmentConstructionProfile innerConstruction,
        FitEaseClass innerFit,
        FitEaseClass outerFit)
    {
        ArgumentNullException.ThrowIfNull(innerConstruction);

        if (innerConstruction.Compressibility == CompressibilityClass.Rigid)
            return 1.0;

        // Pressure mismatch increases when inner garment is bulky/relaxed and outer garment is tight/close
        var bulkPressure = innerConstruction.Bulk switch
        {
            GarmentBulkClass.VeryBulky => 2.0,
            GarmentBulkClass.Bulky => 1.5,
            GarmentBulkClass.Medium => 0.9,
            GarmentBulkClass.Light => 0.4,
            _ => 0.1
        };

        var fitMismatch = Math.Max(0.0, (int)innerFit - (int)outerFit + (outerFit <= FitEaseClass.Close ? 1.0 : 0.0));
        if (fitMismatch <= 0.0)
            return 1.0;

        var compressibilitySensitivity = innerConstruction.Compressibility switch
        {
            CompressibilityClass.High => 0.22,
            CompressibilityClass.Moderate => 0.15,
            CompressibilityClass.Low => 0.07,
            _ => 0.0
        };

        var loss = compressibilitySensitivity * bulkPressure * fitMismatch;
        return Math.Clamp(1.0 - loss, MinCompressionRetentionFloor, 1.0);
    }
}

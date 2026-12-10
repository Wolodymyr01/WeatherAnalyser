namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

internal static class CatalogBuilderHelpers
{
    public static GarmentThermalParameters Thermal(
        string id,
        double iclClo, double iclMinClo, double iclMaxClo,
        double? retPa, double retMinPa, double retMaxPa,
        double fcl, double fclMin, double fclMax,
        double massKg, double massMinKg, double massMaxKg,
        string note)
    {
        var iclSi = iclClo * SiQuantity.CloToM2KPerW;
        var iclMinSi = iclMinClo * SiQuantity.CloToM2KPerW;
        var iclMaxSi = iclMaxClo * SiQuantity.CloToM2KPerW;

        return new GarmentThermalParameters(
            CatalogSourceRegistry.CreateEngineeringEstimate(
                $"{id}.i_cl", iclSi, iclMinSi, iclMaxSi,
                SiUnit.M2KPerW, "clo->m2*K/W", MeasurementScope.Garment, note),
            retPa.HasValue
                ? CatalogSourceRegistry.CreateEngineeringEstimate(
                    $"{id}.r_e_cl", retPa.Value, retMinPa, retMaxPa,
                    SiUnit.M2PaPerW, "m2*Pa/W", MeasurementScope.Garment, note)
                : CatalogSourceRegistry.CreateMissing($"{id}.r_e_cl"),
            CatalogSourceRegistry.CreateEngineeringEstimate(
                $"{id}.f_cl", fcl, fclMin, fclMax,
                SiUnit.Dimensionless, "dimensionless", MeasurementScope.Garment, note),
            CatalogSourceRegistry.CreateEngineeringEstimate(
                $"{id}.mass", massKg, massMinKg, massMaxKg,
                SiUnit.Kilograms, "kg", MeasurementScope.Garment, note));
    }

    public static IReadOnlyDictionary<GarmentModifierKind, IReadOnlyList<string>> Mods(
        params (GarmentModifierKind Kind, string[] Options)[] items)
    {
        var dict = new Dictionary<GarmentModifierKind, IReadOnlyList<string>>(items.Length);
        foreach (var (kind, options) in items)
            dict[kind] = options;
        return dict;
    }

    public static CoverageMaskBuilder TorsoCore(AnatomyCatalog anatomy) =>
        new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.Chest, 1.0)
            .AddSegment(PhysiologicalSegmentId.Back, 1.0);

    public static CoverageMaskBuilder FullUpperTorsoAndArms(AnatomyCatalog anatomy, double wristFraction = 0.85) =>
        new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.Chest, 1.0)
            .AddSegment(PhysiologicalSegmentId.Back, 1.0)
            .AddSegment(PhysiologicalSegmentId.LShoulder, 1.0)
            .AddSegment(PhysiologicalSegmentId.RShoulder, 1.0)
            .AddBilateral("arm.{side}.forearm", 1.0)
            .AddBilateral("arm.{side}.wrist", wristFraction);

    public static CoverageMaskBuilder ShortSleeveUpper(AnatomyCatalog anatomy) =>
        new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.Chest, 1.0)
            .AddSegment(PhysiologicalSegmentId.Back, 1.0)
            .AddBilateral("shoulder.{side}.deltoid", 1.0)
            .AddBilateral("arm.{side}.upper", 0.55);

    public static CoverageMaskBuilder FullPelvis(AnatomyCatalog anatomy) =>
        new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.Pelvis, 1.0);

    public static CoverageMaskBuilder FullLegs(AnatomyCatalog anatomy, double ankleFraction = 0.8) =>
        new CoverageMaskBuilder(anatomy)
            .AddSegment(PhysiologicalSegmentId.Pelvis, 1.0)
            .AddSegment(PhysiologicalSegmentId.LThigh, 1.0)
            .AddSegment(PhysiologicalSegmentId.RThigh, 1.0)
            .AddBilateral("leg.{side}.shin", 1.0)
            .AddBilateral("leg.{side}.calf", 1.0)
            .AddBilateral("leg.{side}.ankle", ankleFraction);
}

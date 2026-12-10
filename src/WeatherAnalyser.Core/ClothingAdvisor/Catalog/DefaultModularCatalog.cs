namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

/// <summary>
/// Canonical v1 modular garment catalog combining MaterialRegistry.DefaultV1 and all
/// CA-03 garment families (#96–#104, 132 approved archetypes).
/// </summary>
public static class DefaultModularCatalog
{
    public static ModularGarmentCatalog V1 { get; } = CreateV1();

    private static ModularGarmentCatalog CreateV1()
    {
        var anatomy = AnatomyCatalog.DefaultV1;
        var materials = MaterialRegistry.DefaultV1;

        var entries = new List<CatalogGarmentEntry>(136);
        entries.AddRange(BaseLayerCatalog.CreateV1(anatomy));
        entries.AddRange(MidLayerCatalog.CreateV1(anatomy));
        entries.AddRange(OuterwearCatalog.CreateV1(anatomy));
        entries.AddRange(LowerAndFullBodyCatalog.CreateV1(anatomy));
        entries.AddRange(FootwearAndSocksCatalog.CreateV1(anatomy));
        entries.AddRange(AccessoriesCatalog.CreateV1(anatomy));

        var migrations = new List<CatalogMigrationMap>
        {
            new(
                "catalog-v0-draft",
                ModularGarmentCatalog.DefaultVersion,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["top.tshirt"] = "top.tshirt_crew",
                    ["outer.hardshell"] = "outer.rain_shell_3l",
                    ["outer.parka"] = "outer.winter_parka_mid",
                    ["footwear.sneakers"] = "footwear.canvas_sneakers",
                    ["acc.beanie"] = "acc.beanie_light",
                    ["acc.gloves_winter"] = "acc.gloves_ski_insulated"
                })
        };

        return new ModularGarmentCatalog(
            ModularGarmentCatalog.DefaultVersion,
            anatomy,
            materials,
            entries,
            migrations);
    }
}

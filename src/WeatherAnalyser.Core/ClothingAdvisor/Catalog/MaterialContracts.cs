using System.Collections.ObjectModel;
using System.Text.RegularExpressions;

namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

public sealed record CatalogSourceRecord(
    string SourceId,
    string Citation,
    string Locator,
    bool IsLiteratureMeasurementSource,
    IReadOnlyList<ProvenanceTier> AllowedTiers,
    string RedistributionPolicy);

/// <summary>
/// Authoritative source registry for CA-03 catalog provenance validation.
/// Mirrors tests/fixtures/clothing-advisor/garment-sources-v1.json and registers
/// an explicit Tier D engineering-estimate source ID so engineering estimates
/// are never conflated with Tier A/B literature measurements.
/// </summary>
public static class CatalogSourceRegistry
{
    public const string RegistryVersion = "garment-sources-v1";
    public const string EngineeringBasisSourceId = "SRC-CA03-ENG-V1";
    public const string EngineeringBasisCitation =
        "WeatherAnalyser CA-03 v1 engineering estimate (bounded sensitivity range; not a direct manikin/hotplate measurement or statistical confidence interval)";
    public const string EngineeringBasisLocator = "docs/clothing-advisor/ca-03-modular-catalog.md#provenance-policy";

    private static readonly ReadOnlyDictionary<string, CatalogSourceRecord> SourcesById =
        new(new Dictionary<string, CatalogSourceRecord>(StringComparer.Ordinal)
        {
            ["SRC-ISO9920"] = new(
                "SRC-ISO9920",
                "ISO 9920:2007 with Cor 1:2008",
                "https://www.iso.org/standard/39257.html",
                IsLiteratureMeasurementSource: true,
                AllowedTiers: [ProvenanceTier.B, ProvenanceTier.C, ProvenanceTier.D],
                RedistributionPolicy: "equations_and_citations_only_no_verbatim_tables"),
            ["SRC-MCCULLOUGH-1985"] = new(
                "SRC-MCCULLOUGH-1985",
                "McCullough, Jones & Huck (1985), ASHRAE Transactions 91, 29-47",
                "https://doczz.net/doc/4679718/mccullough-et-al-1985-a-comprehensive-data-base-for-estim",
                IsLiteratureMeasurementSource: true,
                AllowedTiers: [ProvenanceTier.A, ProvenanceTier.B, ProvenanceTier.C],
                RedistributionPolicy: "citation_only_until_dataset_rights_verified"),
            ["SRC-LU-2015-LOCAL"] = new(
                "SRC-LU-2015-LOCAL",
                "Lu et al. (2015), Clothing resultant thermal insulation, Part II",
                "https://pubmed.ncbi.nlm.nih.gov/25605409/",
                IsLiteratureMeasurementSource: true,
                AllowedTiers: [ProvenanceTier.A, ProvenanceTier.B, ProvenanceTier.C],
                RedistributionPolicy: "citation_only_until_dataset_rights_verified"),
            ["SRC-WANG-2011-ENSEMBLE"] = new(
                "SRC-WANG-2011-ENSEMBLE",
                "Wang et al. (2011), Determination of clothing evaporative resistance on a sweating thermal manikin",
                "https://doi.org/10.1093/annhyg/mer034",
                IsLiteratureMeasurementSource: true,
                AllowedTiers: [ProvenanceTier.A, ProvenanceTier.B, ProvenanceTier.C],
                RedistributionPolicy: "citation_only_until_dataset_rights_verified"),
            ["SRC-KUKLANE-FOOTWEAR"] = new(
                "SRC-KUKLANE-FOOTWEAR",
                "Kuklane (1999), The use of a thermal foot model for footwear insulation and sweat effects",
                "https://doi.org/10.2114/jpa.18.161",
                IsLiteratureMeasurementSource: true,
                AllowedTiers: [ProvenanceTier.A, ProvenanceTier.B, ProvenanceTier.C],
                RedistributionPolicy: "citation_only_until_dataset_rights_verified"),
            ["SRC-ISO11092-FABRICS"] = new(
                "SRC-ISO11092-FABRICS",
                "ISO 11092:2026, sweating guarded hotplate method",
                "https://www.iso.org/standard/85998.html",
                IsLiteratureMeasurementSource: true,
                AllowedTiers: [ProvenanceTier.A, ProvenanceTier.B, ProvenanceTier.C],
                RedistributionPolicy: "cited_academic_parameterization"),
            ["SRC-WETTING-LITERATURE"] = new(
                "SRC-WETTING-LITERATURE",
                "Brode et al. (2008), Dry and wet heat transfer through clothing under cold conditions",
                "https://pubmed.ncbi.nlm.nih.gov/18394328/",
                IsLiteratureMeasurementSource: true,
                AllowedTiers: [ProvenanceTier.A, ProvenanceTier.B, ProvenanceTier.C],
                RedistributionPolicy: "citation_only_until_dataset_rights_verified"),
            [EngineeringBasisSourceId] = new(
                EngineeringBasisSourceId,
                EngineeringBasisCitation,
                EngineeringBasisLocator,
                IsLiteratureMeasurementSource: false,
                AllowedTiers: [ProvenanceTier.D],
                RedistributionPolicy: "original_engineering_estimate")
        });

    public static IReadOnlyDictionary<string, CatalogSourceRecord> All => SourcesById;

    public static bool TryGet(string sourceId, out CatalogSourceRecord record) =>
        SourcesById.TryGetValue(sourceId, out record!);

    public static TrackedQuantity CreateEngineeringEstimate(
        string quantityId,
        double value,
        double min,
        double max,
        SiUnit unit,
        string reportedUnit,
        MeasurementScope scope,
        string? notes = null)
    {
        var provenance = new ParameterProvenance(
            EngineeringBasisSourceId,
            EngineeringBasisCitation,
            EngineeringBasisLocator,
            reportedUnit,
            scope,
            ProvenanceTier.D,
            new UncertaintyBound(min, max, UncertaintyKind.EngineeringSensitivityRange),
            notes);
        return new TrackedQuantity(quantityId, new SiQuantity(value, unit), provenance);
    }

    public static TrackedQuantity CreateMissing(string quantityId) =>
        new(quantityId, null, null);
}

public enum FiberMoistureBehavior
{
    Hydrophilic = 0,
    Hydrophobic = 1,
    HygroscopicBuffered = 2,
    Impermeable = 3
}

public enum FiberLoftRetention
{
    Low = 0,
    Moderate = 1,
    High = 2,
    Rigid = 3
}

public sealed record FiberDefinition
{
    private static readonly Regex FiberIdRegex = new(@"\Afiber\.[a-z0-9_]+\z", RegexOptions.Compiled);

    public string Id { get; }
    public string DisplayName { get; }
    public FiberMoistureBehavior MoistureBehavior { get; }
    public FiberLoftRetention LoftRetention { get; }
    public string? Notes { get; }

    public FiberDefinition(
        string id,
        string displayName,
        FiberMoistureBehavior moistureBehavior,
        FiberLoftRetention loftRetention,
        string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(id) || !FiberIdRegex.IsMatch(id))
            throw new ArgumentException($"Invalid stable fiber ID '{id}'. Expected 'fiber.<name>'.", nameof(id));
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        if (!Enum.IsDefined(moistureBehavior))
            throw new ArgumentOutOfRangeException(nameof(moistureBehavior));
        if (!Enum.IsDefined(loftRetention))
            throw new ArgumentOutOfRangeException(nameof(loftRetention));

        Id = id;
        DisplayName = displayName;
        MoistureBehavior = moistureBehavior;
        LoftRetention = loftRetention;
        Notes = notes;
    }
}

public sealed record FiberBlendComponent
{
    public string FiberId { get; }
    public double MassFraction { get; }

    public FiberBlendComponent(string fiberId, double massFraction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fiberId);
        if (!double.IsFinite(massFraction) || massFraction <= 0.0 || massFraction > 1.0)
            throw new ArgumentOutOfRangeException(nameof(massFraction), "Fiber blend mass fraction must be finite in (0, 1].");
        FiberId = fiberId;
        MassFraction = massFraction;
    }
}

public enum FabricStructure
{
    Woven = 0,
    Knit = 1,
    Fleece = 2,
    LoftFill = 3,
    MembraneLaminate = 4,
    Mesh = 5,
    Leather = 6,
    CoatedTextile = 7,
    FoamSole = 8,
    RubberSole = 9,
    Felt = 10
}

public sealed record FabricPhysicalProperties
{
    public TrackedQuantity ArealMass { get; }
    public TrackedQuantity Thickness { get; }
    public TrackedQuantity DryThermalResistance { get; }
    public TrackedQuantity EvaporativeResistance { get; }
    public TrackedQuantity AirPermeability { get; }

    public FabricPhysicalProperties(
        TrackedQuantity arealMass,
        TrackedQuantity thickness,
        TrackedQuantity dryThermalResistance,
        TrackedQuantity evaporativeResistance,
        TrackedQuantity airPermeability)
    {
        ArealMass = ValidateMaterialQuantity(arealMass, SiUnit.KgPerM2, requirePositive: true, nameof(arealMass));
        Thickness = ValidateMaterialQuantity(thickness, SiUnit.Meters, requirePositive: true, nameof(thickness));
        DryThermalResistance = ValidateMaterialQuantity(dryThermalResistance, SiUnit.M2KPerW, requirePositive: false, nameof(dryThermalResistance));
        EvaporativeResistance = ValidateMaterialQuantity(evaporativeResistance, SiUnit.M2PaPerW, requirePositive: false, nameof(evaporativeResistance));
        AirPermeability = ValidateMaterialQuantity(airPermeability, SiUnit.LitersPerM2Sec, requirePositive: false, nameof(airPermeability));
    }

    public IEnumerable<TrackedQuantity> AllQuantities()
    {
        yield return ArealMass;
        yield return Thickness;
        yield return DryThermalResistance;
        yield return EvaporativeResistance;
        yield return AirPermeability;
    }

    internal static TrackedQuantity ValidateMaterialQuantity(
        TrackedQuantity quantity,
        SiUnit expectedUnit,
        bool requirePositive,
        string paramName)
    {
        ArgumentNullException.ThrowIfNull(quantity, paramName);
        if (quantity.Quantity is null)
            return quantity;

        if (quantity.Quantity.Unit != expectedUnit)
            throw new ArgumentException(
                $"Quantity '{quantity.QuantityId}' must use SI unit '{expectedUnit}', got '{quantity.Quantity.Unit}'.",
                paramName);
        if (requirePositive ? quantity.Quantity.Value <= 0.0 : quantity.Quantity.Value < 0.0)
            throw new ArgumentOutOfRangeException(
                paramName,
                $"Quantity '{quantity.QuantityId}' has out-of-range value {quantity.Quantity.Value}.");
        if (quantity.Provenance?.MeasurementScope != MeasurementScope.Material)
            throw new ArgumentException(
                $"Material quantity '{quantity.QuantityId}' must have MeasurementScope.Material, got '{quantity.Provenance?.MeasurementScope}'.",
                paramName);
        return quantity;
    }
}

public sealed record FabricDefinition
{
    public const double BlendSumTolerance = 1e-6;
    private static readonly Regex FabricIdRegex = new(@"\Afabric\.[a-z0-9_]+\z", RegexOptions.Compiled);

    public string Id { get; }
    public string DisplayName { get; }
    public FabricStructure Structure { get; }
    public IReadOnlyList<FiberBlendComponent> FiberBlend { get; }
    public FabricPhysicalProperties Properties { get; }

    public FabricDefinition(
        string id,
        string displayName,
        FabricStructure structure,
        IReadOnlyList<FiberBlendComponent> fiberBlend,
        FabricPhysicalProperties properties)
    {
        if (string.IsNullOrWhiteSpace(id) || !FabricIdRegex.IsMatch(id))
            throw new ArgumentException($"Invalid stable fabric ID '{id}'. Expected 'fabric.<name>'.", nameof(id));
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        if (!Enum.IsDefined(structure))
            throw new ArgumentOutOfRangeException(nameof(structure));
        ArgumentNullException.ThrowIfNull(fiberBlend);
        if (fiberBlend.Count == 0)
            throw new ArgumentException($"Fabric '{id}' must specify at least one fiber blend component.", nameof(fiberBlend));

        var seenFibers = new HashSet<string>(StringComparer.Ordinal);
        double blendSum = 0.0;
        foreach (var comp in fiberBlend)
        {
            if (!seenFibers.Add(comp.FiberId))
                throw new ArgumentException($"Fabric '{id}' lists duplicate fiber '{comp.FiberId}'.", nameof(fiberBlend));
            blendSum += comp.MassFraction;
        }
        if (Math.Abs(blendSum - 1.0) > BlendSumTolerance)
            throw new ArgumentException(
                $"Fabric '{id}' fiber blend mass fractions must sum to 1.0 (got {blendSum:R}).",
                nameof(fiberBlend));

        Id = id;
        DisplayName = displayName;
        Structure = structure;
        FiberBlend = new ReadOnlyCollection<FiberBlendComponent>(fiberBlend.ToList());
        Properties = properties ?? throw new ArgumentNullException(nameof(properties));
    }
}

public enum WindBarrierClass
{
    Open = 0,
    Low = 1,
    Moderate = 2,
    WindResistant = 3,
    Windproof = 4
}

public enum WaterResistanceClass
{
    None = 0,
    WaterRepellent = 1,
    WaterResistant = 2,
    WaterproofBreathable = 3,
    WaterproofImpermeable = 4
}

public enum MaterialLayerRole
{
    SingleLayer = 0,
    Liner = 1,
    Insulation = 2,
    Membrane = 3,
    Face = 4,
    Insole = 5,
    Midsole = 6,
    Outsole = 7
}

public sealed record MaterialAssemblyLayer(
    string FabricId,
    MaterialLayerRole Role,
    int LayerOrder);

public sealed record MaterialAssembly
{
    private static readonly Regex AssemblyIdRegex = new(@"\Aassembly\.[a-z0-9_]+\z", RegexOptions.Compiled);

    public string Id { get; }
    public string DisplayName { get; }
    public IReadOnlyList<MaterialAssemblyLayer> Layers { get; }
    public WindBarrierClass WindBarrier { get; }
    public WaterResistanceClass WaterResistance { get; }
    public string? Notes { get; }

    public MaterialAssembly(
        string id,
        string displayName,
        IReadOnlyList<MaterialAssemblyLayer> layers,
        WindBarrierClass windBarrier,
        WaterResistanceClass waterResistance,
        string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(id) || !AssemblyIdRegex.IsMatch(id))
            throw new ArgumentException($"Invalid stable assembly ID '{id}'. Expected 'assembly.<name>'.", nameof(id));
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(layers);
        if (layers.Count == 0)
            throw new ArgumentException($"Material assembly '{id}' must include at least one fabric layer.", nameof(layers));
        if (!Enum.IsDefined(windBarrier))
            throw new ArgumentOutOfRangeException(nameof(windBarrier));
        if (!Enum.IsDefined(waterResistance))
            throw new ArgumentOutOfRangeException(nameof(waterResistance));

        var ordered = layers.OrderBy(l => l.LayerOrder).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(ordered[i].FabricId);
            if (!Enum.IsDefined(ordered[i].Role))
                throw new ArgumentOutOfRangeException(nameof(layers));
            if (i > 0 && ordered[i].LayerOrder == ordered[i - 1].LayerOrder)
                throw new ArgumentException($"Material assembly '{id}' has duplicate LayerOrder {ordered[i].LayerOrder}.", nameof(layers));
        }

        Id = id;
        DisplayName = displayName;
        Layers = new ReadOnlyCollection<MaterialAssemblyLayer>(ordered);
        WindBarrier = windBarrier;
        WaterResistance = waterResistance;
        Notes = notes;
    }
}

/// <summary>
/// Immutable, versioned registry separating fibers, fabrics, and layered material assemblies (#96).
/// </summary>
public sealed class MaterialRegistry
{
    public const string DefaultVersion = "materials-v1";

    private readonly ReadOnlyDictionary<string, FiberDefinition> _fibersById;
    private readonly ReadOnlyDictionary<string, FabricDefinition> _fabricsById;
    private readonly ReadOnlyDictionary<string, MaterialAssembly> _assembliesById;

    public string Version { get; }
    public IReadOnlyList<FiberDefinition> Fibers { get; }
    public IReadOnlyList<FabricDefinition> Fabrics { get; }
    public IReadOnlyList<MaterialAssembly> Assemblies { get; }

    public static MaterialRegistry DefaultV1 { get; } = CreateDefaultV1();

    public MaterialRegistry(
        string version,
        IReadOnlyList<FiberDefinition> fibers,
        IReadOnlyList<FabricDefinition> fabrics,
        IReadOnlyList<MaterialAssembly> assemblies)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(fibers);
        ArgumentNullException.ThrowIfNull(fabrics);
        ArgumentNullException.ThrowIfNull(assemblies);

        Version = version;
        var fMap = new Dictionary<string, FiberDefinition>(StringComparer.Ordinal);
        foreach (var f in fibers)
        {
            if (!fMap.TryAdd(f.Id, f))
                throw new ArgumentException($"Duplicate fiber ID '{f.Id}'.", nameof(fibers));
        }

        var fabMap = new Dictionary<string, FabricDefinition>(StringComparer.Ordinal);
        foreach (var fab in fabrics)
        {
            if (!fabMap.TryAdd(fab.Id, fab))
                throw new ArgumentException($"Duplicate fabric ID '{fab.Id}'.", nameof(fabrics));
            foreach (var comp in fab.FiberBlend)
            {
                if (!fMap.ContainsKey(comp.FiberId))
                    throw new ArgumentException($"Fabric '{fab.Id}' references unknown fiber '{comp.FiberId}'.", nameof(fabrics));
            }
        }

        var asmMap = new Dictionary<string, MaterialAssembly>(StringComparer.Ordinal);
        foreach (var asm in assemblies)
        {
            if (!asmMap.TryAdd(asm.Id, asm))
                throw new ArgumentException($"Duplicate assembly ID '{asm.Id}'.", nameof(assemblies));
            foreach (var layer in asm.Layers)
            {
                if (!fabMap.ContainsKey(layer.FabricId))
                    throw new ArgumentException($"Assembly '{asm.Id}' references unknown fabric '{layer.FabricId}'.", nameof(assemblies));
            }
        }

        Fibers = new ReadOnlyCollection<FiberDefinition>(fibers.ToList());
        Fabrics = new ReadOnlyCollection<FabricDefinition>(fabrics.ToList());
        Assemblies = new ReadOnlyCollection<MaterialAssembly>(assemblies.ToList());
        _fibersById = new ReadOnlyDictionary<string, FiberDefinition>(fMap);
        _fabricsById = new ReadOnlyDictionary<string, FabricDefinition>(fabMap);
        _assembliesById = new ReadOnlyDictionary<string, MaterialAssembly>(asmMap);
    }

    public FiberDefinition GetFiber(string id) =>
        _fibersById.TryGetValue(id, out var fiber)
            ? fiber
            : throw new KeyNotFoundException($"Unknown fiber ID '{id}'.");

    public FabricDefinition GetFabric(string id) =>
        _fabricsById.TryGetValue(id, out var fabric)
            ? fabric
            : throw new KeyNotFoundException($"Unknown fabric ID '{id}'.");

    public MaterialAssembly GetAssembly(string id) =>
        _assembliesById.TryGetValue(id, out var assembly)
            ? assembly
            : throw new KeyNotFoundException($"Unknown material assembly ID '{id}'.");

    public bool ContainsAssembly(string id) => _assembliesById.ContainsKey(id);

    private static MaterialRegistry CreateDefaultV1()
    {
        var fibers = new List<FiberDefinition>
        {
            new("fiber.cotton", "Cotton", FiberMoistureBehavior.Hydrophilic, FiberLoftRetention.Low, "Retains liquid moisture; reduced wet loft."),
            new("fiber.merino_wool", "Merino Wool", FiberMoistureBehavior.HygroscopicBuffered, FiberLoftRetention.Moderate, "Buffers moisture vapour; retains partial warmth when damp."),
            new("fiber.wool_coarse", "Carded / Worsted Wool", FiberMoistureBehavior.HygroscopicBuffered, FiberLoftRetention.High, "Tailoring and heavy knit/coat wool."),
            new("fiber.polyester", "Polyester", FiberMoistureBehavior.Hydrophobic, FiberLoftRetention.Moderate, "Low moisture regain; fast wicking/drying."),
            new("fiber.nylon", "Nylon (Polyamide)", FiberMoistureBehavior.Hydrophobic, FiberLoftRetention.Low, "Abrasion-resistant woven shell/liner fiber."),
            new("fiber.elastane", "Elastane / Spandex", FiberMoistureBehavior.Hydrophobic, FiberLoftRetention.Low, "Stretch recovery component."),
            new("fiber.linen", "Linen (Flax)", FiberMoistureBehavior.Hydrophilic, FiberLoftRetention.Low, "High breathability warm-weather bast fiber."),
            new("fiber.silk", "Silk", FiberMoistureBehavior.HygroscopicBuffered, FiberLoftRetention.Low, "Fine lightweight natural filament."),
            new("fiber.viscose", "Viscose / Modal / Lyocell", FiberMoistureBehavior.Hydrophilic, FiberLoftRetention.Low, "Regenerated cellulose drape fiber."),
            new("fiber.down_goose", "Goose / Duck Down Fill", FiberMoistureBehavior.Hydrophilic, FiberLoftRetention.High, "Very high dry loft-to-mass ratio; severe loft loss when wet."),
            new("fiber.synthetic_loft", "Synthetic Batting Fill", FiberMoistureBehavior.Hydrophobic, FiberLoftRetention.High, "Retains substantial loft when damp."),
            new("fiber.eptfe_membrane", "Microporous Waterproof Membrane", FiberMoistureBehavior.Impermeable, FiberLoftRetention.Low, "Liquid barrier with vapour diffusion."),
            new("fiber.leather", "Full-Grain / Suede Leather", FiberMoistureBehavior.HygroscopicBuffered, FiberLoftRetention.Rigid, "Wind-blocking animal hide."),
            new("fiber.rubber_eva", "Vulcanized Rubber / EVA Foam", FiberMoistureBehavior.Impermeable, FiberLoftRetention.Rigid, "Footwear outsole/midsole and rain-boot elastomer.")
        };

        static FabricPhysicalProperties Props(
            string prefix,
            double gsm, double gsmMin, double gsmMax,
            double thickMm, double thickMin, double thickMax,
            double rct, double rctMin, double rctMax,
            double? ret, double retMin, double retMax,
            double? airPerm, double airMin, double airMax,
            string note) =>
            new(
                CatalogSourceRegistry.CreateEngineeringEstimate(
                    $"{prefix}.areal_mass", gsm * 1e-3, gsmMin * 1e-3, gsmMax * 1e-3,
                    SiUnit.KgPerM2, "g/m2", MeasurementScope.Material, note),
                CatalogSourceRegistry.CreateEngineeringEstimate(
                    $"{prefix}.thickness", thickMm * 1e-3, thickMin * 1e-3, thickMax * 1e-3,
                    SiUnit.Meters, "mm", MeasurementScope.Material, note),
                CatalogSourceRegistry.CreateEngineeringEstimate(
                    $"{prefix}.r_ct", rct, rctMin, rctMax,
                    SiUnit.M2KPerW, "m2*K/W", MeasurementScope.Material, note),
                ret.HasValue
                    ? CatalogSourceRegistry.CreateEngineeringEstimate(
                        $"{prefix}.r_et", ret.Value, retMin, retMax,
                        SiUnit.M2PaPerW, "m2*Pa/W", MeasurementScope.Material, note)
                    : CatalogSourceRegistry.CreateMissing($"{prefix}.r_et"),
                airPerm.HasValue
                    ? CatalogSourceRegistry.CreateEngineeringEstimate(
                        $"{prefix}.air_permeability", airPerm.Value, airMin, airMax,
                        SiUnit.LitersPerM2Sec, "L/(m2*s)@100Pa", MeasurementScope.Material, note)
                    : CatalogSourceRegistry.CreateMissing($"{prefix}.air_permeability"));

        var fabrics = new List<FabricDefinition>
        {
            new("fabric.cotton_jersey_light", "Lightweight Cotton Jersey", FabricStructure.Knit,
                [new("fiber.cotton", 0.95), new("fiber.elastane", 0.05)],
                Props("fabric.cotton_jersey_light", 150, 120, 185, 0.55, 0.4, 0.8, 0.015, 0.010, 0.025, 3.2, 2.0, 5.0, 260, 150, 420, "Everyday jersey knit")),
            new("fabric.cotton_jersey_mid", "Midweight Cotton Jersey", FabricStructure.Knit,
                [new("fiber.cotton", 1.0)],
                Props("fabric.cotton_jersey_mid", 200, 175, 240, 0.75, 0.6, 1.0, 0.022, 0.015, 0.032, 4.2, 2.8, 6.5, 180, 100, 300, "Standard tee knit")),
            new("fabric.merino_knit_light", "Lightweight Merino Base Knit", FabricStructure.Knit,
                [new("fiber.merino_wool", 0.87), new("fiber.nylon", 0.13)],
                Props("fabric.merino_knit_light", 150, 130, 175, 0.65, 0.5, 0.9, 0.024, 0.016, 0.035, 3.5, 2.2, 5.5, 310, 180, 480, "150 gsm merino base")),
            new("fabric.merino_knit_mid", "Midweight Merino Base Knit", FabricStructure.Knit,
                [new("fiber.merino_wool", 1.0)],
                Props("fabric.merino_knit_mid", 230, 200, 270, 1.0, 0.8, 1.3, 0.038, 0.026, 0.055, 4.8, 3.2, 7.2, 220, 130, 350, "230 gsm merino thermal")),
            new("fabric.poly_wicking_knit", "Synthetic Wicking Performance Knit", FabricStructure.Knit,
                [new("fiber.polyester", 0.92), new("fiber.elastane", 0.08)],
                Props("fabric.poly_wicking_knit", 140, 110, 180, 0.50, 0.35, 0.75, 0.016, 0.010, 0.026, 2.8, 1.8, 4.5, 360, 200, 560, "Athletic synthetic knit")),
            new("fabric.cotton_poplin", "Woven Cotton Poplin / Oxford", FabricStructure.Woven,
                [new("fiber.cotton", 1.0)],
                Props("fabric.cotton_poplin", 135, 105, 175, 0.35, 0.25, 0.55, 0.012, 0.008, 0.020, 3.6, 2.4, 5.5, 95, 45, 180, "Dress/button-down shirting")),
            new("fabric.cotton_flannel", "Brushed Cotton Flannel", FabricStructure.Woven,
                [new("fiber.cotton", 1.0)],
                Props("fabric.cotton_flannel", 210, 170, 260, 1.1, 0.8, 1.5, 0.036, 0.024, 0.052, 5.2, 3.5, 8.0, 110, 60, 200, "Brushed casual shirting")),
            new("fabric.linen_woven", "Plain-Weave Linen", FabricStructure.Woven,
                [new("fiber.linen", 1.0)],
                Props("fabric.linen_woven", 160, 125, 210, 0.45, 0.30, 0.65, 0.011, 0.007, 0.018, 2.6, 1.6, 4.2, 290, 160, 480, "Open summer woven")),
            new("fabric.silk_woven", "Lightweight Woven Silk", FabricStructure.Woven,
                [new("fiber.silk", 1.0)],
                Props("fabric.silk_woven", 75, 55, 110, 0.20, 0.12, 0.35, 0.009, 0.005, 0.015, 2.4, 1.5, 3.8, 150, 80, 260, "Fine scarf/blouse silk")),
            new("fabric.viscose_woven", "Viscose / Modal Woven", FabricStructure.Woven,
                [new("fiber.viscose", 1.0)],
                Props("fabric.viscose_woven", 145, 110, 190, 0.38, 0.25, 0.55, 0.013, 0.008, 0.022, 3.4, 2.2, 5.2, 140, 75, 240, "Draped dress/blouse fabric")),
            new("fabric.wool_knit_mid", "Midweight Wool Sweater Knit", FabricStructure.Knit,
                [new("fiber.wool_coarse", 0.80), new("fiber.nylon", 0.20)],
                Props("fabric.wool_knit_mid", 340, 260, 440, 2.6, 1.8, 3.6, 0.075, 0.050, 0.110, 8.5, 5.5, 13.0, 240, 130, 400, "Midweight knitwear")),
            new("fabric.wool_knit_chunky", "Chunky Cable-Knit Wool", FabricStructure.Knit,
                [new("fiber.wool_coarse", 1.0)],
                Props("fabric.wool_knit_chunky", 560, 440, 720, 5.0, 3.5, 7.0, 0.135, 0.095, 0.190, 12.0, 8.0, 18.0, 280, 150, 460, "Heavy loft knitwear")),
            new("fabric.cotton_french_terry", "Heavy Cotton Sweatshirt Fleece", FabricStructure.Knit,
                [new("fiber.cotton", 0.80), new("fiber.polyester", 0.20)],
                Props("fabric.cotton_french_terry", 360, 280, 460, 2.5, 1.8, 3.5, 0.068, 0.045, 0.098, 9.0, 6.0, 14.0, 130, 70, 220, "Sweatshirt/hoodie knit")),
            new("fabric.microfleece_100", "Lightweight Microfleece (100 wt)", FabricStructure.Fleece,
                [new("fiber.polyester", 1.0)],
                Props("fabric.microfleece_100", 160, 130, 200, 2.0, 1.4, 2.8, 0.055, 0.038, 0.080, 5.5, 3.5, 8.5, 420, 250, 680, "Breathable 100-weight fleece")),
            new("fabric.fleece_200", "Midweight Polyester Fleece (200 wt)", FabricStructure.Fleece,
                [new("fiber.polyester", 1.0)],
                Props("fabric.fleece_200", 260, 210, 320, 3.6, 2.6, 4.8, 0.095, 0.068, 0.135, 7.5, 5.0, 11.5, 340, 200, 550, "200-weight technical fleece")),
            new("fabric.fleece_pile_300", "Heavyweight High-Pile Fleece (300 wt)", FabricStructure.Fleece,
                [new("fiber.polyester", 1.0)],
                Props("fabric.fleece_pile_300", 380, 310, 480, 6.0, 4.5, 8.0, 0.150, 0.105, 0.210, 10.5, 7.0, 16.0, 300, 170, 480, "High-loft sherpa/300 fleece")),
            new("fabric.denim_mid", "Midweight Cotton Denim (12 oz)", FabricStructure.Woven,
                [new("fiber.cotton", 0.98), new("fiber.elastane", 0.02)],
                Props("fabric.denim_mid", 405, 330, 490, 1.0, 0.8, 1.3, 0.032, 0.022, 0.048, 7.5, 5.0, 11.5, 35, 15, 75, "Standard jeans twill")),
            new("fabric.chino_twill", "Cotton Chino / Twill", FabricStructure.Woven,
                [new("fiber.cotton", 0.97), new("fiber.elastane", 0.03)],
                Props("fabric.chino_twill", 260, 210, 330, 0.65, 0.45, 0.90, 0.024, 0.016, 0.036, 5.8, 3.8, 8.8, 55, 25, 110, "Everyday trouser twill")),
            new("fabric.wool_suiting", "Worsted Wool Suiting", FabricStructure.Woven,
                [new("fiber.wool_coarse", 1.0)],
                Props("fabric.wool_suiting", 270, 220, 340, 0.70, 0.50, 0.95, 0.028, 0.018, 0.042, 5.5, 3.6, 8.5, 80, 40, 150, "Tailored suiting weave")),
            new("fabric.wool_melton_coat", "Heavy Wool Melton Overcoat Cloth", FabricStructure.Felt,
                [new("fiber.wool_coarse", 0.85), new("fiber.nylon", 0.15)],
                Props("fabric.wool_melton_coat", 620, 480, 780, 3.2, 2.2, 4.5, 0.105, 0.072, 0.150, 14.0, 9.0, 21.0, 25, 10, 60, "Dense winter overcoat melton")),
            new("fabric.nylon_ripstop_light", "Lightweight Nylon Ripstop Shell", FabricStructure.Woven,
                [new("fiber.nylon", 1.0)],
                Props("fabric.nylon_ripstop_light", 55, 35, 85, 0.12, 0.08, 0.20, 0.006, 0.003, 0.012, 4.5, 2.5, 8.0, 12, 2, 35, "Windbreaker/down face cloth")),
            new("fabric.softshell_stretch", "Woven Stretch Softshell", FabricStructure.Woven,
                [new("fiber.nylon", 0.88), new("fiber.elastane", 0.12)],
                Props("fabric.softshell_stretch", 240, 180, 320, 1.1, 0.7, 1.6, 0.035, 0.022, 0.055, 7.5, 4.5, 12.5, 18, 5, 45, "Weather-resistant active shell")),
            new("fabric.hardshell_3l", "3-Layer Waterproof Breathable Laminate", FabricStructure.MembraneLaminate,
                [new("fiber.nylon", 0.75), new("fiber.eptfe_membrane", 0.25)],
                Props("fabric.hardshell_3l", 155, 110, 220, 0.40, 0.25, 0.65, 0.018, 0.010, 0.030, 11.0, 6.0, 20.0, 0.5, 0.0, 2.0, "3L waterproof shell laminate")),
            new("fabric.pu_coated_rain", "PU-Coated Impermeable Rain Cloth", FabricStructure.CoatedTextile,
                [new("fiber.polyester", 0.65), new("fiber.rubber_eva", 0.35)],
                Props("fabric.pu_coated_rain", 220, 160, 300, 0.45, 0.30, 0.70, 0.016, 0.010, 0.028, 65.0, 40.0, 120.0, 0.0, 0.0, 0.5, "Non-breathable rainwear")),
            new("fabric.down_loft_light", "Lightweight Down Insulation Fill", FabricStructure.LoftFill,
                [new("fiber.down_goose", 1.0)],
                Props("fabric.down_loft_light", 110, 75, 160, 12.0, 8.0, 18.0, 0.240, 0.160, 0.340, 12.0, 7.0, 20.0, null, 0, 0, "Packable down baffle fill; air perm governed by shell")),
            new("fabric.down_loft_heavy", "Heavyweight Expedition Down Fill", FabricStructure.LoftFill,
                [new("fiber.down_goose", 1.0)],
                Props("fabric.down_loft_heavy", 260, 190, 360, 28.0, 20.0, 38.0, 0.520, 0.360, 0.720, 22.0, 14.0, 35.0, null, 0, 0, "Winter parka/puffer down fill")),
            new("fabric.synth_loft_mid", "Midweight Synthetic Insulation Batting", FabricStructure.LoftFill,
                [new("fiber.synthetic_loft", 1.0)],
                Props("fabric.synth_loft_mid", 100, 60, 150, 9.0, 6.0, 14.0, 0.180, 0.120, 0.260, 10.0, 6.0, 16.0, null, 0, 0, "60-120 g/m2 synthetic fill")),
            new("fabric.synth_loft_heavy", "Heavyweight Synthetic Insulation Batting", FabricStructure.LoftFill,
                [new("fiber.synthetic_loft", 1.0)],
                Props("fabric.synth_loft_heavy", 200, 150, 280, 18.0, 13.0, 25.0, 0.340, 0.240, 0.480, 16.0, 10.0, 26.0, null, 0, 0, "Winter synthetic fill")),
            new("fabric.leather_fullgrain", "Full-Grain Jacket / Footwear Leather", FabricStructure.Leather,
                [new("fiber.leather", 1.0)],
                Props("fabric.leather_fullgrain", 850, 620, 1150, 1.4, 1.0, 2.0, 0.032, 0.020, 0.050, 38.0, 22.0, 65.0, 0.5, 0.0, 3.0, "Windproof leather hide")),
            new("fabric.footwear_mesh", "Breathable Athletic Shoe Mesh", FabricStructure.Mesh,
                [new("fiber.polyester", 0.85), new("fiber.nylon", 0.15)],
                Props("fabric.footwear_mesh", 320, 220, 450, 2.2, 1.4, 3.4, 0.032, 0.020, 0.050, 8.0, 4.5, 14.0, 240, 120, 420, "Running shoe upper mesh")),
            new("fabric.rubber_outsole", "Vulcanized Rubber Footwear Outsole", FabricStructure.RubberSole,
                [new("fiber.rubber_eva", 1.0)],
                Props("fabric.rubber_outsole", 2800, 1800, 4200, 10.0, 5.0, 18.0, 0.065, 0.035, 0.110, null, 0, 0, 0.0, 0.0, 0.0, "Impermeable sole; RET not applicable")),
            new("fabric.eva_insulated_sole", "Thick EVA / Thermal Winter Boot Sole", FabricStructure.FoamSole,
                [new("fiber.rubber_eva", 1.0)],
                Props("fabric.eva_insulated_sole", 2200, 1500, 3400, 24.0, 15.0, 36.0, 0.240, 0.150, 0.360, null, 0, 0, 0.0, 0.0, 0.0, "Insulated winter sole; ground-contact conduction pending #110")),
            new("fabric.cotton_canvas", "Heavy Cotton Canvas / Gabardine", FabricStructure.Woven,
                [new("fiber.cotton", 1.0)],
                Props("fabric.cotton_canvas", 320, 250, 420, 0.85, 0.60, 1.20, 0.028, 0.018, 0.042, 7.0, 4.5, 11.0, 28, 10, 65, "Trench/chore/canvas shoe cloth")),
            new("fabric.poly_liner_taffeta", "Smooth Nylon / Polyester Lining Taffeta", FabricStructure.Woven,
                [new("fiber.polyester", 1.0)],
                Props("fabric.poly_liner_taffeta", 65, 45, 95, 0.14, 0.08, 0.22, 0.007, 0.004, 0.012, 4.8, 3.0, 8.0, 25, 8, 60, "Jacket/coat interior lining")),
            new("fabric.nylon_sheer_knit", "Sheer Nylon Hosiery Knit", FabricStructure.Knit,
                [new("fiber.nylon", 0.85), new("fiber.elastane", 0.15)],
                Props("fabric.nylon_sheer_knit", 45, 25, 80, 0.18, 0.10, 0.30, 0.008, 0.004, 0.015, 2.0, 1.0, 3.5, 550, 350, 850, "Sheer tights/hosiery knit"))
        };

        static MaterialAssembly Single(string id, string name, string fabricId, WindBarrierClass wind, WaterResistanceClass water, string? note = null) =>
            new(id, name, [new(fabricId, MaterialLayerRole.SingleLayer, 0)], wind, water, note);

        var assemblies = new List<MaterialAssembly>
        {
            Single("assembly.cotton_jersey_light", "Lightweight Cotton Jersey", "fabric.cotton_jersey_light", WindBarrierClass.Open, WaterResistanceClass.None),
            Single("assembly.cotton_jersey_mid", "Midweight Cotton Jersey", "fabric.cotton_jersey_mid", WindBarrierClass.Low, WaterResistanceClass.None),
            Single("assembly.merino_base_light", "Lightweight Merino Base", "fabric.merino_knit_light", WindBarrierClass.Open, WaterResistanceClass.None),
            Single("assembly.merino_base_mid", "Midweight Merino Thermal", "fabric.merino_knit_mid", WindBarrierClass.Low, WaterResistanceClass.None),
            Single("assembly.poly_wicking", "Synthetic Wicking Knit", "fabric.poly_wicking_knit", WindBarrierClass.Open, WaterResistanceClass.None),
            Single("assembly.cotton_poplin", "Cotton Poplin Shirting", "fabric.cotton_poplin", WindBarrierClass.Low, WaterResistanceClass.None),
            Single("assembly.cotton_flannel", "Brushed Cotton Flannel", "fabric.cotton_flannel", WindBarrierClass.Low, WaterResistanceClass.None),
            Single("assembly.linen_summer", "Breathable Linen Weave", "fabric.linen_woven", WindBarrierClass.Open, WaterResistanceClass.None),
            Single("assembly.silk_light", "Lightweight Silk", "fabric.silk_woven", WindBarrierClass.Low, WaterResistanceClass.None),
            Single("assembly.viscose_drape", "Viscose / Modal Weave", "fabric.viscose_woven", WindBarrierClass.Low, WaterResistanceClass.None),
            Single("assembly.wool_knit_mid", "Midweight Wool Knit", "fabric.wool_knit_mid", WindBarrierClass.Low, WaterResistanceClass.None),
            Single("assembly.wool_knit_chunky", "Chunky Wool Knit", "fabric.wool_knit_chunky", WindBarrierClass.Low, WaterResistanceClass.None),
            Single("assembly.sweatshirt_fleece", "Heavy Cotton Sweatshirt Fleece", "fabric.cotton_french_terry", WindBarrierClass.Moderate, WaterResistanceClass.None),
            Single("assembly.microfleece_100", "100-Weight Microfleece", "fabric.microfleece_100", WindBarrierClass.Open, WaterResistanceClass.None),
            Single("assembly.fleece_200", "200-Weight Technical Fleece", "fabric.fleece_200", WindBarrierClass.Low, WaterResistanceClass.None),
            Single("assembly.fleece_pile_300", "300-Weight High-Pile Fleece", "fabric.fleece_pile_300", WindBarrierClass.Low, WaterResistanceClass.None),
            Single("assembly.denim_mid", "12 oz Cotton Denim", "fabric.denim_mid", WindBarrierClass.Moderate, WaterResistanceClass.None),
            Single("assembly.chino_twill", "Cotton Chino Twill", "fabric.chino_twill", WindBarrierClass.Moderate, WaterResistanceClass.None),
            Single("assembly.wool_suiting_unlined", "Unlined Worsted Wool Suiting", "fabric.wool_suiting", WindBarrierClass.Moderate, WaterResistanceClass.None),
            Single("assembly.nylon_sheer", "Sheer Nylon Hosiery", "fabric.nylon_sheer_knit", WindBarrierClass.Open, WaterResistanceClass.None),
            Single("assembly.windbreaker_shell", "Ultralight Windbreaker Shell", "fabric.nylon_ripstop_light", WindBarrierClass.WindResistant, WaterResistanceClass.WaterRepellent),
            Single("assembly.softshell_stretch", "Stretch Softshell", "fabric.softshell_stretch", WindBarrierClass.WindResistant, WaterResistanceClass.WaterRepellent),
            Single("assembly.hardshell_3l", "3-Layer Waterproof Breathable Shell", "fabric.hardshell_3l", WindBarrierClass.Windproof, WaterResistanceClass.WaterproofBreathable),
            Single("assembly.rain_pu_impermeable", "Impermeable PU Rain Shell", "fabric.pu_coated_rain", WindBarrierClass.Windproof, WaterResistanceClass.WaterproofImpermeable),
            Single("assembly.canvas_dwr", "DWR-Treated Cotton Canvas / Gabardine", "fabric.cotton_canvas", WindBarrierClass.WindResistant, WaterResistanceClass.WaterRepellent),

            // Multi-layer composite assemblies
            new("assembly.wool_suiting_lined", "Lined Worsted Wool Tailoring",
                [new("fabric.poly_liner_taffeta", MaterialLayerRole.Liner, 0), new("fabric.wool_suiting", MaterialLayerRole.Face, 1)],
                WindBarrierClass.Moderate, WaterResistanceClass.None),
            new("assembly.wool_overcoat_lined", "Lined Heavy Wool Melton Overcoat",
                [new("fabric.poly_liner_taffeta", MaterialLayerRole.Liner, 0), new("fabric.wool_melton_coat", MaterialLayerRole.Face, 1)],
                WindBarrierClass.WindResistant, WaterResistanceClass.WaterRepellent),
            new("assembly.leather_jacket_lined", "Lined Full-Grain Leather",
                [new("fabric.poly_liner_taffeta", MaterialLayerRole.Liner, 0), new("fabric.leather_fullgrain", MaterialLayerRole.Face, 1)],
                WindBarrierClass.Windproof, WaterResistanceClass.WaterResistant),
            new("assembly.down_light_packable", "Packable Light Down Baffle Assembly",
                [new("fabric.nylon_ripstop_light", MaterialLayerRole.Liner, 0), new("fabric.down_loft_light", MaterialLayerRole.Insulation, 1), new("fabric.nylon_ripstop_light", MaterialLayerRole.Face, 2)],
                WindBarrierClass.WindResistant, WaterResistanceClass.WaterRepellent),
            new("assembly.down_heavy_parka", "Heavyweight Winter Down Assembly",
                [new("fabric.poly_liner_taffeta", MaterialLayerRole.Liner, 0), new("fabric.down_loft_heavy", MaterialLayerRole.Insulation, 1), new("fabric.softshell_stretch", MaterialLayerRole.Face, 2)],
                WindBarrierClass.Windproof, WaterResistanceClass.WaterResistant),
            new("assembly.down_waterproof_parka", "Waterproof Insulated Down Parka Assembly",
                [new("fabric.poly_liner_taffeta", MaterialLayerRole.Liner, 0), new("fabric.down_loft_heavy", MaterialLayerRole.Insulation, 1), new("fabric.hardshell_3l", MaterialLayerRole.Membrane, 2)],
                WindBarrierClass.Windproof, WaterResistanceClass.WaterproofBreathable),
            new("assembly.synth_insulated_mid", "Synthetic Insulated Jacket Assembly",
                [new("fabric.nylon_ripstop_light", MaterialLayerRole.Liner, 0), new("fabric.synth_loft_mid", MaterialLayerRole.Insulation, 1), new("fabric.nylon_ripstop_light", MaterialLayerRole.Face, 2)],
                WindBarrierClass.WindResistant, WaterResistanceClass.WaterRepellent),
            new("assembly.synth_insulated_waterproof", "Waterproof Synthetic Alpine/Ski Assembly",
                [new("fabric.poly_liner_taffeta", MaterialLayerRole.Liner, 0), new("fabric.synth_loft_heavy", MaterialLayerRole.Insulation, 1), new("fabric.hardshell_3l", MaterialLayerRole.Membrane, 2)],
                WindBarrierClass.Windproof, WaterResistanceClass.WaterproofBreathable),
            new("assembly.fleece_lined_trouser", "Fleece-Lined Weather Trouser Assembly",
                [new("fabric.microfleece_100", MaterialLayerRole.Liner, 0), new("fabric.softshell_stretch", MaterialLayerRole.Face, 1)],
                WindBarrierClass.WindResistant, WaterResistanceClass.WaterRepellent),
            new("assembly.wool_fleece_lined_knit", "Fleece-Lined Wool Knit Accessory",
                [new("fabric.microfleece_100", MaterialLayerRole.Liner, 0), new("fabric.wool_knit_mid", MaterialLayerRole.Face, 1)],
                WindBarrierClass.Moderate, WaterResistanceClass.None),

            // Footwear upper + sole assemblies
            new("assembly.footwear_sandal_rubber", "Open Rubber/EVA Sandal",
                [new("fabric.rubber_outsole", MaterialLayerRole.Outsole, 0)],
                WindBarrierClass.Open, WaterResistanceClass.WaterResistant),
            new("assembly.footwear_mesh_runner", "Breathable Mesh Athletic Shoe",
                [new("fabric.footwear_mesh", MaterialLayerRole.Face, 0), new("fabric.rubber_outsole", MaterialLayerRole.Outsole, 1)],
                WindBarrierClass.Open, WaterResistanceClass.None),
            new("assembly.footwear_canvas_casual", "Canvas Casual Shoe",
                [new("fabric.cotton_canvas", MaterialLayerRole.Face, 0), new("fabric.rubber_outsole", MaterialLayerRole.Outsole, 1)],
                WindBarrierClass.Low, WaterResistanceClass.None),
            new("assembly.footwear_leather_unlined", "Unlined Leather Dress / Casual Shoe",
                [new("fabric.leather_fullgrain", MaterialLayerRole.Face, 0), new("fabric.rubber_outsole", MaterialLayerRole.Outsole, 1)],
                WindBarrierClass.WindResistant, WaterResistanceClass.WaterRepellent),
            new("assembly.footwear_waterproof_hiker", "Waterproof Breathable Trail / Hiking Footwear",
                [new("fabric.hardshell_3l", MaterialLayerRole.Membrane, 0), new("fabric.leather_fullgrain", MaterialLayerRole.Face, 1), new("fabric.rubber_outsole", MaterialLayerRole.Outsole, 2)],
                WindBarrierClass.Windproof, WaterResistanceClass.WaterproofBreathable),
            new("assembly.footwear_rubber_rainboot", "Vulcanized Rubber Rain Boot",
                [new("fabric.cotton_jersey_light", MaterialLayerRole.Liner, 0), new("fabric.pu_coated_rain", MaterialLayerRole.Face, 1), new("fabric.rubber_outsole", MaterialLayerRole.Outsole, 2)],
                WindBarrierClass.Windproof, WaterResistanceClass.WaterproofImpermeable),
            new("assembly.footwear_winter_insulated", "Insulated Waterproof Winter Boot",
                [new("fabric.fleece_200", MaterialLayerRole.Liner, 0), new("fabric.synth_loft_heavy", MaterialLayerRole.Insulation, 1), new("fabric.leather_fullgrain", MaterialLayerRole.Face, 2), new("fabric.eva_insulated_sole", MaterialLayerRole.Outsole, 3)],
                WindBarrierClass.Windproof, WaterResistanceClass.WaterproofBreathable),
            Single("assembly.sole_rubber_standard", "Standard Rubber Sole", "fabric.rubber_outsole", WindBarrierClass.Windproof, WaterResistanceClass.WaterproofImpermeable),
            Single("assembly.sole_eva_winter", "Thick Insulated EVA/Rubber Winter Sole", "fabric.eva_insulated_sole", WindBarrierClass.Windproof, WaterResistanceClass.WaterproofImpermeable)
        };

        return new MaterialRegistry(DefaultVersion, fibers, fabrics, assemblies);
    }
}

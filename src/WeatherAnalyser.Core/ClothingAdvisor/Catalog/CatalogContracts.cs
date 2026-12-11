using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Catalog;

public enum FitEaseClass
{
    Compression = 0,
    Close = 1,
    Regular = 2,
    Relaxed = 3,
    Oversized = 4
}

public enum GarmentBulkClass
{
    Minimal = 0,
    Light = 1,
    Medium = 2,
    Bulky = 3,
    VeryBulky = 4
}

public enum OpeningVentilationClass
{
    Sealed = 0,
    Restricted = 1,
    Standard = 2,
    OpenBottom = 3,
    OpenSides = 4,
    FullyOpen = 5
}

public enum CompressibilityClass
{
    Rigid = 0,
    Low = 1,
    Moderate = 2,
    High = 3
}

public enum ToeBoxVolumeClass
{
    Snug = 0,
    Standard = 1,
    Roomy = 2,
    Oversized = 3
}

public enum FootwearShaftHeightClass
{
    Open = 0,
    BelowAnkle = 1,
    Ankle = 2,
    MidCalf = 3,
    KneeHigh = 4
}

[Flags]
public enum DressCode
{
    None = 0,
    Relaxed = 1 << 0,
    Casual = 1 << 1,
    SmartCasual = 1 << 2,
    BusinessCasual = 1 << 3,
    Business = 1 << 4,
    Formal = 1 << 5,
    Outdoor = 1 << 6,
    Athletic = 1 << 7,
    All = Relaxed | Casual | SmartCasual | BusinessCasual | Business | Formal | Outdoor | Athletic
}

public static class DressCodeExtensions
{
    public static void ValidateDefinedFlags(this DressCode codes)
    {
        if ((codes & ~DressCode.All) != DressCode.None)
            throw new ArgumentOutOfRangeException(nameof(codes), $"Undefined DressCode bit(s) in '{codes}'.");
    }

    public static bool MatchesAny(this DressCode garmentCodes, DressCode allowedCodes) =>
        (garmentCodes & allowedCodes) != DressCode.None;
}

public enum FootwearVentilationClass
{
    Open = 0,
    Mesh = 1,
    Closed = 2,
    Sealed = 3
}

/// <summary>
/// Footwear-specific fit and sole/ground-contact metadata consumed by #103 (combination rules)
/// and #110 (footwear thermal physics).
/// </summary>
public sealed record FootwearFitProfile
{
    public ToeBoxVolumeClass ToeBoxVolume { get; }
    public double MaxCompatibleSockThicknessMm { get; }
    public FootwearShaftHeightClass ShaftHeight { get; }
    public FootwearVentilationClass Ventilation { get; }
    public TrackedQuantity SoleThicknessM { get; }
    public string SoleMaterialAssemblyId { get; }
    public TrackedQuantity WaterproofHeightM { get; }

    public FootwearFitProfile(
        ToeBoxVolumeClass toeBoxVolume,
        double maxCompatibleSockThicknessMm,
        FootwearShaftHeightClass shaftHeight,
        FootwearVentilationClass ventilation,
        TrackedQuantity soleThicknessM,
        string soleMaterialAssemblyId,
        TrackedQuantity waterproofHeightM)
    {
        if (!Enum.IsDefined(toeBoxVolume))
            throw new ArgumentOutOfRangeException(nameof(toeBoxVolume));
        if (!double.IsFinite(maxCompatibleSockThicknessMm) || maxCompatibleSockThicknessMm < 0.0)
            throw new ArgumentOutOfRangeException(nameof(maxCompatibleSockThicknessMm));
        if (!Enum.IsDefined(shaftHeight))
            throw new ArgumentOutOfRangeException(nameof(shaftHeight));
        if (!Enum.IsDefined(ventilation))
            throw new ArgumentOutOfRangeException(nameof(ventilation));
        ArgumentException.ThrowIfNullOrWhiteSpace(soleMaterialAssemblyId);

        SoleThicknessM = GarmentThermalParameters.ValidateGarmentQuantity(
            soleThicknessM, SiUnit.Meters, requirePositive: true, nameof(soleThicknessM));
        WaterproofHeightM = GarmentThermalParameters.ValidateGarmentQuantity(
            waterproofHeightM, SiUnit.Meters, requirePositive: false, nameof(waterproofHeightM));

        ToeBoxVolume = toeBoxVolume;
        MaxCompatibleSockThicknessMm = maxCompatibleSockThicknessMm;
        ShaftHeight = shaftHeight;
        Ventilation = ventilation;
        SoleMaterialAssemblyId = soleMaterialAssemblyId;
    }
}

public sealed record SockFitProfile
{
    public double NominalThicknessMm { get; }
    public bool IsLinerCompatible { get; }

    public SockFitProfile(double nominalThicknessMm, bool isLinerCompatible)
    {
        if (!double.IsFinite(nominalThicknessMm) || nominalThicknessMm <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(nominalThicknessMm));
        NominalThicknessMm = nominalThicknessMm;
        IsLinerCompatible = isLinerCompatible;
    }
}

public sealed record HeadwearGeometryProfile(
    bool IsRigidOrWideBrim,
    bool BlocksHoodUp,
    bool CoversEars);

public sealed record GarmentConstructionProfile
{
    public FitEaseClass DefaultFitEase { get; }
    public GarmentBulkClass Bulk { get; }
    public OpeningVentilationClass OpeningVentilation { get; }
    public CompressibilityClass Compressibility { get; }
    public DressCode DressCodes { get; }
    public FootwearFitProfile? FootwearFit { get; }
    public SockFitProfile? SockFit { get; }
    public HeadwearGeometryProfile? HeadwearGeometry { get; }

    public GarmentConstructionProfile(
        FitEaseClass defaultFitEase,
        GarmentBulkClass bulk,
        OpeningVentilationClass openingVentilation,
        CompressibilityClass compressibility,
        DressCode dressCodes = DressCode.Casual,
        FootwearFitProfile? footwearFit = null,
        SockFitProfile? sockFit = null,
        HeadwearGeometryProfile? headwearGeometry = null)
    {
        if (!Enum.IsDefined(defaultFitEase))
            throw new ArgumentOutOfRangeException(nameof(defaultFitEase));
        if (!Enum.IsDefined(bulk))
            throw new ArgumentOutOfRangeException(nameof(bulk));
        if (!Enum.IsDefined(openingVentilation))
            throw new ArgumentOutOfRangeException(nameof(openingVentilation));
        if (!Enum.IsDefined(compressibility))
            throw new ArgumentOutOfRangeException(nameof(compressibility));
        dressCodes.ValidateDefinedFlags();
        if (dressCodes == DressCode.None)
            throw new ArgumentOutOfRangeException(nameof(dressCodes), "At least one DressCode flag is required.");

        DefaultFitEase = defaultFitEase;
        Bulk = bulk;
        OpeningVentilation = openingVentilation;
        Compressibility = compressibility;
        DressCodes = dressCodes;
        FootwearFit = footwearFit;
        SockFit = sockFit;
        HeadwearGeometry = headwearGeometry;
    }
}

/// <summary>
/// Garment-scoped physical parameters kept strictly separate from fabric/material parameters (#96).
/// Missing/unmeasured parameters are explicitly preserved as TrackedQuantity with null Quantity.
/// </summary>
public sealed record GarmentThermalParameters
{
    public TrackedQuantity IntrinsicDryInsulation { get; }
    public TrackedQuantity EvaporativeResistance { get; }
    public TrackedQuantity ClothingAreaFactor { get; }
    public TrackedQuantity GarmentMass { get; }

    public GarmentThermalParameters(
        TrackedQuantity intrinsicDryInsulation,
        TrackedQuantity evaporativeResistance,
        TrackedQuantity clothingAreaFactor,
        TrackedQuantity garmentMass)
    {
        IntrinsicDryInsulation = ValidateGarmentQuantity(
            intrinsicDryInsulation, SiUnit.M2KPerW, requirePositive: false, nameof(intrinsicDryInsulation));
        EvaporativeResistance = ValidateGarmentQuantity(
            evaporativeResistance, SiUnit.M2PaPerW, requirePositive: false, nameof(evaporativeResistance));
        ClothingAreaFactor = ValidateGarmentQuantity(
            clothingAreaFactor, SiUnit.Dimensionless, requirePositive: true, nameof(clothingAreaFactor));
        if (ClothingAreaFactor.Quantity is { Value: < 1.0 })
            throw new ArgumentOutOfRangeException(
                nameof(clothingAreaFactor),
                $"Clothing area factor f_cl must be >= 1.0, got {ClothingAreaFactor.Quantity.Value}.");
        GarmentMass = ValidateGarmentQuantity(
            garmentMass, SiUnit.Kilograms, requirePositive: true, nameof(garmentMass));
    }

    public IEnumerable<TrackedQuantity> AllQuantities()
    {
        yield return IntrinsicDryInsulation;
        yield return EvaporativeResistance;
        yield return ClothingAreaFactor;
        yield return GarmentMass;
    }

    internal static TrackedQuantity ValidateGarmentQuantity(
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
                $"Garment quantity '{quantity.QuantityId}' must use SI unit '{expectedUnit}', got '{quantity.Quantity.Unit}'.",
                paramName);
        if (requirePositive ? quantity.Quantity.Value <= 0.0 : quantity.Quantity.Value < 0.0)
            throw new ArgumentOutOfRangeException(
                paramName,
                $"Garment quantity '{quantity.QuantityId}' has out-of-range value {quantity.Quantity.Value}.");
        if (quantity.Provenance?.MeasurementScope != MeasurementScope.Garment)
            throw new ArgumentException(
                $"Garment quantity '{quantity.QuantityId}' must have MeasurementScope.Garment, got '{quantity.Provenance?.MeasurementScope}'.",
                paramName);
        return quantity;
    }
}

public sealed record CatalogGarmentEntry
{
    public GarmentArchetype Archetype { get; }
    public string ShortDescription { get; }
    public string DefaultAssemblyId { get; }
    public IReadOnlyList<string> AllowedAssemblyIds { get; }
    public GarmentConstructionProfile Construction { get; }
    public GarmentThermalParameters ThermalParameters { get; }
    public bool SupportsAsymmetricSingleSide { get; }
    public bool IsApprovedForCatalog { get; }

    public string Id => Archetype.Id;

    public CatalogGarmentEntry(
        GarmentArchetype archetype,
        string defaultAssemblyId,
        IReadOnlyList<string> allowedAssemblyIds,
        GarmentConstructionProfile construction,
        GarmentThermalParameters thermalParameters,
        bool supportsAsymmetricSingleSide = false,
        bool isApprovedForCatalog = true,
        string? shortDescription = null)
    {
        Archetype = archetype ?? throw new ArgumentNullException(nameof(archetype));
        ShortDescription = string.IsNullOrWhiteSpace(shortDescription) ? archetype.DisplayName : shortDescription.Trim();
        ArgumentException.ThrowIfNullOrWhiteSpace(defaultAssemblyId);
        ArgumentNullException.ThrowIfNull(allowedAssemblyIds);
        Construction = construction ?? throw new ArgumentNullException(nameof(construction));
        ThermalParameters = thermalParameters ?? throw new ArgumentNullException(nameof(thermalParameters));

        var distinctAssemblies = allowedAssemblyIds.Distinct(StringComparer.Ordinal).ToList();
        if (!distinctAssemblies.Contains(defaultAssemblyId, StringComparer.Ordinal))
            distinctAssemblies.Insert(0, defaultAssemblyId);

        if (archetype.Family == GarmentFamily.Footwear && construction.FootwearFit is null)
            throw new ArgumentException($"Footwear archetype '{archetype.Id}' must supply FootwearFitProfile.", nameof(construction));
        if (archetype.Family == GarmentFamily.Socks && construction.SockFit is null)
            throw new ArgumentException($"Sock archetype '{archetype.Id}' must supply SockFitProfile.", nameof(construction));

        DefaultAssemblyId = defaultAssemblyId;
        AllowedAssemblyIds = new ReadOnlyCollection<string>(distinctAssemblies);
        SupportsAsymmetricSingleSide = supportsAsymmetricSingleSide;
        IsApprovedForCatalog = isApprovedForCatalog;
    }

    public IEnumerable<TrackedQuantity> AllGarmentQuantities()
    {
        foreach (var q in ThermalParameters.AllQuantities())
            yield return q;
        if (Construction.FootwearFit is { } fw)
        {
            yield return fw.SoleThicknessM;
            yield return fw.WaterproofHeightM;
        }
    }
}

/// <summary>
/// Explicit, deterministic ID migration map between catalog schema versions (#104).
/// </summary>
public sealed record CatalogMigrationMap
{
    public string FromVersion { get; }
    public string ToVersion { get; }
    public IReadOnlyDictionary<string, string> ArchetypeIdRedirects { get; }

    public CatalogMigrationMap(
        string fromVersion,
        string toVersion,
        IReadOnlyDictionary<string, string> archetypeIdRedirects)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fromVersion);
        ArgumentException.ThrowIfNullOrWhiteSpace(toVersion);
        ArgumentNullException.ThrowIfNull(archetypeIdRedirects);

        FromVersion = fromVersion;
        ToVersion = toVersion;
        ArchetypeIdRedirects = new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(archetypeIdRedirects, StringComparer.Ordinal));
    }

    public string ResolveArchetypeId(string legacyId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyId);
        return ArchetypeIdRedirects.TryGetValue(legacyId, out var mapped) ? mapped : legacyId;
    }
}

/// <summary>
/// Immutable, versioned modular garment catalog assembling materials, garment entries,
/// and migration maps without coupling to WPF, 3D rendering, or 1.0 pipelines.
/// </summary>
public sealed class ModularGarmentCatalog
{
    public const string DefaultVersion = "catalog-v1";

    private readonly ReadOnlyDictionary<string, CatalogGarmentEntry> _entriesById;
    private readonly ReadOnlyDictionary<string, GarmentArchetype> _archetypesById;

    public string Version { get; }
    public AnatomyCatalog Anatomy { get; }
    public MaterialRegistry Materials { get; }
    public IReadOnlyList<CatalogGarmentEntry> Entries { get; }
    public IReadOnlyList<CatalogMigrationMap> Migrations { get; }
    public IReadOnlyDictionary<string, GarmentArchetype> ArchetypesById => _archetypesById;

    public ModularGarmentCatalog(
        string version,
        AnatomyCatalog anatomy,
        MaterialRegistry materials,
        IReadOnlyList<CatalogGarmentEntry> entries,
        IReadOnlyList<CatalogMigrationMap>? migrations = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        Anatomy = anatomy ?? throw new ArgumentNullException(nameof(anatomy));
        Materials = materials ?? throw new ArgumentNullException(nameof(materials));
        ArgumentNullException.ThrowIfNull(entries);

        Version = version;
        var entryMap = new Dictionary<string, CatalogGarmentEntry>(StringComparer.Ordinal);
        var archetypeMap = new Dictionary<string, GarmentArchetype>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            if (!entryMap.TryAdd(entry.Id, entry))
                throw new ArgumentException($"Duplicate catalog archetype ID '{entry.Id}'.", nameof(entries));
            archetypeMap[entry.Id] = entry.Archetype;

            // Validate coverage mask belongs to this anatomy instance
            entry.Archetype.BaseCoverage.ValidateAnatomy(anatomy);

            // Validate all material assembly references exist
            foreach (var asmId in entry.AllowedAssemblyIds)
            {
                if (!materials.ContainsAssembly(asmId))
                    throw new ArgumentException(
                        $"Archetype '{entry.Id}' references unknown material assembly '{asmId}'.",
                        nameof(entries));
            }
            if (entry.Construction.FootwearFit is { } fw && !materials.ContainsAssembly(fw.SoleMaterialAssemblyId))
                throw new ArgumentException(
                    $"Footwear archetype '{entry.Id}' references unknown sole assembly '{fw.SoleMaterialAssemblyId}'.",
                    nameof(entries));
        }

        Entries = new ReadOnlyCollection<CatalogGarmentEntry>(entries.ToList());
        Migrations = new ReadOnlyCollection<CatalogMigrationMap>((migrations ?? []).ToList());
        _entriesById = new ReadOnlyDictionary<string, CatalogGarmentEntry>(entryMap);
        _archetypesById = new ReadOnlyDictionary<string, GarmentArchetype>(archetypeMap);
    }

    public bool TryGetEntry(string archetypeId, out CatalogGarmentEntry entry) =>
        _entriesById.TryGetValue(archetypeId, out entry!);

    public CatalogGarmentEntry GetEntry(string archetypeId) =>
        _entriesById.TryGetValue(archetypeId, out var entry)
            ? entry
            : throw new KeyNotFoundException($"Unknown catalog archetype ID '{archetypeId}'.");

    public IReadOnlyList<CatalogGarmentEntry> GetByFamily(GarmentFamily family) =>
        Entries.Where(e => e.Archetype.Family == family).ToList();

    public CatalogGarmentEntry ResolveWithMigration(string archetypeId, string? sourceCatalogVersion = null)
    {
        if (_entriesById.TryGetValue(archetypeId, out var direct))
            return direct;

        var current = archetypeId;
        foreach (var migration in Migrations)
        {
            if (sourceCatalogVersion is null || string.Equals(migration.FromVersion, sourceCatalogVersion, StringComparison.Ordinal))
            {
                current = migration.ResolveArchetypeId(current);
                if (_entriesById.TryGetValue(current, out var migrated))
                    return migrated;
            }
        }

        throw new KeyNotFoundException(
            $"Archetype ID '{archetypeId}' (source version '{sourceCatalogVersion ?? "unspecified"}') was not found in catalog '{Version}'.");
    }
}

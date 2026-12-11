using System.Collections.ObjectModel;
using System.Text.RegularExpressions;

namespace WeatherAnalyser.Core.ClothingAdvisor;

public enum GarmentFamily
{
    Underwear = 0,
    BaseLayer = 1,
    Top = 2,
    MidLayer = 3,
    Outerwear = 4,
    Trousers = 5,
    Skirt = 6,
    Dress = 7,
    Suit = 8,
    Footwear = 9,
    Socks = 10,
    Accessory = 11
}

/// <summary>
/// Inner-to-outer canonical layering slots used for regional stack ordering (#91).
/// </summary>
public enum LayerSlot
{
    SkinContact = 0,
    Base = 10,
    MidInner = 20,
    MidOuter = 30,
    Outer = 40,
    Shell = 50,
    AccessoryOverlay = 60
}

public enum GarmentModifierKind
{
    FitEase = 0,
    SleeveLength = 1,
    HemLength = 2,
    InsulationWeight = 3,
    FabricClass = 4,
    WindResistance = 5,
    WaterResistance = 6,
    Neckline = 7,
    SoleThickness = 8,
    FootwearExposure = 9
}

public sealed record ClothingStateCapabilities(
    bool HasClosure = false,
    bool HasHood = false,
    bool HasRollableSleeves = false,
    bool HasCollar = false,
    bool HasVents = false,
    bool IsRemovableInTransit = true);

public sealed record GarmentArchetype
{
    private static readonly Regex StableArchetypeIdRegex = new(@"\A[a-z0-9]+(\.[a-z0-9_]+)+\z", RegexOptions.Compiled);

    public string Id { get; }
    public string DisplayName { get; }
    public GarmentFamily Family { get; }
    public LayerSlot DefaultSlot { get; }
    public CoverageMask BaseCoverage { get; }
    public ClothingStateCapabilities Capabilities { get; }
    public IReadOnlyDictionary<GarmentModifierKind, IReadOnlyList<string>> AllowedModifiers { get; }
    public string? VisualAssetKey { get; }

    public GarmentArchetype(
        string id,
        string displayName,
        GarmentFamily family,
        LayerSlot defaultSlot,
        CoverageMask baseCoverage,
        ClothingStateCapabilities? capabilities = null,
        IReadOnlyDictionary<GarmentModifierKind, IReadOnlyList<string>>? allowedModifiers = null,
        string? visualAssetKey = null)
    {
        if (string.IsNullOrWhiteSpace(id) || !StableArchetypeIdRegex.IsMatch(id))
            throw new ArgumentException($"Invalid stable archetype ID '{id}'. Expected lowercase dot-delimited ID.", nameof(id));
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("DisplayName is required.", nameof(displayName));
        if (!Enum.IsDefined(family))
            throw new ArgumentOutOfRangeException(nameof(family));
        if (!Enum.IsDefined(defaultSlot))
            throw new ArgumentOutOfRangeException(nameof(defaultSlot));

        Id = id;
        DisplayName = displayName;
        Family = family;
        DefaultSlot = defaultSlot;
        BaseCoverage = baseCoverage ?? throw new ArgumentNullException(nameof(baseCoverage));
        if (BaseCoverage.IsEmpty)
            throw new ArgumentException($"Archetype '{id}' must cover at least one body subzone.", nameof(baseCoverage));

        Capabilities = capabilities ?? new ClothingStateCapabilities();
        VisualAssetKey = visualAssetKey;

        var normalizedMods = new Dictionary<GarmentModifierKind, IReadOnlyList<string>>();
        if (allowedModifiers is not null)
        {
            foreach (var (kind, options) in allowedModifiers)
            {
                if (!Enum.IsDefined(kind))
                    throw new ArgumentException($"Unknown modifier kind '{kind}' on '{id}'.", nameof(allowedModifiers));
                if (options is null || options.Count == 0)
                    throw new ArgumentException($"Allowed modifier '{kind}' on '{id}' must list at least one option.");
                if (options.Any(string.IsNullOrWhiteSpace))
                    throw new ArgumentException($"Allowed modifier '{kind}' on '{id}' contains an empty option.");
                var distinct = options.Select(o => o.Trim()).Distinct(StringComparer.Ordinal).ToList();
                normalizedMods[kind] = new ReadOnlyCollection<string>(distinct);
            }
        }
        AllowedModifiers = new ReadOnlyDictionary<GarmentModifierKind, IReadOnlyList<string>>(normalizedMods);
    }

    public GarmentVariant CreateVariant(IReadOnlyDictionary<GarmentModifierKind, string>? modifiers = null)
    {
        var validated = new SortedDictionary<GarmentModifierKind, string>();
        if (modifiers is not null)
        {
            foreach (var (kind, value) in modifiers)
            {
                if (!AllowedModifiers.TryGetValue(kind, out var allowed))
                    throw new ArgumentException($"Modifier '{kind}' is not allowed on archetype '{Id}'.", nameof(modifiers));
                if (!allowed.Contains(value, StringComparer.Ordinal))
                    throw new ArgumentException(
                        $"Modifier value '{value}' is not allowed for '{kind}' on archetype '{Id}'. Allowed: [{string.Join(", ", allowed)}].",
                        nameof(modifiers));
                validated[kind] = value;
            }
        }

        var canonicalKey = BuildCanonicalVariantKey(Id, validated);
        return new GarmentVariant(
            canonicalKey,
            Id,
            new ReadOnlyDictionary<GarmentModifierKind, string>(validated),
            BaseCoverage);
    }

    private static string BuildCanonicalVariantKey(string archetypeId, IDictionary<GarmentModifierKind, string> modifiers)
    {
        if (modifiers.Count == 0)
            return archetypeId;
        var parts = modifiers
            .OrderBy(kv => kv.Key)
            .Select(kv => $"{kv.Key.ToString().ToLowerInvariant()}={Uri.EscapeDataString(kv.Value)}");
        return $"{archetypeId}[{string.Join(";", parts)}]";
    }
}

public sealed record GarmentVariant
{
    public string CanonicalKey { get; }
    public string ArchetypeId { get; }
    public IReadOnlyDictionary<GarmentModifierKind, string> Modifiers { get; }
    public CoverageMask EffectiveCoverage { get; }
    public string? CatalogVersion { get; }
    public string? AssemblyId { get; }
    public ClothingStateCapabilities? EffectiveCapabilities { get; }

    internal GarmentVariant(
        string canonicalKey,
        string archetypeId,
        IReadOnlyDictionary<GarmentModifierKind, string> modifiers,
        CoverageMask effectiveCoverage,
        string? catalogVersion = null,
        string? assemblyId = null,
        ClothingStateCapabilities? effectiveCapabilities = null)
    {
        CanonicalKey = canonicalKey;
        ArchetypeId = archetypeId;
        Modifiers = modifiers;
        EffectiveCoverage = effectiveCoverage;
        CatalogVersion = catalogVersion;
        AssemblyId = assemblyId;
        EffectiveCapabilities = effectiveCapabilities;
    }

    internal GarmentVariant WithCoverage(CoverageMask coverage) =>
        new(CanonicalKey, ArchetypeId, Modifiers, coverage, CatalogVersion, AssemblyId, EffectiveCapabilities);
}

public sealed record GarmentInstance
{
    private static readonly Regex StableInstanceIdRegex = new(@"\A[a-z0-9][a-z0-9._-]{1,63}\z", RegexOptions.Compiled);

    public string InstanceId { get; }
    public GarmentVariant Variant { get; }
    public LayerSlot Slot { get; }
    public int LayerRank { get; }
    public string? Label { get; }

    public GarmentInstance(
        string instanceId,
        GarmentVariant variant,
        LayerSlot slot,
        int layerRank = 0,
        string? label = null)
    {
        if (string.IsNullOrWhiteSpace(instanceId) || !StableInstanceIdRegex.IsMatch(instanceId))
            throw new ArgumentException($"Invalid stable instance ID '{instanceId}'.", nameof(instanceId));
        if (!Enum.IsDefined(slot))
            throw new ArgumentOutOfRangeException(nameof(slot));

        InstanceId = instanceId;
        Variant = variant ?? throw new ArgumentNullException(nameof(variant));
        Slot = slot;
        LayerRank = layerRank;
        Label = label;
    }
}

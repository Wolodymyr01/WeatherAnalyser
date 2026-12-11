using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Availability;

/// <summary>A named availability policy whose selectors remain independent of wardrobe instances.</summary>
public sealed record ClothingAvailabilityProfile
{
    public string Name { get; }
    public string CatalogVersion { get; }
    public AvailabilityRuleSet Rules { get; }
    public IReadOnlyList<AvailabilityRuleSet> ContextPresets { get; }

    public ClothingAvailabilityProfile(string name, string catalogVersion, AvailabilityRuleSet rules,
        IReadOnlyList<AvailabilityRuleSet>? contextPresets = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogVersion);
        ArgumentNullException.ThrowIfNull(rules);
        var presets = contextPresets?.ToArray() ?? [];
        if (presets.Any(preset => preset is null) ||
            presets.Select(preset => preset.Id).Distinct(StringComparer.Ordinal).Count() != presets.Length)
            throw new ArgumentException("Context preset IDs must be unique within the profile.", nameof(contextPresets));

        Name = name;
        CatalogVersion = catalogVersion;
        Rules = rules;
        ContextPresets = Array.AsReadOnly(presets.OrderBy(preset => preset.Id, StringComparer.Ordinal).ToArray());
    }

    /// <summary>Applies catalog redirects without dropping restrictions whose targets can no longer be resolved.</summary>
    public ClothingAvailabilityProfile MigrateTo(ModularGarmentCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var migrationPath = new List<CatalogMigrationMap>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var version = CatalogVersion;
        while (version != catalog.Version)
        {
            var next = catalog.Migrations.Where(map => map.FromVersion == version).ToArray();
            if (!visited.Add(version) || next.Length != 1)
                throw new InvalidDataException($"Profile '{Rules.Id}' has no unambiguous migration from '{CatalogVersion}' to '{catalog.Version}'.");
            migrationPath.Add(next[0]);
            version = next[0].ToVersion;
        }

        var rules = MigrateRules(Rules);
        var contexts = ContextPresets.Select(MigrateRules).ToArray();
        return new ClothingAvailabilityProfile(Name, catalog.Version, rules, contexts);

        AvailabilityRuleSet MigrateRules(AvailabilityRuleSet set)
        {
            var migrated = set.Rules.Select(rule =>
            {
                var previous = rule.Selector;
                string archetype = previous.ArchetypeId;
                foreach (var map in migrationPath)
                    archetype = map.ResolveArchetypeId(archetype);
                var key = previous.ExactVariantKey is string exact
                    ? archetype + exact[previous.ArchetypeId.Length..] : null;
                return new AvailabilityRule(rule.Id, rule.Kind, new AvailabilitySelector(archetype, previous.Modifiers, key), rule.PreferencePenalty);
            }).ToArray();
            var result = new AvailabilityRuleSet(set.Id, set.Version, migrated, set.RestrictToListedVariants);
            ValidateRuleSet(catalog, result);
            return result;
        }
    }

    internal static void ValidateRuleSet(ModularGarmentCatalog catalog, AvailabilityRuleSet set)
    {
        foreach (var rule in set.Rules)
        {
            var selector = rule.Selector;
            if (!catalog.TryGetEntry(selector.ArchetypeId, out var entry) ||
                selector.Modifiers.Any(modifier => !entry.Archetype.AllowedModifiers.TryGetValue(modifier.Key, out var values) ||
                    !values.Contains(modifier.Value, StringComparer.Ordinal)) ||
                selector.ExactVariantKey is string key && !IsResolvedVariantKey(catalog, selector.ArchetypeId, key))
                throw new InvalidDataException($"Availability rule '{set.Id}/{rule.Id}' targets '{selector}', which cannot be resolved in catalog '{catalog.Version}'.");
        }
    }

    private static bool IsResolvedVariantKey(ModularGarmentCatalog catalog, string archetypeId, string key)
    {
        if (key == archetypeId)
            return VariantGeometryResolver.TryResolve(catalog, archetypeId).IsValid;
        if (!key.EndsWith(']'))
            return false;

        BodySide? side = null;
        var modifiers = new Dictionary<GarmentModifierKind, string>();
        foreach (string part in key[(archetypeId.Length + 1)..^1].Split(';'))
        {
            int separator = part.IndexOf('=');
            if (separator <= 0 || separator == part.Length - 1)
                return false;
            var name = part[..separator];
            var value = Uri.UnescapeDataString(part[(separator + 1)..]);
            if (name == "side")
            {
                if (side.HasValue || value is not ("left" or "right"))
                    return false;
                side = value == "left" ? BodySide.Left : BodySide.Right;
            }
            else if (!Enum.TryParse<GarmentModifierKind>(name, ignoreCase: true, out var kind) ||
                     !Enum.IsDefined(kind) || !modifiers.TryAdd(kind, value))
            {
                return false;
            }
        }

        return VariantGeometryResolver.TryResolve(catalog, archetypeId, modifiers, side).Variant?.CanonicalKey == key;
    }
}

using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Availability;

public enum AvailabilityRuleKind
{
    Allow,
    Exclude,
    Require,
    Prefer
}

public enum AvailabilityScope
{
    Profile,
    Context,
    Temporary
}

/// <summary>Matches a catalog archetype, optionally narrowed by modifiers or its exact resolved variant key.</summary>
public sealed record AvailabilitySelector
{
    public string ArchetypeId { get; }
    public IReadOnlyDictionary<GarmentModifierKind, string> Modifiers { get; }
    public string? ExactVariantKey { get; }

    public AvailabilitySelector(string archetypeId,
        IReadOnlyDictionary<GarmentModifierKind, string>? modifiers = null, string? exactVariantKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archetypeId);
        if (exactVariantKey is not null &&
            (modifiers is { Count: > 0 } ||
             (exactVariantKey != archetypeId && !exactVariantKey.StartsWith(archetypeId + "[", StringComparison.Ordinal))))
            throw new ArgumentException("An exact variant key must belong to the archetype and already includes its modifiers.", nameof(exactVariantKey));

        var copy = new SortedDictionary<GarmentModifierKind, string>();
        if (modifiers is not null)
        {
            foreach (var (kind, value) in modifiers)
            {
                if (!Enum.IsDefined(kind) || string.IsNullOrWhiteSpace(value))
                    throw new ArgumentException("Modifier kinds must be defined and values must be nonempty.", nameof(modifiers));
                copy.Add(kind, value);
            }
        }

        ArchetypeId = archetypeId;
        ExactVariantKey = exactVariantKey;
        Modifiers = new ReadOnlyDictionary<GarmentModifierKind, string>(copy);
    }

    public bool Matches(GarmentVariant variant) =>
        string.Equals(ArchetypeId, variant.ArchetypeId, StringComparison.Ordinal) &&
        (ExactVariantKey is null || string.Equals(ExactVariantKey, variant.CanonicalKey, StringComparison.Ordinal)) &&
        Modifiers.All(pair => variant.Modifiers.TryGetValue(pair.Key, out var value) &&
            string.Equals(pair.Value, value, StringComparison.Ordinal));

    public override string ToString() => ExactVariantKey ?? (Modifiers.Count == 0 ? ArchetypeId :
        $"{ArchetypeId} ({string.Join(", ", Modifiers.OrderBy(pair => pair.Key).Select(pair => $"{pair.Key}={pair.Value}"))})");
}

public sealed record AvailabilityRule
{
    public string Id { get; }
    public AvailabilityRuleKind Kind { get; }
    public AvailabilitySelector Selector { get; }
    public double PreferencePenalty { get; }

    public AvailabilityRule(string id, AvailabilityRuleKind kind, AvailabilitySelector selector, double preferencePenalty = 1.0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        if (!Enum.IsDefined(kind))
            throw new ArgumentOutOfRangeException(nameof(kind));
        if (!double.IsFinite(preferencePenalty) || preferencePenalty < 0)
            throw new ArgumentOutOfRangeException(nameof(preferencePenalty));
        Id = id;
        Kind = kind;
        Selector = selector ?? throw new ArgumentNullException(nameof(selector));
        PreferencePenalty = kind == AvailabilityRuleKind.Prefer ? preferencePenalty : 0.0;
    }
}

/// <summary>An immutable, caller-selected set of rules. Identity and version can be stored by the profile layer.</summary>
public sealed record AvailabilityRuleSet
{
    public string Id { get; }
    public string Version { get; }
    public IReadOnlyList<AvailabilityRule> Rules { get; }
    public bool RestrictToListedVariants { get; }

    public AvailabilityRuleSet(string id, string version, IReadOnlyList<AvailabilityRule> rules, bool restrictToListedVariants = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(rules);
        if (rules.Any(rule => rule is null) || rules.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count() != rules.Count)
            throw new ArgumentException("Rule IDs must be unique within a rule set.", nameof(rules));
        Id = id;
        Version = version;
        Rules = Array.AsReadOnly(rules.OrderBy(rule => rule.Id, StringComparer.Ordinal).ToArray());
        RestrictToListedVariants = restrictToListedVariants;
    }
}

public sealed record AvailabilityRuleReference(AvailabilityScope Scope, string RuleSetId, string RuleSetVersion, string RuleId);

public enum AvailabilityDiagnosticKind
{
    NoAvailableVariants,
    RequiredVariantMissingFromPool,
    RequiredVariantBlocked,
    PreferenceUnavailable
}

public sealed record AvailabilityDiagnostic(
    AvailabilityDiagnosticKind Kind,
    CompatibilityRuleCategory Category,
    string Reason,
    AvailabilityRuleReference? RequestedRule,
    IReadOnlyList<AvailabilityRuleReference> BlockingRules,
    IReadOnlyList<string> MatchingVariantKeys);

public sealed record VariantAvailability(
    GarmentVariant Variant,
    IReadOnlyList<AvailabilityRuleReference> BlockingRules)
{
    public bool IsAvailable => BlockingRules.Count == 0;
}

public sealed record AvailabilityResolution(
    IReadOnlyList<VariantAvailability> Variants,
    IReadOnlyList<AvailabilityDiagnostic> Diagnostics,
    IReadOnlyList<CompatibilityRule> CompatibilityRules)
{
    public IReadOnlyList<AvailabilitySelector> RequiredSelectors { get; init; } = [];

    /// <summary>True when the pool has a candidate for each requirement considered individually.</summary>
    public bool PassesAvailabilityPreflight => Diagnostics.All(d => d.Category != CompatibilityRuleCategory.HardConstraint);
}

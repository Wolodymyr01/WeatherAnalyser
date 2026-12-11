using System.Security.Cryptography;
using System.Text.Json;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Availability;

/// <summary>Temporary availability applies from the inclusive start to the exclusive end.</summary>
public sealed record TemporaryAvailability
{
    public AvailabilityRuleSet Rules { get; }
    public DateTimeOffset StartUtc { get; }
    public DateTimeOffset EndUtc { get; }

    public TemporaryAvailability(AvailabilityRuleSet rules, DateTimeOffset startUtc, DateTimeOffset endUtc)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (endUtc <= startUtc)
            throw new ArgumentOutOfRangeException(nameof(endUtc), "Temporary availability must end after it starts.");
        if (rules.Rules.Any(rule => rule.Kind is not (AvailabilityRuleKind.Allow or AvailabilityRuleKind.Exclude)))
            throw new ArgumentException("Temporary availability supports allow and exclude rules.", nameof(rules));
        Rules = rules;
        StartUtc = startUtc.ToUniversalTime();
        EndUtc = endUtc.ToUniversalTime();
    }

    public bool IsActiveAt(DateTimeOffset instant) => instant >= StartUtc && instant < EndUtc;
}

public sealed record ResolvedAvailabilityScenario(
    string CatalogVersion,
    string AvailabilityVersion,
    AvailabilityResolution Availability)
{
    public ClothingAdvisorVersionStamp AttachToVersionStamp(ClothingAdvisorVersionStamp stamp)
    {
        ArgumentNullException.ThrowIfNull(stamp);
        if (stamp.CatalogVersion != CatalogVersion)
            throw new ArgumentException("The scenario and analysis must use the same catalog version.", nameof(stamp));
        return new ClothingAdvisorVersionStamp(stamp.SpecVersion, stamp.AnatomyVersion, stamp.CatalogVersion,
            stamp.PhysicsVersion, stamp.PhysiologyModelVersion, stamp.GarmentSourceRegistryVersion,
            stamp.AnthropometryProfileId, stamp.WeatherDatasetIdentity, AvailabilityVersion);
    }

    /// <summary>Evaluates the worn garments for this phase, with optional additional compatibility rules.</summary>
    public CompatibilityEvaluationResult EvaluateOutfit(ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentInstance> garments, OutfitState? state = null, IEnumerable<CompatibilityRule>? additionalRules = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(garments);
        if (catalog.Version != CatalogVersion)
            throw new ArgumentException("The outfit and the availability scenario must use the same catalog version.", nameof(catalog));
        var knownInstances = garments.Select(garment => garment.InstanceId).ToHashSet(StringComparer.Ordinal);
        if (knownInstances.Count != garments.Count ||
            state?.StatesByInstance.Values.Any(item => !knownInstances.Contains(item.InstanceId) || !Enum.IsDefined(item.Status)) == true)
            throw new ArgumentException("Outfit state must describe known garments with defined wear statuses.", nameof(state));

        var worn = garments.Where(garment => state is null ||
            !state.StatesByInstance.TryGetValue(garment.InstanceId, out var item) || item.Status == WearStatus.Worn).ToArray();
        var stack = RegionalStackBuilder.Build(catalog.Anatomy, worn);
        return CompatibilityEvaluator.Evaluate(new CompatibilityEvaluationContext(worn, stack, catalog.ArchetypesById),
            additionalRules is null ? Availability.CompatibilityRules : Availability.CompatibilityRules.Concat(additionalRules));
    }
}

/// <summary>Resolves a selected saved context and temporary rules at an explicit phase instant.</summary>
public static class AvailabilityScenario
{
    public static ResolvedAvailabilityScenario Resolve(ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentVariant> candidateVariants, ClothingAvailabilityProfile profile, DateTimeOffset instant,
        string? contextPresetId = null, TemporaryAvailability? temporary = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(candidateVariants);
        ArgumentNullException.ThrowIfNull(profile);
        if (candidateVariants.Any(variant => variant is null || variant.CatalogVersion != catalog.Version))
            throw new ArgumentException("Candidate variants must be resolved against the active catalog.", nameof(candidateVariants));

        var migrated = profile.MigrateTo(catalog);
        var context = contextPresetId is null ? null :
            migrated.ContextPresets.FirstOrDefault(preset => preset.Id == contextPresetId) ??
            throw new ArgumentException($"Profile '{profile.Rules.Id}' has no context preset '{contextPresetId}'.", nameof(contextPresetId));
        var activeTemporary = temporary?.IsActiveAt(instant) == true ? temporary : null;
        if (activeTemporary is not null)
            ClothingAvailabilityProfile.ValidateRuleSet(catalog, activeTemporary.Rules);

        var resolution = AvailabilityEvaluator.Resolve(candidateVariants, migrated.Rules, context, activeTemporary?.Rules);
        var identity = JsonSerializer.SerializeToUtf8Bytes(new { catalog.Version, Profile = migrated.Rules, Context = context, Temporary = activeTemporary });
        var version = $"availability-v1:{Convert.ToHexString(SHA256.HashData(identity))}";
        return new ResolvedAvailabilityScenario(catalog.Version, version, resolution);
    }
}

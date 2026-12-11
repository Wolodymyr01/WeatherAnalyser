using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

/// <summary>
/// CA-09.03 (#147): Contextual appropriateness rules covering dress-code enforcement,
/// activity-specific footwear/mobility/breathability rules, and precipitation/wind context.
/// Hard contextual rules are never silently relaxed; soft rules contribute versioned penalties.
/// </summary>
public static class ContextualAppropriatenessRules
{
    public const string Version = OptimizationVersions.ContextRulesVersion;

    public static IReadOnlyList<CompatibilityRule> CreateRules(
        ModularGarmentCatalog catalog,
        ContextualAppropriatenessSpec spec)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(spec);

        var rules = new List<CompatibilityRule>();

        // 1. Dress code rule (hard or soft depending on spec)
        if (spec.AllowedDressCodes != DressCode.None)
        {
            rules.Add(CreateDressCodeRule(catalog, spec.AllowedDressCodes, spec.DressCodeEnforcement, spec.SoftPenaltyScale));
        }

        // 2. Precipitation protection hard constraint
        if (spec.RequirePrecipitationProtection)
        {
            rules.Add(CreateWaterproofOuterRule(catalog));
        }

        // 3. High wind protection soft preference
        if (spec.RequireHighWindProtection && spec.SoftPenaltyScale > 0.0)
        {
            rules.Add(CreateWindProtectionSoftRule(catalog, spec.SoftPenaltyScale));
        }

        // 4. Activity-specific rules
        if (spec.Activity is { } activity)
        {
            bool isHighExertion = activity.MetabolicRateMet >= 4.0;
            bool isRunning = activity.Id is "act.jogging" or "act.running" || activity.MetabolicRateMet >= 6.0;
            bool isCycling = string.Equals(activity.Id, "act.commute_cycling", StringComparison.Ordinal);

            if (isHighExertion)
            {
                rules.Add(CreateActiveFootwearHardRule(catalog, activity.DisplayName));
                if (spec.SoftPenaltyScale > 0.0)
                {
                    rules.Add(CreateHighExertionImpermeableSoftRule(catalog, activity.DisplayName, spec.SoftPenaltyScale));
                    rules.Add(CreateHighExertionBulkSoftRule(catalog, activity.DisplayName, spec.SoftPenaltyScale));
                }
            }

            if (isRunning)
            {
                rules.Add(CreateRunningDressSuitHardRule(catalog, activity.DisplayName));
            }

            if (isCycling)
            {
                rules.Add(CreateCyclingMobilityHardRule(catalog));
            }
        }

        return new ReadOnlyCollection<CompatibilityRule>(rules);
    }

    private static CompatibilityRule CreateDressCodeRule(
        ModularGarmentCatalog catalog,
        DressCode allowedCodes,
        CompatibilityRuleCategory category,
        double softScale)
    {
        allowedCodes.ValidateDefinedFlags();
        var formatted = allowedCodes.ToString();
        var ruleId = category == CompatibilityRuleCategory.HardConstraint
            ? "context.hard.dress_code"
            : "context.soft.dress_code";

        return new CompatibilityRule(
            ruleId,
            category,
            $"Visible garments should match the '{formatted}' dress-code context.",
            ctx =>
            {
                var offending = new List<string>();
                foreach (var g in ctx.WornGarments)
                {
                    if (!catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry))
                        continue;
                    if (entry.Archetype.Family == GarmentFamily.Underwear || g.Slot == LayerSlot.SkinContact)
                        continue;
                    if (!entry.Construction.DressCodes.MatchesAny(allowedCodes))
                        offending.Add(g.InstanceId);
                }

                if (offending.Count == 0)
                    return null;

                var ordered = offending.OrderBy(id => id, StringComparer.Ordinal).ToList();
                return new CompatibilityViolation(
                    ruleId,
                    category,
                    $"Garment(s) [{string.Join(", ", ordered)}] do not match '{formatted}' dress code.",
                    ordered,
                    SoftPenalty: category == CompatibilityRuleCategory.SoftPreference ? 0.40 * ordered.Count * softScale : 0.0,
                    OptionalRelaxationHint: category == CompatibilityRuleCategory.HardConstraint
                        ? $"Replace non-conforming garment(s) or explicitly relax dress code '{formatted}'."
                        : null);
            });
    }

    private static CompatibilityRule CreateWaterproofOuterRule(ModularGarmentCatalog catalog) => new(
        "context.hard.waterproof_outerwear",
        CompatibilityRuleCategory.HardConstraint,
        "Precipitation context requires waterproof outerwear.",
        ctx =>
        {
            var hasWaterproof = ctx.WornGarments.Any(g =>
                catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                entry.Archetype.Family == GarmentFamily.Outerwear &&
                catalog.Materials.GetAssembly(g.Variant.AssemblyId ?? entry.DefaultAssemblyId).WaterResistance is
                    WaterResistanceClass.WaterproofBreathable or WaterResistanceClass.WaterproofImpermeable);

            if (hasWaterproof)
                return null;

            return new CompatibilityViolation(
                "context.hard.waterproof_outerwear",
                CompatibilityRuleCategory.HardConstraint,
                "Precipitation protection requires a waterproof outer layer, but none is worn.",
                Array.Empty<string>(),
                OptionalRelaxationHint: "Include waterproof outerwear or explicitly relax precipitation protection.");
        });

    private static CompatibilityRule CreateWindProtectionSoftRule(ModularGarmentCatalog catalog, double softScale) => new(
        "context.soft.wind_protection",
        CompatibilityRuleCategory.SoftPreference,
        "High-wind context prefers wind-resistant or windproof outerwear.",
        ctx =>
        {
            var hasWindBarrier = ctx.WornGarments.Any(g =>
                catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                entry.Archetype.Family == GarmentFamily.Outerwear &&
                catalog.Materials.GetAssembly(g.Variant.AssemblyId ?? entry.DefaultAssemblyId).WindBarrier is
                    WindBarrierClass.WindResistant or WindBarrierClass.Windproof);

            if (hasWindBarrier)
                return null;

            return new CompatibilityViolation(
                "context.soft.wind_protection",
                CompatibilityRuleCategory.SoftPreference,
                "No wind-resistant or windproof outer layer is present under high-wind conditions.",
                Array.Empty<string>(),
                SoftPenalty: 0.30 * softScale);
        });

    private static CompatibilityRule CreateActiveFootwearHardRule(ModularGarmentCatalog catalog, string activityName) => new(
        "context.hard.activity_footwear",
        CompatibilityRuleCategory.HardConstraint,
        $"High-exertion activity '{activityName}' requires closed, non-formal footwear.",
        ctx =>
        {
            var offending = new List<string>();
            bool hasFootwear = false;
            foreach (var g in ctx.WornGarments)
            {
                if (!catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) ||
                    entry.Archetype.Family != GarmentFamily.Footwear)
                    continue;

                hasFootwear = true;
                var fit = entry.Construction.FootwearFit;
                bool isOpenFootwear = fit is { Ventilation: FootwearVentilationClass.Open } or { ShaftHeight: FootwearShaftHeightClass.Open };
                var codes = entry.Construction.DressCodes;
                bool isFormalOnly = codes.MatchesAny(DressCode.Business | DressCode.Formal) &&
                                    !codes.MatchesAny(DressCode.Athletic | DressCode.Outdoor | DressCode.Casual);

                if (isOpenFootwear || isFormalOnly)
                    offending.Add(g.InstanceId);
            }

            if (hasFootwear && offending.Count == 0)
                return null;

            var ordered = offending.OrderBy(id => id, StringComparer.Ordinal).ToList();
            return new CompatibilityViolation(
                "context.hard.activity_footwear",
                CompatibilityRuleCategory.HardConstraint,
                hasFootwear ? $"Footwear [{string.Join(", ", ordered)}] is unsuitable for high-exertion activity '{activityName}'." :
                    $"High-exertion activity '{activityName}' requires worn footwear.",
                ordered,
                OptionalRelaxationHint: "Select closed athletic/outdoor footwear or explicitly relax the activity footwear constraint.");
        });

    private static CompatibilityRule CreateRunningDressSuitHardRule(ModularGarmentCatalog catalog, string activityName) => new(
        "context.hard.running_mobility",
        CompatibilityRuleCategory.HardConstraint,
        $"Running activity '{activityName}' excludes formal suits and long skirts/dresses.",
        ctx =>
        {
            var offending = ctx.WornGarments
                .Where(g => catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                            entry.Archetype.Family is GarmentFamily.Suit or GarmentFamily.Dress or GarmentFamily.Skirt)
                .Select(g => g.InstanceId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();

            if (offending.Count == 0)
                return null;

            return new CompatibilityViolation(
                "context.hard.running_mobility",
                CompatibilityRuleCategory.HardConstraint,
                $"Garment(s) [{string.Join(", ", offending)}] are unsuitable for running activity '{activityName}'.",
                offending,
                OptionalRelaxationHint: "Use athletic top and trousers/shorts or explicitly relax the running mobility rule.");
        });

    private static CompatibilityRule CreateCyclingMobilityHardRule(ModularGarmentCatalog catalog) => new(
        "context.hard.cycling_mobility",
        CompatibilityRuleCategory.HardConstraint,
        "Commuter cycling excludes dresses and skirts that restrict pedaling.",
        ctx =>
        {
            var offending = ctx.WornGarments
                .Where(g => catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                            entry.Archetype.Family is GarmentFamily.Dress or GarmentFamily.Skirt)
                .Select(g => g.InstanceId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();

            if (offending.Count == 0)
                return null;

            return new CompatibilityViolation(
                "context.hard.cycling_mobility",
                CompatibilityRuleCategory.HardConstraint,
                $"Garment(s) [{string.Join(", ", offending)}] restrict leg mobility during cycling.",
                offending,
                OptionalRelaxationHint: "Select trousers/shorts for cycling or explicitly relax the cycling mobility rule.");
        });

    private static CompatibilityRule CreateHighExertionImpermeableSoftRule(
        ModularGarmentCatalog catalog,
        string activityName,
        double softScale) => new(
        "context.soft.activity_breathability",
        CompatibilityRuleCategory.SoftPreference,
        $"High-exertion activity '{activityName}' penalizes non-breathable impermeable shells.",
        ctx =>
        {
            var impermeable = ctx.WornGarments
                .Where(g => catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                            catalog.Materials.GetAssembly(g.Variant.AssemblyId ?? entry.DefaultAssemblyId).WaterResistance ==
                                WaterResistanceClass.WaterproofImpermeable)
                .Select(g => g.InstanceId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();

            if (impermeable.Count == 0)
                return null;

            return new CompatibilityViolation(
                "context.soft.activity_breathability",
                CompatibilityRuleCategory.SoftPreference,
                $"Impermeable garment(s) [{string.Join(", ", impermeable)}] trap sweat during '{activityName}'.",
                impermeable,
                SoftPenalty: 0.45 * softScale);
        });

    private static CompatibilityRule CreateHighExertionBulkSoftRule(
        ModularGarmentCatalog catalog,
        string activityName,
        double softScale) => new(
        "context.soft.activity_bulk",
        CompatibilityRuleCategory.SoftPreference,
        $"High-exertion activity '{activityName}' penalizes very bulky garments.",
        ctx =>
        {
            var veryBulky = ctx.WornGarments
                .Where(g => catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                            entry.Construction.Bulk >= GarmentBulkClass.VeryBulky)
                .Select(g => g.InstanceId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();

            if (veryBulky.Count == 0)
                return null;

            return new CompatibilityViolation(
                "context.soft.activity_bulk",
                CompatibilityRuleCategory.SoftPreference,
                $"Very bulky garment(s) [{string.Join(", ", veryBulky)}] restrict mobility during '{activityName}'.",
                veryBulky,
                SoftPenalty: 0.35 * veryBulky.Count * softScale);
        });
}

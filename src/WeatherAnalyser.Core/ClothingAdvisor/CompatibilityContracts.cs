using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor;

/// <summary>
/// Strict 3-tier compatibility rule taxonomy (#93):
/// Physical rules are mechanical/spatial impossibilities;
/// HardConstraint rules are user/context/safety constraints that MUST NEVER be silently relaxed;
/// SoftPreference rules contribute advisory penalty scores without blocking feasibility.
/// </summary>
public enum CompatibilityRuleCategory
{
    Physical = 0,
    HardConstraint = 1,
    SoftPreference = 2
}

public sealed record CompatibilityEvaluationContext(
    IReadOnlyList<GarmentInstance> WornGarments,
    RegionalOutfitStack Stack,
    IReadOnlyDictionary<string, GarmentArchetype> ArchetypesById,
    string? ContextTag = null);

public sealed record CompatibilityViolation(
    string RuleId,
    CompatibilityRuleCategory Category,
    string Reason,
    IReadOnlyList<string> AffectedInstanceIds,
    double SoftPenalty = 0.0,
    string? OptionalRelaxationHint = null,
    bool IsIndeterminate = false);

public sealed record CompatibilityRule(
    string RuleId,
    CompatibilityRuleCategory Category,
    string Description,
    Func<CompatibilityEvaluationContext, CompatibilityViolation?> Evaluate)
{
    public CompatibilityRule Validate()
    {
        if (string.IsNullOrWhiteSpace(RuleId))
            throw new ArgumentException("RuleId is required.", nameof(RuleId));
        if (string.IsNullOrWhiteSpace(Description))
            throw new ArgumentException("Description is required.", nameof(Description));
        if (!Enum.IsDefined(Category))
            throw new ArgumentOutOfRangeException(nameof(Category));
        if (Evaluate is null)
            throw new ArgumentNullException(nameof(Evaluate));
        return this;
    }
}

public sealed record CompatibilityEvaluationResult(
    bool IsPhysicallyValid,
    bool SatisfiesHardConstraints,
    bool IsFeasible,
    IReadOnlyList<CompatibilityViolation> PhysicalViolations,
    IReadOnlyList<CompatibilityViolation> UnresolvedPhysicalChecks,
    IReadOnlyList<CompatibilityViolation> HardViolations,
    IReadOnlyList<CompatibilityViolation> SoftPenalties,
    double TotalSoftPenalty,
    IReadOnlyList<string> OptionalRelaxationSuggestions);

public static class CompatibilityEvaluator
{
    /// <summary>
    /// Built-in physical rule: rejects same-slot spatial collisions detected by RegionalStackBuilder.
    /// </summary>
    public static CompatibilityRule NoSameSlotStackCollisionRule { get; } = new(
        "phys.no_same_slot_collision",
        CompatibilityRuleCategory.Physical,
        "No two worn garments may occupy the exact same layer slot and rank on the same body subzone.",
        ctx =>
        {
            var collision = ctx.Stack.Collisions.FirstOrDefault(c => c.IsDefinite)
                ?? ctx.Stack.Collisions.FirstOrDefault();
            if (collision is null)
                return null;

            return new CompatibilityViolation(
                "phys.no_same_slot_collision",
                CompatibilityRuleCategory.Physical,
                collision.Message,
                collision.ConflictingInstanceIds,
                IsIndeterminate: !collision.IsDefinite);
        });

    public static CompatibilityEvaluationResult Evaluate(
        CompatibilityEvaluationContext context,
        IEnumerable<CompatibilityRule> rules)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(rules);

        var physical = new List<CompatibilityViolation>();
        var unresolvedPhysical = new List<CompatibilityViolation>();
        var hard = new List<CompatibilityViolation>();
        var soft = new List<CompatibilityViolation>();
        var relaxations = new List<string>();
        double totalSoftPenalty = 0.0;

        foreach (var rule in rules)
        {
            rule.Validate();
            var violation = rule.Evaluate(context);
            if (violation is null) continue;

            if (violation.Category != rule.Category)
                throw new InvalidOperationException(
                    $"Rule '{rule.RuleId}' ({rule.Category}) returned a violation with mismatched category '{violation.Category}'.");
            if (!string.Equals(violation.RuleId, rule.RuleId, StringComparison.Ordinal))
                throw new InvalidOperationException($"Rule '{rule.RuleId}' returned a violation for '{violation.RuleId}'.");
            if (violation.IsIndeterminate && rule.Category != CompatibilityRuleCategory.Physical)
                throw new InvalidOperationException($"Only physical rules may report unresolved geometry ('{rule.RuleId}').");

            switch (rule.Category)
            {
                case CompatibilityRuleCategory.Physical:
                    (violation.IsIndeterminate ? unresolvedPhysical : physical).Add(violation);
                    break;
                case CompatibilityRuleCategory.HardConstraint:
                    hard.Add(violation);
                    if (!string.IsNullOrWhiteSpace(violation.OptionalRelaxationHint))
                        relaxations.Add($"[{rule.RuleId}] {violation.OptionalRelaxationHint}");
                    break;
                case CompatibilityRuleCategory.SoftPreference:
                    if (!double.IsFinite(violation.SoftPenalty) || violation.SoftPenalty < 0.0)
                        throw new InvalidOperationException(
                            $"Soft rule '{rule.RuleId}' produced invalid negative/non-finite penalty {violation.SoftPenalty}.");
                    soft.Add(violation);
                    totalSoftPenalty += violation.SoftPenalty;
                    if (!double.IsFinite(totalSoftPenalty))
                        throw new InvalidOperationException("The total soft penalty is not finite.");
                    break;
            }
        }

        var isPhysicallyValid = physical.Count == 0 && unresolvedPhysical.Count == 0;
        var satisfiesHard = hard.Count == 0;
        return new CompatibilityEvaluationResult(
            isPhysicallyValid,
            satisfiesHard,
            isPhysicallyValid && satisfiesHard,
            new ReadOnlyCollection<CompatibilityViolation>(physical),
            new ReadOnlyCollection<CompatibilityViolation>(unresolvedPhysical),
            new ReadOnlyCollection<CompatibilityViolation>(hard),
            new ReadOnlyCollection<CompatibilityViolation>(soft),
            totalSoftPenalty,
            new ReadOnlyCollection<string>(relaxations));
    }
}

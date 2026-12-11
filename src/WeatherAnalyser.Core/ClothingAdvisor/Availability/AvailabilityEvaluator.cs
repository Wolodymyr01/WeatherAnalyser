namespace WeatherAnalyser.Core.ClothingAdvisor.Availability;

/// <summary>
/// Resolves availability for a catalog variant pool. Allow rules form a union within each selected
/// scope, and every scope with an allow list must match. Any exclusion blocks the variant.
/// Requirements accumulate across scopes. The resulting rules evaluate the worn outfit.
/// </summary>
public static class AvailabilityEvaluator
{
    public static AvailabilityResolution Resolve(
        IReadOnlyList<GarmentVariant> candidateVariants,
        AvailabilityRuleSet profile,
        AvailabilityRuleSet? context = null,
        AvailabilityRuleSet? temporary = null)
    {
        ArgumentNullException.ThrowIfNull(candidateVariants);
        ArgumentNullException.ThrowIfNull(profile);
        if (candidateVariants.Any(variant => variant is null) ||
            candidateVariants.Select(variant => variant.CatalogVersion).Distinct(StringComparer.Ordinal).Skip(1).Any())
            throw new ArgumentException("The pool must contain variants from one catalog version.", nameof(candidateVariants));

        var pool = candidateVariants.DistinctBy(variant => variant.CanonicalKey, StringComparer.Ordinal)
            .OrderBy(variant => variant.CanonicalKey, StringComparer.Ordinal).ToArray();
        var catalogVersion = pool.FirstOrDefault()?.CatalogVersion;
        var knownKeys = pool.Select(variant => variant.CanonicalKey).ToHashSet(StringComparer.Ordinal);
        var scopes = new[]
        {
            (Scope: AvailabilityScope.Profile, Set: (AvailabilityRuleSet?)profile),
            (Scope: AvailabilityScope.Context, Set: context),
            (Scope: AvailabilityScope.Temporary, Set: temporary)
        };
        var rules = scopes.Where(scope => scope.Set is not null).SelectMany(scope => scope.Set!.Rules.Select(rule =>
            new ScopedRule(rule, new AvailabilityRuleReference(scope.Scope, scope.Set.Id, scope.Set.Version, rule.Id)))).ToArray();
        var allowLists = new List<(AvailabilityScope Scope, ScopedRule[] Rules, AvailabilityRuleReference[] References)>();
        foreach (var (scope, set) in scopes)
        {
            if (set is null)
                continue;
            var allows = rules.Where(rule => rule.Reference.Scope == scope && rule.Rule.Kind == AvailabilityRuleKind.Allow).ToArray();
            if (allows.Length > 0)
                allowLists.Add((scope, allows, allows.Select(rule => rule.Reference).ToArray()));
            else if (set.RestrictToListedVariants)
                allowLists.Add((scope, [], [new AvailabilityRuleReference(scope, set.Id, set.Version, "(empty allow-list)")]));
        }
        var exclusions = rules.Where(rule => rule.Rule.Kind == AvailabilityRuleKind.Exclude).ToArray();
        var decisions = pool.Select(variant =>
        {
            var outsideAllowLists = allowLists.Where(list => !list.Rules.Any(rule => rule.Rule.Selector.Matches(variant)))
                .SelectMany(list => list.References);
            var matchingExclusions = exclusions.Where(rule => rule.Rule.Selector.Matches(variant)).Select(rule => rule.Reference);
            var blockers = outsideAllowLists.Concat(matchingExclusions).ToArray();
            return new VariantAvailability(variant, Array.AsReadOnly(blockers));
        }).ToArray();
        var availableKeys = decisions.Where(variant => variant.IsAvailable).Select(variant => variant.Variant.CanonicalKey)
            .ToHashSet(StringComparer.Ordinal);

        var checks = new List<CompatibilityRule>();
        var diagnostics = new List<AvailabilityDiagnostic>();
        if (availableKeys.Count == 0)
        {
            var blockers = CollectBlockers(decisions);
            var reason = pool.Length == 0 ? "The candidate pool contains no garment variants." :
                $"No candidate variant satisfies the active availability rules. Blocking rules: {DescribeRules(blockers)}.";
            diagnostics.Add(new AvailabilityDiagnostic(AvailabilityDiagnosticKind.NoAvailableVariants,
                CompatibilityRuleCategory.HardConstraint, reason, null, Array.AsReadOnly(blockers),
                Array.AsReadOnly(pool.Select(variant => variant.CanonicalKey).ToArray())));
            checks.Add(new CompatibilityRule("availability.empty_pool", CompatibilityRuleCategory.HardConstraint, reason,
                _ => new CompatibilityViolation("availability.empty_pool", CompatibilityRuleCategory.HardConstraint, reason, [])));
        }

        AddWornCheck("availability.outside_pool", "Only variants in the supplied candidate pool may be worn.",
            garment => !IsKnown(garment.Variant));
        foreach (var list in allowLists)
        {
            var reason = list.Rules.Length > 0
                ? $"Worn variants must match at least one allow rule in {DescribeRules(list.References)}."
                : $"{DescribeRules(list.References)} permits no variants.";
            AddWornCheck($"availability.allow.{list.Scope}", reason,
                garment => IsKnown(garment.Variant) && !list.Rules.Any(rule => rule.Rule.Selector.Matches(garment.Variant)));
        }
        foreach (var excluded in exclusions)
        {
            var reason = $"{DescribeRules([excluded.Reference])} excludes '{excluded.Rule.Selector}'.";
            AddWornCheck(CheckId(excluded), reason,
                garment => IsKnown(garment.Variant) && excluded.Rule.Selector.Matches(garment.Variant));
        }

        foreach (var requested in rules.Where(rule => rule.Rule.Kind is AvailabilityRuleKind.Require or AvailabilityRuleKind.Prefer))
        {
            var matching = decisions.Where(candidate => requested.Rule.Selector.Matches(candidate.Variant)).ToArray();
            bool isRequired = requested.Rule.Kind == AvailabilityRuleKind.Require;
            var category = isRequired ? CompatibilityRuleCategory.HardConstraint : CompatibilityRuleCategory.SoftPreference;
            string id = CheckId(requested);
            string requirement = $"{DescribeRules([requested.Reference])} {(isRequired ? "requires" : "prefers")} '{requested.Rule.Selector}'";
            var viable = matching.Where(candidate => candidate.IsAvailable).Select(candidate => candidate.Variant.CanonicalKey)
                .ToHashSet(StringComparer.Ordinal);
            if (viable.Count == 0)
            {
                var blockers = CollectBlockers(matching);
                string reason = matching.Length == 0
                    ? $"{requirement}, but the candidate pool contains no matching variant."
                    : $"{requirement}, but all matching variants are blocked by {DescribeRules(blockers)}.";
                var kind = !isRequired ? AvailabilityDiagnosticKind.PreferenceUnavailable :
                    matching.Length == 0 ? AvailabilityDiagnosticKind.RequiredVariantMissingFromPool : AvailabilityDiagnosticKind.RequiredVariantBlocked;
                diagnostics.Add(new AvailabilityDiagnostic(kind, category, reason, requested.Reference, Array.AsReadOnly(blockers),
                    Array.AsReadOnly(matching.Select(candidate => candidate.Variant.CanonicalKey).ToArray())));
                if (isRequired)
                    checks.Add(new CompatibilityRule(id, category, reason, _ => new CompatibilityViolation(id, category, reason, [])));
                continue;
            }

            var unmet = $"{requirement}. The outfit has no available matching garment.";
            if (isRequired || requested.Rule.PreferencePenalty > 0)
                checks.Add(new CompatibilityRule(id, category, unmet, outfit =>
                    outfit.WornGarments.Any(garment => IsKnown(garment.Variant) && viable.Contains(garment.Variant.CanonicalKey)) ? null :
                    new CompatibilityViolation(id, category, unmet, [], requested.Rule.PreferencePenalty)));
        }

        return new AvailabilityResolution(Array.AsReadOnly(decisions), diagnostics.AsReadOnly(), checks.AsReadOnly())
        {
            RequiredSelectors = Array.AsReadOnly(rules.Where(rule => rule.Rule.Kind == AvailabilityRuleKind.Require)
                .Select(rule => rule.Rule.Selector).ToArray())
        };

        bool IsKnown(GarmentVariant variant) =>
            string.Equals(catalogVersion, variant.CatalogVersion, StringComparison.Ordinal) && knownKeys.Contains(variant.CanonicalKey);

        void AddWornCheck(string id, string reason, Func<GarmentInstance, bool> isBlocked)
        {
            checks.Add(new CompatibilityRule(id, CompatibilityRuleCategory.HardConstraint, reason, outfit =>
            {
                var blocked = outfit.WornGarments.Where(isBlocked).Select(garment => garment.InstanceId)
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                return blocked.Length == 0 ? null : new CompatibilityViolation(id, CompatibilityRuleCategory.HardConstraint,
                    $"{reason} Affected garments: {string.Join(", ", blocked)}.", Array.AsReadOnly(blocked));
            }));
        }
    }

    private static string CheckId(ScopedRule rule) => $"availability.rule.{rule.Reference.Scope}.{rule.Reference.RuleId}";

    private static AvailabilityRuleReference[] CollectBlockers(IEnumerable<VariantAvailability> candidates) =>
        candidates.SelectMany(candidate => candidate.BlockingRules).Distinct().OrderBy(reference => reference.Scope)
            .ThenBy(reference => reference.RuleId, StringComparer.Ordinal).ToArray();

    private static string DescribeRules(IEnumerable<AvailabilityRuleReference> references) =>
        string.Join(", ", references.Select(reference => $"{reference.Scope} '{reference.RuleSetId}' / '{reference.RuleId}'"));

    private sealed record ScopedRule(AvailabilityRule Rule, AvailabilityRuleReference Reference);
}

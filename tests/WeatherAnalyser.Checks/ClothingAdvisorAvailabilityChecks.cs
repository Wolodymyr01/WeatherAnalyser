using WeatherAnalyser.Core.ClothingAdvisor;
using WeatherAnalyser.Core.ClothingAdvisor.Availability;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

internal static partial class Program
{
    private static void ClothingAdvisorAvailabilityChecks()
    {
        var catalog = DefaultModularCatalog.V1;
        var defaultTee = VariantGeometryResolver.TryResolve(catalog, "top.tshirt_crew").Variant!;
        var longSleeves = new Dictionary<GarmentModifierKind, string> { [GarmentModifierKind.SleeveLength] = "long" };
        var longTee = VariantGeometryResolver.TryResolve(catalog, defaultTee.ArchetypeId, longSleeves).Variant!;
        var trousers = VariantGeometryResolver.TryResolve(catalog, "trousers.jeans_mid").Variant!;
        var left = VariantGeometryResolver.TryResolve(catalog, "acc.gloves_knit_wool", asymmetricSideOverride: BodySide.Left).Variant!;
        var right = VariantGeometryResolver.TryResolve(catalog, left.ArchetypeId, asymmetricSideOverride: BodySide.Right).Variant!;
        GarmentVariant[] pool = [defaultTee, longTee, trousers, left, right];

        var anyTee = new AvailabilitySelector(defaultTee.ArchetypeId);
        var longTeeSelector = new AvailabilitySelector(longTee.ArchetypeId, longSleeves);
        // The selector must be a snapshot of the caller's rule input.
        longSleeves[GarmentModifierKind.SleeveLength] = "short";
        True(longTeeSelector.Matches(longTee) && !longTeeSelector.Matches(defaultTee), "Modifier matching uses the declared values and snapshots input");
        var anyGlove = new AvailabilitySelector(left.ArchetypeId);
        var exactRightGlove = new AvailabilitySelector(right.ArchetypeId, exactVariantKey: right.CanonicalKey);
        True(exactRightGlove.Matches(right) && !exactRightGlove.Matches(left), "Exact variant selectors preserve asymmetry");

        var profile = new AvailabilityRuleSet("daily", "profile-v1",
        [
            new("tee", AvailabilityRuleKind.Allow, anyTee),
            new("gloves", AvailabilityRuleKind.Allow, anyGlove),
            new("pants", AvailabilityRuleKind.Allow, new(trousers.ArchetypeId)),
            new("long", AvailabilityRuleKind.Require, longTeeSelector),
            new("right", AvailabilityRuleKind.Prefer, exactRightGlove, preferencePenalty: 2)
        ]);
        var context = new AvailabilityRuleSet("trip", "context-v1",
        [
            new("travel-tops", AvailabilityRuleKind.Allow, longTeeSelector),
            new("travel-gloves", AvailabilityRuleKind.Allow, anyGlove)
        ]);

        var resolved = AvailabilityEvaluator.Resolve(pool, profile, context);
        True(resolved.PassesAvailabilityPreflight && Available(resolved).SequenceEqual(
            new[] { longTee.CanonicalKey, left.CanonicalKey, right.CanonicalKey }.Order(StringComparer.Ordinal)),
            "Allow rules union within a scope and intersect between scopes");
        var viable = Evaluate(resolved, [longTee, right]);
        True(viable.IsFeasible && viable.TotalSoftPenalty == 0, "A worn right glove satisfies the soft preference");
        var oppositeSide = Evaluate(resolved, [longTee, left]);
        True(oppositeSide.IsFeasible && oppositeSide.TotalSoftPenalty == 2, "A missing preference adds only a soft penalty");
        var missing = Evaluate(resolved, [right]);
        True(!missing.IsFeasible && missing.HardViolations.Single().RuleId == "availability.rule.Profile.long",
            "A viable pool does not let a candidate omit a required garment");
        var excludedFromContext = Evaluate(resolved, [longTee, trousers]);
        True(!excludedFromContext.IsFeasible && excludedFromContext.HardViolations.Any(v =>
            v.RuleId == "availability.allow.Context" && v.AffectedInstanceIds.Contains("fixture-1")),
            "A profile allow cannot bypass a context allow-list");

        var temporary = new AvailabilityRuleSet("packed-bag", "packing-v3",
        [
            new("long-not-packed", AvailabilityRuleKind.Exclude, longTeeSelector),
            new("right-not-packed", AvailabilityRuleKind.Exclude, exactRightGlove)
        ]);
        var conflicted = AvailabilityEvaluator.Resolve(pool, profile, context, temporary);
        var requiredBlocked = conflicted.Diagnostics.Single(d => d.Kind == AvailabilityDiagnosticKind.RequiredVariantBlocked);
        Equal(new AvailabilityRuleReference(AvailabilityScope.Profile, "daily", "profile-v1", "long"),
            requiredBlocked.RequestedRule!, "Conflict identifies the originating requirement and version");
        Equal(new AvailabilityRuleReference(AvailabilityScope.Temporary, "packed-bag", "packing-v3", "long-not-packed"),
            requiredBlocked.BlockingRules.Single(), "Conflict identifies the temporary exclusion and version");
        True(requiredBlocked.MatchingVariantKeys.SequenceEqual([longTee.CanonicalKey]), "Conflict points to the exact blocked pool variant");
        var preferenceBlocked = conflicted.Diagnostics.Single(d => d.Kind == AvailabilityDiagnosticKind.PreferenceUnavailable);
        Equal(CompatibilityRuleCategory.SoftPreference, preferenceBlocked.Category, "Unavailable preference remains advisory");
        var noRelaxation = Evaluate(conflicted, [longTee, right]);
        True(!conflicted.PassesAvailabilityPreflight && !noRelaxation.IsFeasible && noRelaxation.TotalSoftPenalty == 0 &&
             noRelaxation.OptionalRelaxationSuggestions.Count == 0 &&
             noRelaxation.HardViolations.Any(v => v.RuleId == "availability.rule.Temporary.long-not-packed"),
            "Temporary exclusions remain hard even when their targets are required or preferred");

        var exactRequired = new AvailabilityRuleSet("pair", "v1", [new("right", AvailabilityRuleKind.Require, exactRightGlove)]);
        var noRight = AvailabilityEvaluator.Resolve([left, longTee], exactRequired);
        True(noRight.Diagnostics.Any(d => d.Kind == AvailabilityDiagnosticKind.RequiredVariantMissingFromPool && d.BlockingRules.Count == 0),
            "A missing pool variant is distinguished from a rule conflict");
        True(!Evaluate(noRight, [right]).IsFeasible, "A candidate cannot introduce a variant outside the supplied pool");
        var allowTee = new AvailabilityRuleSet("tops", "v1", [new("only-top", AvailabilityRuleKind.Allow, anyTee)]);
        var allowGloves = new AvailabilityRuleSet("hands", "v1", [new("only-hand", AvailabilityRuleKind.Allow, anyGlove)]);
        var disjoint = AvailabilityEvaluator.Resolve(pool, allowTee, allowGloves);
        var exhausted = disjoint.Diagnostics.Single();
        True(!disjoint.PassesAvailabilityPreflight && exhausted.Kind == AvailabilityDiagnosticKind.NoAvailableVariants &&
             exhausted.BlockingRules.Select(r => r.Scope).SequenceEqual([AvailabilityScope.Profile, AvailabilityScope.Context]),
            "Disjoint policy layers report the rules that exhausted the pool");
        var reordered = AvailabilityEvaluator.Resolve(pool.Reverse().ToArray(), allowTee, allowGloves);
        True(reordered.Diagnostics.Single().BlockingRules.SequenceEqual(exhausted.BlockingRules) &&
             reordered.Diagnostics.Single().MatchingVariantKeys.SequenceEqual(exhausted.MatchingVariantKeys),
            "Pool order cannot change conflict attribution");
        var profileExclusion = new AvailabilityRuleSet("restriction", "v1", [new("right-forbidden", AvailabilityRuleKind.Exclude, exactRightGlove)]);
        var contextRequirement = new AvailabilityRuleSet("context", "v1",
            [new("any-glove", AvailabilityRuleKind.Allow, anyGlove), new("right-needed", AvailabilityRuleKind.Require, exactRightGlove)]);
        var laterConflict = AvailabilityEvaluator.Resolve(pool, profileExclusion, contextRequirement);
        True(!laterConflict.PassesAvailabilityPreflight &&
             laterConflict.Diagnostics.Single().BlockingRules.Single().Scope == AvailabilityScope.Profile,
            "Context allowances and requirements cannot override an earlier profile exclusion");

        var unrestricted = AvailabilityEvaluator.Resolve(pool, new AvailabilityRuleSet("unrestricted", "v1", []));
        var overlapping = Evaluate(unrestricted, [defaultTee, longTee], enforcePhysical: true);
        True(overlapping.SatisfiesHardConstraints && !overlapping.IsFeasible && overlapping.PhysicalViolations.Count > 0,
            "Availability rules compose with physical checks and cannot override them");

        ExpectClothingException<ArgumentException>(() => new AvailabilityRuleSet("duplicate", "v1",
            [new("same", AvailabilityRuleKind.Prefer, anyTee), new("same", AvailabilityRuleKind.Exclude, anyTee)]),
            "Duplicate rule IDs cannot make conflict attribution ambiguous");
        ExpectClothingException<ArgumentException>(() => new AvailabilitySelector(left.ArchetypeId, exactVariantKey: trousers.CanonicalKey),
            "An exact variant key cannot point at a different archetype");

        static IEnumerable<string> Available(AvailabilityResolution resolution) =>
            resolution.Variants.Where(v => v.IsAvailable).Select(v => v.Variant.CanonicalKey);

        CompatibilityEvaluationResult Evaluate(AvailabilityResolution resolution, IReadOnlyList<GarmentVariant> worn, bool enforcePhysical = false)
        {
            var garments = worn.Select((variant, index) => new GarmentInstance($"fixture-{index}", variant,
                catalog.GetEntry(variant.ArchetypeId).Archetype.DefaultSlot)).ToArray();
            var stack = RegionalStackBuilder.Build(catalog.Anatomy, garments);
            var rules = enforcePhysical
                ? resolution.CompatibilityRules.Append(CompatibilityEvaluator.NoSameSlotStackCollisionRule)
                : resolution.CompatibilityRules;
            return CompatibilityEvaluator.Evaluate(new CompatibilityEvaluationContext(garments, stack, catalog.ArchetypesById), rules);
        }
    }
}

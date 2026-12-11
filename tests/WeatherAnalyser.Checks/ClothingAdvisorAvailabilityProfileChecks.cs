using System.IO;
using WeatherAnalyser.Core;
using WeatherAnalyser.Core.ClothingAdvisor;
using WeatherAnalyser.Core.ClothingAdvisor.Availability;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

internal static partial class Program
{
    private static void ClothingAdvisorAvailabilityProfileChecks(string root)
    {
        var catalog = DefaultModularCatalog.V1;
        var tee = VariantGeometryResolver.TryResolve(catalog, "top.tshirt_crew").Variant!;
        var right = VariantGeometryResolver.TryResolve(catalog, "acc.gloves_knit_wool", asymmetricSideOverride: BodySide.Right).Variant!;
        var left = VariantGeometryResolver.TryResolve(catalog, right.ArchetypeId, asymmetricSideOverride: BodySide.Left).Variant!;
        var teeSelector = new AvailabilitySelector(tee.ArchetypeId);
        var rightSelector = new AvailabilitySelector(right.ArchetypeId, exactVariantKey: right.CanonicalKey);
        var profile = new ClothingAvailabilityProfile("Walking layers", catalog.Version,
            new AvailabilityRuleSet("walking", "1", [new("right-glove", AvailabilityRuleKind.Require, rightSelector)]),
            [new("commute", "2", [new("top", AvailabilityRuleKind.Allow, teeSelector), new("right-glove", AvailabilityRuleKind.Allow, rightSelector)])]);
        var spareProfile = new ClothingAvailabilityProfile("Weekend", catalog.Version,
            new AvailabilityRuleSet("weekend", "1", [new("left", AvailabilityRuleKind.Prefer, new(left.ArchetypeId, exactVariantKey: left.CanonicalKey), 2.5)]));
        var path = Path.Combine(root, "profiles.json");
        AvailabilityProfileStore.Save(path, [spareProfile, profile], catalog);
        var saved = AvailabilityProfileStore.Read(path, catalog);
        True(saved.Select(p => p.Rules.Id).SequenceEqual(["walking", "weekend"]), "Named profiles persist and reload in stable order");
        Equal(profile.Name, saved[0].Name, "Profile name survives reopening the offline file");
        True(saved[0].Rules.Rules.Single().Selector.Matches(right) && !saved[0].Rules.Rules.Single().Selector.Matches(left),
            "Exact one-sided selectors survive persistence");
        Equal(2.5, saved[1].Rules.Rules.Single().PreferencePenalty, "A custom soft penalty survives persistence");
        Equal("2", saved[0].ContextPresets.Single().Version, "Context preset version survives persistence");

        var instant = new DateTimeOffset(2025, 12, 31, 23, 0, 0, TimeSpan.FromHours(1));
        var window = new TemporaryAvailability(
            new AvailabilityRuleSet("packed-bag", "4", [new("packed-tee", AvailabilityRuleKind.Allow, teeSelector)],
                restrictToListedVariants: true),
            instant, instant.AddHours(3));
        GarmentVariant[] candidates = [tee, left, right];
        var outside = AvailabilityScenario.Resolve(catalog, candidates, saved[0], instant.AddTicks(-1), "commute", window);
        var inside = AvailabilityScenario.Resolve(catalog, candidates, saved[0], instant.ToUniversalTime(), "commute", window);
        var expiry = AvailabilityScenario.Resolve(catalog, candidates, saved[0], instant.AddHours(3), "commute", window);
        True(outside.Availability.PassesAvailabilityPreflight && expiry.Availability.PassesAvailabilityPreflight &&
             !inside.Availability.PassesAvailabilityPreflight, "Travel availability starts inclusively and expires exclusively by UTC instant");
        var conflict = inside.Availability.Diagnostics.Single(d => d.Kind == AvailabilityDiagnosticKind.RequiredVariantBlocked);
        Equal(new AvailabilityRuleReference(AvailabilityScope.Temporary, "packed-bag", "4", "packed-tee"),
            conflict.BlockingRules.Single(), "Saved requirements retain the source of a temporary travel conflict");
        Equal(outside.AvailabilityVersion, expiry.AvailabilityVersion, "An inactive temporary rule does not alter the effective identity");
        True(inside.AvailabilityVersion != outside.AvailabilityVersion, "Active temporary availability invalidates stale analysis identities");
        var unselected = AvailabilityScenario.Resolve(catalog, candidates, saved[0], instant);
        True(unselected.Availability.Variants.Single(v => v.Variant == left).IsAvailable &&
             !outside.Availability.Variants.Single(v => v.Variant == left).IsAvailable &&
             unselected.AvailabilityVersion != outside.AvailabilityVersion, "Only the selected context filters the available variants and contributes to the identity");

        var initialStamp = ClothingAdvisorVersionStamp.DefaultV1(catalog.Version, "physics-v1", "jos3-cs-v1", "weather-source");
        var stamped = inside.AttachToVersionStamp(initialStamp);
        Equal(inside.AvailabilityVersion, stamped.AvailabilityProfileVersion!, "Active rule identity reaches the existing analysis version stamp");
        Equal("weather-source", stamped.WeatherDatasetIdentity!, "Availability stamping preserves weather provenance");

        GarmentInstance[] garments =
        [
            new("trip-top", tee, LayerSlot.Base),
            new("trip-glove", right, LayerSlot.AccessoryOverlay)
        ];
        var carried = new OutfitState(new Dictionary<string, GarmentState> { ["trip-glove"] = new("trip-glove", WearStatus.Carried) });
        var unavailable = new OutfitState(new Dictionary<string, GarmentState> { ["trip-glove"] = new("trip-glove", WearStatus.Unavailable) });
        True(outside.EvaluateOutfit(catalog, garments).IsFeasible &&
             !outside.EvaluateOutfit(catalog, garments, carried).IsFeasible &&
             !outside.EvaluateOutfit(catalog, garments, unavailable).IsFeasible,
            "Carried and unavailable garments never fulfill a worn requirement");
        True(!inside.EvaluateOutfit(catalog, garments).IsFeasible, "Even worn garments are blocked by the active travel subset");

        var emptyBag = new TemporaryAvailability(new AvailabilityRuleSet("empty-bag", "1", [], restrictToListedVariants: true),
            instant, instant.AddHours(1));
        var empty = AvailabilityScenario.Resolve(catalog, candidates, saved[0], instant, "commute", emptyBag);
        True(empty.Availability.Variants.All(variant => !variant.IsAvailable) &&
             empty.Availability.Diagnostics.Any(d => d.Kind == AvailabilityDiagnosticKind.NoAvailableVariants &&
                 d.BlockingRules.Any(rule => rule.RuleSetId == "empty-bag")), "An explicitly empty packed subset grants no availability");
        ExpectClothingException<ArgumentException>(() => AvailabilityScenario.Resolve(catalog, candidates, saved[0], instant, "unknown"),
            "A stale context selection does not silently fall back to the base profile");
        ExpectClothingException<ArgumentOutOfRangeException>(() => new TemporaryAvailability(window.Rules, instant, instant),
            "Empty time intervals are rejected");

        var legacyPath = Path.Combine(root, "legacy.json");
        const string legacy = """
            {
              "SchemaVersion": 1,
              "Profiles": [{
                "Name": "Migrated",
                "CatalogVersion": "catalog-v0-draft",
                "Rules": {"Id":"legacy","Version":"3","Rules":[
                  {"Id":"long","Kind":"Require","Selector":{"ArchetypeId":"top.tshirt","ExactVariantKey":"top.tshirt[sleevelength=long]"}},
                  {"Id":"fabric","Kind":"Exclude","Selector":{"ArchetypeId":"top.tshirt","Modifiers":{"SleeveLength":"short"}}}
                ]},
                "ContextPresets": [{"Id":"rain","Version":"1","Rules":[
                  {"Id":"shell","Kind":"Require","Selector":{"ArchetypeId":"outer.hardshell"}}
                ]}]
              }]
            }
            """;
        File.WriteAllText(legacyPath, legacy);
        var migrated = AvailabilityProfileStore.Read(legacyPath, catalog).Single();
        Equal(catalog.Version, migrated.CatalogVersion, "Loading a legacy catalog profile applies the registered redirects");
        Equal("top.tshirt_crew[sleevelength=long]", migrated.Rules.Rules.Single(rule => rule.Id == "long").Selector.ExactVariantKey!,
            "Exact keys retain modifiers during catalog migration");
        Equal("short", migrated.Rules.Rules.Single(rule => rule.Id == "fabric").Selector.Modifiers[GarmentModifierKind.SleeveLength],
            "Partial modifier selectors retain their constraints during migration");
        Equal("outer.rain_shell_3l", migrated.ContextPresets.Single().Rules.Single().Selector.ArchetypeId, "Context selectors migrate too");
        Equal(legacy, File.ReadAllText(legacyPath), "Reading a migrated profile does not rewrite the saved original");
        AvailabilityProfileStore.Save(legacyPath, [migrated], catalog);
        Equal(catalog.Version, AvailabilityProfileStore.Read(legacyPath, catalog).Single().CatalogVersion, "Saving a migration persists the current catalog version");

        var beforeFailedSave = File.ReadAllText(path);
        var invalid = new ClothingAvailabilityProfile("Invalid", catalog.Version,
            new AvailabilityRuleSet("invalid", "1", [new("stale", AvailabilityRuleKind.Exclude, new("top.missing"))]));
        ExpectClothingException<InvalidDataException>(() => AvailabilityProfileStore.Save(path, [invalid], catalog),
            "An unresolved exclusion fails closed and cannot replace an existing profile file");
        Equal(beforeFailedSave, File.ReadAllText(path), "A failed save preserves the existing document");
        var brokenPath = Path.Combine(root, "broken.json");
        File.WriteAllText(brokenPath, legacy.Replace("top.tshirt", "top.removed", StringComparison.Ordinal));
        ExpectClothingException<InvalidDataException>(() => AvailabilityProfileStore.Read(brokenPath, catalog),
            "A removed legacy target cannot be silently dropped on load");
        File.WriteAllText(brokenPath, """{"SchemaVersion":99,"Profiles":[]}""");
        ExpectClothingException<InvalidDataException>(() => AvailabilityProfileStore.Read(brokenPath, catalog), "Unsupported future file schema is rejected");
        File.WriteAllText(brokenPath, """{"SchemaVersion":1,"Profiles":[],"Profiles":[]}""");
        ExpectClothingException<InvalidDataException>(() => AvailabilityProfileStore.Read(brokenPath, catalog), "Duplicate JSON properties cannot replace stored rule data");
    }
}

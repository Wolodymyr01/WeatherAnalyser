using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Availability;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

public enum OutfitRegionKind
{
    UpperBody = 0,
    LowerBody = 1,
    FullBody = 2,
    FootwearAndSocks = 3,
    HeadAndNeck = 4,
    Hands = 5
}

public sealed record LocalCombinationOptions(
    bool AllowAsymmetricGeneration = false,
    bool RequireUpperCoverage = true,
    bool RequireLowerCoverage = true,
    bool RequireFootwear = false,
    int MaxCombinationsPerRegion = 64);

public sealed record LocalRegionalCombination(
    OutfitRegionKind Region,
    string CompositionKey,
    IReadOnlyList<GarmentVariant> Variants,
    double EstimatedDryClo,
    double EstimatedBulkUnits,
    double EstimatedMassKg);

public sealed record LocalCombinationPool(
    IReadOnlyList<LocalRegionalCombination> UpperBody,
    IReadOnlyList<LocalRegionalCombination> LowerBody,
    IReadOnlyList<LocalRegionalCombination> FullBody,
    IReadOnlyList<LocalRegionalCombination> FootwearAndSocks,
    IReadOnlyList<LocalRegionalCombination> HeadAndNeck,
    IReadOnlyList<LocalRegionalCombination> Hands,
    int FilteredAsymmetricVariantCount,
    int RejectedInvalidStackCount);

/// <summary>
/// CA-09.02 (#146): Generates physically valid, symmetric-default local regional garment combinations
/// from the available variant pool, pruning same-slot collisions, footwear/sock volume overflows,
/// duplicate footwear, and close-fit outer-over-bulky-midlayer violations early (#91, #103, #145).
/// </summary>
public static class LocalCombinationGenerator
{
    public static LocalCombinationPool Generate(
        ModularGarmentCatalog catalog,
        OptimizationConstraintSpec constraints,
        LocalCombinationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        Generate(catalog, constraints, options, cancellationToken, null, null);

    internal static LocalCombinationPool Generate(ModularGarmentCatalog catalog, OptimizationConstraintSpec constraints,
        LocalCombinationOptions? options, CancellationToken cancellationToken,
        IReadOnlyList<VariantAvailability>? phaseVariants, IReadOnlyList<AvailabilitySelector>? required)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(constraints);
        var opts = options ?? new LocalCombinationOptions();
        var requirements = required ?? constraints.Availability.Availability.RequiredSelectors
            .Concat((constraints.CatalogConstraints?.RequiredArchetypeIds ?? []).Select(id => new AvailabilitySelector(id))).ToArray();
        if (opts.MaxCombinationsPerRegion < 1)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxCombinationsPerRegion must be at least 1.");

        var physicalRules = CatalogCompatibilityRules.CreateDefaultRules(catalog)
            .Where(r => r.Category == CompatibilityRuleCategory.Physical)
            .ToArray();

        int filteredAsymmetric = 0;
        int rejectedInvalid = 0;

        var available = new List<(GarmentVariant Variant, CatalogGarmentEntry Entry)>();
        foreach (var va in phaseVariants ?? constraints.Availability.Availability.Variants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!va.IsAvailable)
                continue;
            if (!catalog.TryGetEntry(va.Variant.ArchetypeId, out var entry))
                continue;

            bool isAsymmetricVariant = va.Variant.CanonicalKey.Contains("side=left", StringComparison.Ordinal) ||
                                       va.Variant.CanonicalKey.Contains("side=right", StringComparison.Ordinal);
            if (isAsymmetricVariant && !opts.AllowAsymmetricGeneration && !requirements.Any(r => r.Matches(va.Variant)))
            {
                filteredAsymmetric++;
                continue;
            }

            available.Add((va.Variant, entry));
        }

        // Partition available variants by functional region
        var upperBase = new List<GarmentVariant>();
        var upperMid = new List<GarmentVariant>();
        var upperOuter = new List<GarmentVariant>();
        var upperShell = new List<GarmentVariant>();

        var lowerBase = new List<GarmentVariant>();
        var lowerMain = new List<GarmentVariant>();
        var fullBody = new List<GarmentVariant>();
        var upperUnderwear = new List<GarmentVariant>();
        var lowerUnderwear = new List<GarmentVariant>();

        var socks = new List<GarmentVariant>();
        var footwear = new List<GarmentVariant>();

        var headNeck = new List<GarmentVariant>();
        var hands = new List<GarmentVariant>();

        foreach (var (variant, entry) in available.OrderBy(x => x.Variant.CanonicalKey, StringComparer.Ordinal))
        {
            var fam = entry.Archetype.Family;
            var slot = entry.Archetype.DefaultSlot;

            switch (fam)
            {
                case GarmentFamily.Underwear:
                    if (requirements.Any(requirement => requirement.Matches(variant)))
                        (CoversLowerBodyOnly(catalog.Anatomy, variant.EffectiveCoverage) ? lowerUnderwear : upperUnderwear).Add(variant);
                    break;
                case GarmentFamily.BaseLayer:
                    if (CoversLowerBodyOnly(catalog.Anatomy, variant.EffectiveCoverage))
                        lowerBase.Add(variant);
                    else
                        upperBase.Add(variant);
                    break;
                case GarmentFamily.Top:
                    upperBase.Add(variant);
                    break;
                case GarmentFamily.MidLayer:
                    upperMid.Add(variant);
                    break;
                case GarmentFamily.Outerwear:
                    if (slot == LayerSlot.Shell)
                        upperShell.Add(variant);
                    else
                        upperOuter.Add(variant);
                    break;
                case GarmentFamily.Trousers:
                case GarmentFamily.Skirt:
                    lowerMain.Add(variant);
                    break;
                case GarmentFamily.Dress:
                case GarmentFamily.Suit:
                    fullBody.Add(variant);
                    break;
                case GarmentFamily.Socks:
                    socks.Add(variant);
                    break;
                case GarmentFamily.Footwear:
                    footwear.Add(variant);
                    break;
                case GarmentFamily.Accessory:
                    if (CoversHands(catalog.Anatomy, variant.EffectiveCoverage))
                        hands.Add(variant);
                    else
                        headNeck.Add(variant);
                    break;
            }
        }

        // 1. Upper body stacks: base x (none | mid) x (none | outer) x (none | shell)
        var upperCombos = BuildValidatedCombinations(
            OutfitRegionKind.UpperBody,
            AddUnderlayers(EnumerateUpperCandidates(upperBase, upperMid, upperOuter, upperShell, opts.RequireUpperCoverage),
                upperUnderwear),
            upperBase.Concat(upperMid).Concat(upperOuter).Concat(upperShell).Concat(upperUnderwear),
            opts.MaxCombinationsPerRegion);

        // 2. Lower body stacks: (none | thermal base) x (main lower)
        var lowerCombos = BuildValidatedCombinations(
            OutfitRegionKind.LowerBody,
            AddUnderlayers(EnumerateLowerCandidates(lowerBase, lowerMain, opts.RequireLowerCoverage), lowerUnderwear),
            lowerBase.Concat(lowerMain).Concat(lowerUnderwear),
            opts.MaxCombinationsPerRegion);

        // 3. Full body stacks (dress / suit optionally paired with outer/shell)
        var fullCombos = BuildValidatedCombinations(
            OutfitRegionKind.FullBody,
            AddUnderlayers(AddUnderlayers(EnumerateFullBodyCandidates(fullBody, upperOuter, upperShell), upperUnderwear), lowerUnderwear),
            fullBody.Concat(upperOuter).Concat(upperShell).Concat(upperUnderwear).Concat(lowerUnderwear),
            opts.MaxCombinationsPerRegion);

        // 4. Footwear & socks: (none | sock) x (none | footwear)
        var footCombos = BuildValidatedCombinations(
            OutfitRegionKind.FootwearAndSocks,
            EnumerateFootwearCandidates(socks, footwear, opts.RequireFootwear),
            socks.Concat(footwear),
            opts.MaxCombinationsPerRegion);

        // 5. Head & neck accessories: empty, single, or non-colliding pair (e.g. beanie + scarf)
        var headCombos = BuildValidatedCombinations(
            OutfitRegionKind.HeadAndNeck,
            EnumerateAccessoryCandidates(headNeck, allowPairs: true),
            headNeck,
            opts.MaxCombinationsPerRegion);

        // 6. Hand accessories: empty or single handwear
        var handCombos = BuildValidatedCombinations(
            OutfitRegionKind.Hands,
            EnumerateAccessoryCandidates(hands, allowPairs: requirements.Count(requirement => hands.Any(requirement.Matches)) > 1),
            hands,
            opts.MaxCombinationsPerRegion);

        return new LocalCombinationPool(
            upperCombos,
            lowerCombos,
            fullCombos,
            footCombos,
            headCombos,
            handCombos,
            filteredAsymmetric,
            rejectedInvalid);

        IReadOnlyList<LocalRegionalCombination> BuildValidatedCombinations(
            OutfitRegionKind region,
            IEnumerable<IReadOnlyList<GarmentVariant>> rawSets,
            IEnumerable<GarmentVariant> regionVariants,
            int maxCount)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var valid = new List<LocalRegionalCombination>();
            var variants = regionVariants.ToArray();
            var relevant = requirements.Where(requirement => variants.Any(requirement.Matches)).ToArray();
            var protectedCombos = new LocalRegionalCombination?[relevant.Length];
            LocalRegionalCombination? bestCombined = null;
            int bestMatchCount = 0;

            foreach (var set in rawSets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = OutfitCompositionKey.Compute(set);
                if (!seen.Add(key))
                    continue;

                if (set.Count > 0)
                {
                    var instances = InstantiateCanonical(catalog, set);
                    var stack = RegionalStackBuilder.Build(catalog.Anatomy, instances);
                    var eval = CompatibilityEvaluator.Evaluate(
                        new CompatibilityEvaluationContext(instances, stack, catalog.ArchetypesById),
                        physicalRules);
                    if (!eval.IsPhysicallyValid)
                    {
                        rejectedInvalid++;
                        continue;
                    }
                }

                double clo = 0.0;
                double bulk = 0.0;
                double mass = 0.0;
                foreach (var v in set)
                {
                    var entry = catalog.GetEntry(v.ArchetypeId);
                    clo += (entry.ThermalParameters.IntrinsicDryInsulation.Quantity?.Value ?? 0.0) / SiQuantity.CloToM2KPerW;
                    bulk += (int)entry.Construction.Bulk;
                    mass += entry.ThermalParameters.GarmentMass.Quantity?.Value ?? 0.0;
                }

                var combination = new LocalRegionalCombination(
                    region,
                    key,
                    new ReadOnlyCollection<GarmentVariant>(set.ToList()),
                    clo,
                    bulk,
                    mass);
                if (valid.Count < maxCount)
                    valid.Add(combination);
                int matchCount = 0;
                for (int i = 0; i < relevant.Length; i++)
                {
                    if (!set.Any(relevant[i].Matches))
                        continue;
                    protectedCombos[i] ??= combination;
                    matchCount++;
                }
                if (matchCount > bestMatchCount)
                {
                    bestMatchCount = matchCount;
                    bestCombined = combination;
                }

                if (valid.Count >= maxCount && bestMatchCount == relevant.Length)
                    break;
            }

            return new ReadOnlyCollection<LocalRegionalCombination>(
                new[] { bestCombined }.Concat(protectedCombos).OfType<LocalRegionalCombination>().Concat(valid)
                    .DistinctBy(combination => combination.CompositionKey, StringComparer.Ordinal)
                    .OrderBy(c => c.CompositionKey, StringComparer.Ordinal).ToList());
        }
    }

    /// <summary>
    /// Instantiates a deterministic list of GarmentInstances from canonical GarmentVariants.
    /// </summary>
    public static IReadOnlyList<GarmentInstance> InstantiateCanonical(
        ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentVariant> variants)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(variants);

        var ordered = variants.OrderBy(v => v.CanonicalKey, StringComparer.Ordinal).ToArray();
        var instances = new List<GarmentInstance>(ordered.Length);
        for (int i = 0; i < ordered.Length; i++)
        {
            var v = ordered[i];
            var entry = catalog.GetEntry(v.ArchetypeId);
            int rank = CanonicalFamilyLayerRank(entry.Archetype.Family);
            instances.Add(new GarmentInstance($"g{i:D2}", v, entry.Archetype.DefaultSlot, layerRank: rank, entry.Archetype.DisplayName));
        }

        return new ReadOnlyCollection<GarmentInstance>(instances);
    }

    private static int CanonicalFamilyLayerRank(GarmentFamily family) => family switch
    {
        GarmentFamily.Underwear => 0,
        GarmentFamily.Socks => 0,
        GarmentFamily.BaseLayer => 0,
        GarmentFamily.Top => 1,
        GarmentFamily.Trousers => 1,
        GarmentFamily.Skirt => 1,
        GarmentFamily.Dress => 1,
        GarmentFamily.Suit => 1,
        GarmentFamily.MidLayer => 0,
        GarmentFamily.Outerwear => 0,
        GarmentFamily.Footwear => 2,
        GarmentFamily.Accessory => 0,
        _ => 0
    };

    private static IEnumerable<IReadOnlyList<GarmentVariant>> EnumerateUpperCandidates(
        List<GarmentVariant> bases,
        List<GarmentVariant> mids,
        List<GarmentVariant> outers,
        List<GarmentVariant> shells,
        bool requireBase)
    {
        var baseChoices = requireBase && bases.Count > 0
            ? bases.Select(b => (GarmentVariant?)b).ToArray()
            : bases.Select(b => (GarmentVariant?)b).Prepend(null).ToArray();
        var midChoices = mids.Select(m => (GarmentVariant?)m).Prepend(null).ToArray();
        var outerChoices = outers.Select(o => (GarmentVariant?)o).Prepend(null).ToArray();
        var shellChoices = shells.Select(s => (GarmentVariant?)s).Prepend(null).ToArray();

        foreach (var b in baseChoices)
        {
            foreach (var m in midChoices)
            {
                foreach (var o in outerChoices)
                {
                    foreach (var s in shellChoices)
                    {
                        var list = new List<GarmentVariant>(4);
                        if (b is not null) list.Add(b);
                        if (m is not null) list.Add(m);
                        if (o is not null) list.Add(o);
                        if (s is not null) list.Add(s);
                        if (list.Count == 0 && requireBase)
                            continue;
                        yield return list;
                    }
                }
            }
        }
    }

    private static IEnumerable<IReadOnlyList<GarmentVariant>> EnumerateLowerCandidates(
        List<GarmentVariant> bases,
        List<GarmentVariant> mains,
        bool requireLower)
    {
        var baseChoices = bases.Select(b => (GarmentVariant?)b).Prepend(null).ToArray();
        var mainChoices = requireLower && mains.Count > 0
            ? mains.Select(m => (GarmentVariant?)m).ToArray()
            : mains.Select(m => (GarmentVariant?)m).Prepend(null).ToArray();

        foreach (var b in baseChoices)
        {
            foreach (var m in mainChoices)
            {
                var list = new List<GarmentVariant>(2);
                if (b is not null) list.Add(b);
                if (m is not null) list.Add(m);
                if (list.Count == 0 && requireLower)
                    continue;
                yield return list;
            }
        }
    }

    private static IEnumerable<IReadOnlyList<GarmentVariant>> EnumerateFullBodyCandidates(
        List<GarmentVariant> fullBodies,
        List<GarmentVariant> outers,
        List<GarmentVariant> shells)
    {
        var outerChoices = outers.Select(o => (GarmentVariant?)o).Prepend(null).ToArray();
        var shellChoices = shells.Select(s => (GarmentVariant?)s).Prepend(null).ToArray();

        foreach (var fb in fullBodies)
        {
            foreach (var o in outerChoices)
            {
                foreach (var s in shellChoices)
                {
                    var list = new List<GarmentVariant>(3) { fb };
                    if (o is not null) list.Add(o);
                    if (s is not null) list.Add(s);
                    yield return list;
                }
            }
        }
    }

    private static IEnumerable<IReadOnlyList<GarmentVariant>> EnumerateFootwearCandidates(
        List<GarmentVariant> socks,
        List<GarmentVariant> footwear,
        bool requireFootwear)
    {
        var sockChoices = socks.Select(s => (GarmentVariant?)s).Prepend(null).ToArray();
        var fwChoices = requireFootwear
            ? footwear.Select(f => (GarmentVariant?)f).ToArray()
            : footwear.Select(f => (GarmentVariant?)f).Prepend(null).ToArray();

        foreach (var fw in fwChoices)
        {
            foreach (var sk in sockChoices)
            {
                var list = new List<GarmentVariant>(2);
                if (sk is not null) list.Add(sk);
                if (fw is not null) list.Add(fw);
                if (list.Count == 0 && requireFootwear)
                    continue;
                yield return list;
            }
        }
    }

    private static IEnumerable<IReadOnlyList<GarmentVariant>> AddUnderlayers(
        IEnumerable<IReadOnlyList<GarmentVariant>> combinations, IReadOnlyList<GarmentVariant> underlayers)
    {
        foreach (var combination in combinations)
        {
            yield return combination;
            foreach (var underlayer in underlayers)
                yield return [underlayer, .. combination];
        }
    }

    private static IEnumerable<IReadOnlyList<GarmentVariant>> EnumerateAccessoryCandidates(
        List<GarmentVariant> items,
        bool allowPairs)
    {
        yield return Array.Empty<GarmentVariant>();
        for (int i = 0; i < items.Count; i++)
        {
            yield return [items[i]];
            if (!allowPairs)
                continue;
            for (int j = i + 1; j < items.Count; j++)
                yield return [items[i], items[j]];
        }
    }

    private static bool CoversLowerBodyOnly(AnatomyCatalog anatomy, CoverageMask mask)
    {
        bool hasLower = false;
        bool hasUpper = false;
        foreach (var (subzoneId, cov) in mask.CoverageBySubzone)
        {
            if (cov <= CoverageMask.ZeroTolerance) continue;
            var seg = anatomy.GetSubzone(subzoneId).ParentSegment;
            if (seg is PhysiologicalSegmentId.Pelvis or PhysiologicalSegmentId.LThigh or PhysiologicalSegmentId.RThigh
                or PhysiologicalSegmentId.LLeg or PhysiologicalSegmentId.RLeg)
                hasLower = true;
            if (seg is PhysiologicalSegmentId.Chest or PhysiologicalSegmentId.Back
                or PhysiologicalSegmentId.LShoulder or PhysiologicalSegmentId.RShoulder
                or PhysiologicalSegmentId.LArm or PhysiologicalSegmentId.RArm)
                hasUpper = true;
        }
        return hasLower && !hasUpper;
    }

    private static bool CoversHands(AnatomyCatalog anatomy, CoverageMask mask)
    {
        foreach (var (subzoneId, cov) in mask.CoverageBySubzone)
        {
            if (cov <= CoverageMask.ZeroTolerance) continue;
            var seg = anatomy.GetSubzone(subzoneId).ParentSegment;
            if (seg is PhysiologicalSegmentId.LHand or PhysiologicalSegmentId.RHand)
                return true;
        }
        return false;
    }
}

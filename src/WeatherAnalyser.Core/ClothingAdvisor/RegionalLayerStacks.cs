using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor;

public sealed record SubzoneLayerEntry(
    string InstanceId,
    string ArchetypeId,
    string VariantKey,
    LayerSlot Slot,
    int LayerRank,
    double CoverageFraction,
    int StackOrderIndex);

public sealed record SubzoneLayerStack(
    string SubzoneId,
    PhysiologicalSegmentId ParentSegment,
    IReadOnlyList<SubzoneLayerEntry> Layers,
    CoverageFractionBounds CoveredFraction,
    CoverageFractionBounds UncoveredFraction);

public sealed record StackCollisionDiagnostic(
    string SubzoneId,
    LayerSlot Slot,
    IReadOnlyList<string> ConflictingInstanceIds,
    string Message,
    bool IsDefinite);

public sealed record PhysiologicalSegmentStackSummary(
    PhysiologicalSegmentId SegmentId,
    CoverageFractionBounds CoveredAreaFraction,
    CoverageFractionBounds UncoveredAreaFraction,
    int MaxLayerDepth,
    IReadOnlyList<SubzoneLayerStack> SubzoneStacks);

public sealed record RegionalOutfitStack(
    string AnatomyVersion,
    IReadOnlyDictionary<string, SubzoneLayerStack> Subzones,
    IReadOnlyDictionary<PhysiologicalSegmentId, PhysiologicalSegmentStackSummary> Segments,
    IReadOnlyList<StackCollisionDiagnostic> Collisions)
{
    public bool HasSameSlotCollisions => Collisions.Any(collision => collision.IsDefinite);
}

/// <summary>
/// Projects worn garments (including multi-zone garments) onto per-subzone inner-to-outer
/// layer stacks and 17 JOS-3 segment summaries (#91).
/// </summary>
public static class RegionalStackBuilder
{
    public static RegionalOutfitStack Build(AnatomyCatalog anatomy, IReadOnlyList<GarmentInstance> wornGarments)
    {
        ArgumentNullException.ThrowIfNull(anatomy);
        ArgumentNullException.ThrowIfNull(wornGarments);

        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in wornGarments)
        {
            if (!seenIds.Add(g.InstanceId))
                throw new ArgumentException($"Duplicate garment instance ID '{g.InstanceId}' in outfit stack.", nameof(wornGarments));
            g.Variant.EffectiveCoverage.ValidateAnatomy(anatomy);
        }

        var subzoneStacks = new Dictionary<string, SubzoneLayerStack>(anatomy.Subzones.Count, StringComparer.Ordinal);
        var collisions = new List<StackCollisionDiagnostic>();

        foreach (var subzone in anatomy.Subzones)
        {
            var covering = new List<(GarmentInstance Garment, double Coverage)>();
            foreach (var g in wornGarments)
            {
                var cov = g.Variant.EffectiveCoverage.GetSubzoneCoverage(subzone.Id);
                if (cov > CoverageMask.ZeroTolerance)
                    covering.Add((g, cov));
            }

            covering.Sort((a, b) =>
            {
                var slotCmp = a.Garment.Slot.CompareTo(b.Garment.Slot);
                if (slotCmp != 0) return slotCmp;
                var rankCmp = a.Garment.LayerRank.CompareTo(b.Garment.LayerRank);
                if (rankCmp != 0) return rankCmp;
                return string.CompareOrdinal(a.Garment.InstanceId, b.Garment.InstanceId);
            });

            var entries = new List<SubzoneLayerEntry>(covering.Count);
            double maxCov = 0.0;
            double sumCov = 0.0;
            for (var i = 0; i < covering.Count; i++)
            {
                var (g, cov) = covering[i];
                if (cov > maxCov) maxCov = cov;
                sumCov += cov;
                entries.Add(new SubzoneLayerEntry(
                    g.InstanceId,
                    g.Variant.ArchetypeId,
                    g.Variant.CanonicalKey,
                    g.Slot,
                    g.LayerRank,
                    cov,
                    i));
            }

            // Detect same-slot collisions at identical LayerRank (e.g., two Outer coats on the same subzone)
            foreach (var slotGroup in covering.GroupBy(x => (x.Garment.Slot, x.Garment.LayerRank)))
            {
                var items = slotGroup.ToArray();
                for (var i = 0; i < items.Length; i++)
                {
                    for (var j = i + 1; j < items.Length; j++)
                    {
                        var ids = Array.AsReadOnly(new[] { items[i].Garment.InstanceId, items[j].Garment.InstanceId });
                        var definite = items[i].Coverage + items[j].Coverage - 1.0 > CoverageMask.ZeroTolerance;
                        var description = definite ? "Overlapping garments" : "Garments with unresolved overlap";
                        collisions.Add(new StackCollisionDiagnostic(subzone.Id, slotGroup.Key.Slot, ids,
                            $"{description} occupy slot '{slotGroup.Key.Slot}' (rank {slotGroup.Key.LayerRank}) on subzone '{subzone.Id}': {string.Join(", ", ids)}.",
                            definite));
                    }
                }
            }

            subzoneStacks[subzone.Id] = new SubzoneLayerStack(
                subzone.Id,
                subzone.ParentSegment,
                new ReadOnlyCollection<SubzoneLayerEntry>(entries),
                new CoverageFractionBounds(maxCov, Math.Min(sumCov, 1.0)),
                new CoverageFractionBounds(Math.Max(0.0, 1.0 - sumCov), 1.0 - maxCov));
        }

        var segmentSummaries = new Dictionary<PhysiologicalSegmentId, PhysiologicalSegmentStackSummary>(17);
        foreach (var seg in anatomy.Segments)
        {
            var segSubzones = anatomy.GetSubzonesForSegment(seg.Id);
            var stacks = new List<SubzoneLayerStack>(segSubzones.Count);
            double minimumCovered = 0.0;
            double maximumCovered = 0.0;
            int maxDepth = 0;

            foreach (var sz in segSubzones)
            {
                var st = subzoneStacks[sz.Id];
                stacks.Add(st);
                minimumCovered += sz.WithinSegmentAreaFraction * st.CoveredFraction.Minimum;
                maximumCovered += sz.WithinSegmentAreaFraction * st.CoveredFraction.Maximum;
                if (st.Layers.Count > maxDepth)
                    maxDepth = st.Layers.Count;
            }

            minimumCovered = Math.Clamp(minimumCovered, 0.0, 1.0);
            maximumCovered = Math.Clamp(maximumCovered, minimumCovered, 1.0);
            segmentSummaries[seg.Id] = new PhysiologicalSegmentStackSummary(
                seg.Id,
                new CoverageFractionBounds(minimumCovered, maximumCovered),
                new CoverageFractionBounds(1.0 - maximumCovered, 1.0 - minimumCovered),
                maxDepth,
                new ReadOnlyCollection<SubzoneLayerStack>(stacks));
        }

        return new RegionalOutfitStack(
            anatomy.Version,
            new ReadOnlyDictionary<string, SubzoneLayerStack>(subzoneStacks),
            new ReadOnlyDictionary<PhysiologicalSegmentId, PhysiologicalSegmentStackSummary>(segmentSummaries),
            new ReadOnlyCollection<StackCollisionDiagnostic>(collisions));
    }
}

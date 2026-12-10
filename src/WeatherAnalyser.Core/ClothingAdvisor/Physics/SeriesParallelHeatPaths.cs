namespace WeatherAnalyser.Core.ClothingAdvisor.Physics;

/// <summary>
/// CA-04.02 (#106): Series layer stacking per subzone and exact area-weighted parallel
/// conductance projection onto the 17 JOS-3 physiological segments.
/// </summary>
public static class SeriesParallelHeatPaths
{
    public const double MinResistanceFloor = 1e-6;

    internal sealed record LayerPath(SensitivityInterval Fraction, SubzoneThermalProperties Properties);

    internal static IReadOnlyList<LayerPath> EvaluateLayerPaths(
        SubzoneLayerStack zone, Func<IReadOnlyList<SubzoneLayerEntry>, SubzoneThermalProperties> evaluate)
    {
        var partialCount = zone.Layers.Count(layer => layer.CoverageFraction < 1.0);
        var paths = new List<LayerPath>();
        for (var mask = 0; mask < (1 << partialCount); mask++)
        {
            var included = new List<SubzoneLayerEntry>();
            var nominal = 1.0;
            var minimum = 1.0;
            var maximum = 1.0;
            var index = 0;
            foreach (var layer in zone.Layers)
            {
                if (layer.CoverageFraction == 1.0)
                {
                    included.Add(layer);
                    continue;
                }

                var covered = (mask & (1 << index++)) != 0;
                if (covered)
                    included.Add(layer);
                var eventFraction = covered ? layer.CoverageFraction : 1.0 - layer.CoverageFraction;
                nominal *= eventFraction;
                minimum -= 1.0 - eventFraction;
                maximum = Math.Min(maximum, eventFraction);
            }

            var fraction = SensitivityInterval.CreateOrdered(Math.Max(0.0, minimum), nominal, maximum);
            paths.Add(new LayerPath(fraction, evaluate(included)));
        }

        return paths;
    }

    internal static SubzoneThermalProperties CombineLayerPaths(SubzoneLayerStack zone, IReadOnlyList<LayerPath> paths)
    {
        var dry = CombineResistance(paths, properties => properties.TotalDryResistanceM2KPerW);
        var evap = CombineResistance(paths, properties => properties.TotalEvaporativeResistanceM2PaPerW);
        var fcl = paths.Sum(path => path.Fraction.Nominal * path.Properties.ClothingAreaFactor);
        var eMax = paths.Sum(path => path.Fraction.Nominal * path.Properties.MaxEvaporativeCoolingWPerM2);
        var groundFlux = paths.Any(path => path.Properties.GroundConductionFluxWPerM2.HasValue)
            ? (double?)paths.Sum(path => path.Fraction.Nominal * path.Properties.GroundConductionFluxWPerM2.GetValueOrDefault())
            : null;
        var airConductance = paths.Sum(path => path.Fraction.Nominal *
            (path.Properties.AirDryConductanceWPerM2K ?? 1.0 / path.Properties.TotalDryResistanceM2KPerW.Nominal));
        var groundConductance = paths.Sum(path => path.Fraction.Nominal * path.Properties.GroundDryConductanceWPerM2K);
        return new SubzoneThermalProperties(
            zone.SubzoneId, zone.ParentSegment, zone.CoveredFraction,
            CombineResistance(paths, properties => properties.IntrinsicDryResistanceM2KPerW, zeroResistanceIsExact: true),
            dry,
            CombineResistance(paths, properties => properties.IntrinsicEvaporativeResistanceM2PaPerW, zeroResistanceIsExact: true),
            evap, fcl, LocalThermalResistanceModel.ComputePermeabilityIndexIm(dry.Nominal, evap.Nominal), eMax, groundFlux,
            paths.Any(path => path.Properties.HasEvaporativeFallback),
            paths.Max(path => path.Properties.WorstProvenanceTier),
            airConductance, groundConductance);
    }

    private static SensitivityInterval CombineResistance(
        IReadOnlyList<LayerPath> paths, Func<SubzoneThermalProperties, SensitivityInterval> select,
        bool zeroResistanceIsExact = false)
    {
        if (paths.Count == 1)
            return select(paths[0].Properties);

        var values = paths.Select(path => (path.Fraction, Resistance: select(path.Properties))).ToArray();
        if (zeroResistanceIsExact)
        {
            // Intrinsic insulation is derived from total resistance later. A bare
            // path has no intrinsic garment resistance and retains its air layer.
            return SensitivityInterval.CreateOrdered(
                values.Min(path => path.Resistance.Min),
                values.Sum(path => path.Fraction.Nominal * path.Resistance.Nominal),
                values.Max(path => path.Resistance.Max));
        }

        var nominalConductance = values.Sum(path => path.Fraction.Nominal * Conductance(path.Resistance.Nominal));
        var minimumConductance = OptimizeConductance(values.Select(path => (path.Fraction, Conductance(path.Resistance.Max)))
            .OrderBy(path => path.Item2));
        var maximumConductance = OptimizeConductance(values.Select(path => (path.Fraction, Conductance(path.Resistance.Min)))
            .OrderByDescending(path => path.Item2));
        return SensitivityInterval.CreateOrdered(1.0 / maximumConductance, 1.0 / nominalConductance, 1.0 / minimumConductance);
    }

    private static double Conductance(double resistance) => 1.0 / Math.Max(MinResistanceFloor, resistance);

    // Relax the joint placement constraints to each path's area bounds plus the
    // unit-area constraint. The extremal conductances conservatively bracket the real geometry.
    private static double OptimizeConductance(IEnumerable<(SensitivityInterval Fraction, double Conductance)> sorted)
    {
        var paths = sorted.ToArray();
        var remaining = Math.Max(0.0, 1.0 - paths.Sum(path => path.Fraction.Min));
        var conductance = paths.Sum(path => path.Fraction.Min * path.Conductance);
        foreach (var (fraction, value) in paths)
        {
            var extra = Math.Min(remaining, fraction.Max - fraction.Min);
            conductance += extra * value;
            remaining -= extra;
        }

        return conductance;
    }

    /// <summary>
    /// Combines covered and uncovered skin fractions on a single subzone in parallel,
    /// propagating both parameter sensitivity bounds and partial-overlap coverage bounds.
    /// </summary>
    public static (SensitivityInterval TotalDry, SensitivityInterval TotalEvap) CombineCoveredAndUncoveredParallel(
        CoverageFractionBounds coveredBounds,
        SensitivityInterval coveredTotalDry,
        SensitivityInterval coveredTotalEvap,
        SurfaceAirLayerProperties surfaceAir)
    {
        var cMin = Math.Clamp(coveredBounds.Minimum, 0.0, 1.0);
        var cMax = Math.Clamp(coveredBounds.Maximum, cMin, 1.0);
        var cNom = 0.5 * (cMin + cMax);

        var dryMin = ParallelTwoPath(cMin, coveredTotalDry.Min, surfaceAir.DryResistanceM2KPerW);
        var dryNom = ParallelTwoPath(cNom, coveredTotalDry.Nominal, surfaceAir.DryResistanceM2KPerW);
        var dryMax = ParallelTwoPath(cMax, coveredTotalDry.Max, surfaceAir.DryResistanceM2KPerW);

        var evapMin = ParallelTwoPath(cMin, coveredTotalEvap.Min, surfaceAir.EvaporativeResistanceM2PaPerW);
        var evapNom = ParallelTwoPath(cNom, coveredTotalEvap.Nominal, surfaceAir.EvaporativeResistanceM2PaPerW);
        var evapMax = ParallelTwoPath(cMax, coveredTotalEvap.Max, surfaceAir.EvaporativeResistanceM2PaPerW);

        return (
            SensitivityInterval.CreateOrdered(dryMin, dryNom, dryMax),
            SensitivityInterval.CreateOrdered(evapMin, evapNom, evapMax));
    }

    public static double ParallelTwoPath(double coveredFraction, double coveredResistance, double bareResistance)
    {
        var c = Math.Clamp(coveredFraction, 0.0, 1.0);
        var rCov = Math.Max(MinResistanceFloor, coveredResistance);
        var rBare = Math.Max(MinResistanceFloor, bareResistance);
        var conductance = c / rCov + (1.0 - c) / rBare;
        return 1.0 / Math.Max(MinResistanceFloor, conductance);
    }

    /// <summary>
    /// Projects subzone-level thermal properties onto a parent JOS-3 segment using exact
    /// area-weighted parallel conductance (conserving heat flux for uniform delta-T).
    /// </summary>
    public static SegmentThermalProperties ProjectToSegment(
        AnatomyCatalog anatomy,
        PhysiologicalSegmentId segmentId,
        IReadOnlyDictionary<string, SubzoneThermalProperties> subzonesById,
        SurfaceAirLayerProperties surfaceAir)
    {
        ArgumentNullException.ThrowIfNull(anatomy);
        ArgumentNullException.ThrowIfNull(subzonesById);
        ArgumentNullException.ThrowIfNull(surfaceAir);

        var seg = anatomy.GetSegment(segmentId);
        var segSubzones = anatomy.GetSubzonesForSegment(segmentId);

        double gDryMin = 0.0, gDryNom = 0.0, gDryMax = 0.0;
        double gEvapMin = 0.0, gEvapNom = 0.0, gEvapMax = 0.0;
        double covMin = 0.0, covMax = 0.0;
        double fclWeighted = 0.0;
        double eMaxWeighted = 0.0;
        double groundFluxWeighted = 0.0;
        double airConductanceWeighted = 0.0;
        double groundConductanceWeighted = 0.0;
        bool hasGroundFlux = false;
        bool hasEvapFallback = false;
        var worstTier = ProvenanceTier.A;

        foreach (var sz in segSubzones)
        {
            var props = subzonesById[sz.Id];
            var w = sz.WithinSegmentAreaFraction;

            // Parallel conductance: high resistance -> low conductance, so Max resistance gives Min conductance
            gDryMin += w / Math.Max(MinResistanceFloor, props.TotalDryResistanceM2KPerW.Max);
            gDryNom += w / Math.Max(MinResistanceFloor, props.TotalDryResistanceM2KPerW.Nominal);
            gDryMax += w / Math.Max(MinResistanceFloor, props.TotalDryResistanceM2KPerW.Min);

            gEvapMin += w / Math.Max(MinResistanceFloor, props.TotalEvaporativeResistanceM2PaPerW.Max);
            gEvapNom += w / Math.Max(MinResistanceFloor, props.TotalEvaporativeResistanceM2PaPerW.Nominal);
            gEvapMax += w / Math.Max(MinResistanceFloor, props.TotalEvaporativeResistanceM2PaPerW.Min);

            covMin += w * props.CoveredFraction.Minimum;
            covMax += w * props.CoveredFraction.Maximum;
            fclWeighted += w * props.ClothingAreaFactor;
            eMaxWeighted += w * props.MaxEvaporativeCoolingWPerM2;
            airConductanceWeighted += w * (props.AirDryConductanceWPerM2K ?? Conductance(props.TotalDryResistanceM2KPerW.Nominal));
            groundConductanceWeighted += w * props.GroundDryConductanceWPerM2K;

            if (props.GroundConductionFluxWPerM2 is { } gFlux)
            {
                groundFluxWeighted += w * gFlux;
                hasGroundFlux = true;
            }

            if (props.HasEvaporativeFallback)
                hasEvapFallback = true;
            worstTier = LocalThermalResistanceModel.Worst(worstTier, props.WorstProvenanceTier);
        }

        var totalDry = SensitivityInterval.CreateOrdered(
            1.0 / Math.Max(MinResistanceFloor, gDryMax),
            1.0 / Math.Max(MinResistanceFloor, gDryNom),
            1.0 / Math.Max(MinResistanceFloor, gDryMin));

        var totalEvap = SensitivityInterval.CreateOrdered(
            1.0 / Math.Max(MinResistanceFloor, gEvapMax),
            1.0 / Math.Max(MinResistanceFloor, gEvapNom),
            1.0 / Math.Max(MinResistanceFloor, gEvapMin));

        var fcl = Math.Max(1.0, fclWeighted);
        var airDryOverFcl = surfaceAir.DryResistanceM2KPerW / fcl;
        var airEvapOverFcl = surfaceAir.EvaporativeResistanceM2PaPerW / fcl;

        var intrinsicDry = SensitivityInterval.CreateOrdered(
            Math.Max(0.0, totalDry.Min - airDryOverFcl),
            Math.Max(0.0, totalDry.Nominal - airDryOverFcl),
            Math.Max(0.0, totalDry.Max - airDryOverFcl));

        var intrinsicEvap = SensitivityInterval.CreateOrdered(
            Math.Max(0.0, totalEvap.Min - airEvapOverFcl),
            Math.Max(0.0, totalEvap.Nominal - airEvapOverFcl),
            Math.Max(0.0, totalEvap.Max - airEvapOverFcl));

        var im = LocalThermalResistanceModel.ComputePermeabilityIndexIm(totalDry.Nominal, totalEvap.Nominal);

        return new SegmentThermalProperties(
            segmentId,
            seg.ReferenceBsaM2,
            new CoverageFractionBounds(Math.Clamp(covMin, 0.0, 1.0), Math.Clamp(covMax, covMin, 1.0)),
            intrinsicDry,
            totalDry,
            intrinsicEvap,
            totalEvap,
            fcl,
            im,
            eMaxWeighted,
            hasGroundFlux ? groundFluxWeighted : null,
            hasEvapFallback,
            worstTier,
            airConductanceWeighted,
            groundConductanceWeighted);
    }

    /// <summary>
    /// Computes whole-body area-weighted parallel ensemble resistances for reference comparison only.
    /// Does not replace the 17-segment local properties passed to JOS-3.
    /// </summary>
    public static (SensitivityInterval EnsembleIntrinsicDry, SensitivityInterval EnsembleTotalDry, SensitivityInterval EnsembleTotalEvap, double EnsembleIm)
        ComputeWholeBodyParallelSummary(
            AnatomyCatalog anatomy,
            IReadOnlyDictionary<PhysiologicalSegmentId, SegmentThermalProperties> segments,
            SurfaceAirLayerProperties surfaceAir)
    {
        double gDryMin = 0.0, gDryNom = 0.0, gDryMax = 0.0;
        double gEvapMin = 0.0, gEvapNom = 0.0, gEvapMax = 0.0;
        double fclWeighted = 0.0;
        double weightSum = 0.0;

        foreach (var seg in anatomy.Segments)
        {
            var props = segments[seg.Id];
            var w = seg.ReferenceAreaFraction;
            weightSum += w;

            gDryMin += w / Math.Max(MinResistanceFloor, props.TotalDryResistanceM2KPerW.Max);
            gDryNom += w / Math.Max(MinResistanceFloor, props.TotalDryResistanceM2KPerW.Nominal);
            gDryMax += w / Math.Max(MinResistanceFloor, props.TotalDryResistanceM2KPerW.Min);

            gEvapMin += w / Math.Max(MinResistanceFloor, props.TotalEvaporativeResistanceM2PaPerW.Max);
            gEvapNom += w / Math.Max(MinResistanceFloor, props.TotalEvaporativeResistanceM2PaPerW.Nominal);
            gEvapMax += w / Math.Max(MinResistanceFloor, props.TotalEvaporativeResistanceM2PaPerW.Min);

            fclWeighted += w * props.ClothingAreaFactor;
        }

        var totalDry = SensitivityInterval.CreateOrdered(
            weightSum / Math.Max(MinResistanceFloor, gDryMax),
            weightSum / Math.Max(MinResistanceFloor, gDryNom),
            weightSum / Math.Max(MinResistanceFloor, gDryMin));

        var totalEvap = SensitivityInterval.CreateOrdered(
            weightSum / Math.Max(MinResistanceFloor, gEvapMax),
            weightSum / Math.Max(MinResistanceFloor, gEvapNom),
            weightSum / Math.Max(MinResistanceFloor, gEvapMin));

        var fcl = Math.Max(1.0, fclWeighted / Math.Max(MinResistanceFloor, weightSum));
        var airOverFcl = surfaceAir.DryResistanceM2KPerW / fcl;

        var intrinsicDry = SensitivityInterval.CreateOrdered(
            Math.Max(0.0, totalDry.Min - airOverFcl),
            Math.Max(0.0, totalDry.Nominal - airOverFcl),
            Math.Max(0.0, totalDry.Max - airOverFcl));

        var im = LocalThermalResistanceModel.ComputePermeabilityIndexIm(totalDry.Nominal, totalEvap.Nominal);
        return (intrinsicDry, totalDry, totalEvap, im);
    }
}

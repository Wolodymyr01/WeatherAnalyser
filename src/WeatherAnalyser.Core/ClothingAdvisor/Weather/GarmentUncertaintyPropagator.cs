using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;

namespace WeatherAnalyser.Core.ClothingAdvisor.Weather;

public enum GarmentSensitivityCorner
{
    Nominal = 0,
    LowDryResistance = 1,
    HighDryResistance = 2,
    LowEvaporativeResistance = 3,
    HighEvaporativeResistance = 4
}

public sealed record GarmentSensitivityAttribution(
    string InstanceId,
    string ArchetypeId,
    string AssemblyId,
    ProvenanceTier WorstProvenanceTier,
    UncertaintyKind DryUncertaintyKind,
    UncertaintyKind EvapUncertaintyKind,
    double DryResistanceHalfWidthM2KPerW,
    double EvapResistanceHalfWidthM2PaPerW,
    double CoveredBsaFraction,
    double WeightedDryContributionM2KPerW,
    bool HasEvaporativeFallback);

public sealed record GarmentUncertaintyReport(
    string ScenariosVersion,
    ClothingAdvisorVersionStamp VersionStamp,
    PhysicsApplicabilityStatus Applicability,
    ProvenanceTier WorstProvenanceTier,
    UncertaintyKind EffectiveUncertaintyKind,
    bool HasEngineeringSensitivityBounds,
    bool IsStatisticalConfidenceInterval,
    SensitivityInterval EnsembleIntrinsicDryResistanceM2KPerW,
    SensitivityInterval EnsembleTotalDryResistanceM2KPerW,
    SensitivityInterval EnsembleTotalEvaporativeResistanceM2PaPerW,
    IReadOnlyList<GarmentSensitivityAttribution> Attributions,
    OutfitPhysicsEvaluation NominalEvaluation,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> Limitations);

/// <summary>
/// Outer sensitivity envelope over a probabilistic weather scenario summary (#133).
/// Keeps probabilistic weather uncertainty strictly separate from non-probabilistic garment engineering ranges.
/// </summary>
public sealed record BoundedProbabilisticSummary(
    string EventLabel,
    double NominalProbability,
    double SensitivityMinProbability,
    double SensitivityMaxProbability,
    int WeatherScenarioDenominator,
    WeatherSourceKind WeatherSourceKind,
    UncertaintyKind GarmentUncertaintyKind,
    bool IsGarmentBoundStatisticalCi,
    IReadOnlyList<string> Limitations);

/// <summary>
/// CA-07.06 (#133): Propagates garment parameter provenance and uncertainty bounds (#94, #112)
/// through clothing physics via deterministic interval/envelope sensitivity analysis.
/// Strictly refuses to infer or sample probability distributions from EngineeringSensitivityRange bounds.
/// </summary>
public static class GarmentUncertaintyPropagator
{
    /// <summary>
    /// Guard enforcing #133 acceptance criterion: engineering ranges are sensitivity bounds, never probability distributions.
    /// </summary>
    public static void EnsureProbabilisticSamplingAllowed(UncertaintyKind kind)
    {
        if (kind is UncertaintyKind.EngineeringSensitivityRange or UncertaintyKind.NotReported)
        {
            throw new InvalidOperationException(
                $"Cannot infer or sample a probability distribution from UncertaintyKind.{kind}. " +
                "Engineering ranges must be propagated deterministically as sensitivity envelopes and never labeled as confidence intervals.");
        }
    }

    /// <summary>
    /// Evaluates nominal clothing physics and deterministic per-garment uncertainty attribution
    /// without fabricating statistical distributions over Tier B/C/D engineering ranges.
    /// </summary>
    public static GarmentUncertaintyReport Propagate(
        ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentInstance> wornGarments,
        OutfitState? outfitState,
        ClothingPhysicsEnvironment environment,
        ClothingAdvisorVersionStamp versionStamp,
        IReadOnlyDictionary<string, double>? initialMoistureByInstance = null,
        double rainExposureHours = 1.0)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(wornGarments);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(versionStamp);

        var nominalEval = ClothingPhysicsEngine.Evaluate(
            catalog,
            wornGarments,
            outfitState,
            environment,
            initialMoistureByInstance,
            rainExposureHours);

        var warnings = new List<string>(nominalEval.Warnings);
        var limitations = new List<string>
        {
            "Garment parameter bounds are propagated deterministically as sensitivity intervals; no probability distribution is inferred from engineering ranges.",
            "Resulting garment intervals are NOT statistical confidence intervals."
        };

        var attributions = new List<GarmentSensitivityAttribution>();
        var statesById = outfitState?.StatesByInstance ?? new Dictionary<string, GarmentState>(StringComparer.Ordinal);
        var totalBsa = catalog.Anatomy.Subzones.Sum(s => s.ReferenceBsaM2);
        var hasEngineeringBounds = false;
        var hasReportedStatistical = false;
        var worstTier = nominalEval.WorstProvenanceTier;

        if (nominalEval.Applicability == PhysicsApplicabilityStatus.ResearchOnly)
        {
            foreach (var garment in wornGarments)
            {
                if (statesById.TryGetValue(garment.InstanceId, out var st) && st.Status != WearStatus.Worn)
                    continue;

                var entry = catalog.GetEntry(garment.Variant.ArchetypeId);
                var assemblyId = garment.Variant.AssemblyId!;
                var assembly = catalog.Materials.GetAssembly(assemblyId);
                var layerRes = LocalThermalResistanceModel.EvaluateGarmentLayer(catalog, garment, 1.0);

                var (dryKind, evapKind) = InspectAssemblyUncertaintyKinds(catalog, entry.Archetype.Family, assembly, layerRes.IsEvaporativeFallback);
                if (dryKind is UncertaintyKind.EngineeringSensitivityRange or UncertaintyKind.NotReported ||
                    evapKind is UncertaintyKind.EngineeringSensitivityRange or UncertaintyKind.NotReported ||
                    layerRes.IsEvaporativeFallback)
                {
                    hasEngineeringBounds = true;
                }
                else
                {
                    hasReportedStatistical = true;
                }

                worstTier = (ProvenanceTier)Math.Max((int)worstTier, (int)layerRes.ProvenanceTier);

                var coveredAreaM2 = 0.0;
                foreach (var sz in catalog.Anatomy.Subzones)
                {
                    var cov = garment.Variant.EffectiveCoverage.GetSubzoneCoverage(sz.Id);
                    if (cov > 0.0)
                        coveredAreaM2 += sz.ReferenceBsaM2 * cov;
                }
                var coveredBsaFrac = totalBsa > 0.0 ? coveredAreaM2 / totalBsa : 0.0;
                var dryHalf = 0.5 * (layerRes.DryResistanceM2KPerW.Max - layerRes.DryResistanceM2KPerW.Min);
                var evapHalf = 0.5 * (layerRes.EvaporativeResistanceM2PaPerW.Max - layerRes.EvaporativeResistanceM2PaPerW.Min);

                attributions.Add(new GarmentSensitivityAttribution(
                    garment.InstanceId,
                    garment.Variant.ArchetypeId,
                    assemblyId,
                    layerRes.ProvenanceTier,
                    dryKind,
                    evapKind,
                    dryHalf,
                    evapHalf,
                    coveredBsaFrac,
                    dryHalf * coveredBsaFrac,
                    layerRes.IsEvaporativeFallback));
            }
        }
        else
        {
            hasEngineeringBounds = true;
            warnings.Add("Clothing physics evaluation is Unsupported; garment sensitivity attribution is omitted.");
        }

        attributions.Sort((a, b) =>
        {
            var cmp = b.WeightedDryContributionM2KPerW.CompareTo(a.WeightedDryContributionM2KPerW);
            return cmp != 0 ? cmp : string.Compare(a.InstanceId, b.InstanceId, StringComparison.Ordinal);
        });

        var effectiveKind = hasEngineeringBounds || !hasReportedStatistical
            ? UncertaintyKind.EngineeringSensitivityRange
            : UncertaintyKind.ReportedMeasurementUncertainty;

        // Deterministic propagation does not establish confidence coverage, even for measured inputs.

        if (hasEngineeringBounds)
            limitations.Add($"Worst contributing garment provenance is Tier {worstTier}; uncertainty is reported strictly as EngineeringSensitivityRange.");

        return new GarmentUncertaintyReport(
            WeatherExposureVersions.ScenariosVersion,
            versionStamp,
            nominalEval.Applicability,
            worstTier,
            effectiveKind,
            hasEngineeringBounds,
            false,
            nominalEval.EnsembleIntrinsicDryResistanceM2KPerW,
            nominalEval.EnsembleTotalDryResistanceM2KPerW,
            nominalEval.EnsembleTotalEvaporativeResistanceM2PaPerW,
            new ReadOnlyCollection<GarmentSensitivityAttribution>(attributions),
            nominalEval,
            new ReadOnlyCollection<string>(warnings),
            new ReadOnlyCollection<string>(limitations));
    }

    /// <summary>
    /// Composes probabilistic weather scenarios (#131 or #132) with deterministic garment sensitivity corners (#133),
    /// returning an outer [Min, Max] sensitivity envelope around the nominal scenario exceedance probability.
    /// </summary>
    public static BoundedProbabilisticSummary ComposeWithWeatherScenarios<TScenario>(
        string eventLabel,
        WeatherSourceKind weatherSourceKind,
        IReadOnlyList<(TScenario Scenario, double Weight)> weightedScenarios,
        GarmentUncertaintyReport garmentReport,
        Func<TScenario, GarmentSensitivityCorner, bool> eventPredicate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventLabel);
        ArgumentNullException.ThrowIfNull(weightedScenarios);
        ArgumentNullException.ThrowIfNull(garmentReport);
        ArgumentNullException.ThrowIfNull(eventPredicate);
        if (weightedScenarios.Count == 0)
            throw new ArgumentException("At least one weather scenario is required.", nameof(weightedScenarios));
        if (garmentReport.Applicability != PhysicsApplicabilityStatus.ResearchOnly)
            throw new ArgumentException("A supported garment sensitivity evaluation is required.", nameof(garmentReport));
        if (weatherSourceKind is not (WeatherSourceKind.HistoricalReanalysis or WeatherSourceKind.ForecastEnsemble))
            throw new ArgumentException("Probability requires an empirical block population or an ensemble forecast.", nameof(weatherSourceKind));
        if (weightedScenarios.Any(s => !double.IsFinite(s.Weight) || s.Weight <= 0))
            throw new ArgumentException("Each scenario weight must be finite and positive.", nameof(weightedScenarios));

        var totalWeight = weightedScenarios.Sum(s => s.Weight);
        if (!double.IsFinite(totalWeight) || totalWeight <= 0.0)
            throw new ArgumentException("Scenario weights must be finite and positive.", nameof(weightedScenarios));

        double EvalProb(GarmentSensitivityCorner corner)
        {
            var hits = 0.0;
            foreach (var (scenario, w) in weightedScenarios)
            {
                if (eventPredicate(scenario, corner))
                    hits += w;
            }
            return hits / totalWeight;
        }

        var pNom = EvalProb(GarmentSensitivityCorner.Nominal);
        var pLowDry = EvalProb(GarmentSensitivityCorner.LowDryResistance);
        var pHighDry = EvalProb(GarmentSensitivityCorner.HighDryResistance);
        var pLowEvap = EvalProb(GarmentSensitivityCorner.LowEvaporativeResistance);
        var pHighEvap = EvalProb(GarmentSensitivityCorner.HighEvaporativeResistance);

        var pMin = Math.Min(pNom, Math.Min(Math.Min(pLowDry, pHighDry), Math.Min(pLowEvap, pHighEvap)));
        var pMax = Math.Max(pNom, Math.Max(Math.Max(pLowDry, pHighDry), Math.Max(pLowEvap, pHighEvap)));

        var limitations = new List<string>
        {
            $"Weather probability computed over {weightedScenarios.Count} {weatherSourceKind} scenarios.",
            $"The [{pMin:P1}, {pMax:P1}] range summarizes the tested garment sensitivity corners. It has no statistical coverage and does not bound untested combinations."
        };

        return new BoundedProbabilisticSummary(
            eventLabel,
            pNom,
            pMin,
            pMax,
            weightedScenarios.Count,
            weatherSourceKind,
            garmentReport.EffectiveUncertaintyKind,
            IsGarmentBoundStatisticalCi: false,
            new ReadOnlyCollection<string>(limitations));
    }

    private static (UncertaintyKind DryKind, UncertaintyKind EvapKind) InspectAssemblyUncertaintyKinds(
        ModularGarmentCatalog catalog,
        GarmentFamily family,
        MaterialAssembly assembly,
        bool isEvapFallback)
    {
        var dryKind = UncertaintyKind.ReportedMeasurementUncertainty;
        var evapKind = isEvapFallback ? UncertaintyKind.EngineeringSensitivityRange : UncertaintyKind.ReportedMeasurementUncertainty;
        var sawDry = false;
        var sawEvap = false;

        foreach (var layer in assembly.Layers)
        {
            if (family == GarmentFamily.Footwear &&
                layer.Role is MaterialLayerRole.Insole or MaterialLayerRole.Midsole or MaterialLayerRole.Outsole)
                continue;

            var fabric = catalog.Materials.GetFabric(layer.FabricId);
            var dKind = fabric.Properties.DryThermalResistance.Provenance?.UncertaintyKind ?? UncertaintyKind.NotReported;
            sawDry = true;
            if (dKind is UncertaintyKind.EngineeringSensitivityRange or UncertaintyKind.NotReported)
                dryKind = UncertaintyKind.EngineeringSensitivityRange;

            var eKind = fabric.Properties.EvaporativeResistance.Provenance?.UncertaintyKind ?? UncertaintyKind.NotReported;
            if (fabric.Properties.EvaporativeResistance.Quantity is not null)
            {
                sawEvap = true;
                if (eKind is UncertaintyKind.EngineeringSensitivityRange or UncertaintyKind.NotReported)
                    evapKind = UncertaintyKind.EngineeringSensitivityRange;
            }
            else
            {
                evapKind = UncertaintyKind.EngineeringSensitivityRange;
            }
        }

        if (!sawDry) dryKind = UncertaintyKind.NotReported;
        if (!sawEvap && !isEvapFallback) evapKind = UncertaintyKind.NotReported;
        return (dryKind, evapKind);
    }
}

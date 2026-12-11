using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.FastModel;
using WeatherAnalyser.Core.ClothingAdvisor.Weather;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

/// <summary>
/// CA-09.05 (#149): Normalized multiobjective ranking with versioned fixed scales and weights,
/// integrating full comfort/preference/duration/uncertainty/transition/bulk/mass metrics
/// and strictly deterministic tie-breaking.
/// </summary>
public static class MultiObjectiveRanker
{
    public const string Version = OptimizationVersions.RankingVersion;

    public static ObjectiveVector ComputeRawObjectivesFromFull(
        ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentInstance> kitGarments,
        ComfortAssessmentReport comfort,
        TransitionPlanSummary? transitions = null,
        GarmentUncertaintyReport? uncertaintyReport = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(kitGarments);
        ArgumentNullException.ThrowIfNull(comfort);

        double globalDiscomfort = ComputeGlobalDiscomfort(comfort.FinalGlobalComfort, comfort.Preference);
        double localDiscomfort = ComputeLocalDiscomfort(comfort.FinalGlobalComfort, comfort.Compensation, comfort.Preference);
        double durationDiscomfort = comfort.Duration is not null
            ? Math.Clamp(comfort.Duration.NormalizedDiscomfortIntensity, 0.0, 2.0)
            : globalDiscomfort;

        ComputeGarmentBulkAndMass(catalog, kitGarments, out double bulkUnits, out double massKg);
        double transitionScore = ComputeTransitionComplexity(transitions);
        double uncertaintyScore = ComputeUncertaintyScore(catalog, kitGarments, uncertaintyReport);

        return new ObjectiveVector(
            globalDiscomfort,
            localDiscomfort,
            durationDiscomfort,
            bulkUnits,
            massKg,
            transitionScore,
            uncertaintyScore);
    }

    public static ObjectiveVector ComputeRawObjectivesFromFast(
        ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentInstance> kitGarments,
        FastThermalEstimate fastEstimate,
        TransitionPlanSummary? transitions = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(kitGarments);
        ArgumentNullException.ThrowIfNull(fastEstimate);

        double globalDiscomfort = fastEstimate.GlobalComfort is not null
            ? ComputeGlobalDiscomfort(fastEstimate.GlobalComfort, fastEstimate.PreferenceEvaluation)
            : double.IsFinite(fastEstimate.ScreeningDiscomfortScore)
                ? fastEstimate.ScreeningDiscomfortScore
                : 2.0;

        double localDiscomfort = fastEstimate.GlobalComfort is not null
            ? Math.Clamp(-fastEstimate.GlobalComfort.WorstLocalComfort / 4.0, 0.0, 1.5)
              + (fastEstimate.PreferenceEvaluation?.ExceedsLocalDeviationTolerance == true ? 0.25 : 0.0)
            : globalDiscomfort;

        double durationDiscomfort = globalDiscomfort;
        ComputeGarmentBulkAndMass(catalog, kitGarments, out double bulkUnits, out double massKg);
        double transitionScore = ComputeTransitionComplexity(transitions);
        double uncertaintyScore = ComputeUncertaintyScore(catalog, kitGarments, uncertaintyReport: null);

        return new ObjectiveVector(
            globalDiscomfort,
            localDiscomfort,
            durationDiscomfort,
            bulkUnits,
            massKg,
            transitionScore,
            uncertaintyScore);
    }

    public static RankedOutfitCandidate ScoreCandidate(
        string candidateId,
        IReadOnlyList<GarmentInstance> kitGarments,
        PlannedOutfitSchedule? schedule,
        OutfitConstraintEvaluation constraintEvaluation,
        ObjectiveVector rawObjectives,
        bool isFullSimulation,
        bool isDurationEstimated,
        RankingScaleSpec? scales = null,
        ObjectiveWeights? weights = null,
        ComfortAssessmentReport? fullComfortReport = null,
        FastThermalEstimate? fastEstimate = null,
        GarmentUncertaintyReport? uncertaintyReport = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateId);
        ArgumentNullException.ThrowIfNull(kitGarments);
        ArgumentNullException.ThrowIfNull(constraintEvaluation);
        ArgumentNullException.ThrowIfNull(rawObjectives);

        var scaleSpec = scales ?? RankingScaleSpec.DefaultV1;
        var weightSpec = weights ?? ObjectiveWeights.DefaultV1;

        var normalized = rawObjectives.Normalize(scaleSpec);
        double normalizedSoft = constraintEvaluation.TotalSoftPenalty / scaleSpec.SoftPenaltyScale;
        double composite = normalized.WeightedScalar(weightSpec) + weightSpec.SoftPreference * normalizedSoft;

        return new RankedOutfitCandidate(
            candidateId,
            OutfitCompositionKey.Compute(kitGarments),
            new ReadOnlyCollection<GarmentInstance>(kitGarments.ToList()),
            schedule,
            constraintEvaluation,
            rawObjectives,
            normalized,
            normalizedSoft,
            composite,
            isFullSimulation,
            isDurationEstimated,
            fullComfortReport,
            fastEstimate,
            uncertaintyReport);
    }

    /// <summary>
    /// Filters to feasible candidates only (safety/hard constraints ALWAYS precede ranking)
    /// and returns deterministically ordered candidates.
    /// </summary>
    public static IReadOnlyList<RankedOutfitCandidate> RankFeasible(IEnumerable<RankedOutfitCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return new ReadOnlyCollection<RankedOutfitCandidate>(
            candidates
                .Where(c => c.ConstraintEvaluation.IsFeasible && c.NormalizedObjectives.IsAllFinite() && double.IsFinite(c.CompositeScore))
                .OrderBy(c => c.CompositeScore)
                .ThenBy(c => c.NormalizedObjectives.GlobalDiscomfort)
                .ThenBy(c => c.NormalizedObjectives.LocalDiscomfort)
                .ThenBy(c => c.CompositionKey, StringComparer.Ordinal)
                .ThenBy(c => c.CandidateId, StringComparer.Ordinal)
                .ToList());
    }

    private static double ComputeGlobalDiscomfort(
        GlobalComfortStepResult? global,
        PreferenceIntervalEvaluation? preference)
    {
        double baseDiscomfort = global is not null
            ? Math.Clamp(global.NormalizedOverallDiscomfort, 0.0, 2.0)
            : 1.5;

        double prefPenalty = preference is not null
            ? Math.Clamp(preference.NormalizedIntervalPenalty, 0.0, 2.0)
            : 0.0;

        // Weighted blend emphasizing user sensation interval (#125) alongside physiological discomfort
        return 0.55 * baseDiscomfort + 0.45 * prefPenalty;
    }

    private static double ComputeLocalDiscomfort(
        GlobalComfortStepResult? global,
        BoundedCompensationEvaluation compensation,
        PreferenceIntervalEvaluation? preference)
    {
        double worstLocal = global is not null
            ? Math.Clamp(-global.WorstLocalComfort / 4.0, 0.0, 1.5)
            : 1.5;

        int localViolations = compensation.LocalViolationCount;
        double compPenalty = localViolations == 0 ? 0.0 : 0.35 + 0.10 * Math.Min(4, localViolations);
        double localDevPenalty = preference?.ExceedsLocalDeviationTolerance == true ? 0.25 : 0.0;
        return worstLocal + compPenalty + localDevPenalty;
    }

    private static void ComputeGarmentBulkAndMass(
        ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentInstance> kitGarments,
        out double bulkUnits,
        out double massKg)
    {
        bulkUnits = 0.0;
        massKg = 0.0;
        foreach (var g in kitGarments)
        {
            if (!catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry))
                continue;
            bulkUnits += (int)entry.Construction.Bulk;
            massKg += entry.ThermalParameters.GarmentMass.Quantity?.Value ?? 0.0;
        }
    }

    private static double ComputeTransitionComplexity(TransitionPlanSummary? transitions)
    {
        if (transitions is null)
            return 0.0;

        return transitions.TotalLayersDonned +
               transitions.TotalLayersDoffed +
               0.35 * transitions.TotalStateAdjustments +
               0.50 * transitions.MaxCarriedItems;
    }

    private static double ComputeUncertaintyScore(
        ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentInstance> kitGarments,
        GarmentUncertaintyReport? uncertaintyReport)
    {
        // Non-probabilistic deterministic sensitivity score derived from provenance tier and
        // engineering sensitivity half-widths (#133). Never interpreted as a confidence interval.
        if (uncertaintyReport is not null && uncertaintyReport.Attributions.Count > 0)
        {
            double tierPenalty = ProvenanceTierPenalty(uncertaintyReport.WorstProvenanceTier);
            double widthSum = uncertaintyReport.Attributions.Sum(a => a.WeightedDryContributionM2KPerW);
            double normalizedWidth = Math.Clamp(widthSum / 0.15, 0.0, 1.0);
            return 0.55 * tierPenalty + 0.45 * normalizedWidth;
        }

        if (kitGarments.Count == 0)
            return 0.0;

        var worstTier = ProvenanceTier.A;
        double relHalfWidthSum = 0.0;
        int counted = 0;

        foreach (var g in kitGarments)
        {
            if (!catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry))
                continue;
            var dry = entry.ThermalParameters.IntrinsicDryInsulation;
            if (dry.Provenance is { } prov)
            {
                if (prov.Tier > worstTier)
                    worstTier = prov.Tier;
                if (prov.Uncertainty is { } bound && dry.Quantity is { Value: > 1e-6 } qty)
                {
                    relHalfWidthSum += Math.Clamp((bound.Max - bound.Min) * 0.5 / qty.Value, 0.0, 1.0);
                    counted++;
                }
            }
        }

        double meanRelHalfWidth = counted > 0 ? relHalfWidthSum / counted : 0.25;
        return 0.55 * ProvenanceTierPenalty(worstTier) + 0.45 * meanRelHalfWidth;
    }

    private static double ProvenanceTierPenalty(ProvenanceTier tier) => tier switch
    {
        ProvenanceTier.A => 0.0,
        ProvenanceTier.B => 0.20,
        ProvenanceTier.C => 0.45,
        ProvenanceTier.D => 0.70,
        _ => 0.80
    };
}

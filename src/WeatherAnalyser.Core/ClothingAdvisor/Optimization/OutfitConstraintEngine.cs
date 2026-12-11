using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Availability;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

/// <summary>
/// CA-09.01 (#145): Unified constraint engine enforcing availability, physical compatibility,
/// contextual rules, and fail-closed physiological risk eligibility before ranking.
/// Hard constraints are NEVER silently relaxed; infeasibility is always explained with optional
/// explicitly labeled relaxation suggestions.
/// </summary>
public static class OutfitConstraintEngine
{
    internal static IReadOnlyList<OptimizationConstraintSpec> ResolvePhases(ModularGarmentCatalog catalog,
        OptimizationConstraintSpec spec, IReadOnlyList<OptimizationPhaseSpec> phases, bool requireFootwear = false)
    {
        var variants = spec.Availability.Availability.Variants.Select(v => v.Variant).ToArray();
        return phases.Select(phase =>
        {
            var availability = spec.Availability;
            if (spec.SavedProfile is { } profile)
            {
                if (spec.TemporaryAvailability is { } window)
                {
                    if (phase.PhaseInstantUtc is not { } start)
                        throw new ArgumentException($"Phase '{phase.PhaseId}' needs a UTC start for temporary availability.", nameof(phases));
                    var end = start.AddSeconds(phase.DurationSec);
                    if (window.StartUtc > start && window.StartUtc < end || window.EndUtc > start && window.EndUtc < end)
                        throw new ArgumentException($"Phase '{phase.PhaseId}' must be split at the temporary availability boundary.", nameof(phases));
                }
                availability = AvailabilityScenario.Resolve(catalog, variants, profile,
                    phase.PhaseInstantUtc ?? DateTimeOffset.UnixEpoch, phase.ContextPresetId, spec.TemporaryAvailability);
            }
            else if (phase.ContextPresetId is not null)
                throw new ArgumentException($"Phase '{phase.PhaseId}' selects a context preset without a saved profile.", nameof(phases));

            var context = new ContextualAppropriatenessSpec(spec.Context.AllowedDressCodes, spec.Context.DressCodeEnforcement,
                phase.Activity, spec.Context.RequirePrecipitationProtection, spec.Context.RequireHighWindProtection, spec.Context.SoftPenaltyScale);
            var rules = requireFootwear ? spec.AdditionalRules.Append(new CompatibilityRule("availability.require_footwear",
                CompatibilityRuleCategory.HardConstraint, "The outfit must include worn footwear.",
                outfit => outfit.WornGarments.Any(g => catalog.TryGetEntry(g.Variant.ArchetypeId, out var entry) &&
                    entry.Archetype.Family == GarmentFamily.Footwear)
                    ? null : new CompatibilityViolation("availability.require_footwear", CompatibilityRuleCategory.HardConstraint,
                        "The outfit must include worn footwear.", []))).ToArray() : spec.AdditionalRules;
            return new OptimizationConstraintSpec(availability, spec.CatalogConstraints, context, spec.RiskPolicy,
                spec.EligibilityGate, rules);
        }).ToArray();
    }

    internal static OutfitConstraintEvaluation EvaluateSchedule(ModularGarmentCatalog catalog, PlannedOutfitSchedule schedule,
        IReadOnlyList<OptimizationPhaseSpec> phases, IReadOnlyList<OptimizationConstraintSpec> phaseConstraints,
        PhysiologicalRiskEvaluation? risk = null, CancellationToken cancellationToken = default)
    {
        OutfitConstraintEvaluation? worst = null;
        for (int i = 0; i < phases.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var evaluation = Evaluate(catalog, schedule.KitGarments, phaseConstraints[i], schedule.PhaseStates[i], risk);
            if (!evaluation.IsFeasible)
                return evaluation with
                {
                    InfeasibilityReasons = Array.AsReadOnly(evaluation.InfeasibilityReasons
                        .Select(reason => $"Phase '{phases[i].PhaseId}': {reason}").ToArray())
                };
            if (worst is null || evaluation.TotalSoftPenalty > worst.TotalSoftPenalty)
                worst = evaluation;
        }
        return worst!;
    }

    /// <summary>
    /// Runs fail-fast preflight checks over the resolved availability pool and hard context rules
    /// before candidate generation begins. Returns null when preflight passes.
    /// </summary>
    public static InfeasibilityReport? RunPreflight(
        ModularGarmentCatalog catalog,
        OptimizationConstraintSpec spec)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(spec);

        if (catalog.Version != spec.Availability.CatalogVersion)
            throw new ArgumentException(
                $"Catalog version '{catalog.Version}' does not match availability scenario version '{spec.Availability.CatalogVersion}'.",
                nameof(spec));

        var reasons = new List<string>();
        var violatedIds = new List<string>();
        var relaxations = new List<RelaxationOption>();

        var availability = spec.Availability.Availability;
        if (!availability.PassesAvailabilityPreflight)
        {
            foreach (var diag in availability.Diagnostics.Where(d => d.Category == CompatibilityRuleCategory.HardConstraint))
            {
                reasons.Add(diag.Reason);
                violatedIds.Add($"availability.{diag.Kind}");
                relaxations.Add(new RelaxationOption(
                    $"availability.{diag.Kind}",
                    "Availability",
                    BuildAvailabilityRelaxationText(diag),
                    RequiresExplicitUserOptIn: true));
            }
        }

        var availableVariants = availability.Variants
            .Where(v => v.IsAvailable)
            .Select(v => v.Variant)
            .ToArray();

        // Check catalog-level explicit required archetypes against the available pool
        if (spec.CatalogConstraints?.RequiredArchetypeIds is { Count: > 0 } requiredIds)
        {
            var availableArchetypes = availableVariants.Select(v => v.ArchetypeId).ToHashSet(StringComparer.Ordinal);
            foreach (var req in requiredIds.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal))
            {
                if (!availableArchetypes.Contains(req))
                {
                    reasons.Add($"Required archetype '{req}' is not present in the available variant pool.");
                    violatedIds.Add("hard.required_archetype");
                    relaxations.Add(new RelaxationOption(
                        "hard.required_archetype",
                        "CatalogConstraint",
                        $"Explicitly allow archetype '{req}' in the availability profile or remove the requirement.",
                        RequiresExplicitUserOptIn: true));
                }
            }
        }

        // Check hard waterproof outerwear requirement against available pool
        bool requireWaterproof = spec.Context.RequirePrecipitationProtection ||
                                 (spec.CatalogConstraints?.RequireWaterproofOuterwear ?? false);
        if (requireWaterproof && availableVariants.Length > 0)
        {
            bool hasWaterproofOuter = availableVariants.Any(v =>
                catalog.TryGetEntry(v.ArchetypeId, out var entry) &&
                entry.Archetype.Family == GarmentFamily.Outerwear &&
                catalog.Materials.GetAssembly(v.AssemblyId ?? entry.DefaultAssemblyId).WaterResistance is
                    WaterResistanceClass.WaterproofBreathable or WaterResistanceClass.WaterproofImpermeable);

            if (!hasWaterproofOuter)
            {
                reasons.Add("Precipitation protection requires waterproof outerwear, but no waterproof outerwear is available in the pool.");
                violatedIds.Add("context.hard.waterproof_outerwear");
                relaxations.Add(new RelaxationOption(
                    "context.hard.waterproof_outerwear",
                    "Context",
                    "Add a waterproof outerwear garment to the availability profile or explicitly relax the waterproof requirement.",
                    RequiresExplicitUserOptIn: true));
            }
        }

        // Check hard dress-code requirement against available visible garments
        var hardDressCodes = spec.Context.DressCodeEnforcement == CompatibilityRuleCategory.HardConstraint
            ? spec.Context.AllowedDressCodes
            : DressCode.None;

        if (spec.CatalogConstraints is not null)
            hardDressCodes |= spec.CatalogConstraints.AllowedDressCodes;

        if (hardDressCodes != DressCode.None && availableVariants.Length > 0)
        {
            bool hasAnyMatchingVisible = availableVariants.Any(v =>
                catalog.TryGetEntry(v.ArchetypeId, out var entry) &&
                entry.Archetype.Family != GarmentFamily.Underwear &&
                entry.Archetype.DefaultSlot != LayerSlot.SkinContact &&
                entry.Construction.DressCodes.MatchesAny(hardDressCodes));

            if (!hasAnyMatchingVisible)
            {
                var formatted = hardDressCodes.ToString();
                reasons.Add($"Required dress code '{formatted}' has no matching visible garments in the available pool.");
                violatedIds.Add("context.hard.dress_code");
                relaxations.Add(new RelaxationOption(
                    "context.hard.dress_code",
                    "Context",
                    $"Enable garments matching '{formatted}' in the availability profile or explicitly relax the dress code constraint.",
                    RequiresExplicitUserOptIn: true));
            }
        }

        if (reasons.Count == 0)
            return null;

        return new InfeasibilityReport(
            InfeasibilityStage.PreflightAvailability,
            $"Optimization preflight failed: {reasons.Count} hard constraint conflict(s) detected.",
            new ReadOnlyCollection<string>(reasons),
            availability.Diagnostics,
            new ReadOnlyCollection<string>(violatedIds.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList()),
            new ReadOnlyCollection<RelaxationOption>(relaxations));
    }

    /// <summary>
    /// Evaluates structural, availability, catalog, contextual, and optional physiological risk
    /// constraints for a candidate outfit.
    /// </summary>
    public static OutfitConstraintEvaluation Evaluate(
        ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentInstance> garments,
        OptimizationConstraintSpec spec,
        OutfitState? outfitState = null,
        PhysiologicalRiskEvaluation? riskEvaluation = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(garments);
        ArgumentNullException.ThrowIfNull(spec);

        var catalogRules = CatalogCompatibilityRules.CreateDefaultRules(catalog, outfitState, spec.CatalogConstraints);
        var contextRules = ContextualAppropriatenessRules.CreateRules(catalog, spec.Context);
        var combinedRules = catalogRules
            .Concat(contextRules)
            .Concat(spec.AdditionalRules);

        var compatibility = spec.Availability.EvaluateOutfit(catalog, garments, outfitState, combinedRules);

        PhysiologicalEligibilityDecision? physDecision = null;
        if (riskEvaluation is not null)
            physDecision = EvaluatePhysiologicalEligibility(riskEvaluation, spec.EligibilityGate);

        bool physEligible = physDecision?.IsEligible ?? true;
        bool isProductionEligible = physDecision?.IsProductionEligible ?? false;
        bool isFeasible = compatibility.IsFeasible && physEligible;

        var infeasibilityReasons = new List<string>();
        var relaxations = new List<RelaxationOption>();

        foreach (var v in compatibility.PhysicalViolations)
            infeasibilityReasons.Add($"[Physical:{v.RuleId}] {v.Reason}");
        foreach (var v in compatibility.UnresolvedPhysicalChecks)
            infeasibilityReasons.Add($"[UnresolvedPhysical:{v.RuleId}] {v.Reason}");
        foreach (var v in compatibility.HardViolations)
        {
            infeasibilityReasons.Add($"[Hard:{v.RuleId}] {v.Reason}");
            if (!string.IsNullOrWhiteSpace(v.OptionalRelaxationHint))
            {
                relaxations.Add(new RelaxationOption(
                    v.RuleId,
                    v.RuleId.StartsWith("availability.", StringComparison.Ordinal) ? "Availability" : "Constraint",
                    v.OptionalRelaxationHint,
                    RequiresExplicitUserOptIn: true));
            }
            else if (v.RuleId.StartsWith("availability.", StringComparison.Ordinal))
            {
                relaxations.Add(new RelaxationOption(
                    v.RuleId,
                    "Availability",
                    $"Explicitly adjust availability rule '{v.RuleId}' to permit this outfit.",
                    RequiresExplicitUserOptIn: true));
            }
        }

        if (physDecision is { IsEligible: false })
        {
            foreach (var r in physDecision.RejectionReasons)
                infeasibilityReasons.Add($"[SafetyGate] {r}");
        }

        return new OutfitConstraintEvaluation(
            compatibility.IsPhysicallyValid,
            compatibility.SatisfiesHardConstraints,
            physEligible,
            isProductionEligible,
            isFeasible,
            compatibility,
            physDecision,
            compatibility.TotalSoftPenalty,
            new ReadOnlyCollection<string>(infeasibilityReasons),
            new ReadOnlyCollection<RelaxationOption>(relaxations));
    }

    /// <summary>
    /// Enforces the fail-closed physiological risk eligibility gate (#126, #145, #197).
    /// </summary>
    public static PhysiologicalEligibilityDecision EvaluatePhysiologicalEligibility(
        PhysiologicalRiskEvaluation risk,
        EligibilityGateMode gateMode = EligibilityGateMode.ProductionFailClosed)
    {
        ArgumentNullException.ThrowIfNull(risk);
        if (!Enum.IsDefined(gateMode))
            throw new ArgumentOutOfRangeException(nameof(gateMode));

        if (risk.UnsupportedReasons.Count > 0)
            return Decision(false, Array.AsReadOnly(risk.UnsupportedReasons.ToArray()));
        var unsafeFindings = risk.Findings.Where(f => f.Severity is PhysiologicalRiskOutcome.Unsafe or PhysiologicalRiskOutcome.Unsupported)
            .Select(f => f.Reason).ToArray();
        if (unsafeFindings.Length > 0)
            return Decision(false, Array.AsReadOnly(unsafeFindings));
        if (gateMode == EligibilityGateMode.ProductionFailClosed)
            return Decision(false, ["Production eligibility remains disabled pending an approved policy under #197."]);

        var checkpoint = risk.Outcome == PhysiologicalRiskOutcome.ResearchOnly ? risk.ResearchCheckpointOutcome : risk.Outcome;
        return checkpoint is PhysiologicalRiskOutcome.Safe or PhysiologicalRiskOutcome.Warning
            ? Decision(true, [])
            : Decision(false, [$"Physiological outcome '{risk.Outcome}' with research checkpoint '{risk.ResearchCheckpointOutcome}' is ineligible."]);

        PhysiologicalEligibilityDecision Decision(bool eligible, IReadOnlyList<string> reasons) =>
            new(eligible, false, gateMode, risk.Outcome, risk.ResearchCheckpointOutcome, reasons);
    }

    /// <summary>
    /// Aggregates rejection causes across failed candidates into a structured InfeasibilityReport.
    /// </summary>
    public static InfeasibilityReport BuildPostSearchInfeasibilityReport(
        InfeasibilityStage stage,
        IReadOnlyList<OutfitConstraintEvaluation> failedEvaluations,
        ResolvedAvailabilityScenario availability)
    {
        ArgumentNullException.ThrowIfNull(failedEvaluations);
        ArgumentNullException.ThrowIfNull(availability);

        var ruleCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var relaxationByKey = new Dictionary<string, RelaxationOption>(StringComparer.Ordinal);
        var sampleReasons = new List<string>();

        foreach (var eval in failedEvaluations)
        {
            foreach (var v in eval.Compatibility.PhysicalViolations.Concat(eval.Compatibility.UnresolvedPhysicalChecks).Concat(eval.Compatibility.HardViolations))
                ruleCounts[v.RuleId] = ruleCounts.GetValueOrDefault(v.RuleId) + 1;

            if (eval.PhysiologicalEligibility is { IsEligible: false })
                ruleCounts["safety.physiological_eligibility"] = ruleCounts.GetValueOrDefault("safety.physiological_eligibility") + 1;

            foreach (var opt in eval.ExplicitRelaxationOptions)
                relaxationByKey.TryAdd(opt.RuleId, opt);

            foreach (var reason in eval.InfeasibilityReasons)
            {
                if (sampleReasons.Count < 8 && !sampleReasons.Contains(reason, StringComparer.Ordinal))
                    sampleReasons.Add(reason);
            }
        }

        var dominantRules = ruleCounts
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Key)
            .Take(6)
            .ToList();

        if (sampleReasons.Count == 0)
            sampleReasons.Add($"No feasible outfit could be assembled at stage '{stage}'.");

        return new InfeasibilityReport(
            stage,
            $"No feasible outfit satisfied all hard constraints at stage '{stage}' ({failedEvaluations.Count} candidate(s) evaluated).",
            new ReadOnlyCollection<string>(sampleReasons),
            availability.Availability.Diagnostics,
            new ReadOnlyCollection<string>(dominantRules),
            new ReadOnlyCollection<RelaxationOption>(
                relaxationByKey.Values.OrderBy(r => r.RuleId, StringComparer.Ordinal).ToList()));
    }

    private static string BuildAvailabilityRelaxationText(AvailabilityDiagnostic diag) =>
        diag.Kind switch
        {
            AvailabilityDiagnosticKind.NoAvailableVariants =>
                "Broaden active allow-lists or remove exclusions so at least one garment variant is available.",
            AvailabilityDiagnosticKind.RequiredVariantMissingFromPool =>
                "Include a matching variant in the candidate pool or explicitly remove the Require rule.",
            AvailabilityDiagnosticKind.RequiredVariantBlocked =>
                "Remove conflicting Exclude/Allow rules blocking the required variant, or explicitly relax the Require rule.",
            _ => "Review active availability rules."
        };
}

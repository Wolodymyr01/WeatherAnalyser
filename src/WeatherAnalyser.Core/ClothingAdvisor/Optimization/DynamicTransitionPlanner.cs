using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Availability;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.Optimization;

public sealed record TransitionPlanningOptions(
    int MaxCarriedItems = 3,
    double MaxCarriedMassKg = 2.5,
    bool AllowLayerDoffingIndoors = true,
    bool AllowStateAdjustments = true);

public sealed record TransitionPlanSummary(
    int TotalTransitionActions,
    int TotalLayersDonned,
    int TotalLayersDoffed,
    int TotalStateAdjustments,
    int MaxCarriedItems,
    double MaxCarriedMassKg);

public sealed record PlannedOutfitSchedule(
    bool IsValid,
    IReadOnlyList<GarmentInstance> KitGarments,
    IReadOnlyList<OutfitState> PhaseStates,
    IReadOnlyDictionary<string, ClothingStateCapabilities> CapabilitiesByInstance,
    TransitionPlanSummary Summary,
    IReadOnlyList<string> Errors);

/// <summary>
/// CA-09.06 (#150): Plans and validates simple multi-phase clothing state transitions
/// (Worn/Carried, Closure, Hood, Vents) respecting StateTransitionValidator (#92),
/// carried-item conservation, removability in transit, hood/headwear compatibility,
/// and TransientSimulationRunner (#119) integration.
/// </summary>
public static class DynamicTransitionPlanner
{
    public const string Version = OptimizationVersions.TransitionPlannerVersion;

    public static PlannedOutfitSchedule Plan(
        ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentInstance> kitGarments,
        IReadOnlyList<OptimizationPhaseSpec> phases,
        TransitionPlanningOptions? options = null,
        IReadOnlyList<OptimizationConstraintSpec>? phaseConstraints = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(kitGarments);
        ArgumentNullException.ThrowIfNull(phases);
        if (phases.Count == 0)
            throw new ArgumentException("At least one phase is required to plan transitions.", nameof(phases));
        if (phaseConstraints is not null && phaseConstraints.Count != phases.Count)
            throw new ArgumentException("Constraint inputs must align with the exposure phases.", nameof(phaseConstraints));

        var opts = options ?? new TransitionPlanningOptions();
        if (opts.MaxCarriedItems < 0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxCarriedItems cannot be negative.");
        if (!double.IsFinite(opts.MaxCarriedMassKg) || opts.MaxCarriedMassKg < 0.0)
            throw new ArgumentOutOfRangeException(nameof(options), "MaxCarriedMassKg must be finite and non-negative.");

        var capsByInstance = new Dictionary<string, ClothingStateCapabilities>(StringComparer.Ordinal);
        var entriesByInstance = new Dictionary<string, CatalogGarmentEntry>(StringComparer.Ordinal);
        foreach (var g in kitGarments)
        {
            var entry = catalog.GetEntry(g.Variant.ArchetypeId);
            entriesByInstance[g.InstanceId] = entry;
            capsByInstance[g.InstanceId] = g.Variant.EffectiveCapabilities ?? entry.Archetype.Capabilities;
        }

        var phaseStates = new List<OutfitState>(phases.Count);
        var errors = new List<string>();
        int maxCarriedCount = 0;
        double maxCarriedMass = 0.0;

        for (int phaseIndex = 0; phaseIndex < phases.Count; phaseIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var phase = phases[phaseIndex];
            var spec = phaseConstraints?[phaseIndex];
            var available = spec?.Availability.Availability.Variants.Where(v => v.IsAvailable)
                .Select(v => v.Variant.CanonicalKey).ToHashSet(StringComparer.Ordinal);
            var temporarilyUnavailable = spec?.Availability.Availability.Variants
                .Where(v => v.BlockingRules.Any(rule => rule.Scope == AvailabilityScope.Temporary))
                .Select(v => v.Variant.CanonicalKey).ToHashSet(StringComparer.Ordinal);
            var required = spec?.Availability.Availability.RequiredSelectors ?? [];
            var mustWear = required.Concat((spec?.CatalogConstraints?.RequiredArchetypeIds ?? []).Select(id => new AvailabilitySelector(id)))
                .Select(requirement => kitGarments.FirstOrDefault(g => requirement.Matches(g.Variant) &&
                    (available is null || available.Contains(g.Variant.CanonicalKey))))
                .OfType<GarmentInstance>().Select(g => g.InstanceId).ToHashSet(StringComparer.Ordinal);
            var env = phase.Environment;
            bool isWarmIndoor = env.AirTemperatureC >= 19.0 && env.AirSpeedMs <= 0.5 && env.PrecipitationRateMmPerHr <= 0.0;
            bool isMild = env.AirTemperatureC >= 14.0 && env.PrecipitationRateMmPerHr <= 0.0 && env.AirSpeedMs < 3.0;
            bool isCold = env.AirTemperatureC <= 8.0 || env.AirSpeedMs >= 4.0;
            bool isRainy = env.PrecipitationRateMmPerHr > 0.0;
            bool isHighExertion = phase.Activity.MetabolicRateMet >= 4.0;

            bool hasHoodBlockingHeadwear = kitGarments.Any(g =>
                entriesByInstance[g.InstanceId].Construction.HeadwearGeometry is { BlocksHoodUp: true });

            var states = new Dictionary<string, GarmentState>(StringComparer.Ordinal);
            int carriedCount = 0;
            double carriedMass = 0.0;

            // Process in deterministic outer-to-inner order so outerwear/accessories are doffed before midlayers indoors
            var ordered = kitGarments
                .OrderByDescending(g => g.Slot)
                .ThenBy(g => g.InstanceId, StringComparer.Ordinal)
                .ToArray();

            foreach (var g in ordered)
            {
                var entry = entriesByInstance[g.InstanceId];
                var caps = capsByInstance[g.InstanceId];
                var massKg = entry.ThermalParameters.GarmentMass.Quantity?.Value ?? 0.0;

                bool blocked = available is not null && !available.Contains(g.Variant.CanonicalKey);
                if (temporarilyUnavailable?.Contains(g.Variant.CanonicalKey) == true)
                    errors.Add($"Phase '{phase.PhaseId}': temporary availability excludes garment '{g.InstanceId}' from the kit.");
                bool wantCarry = blocked;
                if (!blocked && !mustWear.Contains(g.InstanceId) && opts.AllowLayerDoffingIndoors &&
                    caps.IsRemovableInTransit && isWarmIndoor)
                {
                    if (entry.Archetype.Family is GarmentFamily.Outerwear or GarmentFamily.Accessory)
                        wantCarry = true;
                    else if (entry.Archetype.Family == GarmentFamily.MidLayer &&
                             entry.Construction.Bulk >= GarmentBulkClass.Medium &&
                             kitGarments.Any(other =>
                                 other.InstanceId != g.InstanceId &&
                                 entriesByInstance[other.InstanceId].Archetype.Family is GarmentFamily.BaseLayer or GarmentFamily.Top))
                        wantCarry = true;
                }

                if (wantCarry && caps.IsRemovableInTransit &&
                    carriedCount + 1 <= opts.MaxCarriedItems &&
                    carriedMass + massKg <= opts.MaxCarriedMassKg + 1e-9)
                {
                    carriedCount++;
                    carriedMass += massKg;
                    states[g.InstanceId] = new GarmentState(g.InstanceId, WearStatus.Carried);
                    continue;
                }
                if (blocked)
                    errors.Add($"Phase '{phase.PhaseId}': unavailable garment '{g.InstanceId}' cannot be carried within the transition limits.");

                // Worn state with bounded valid adjustments
                var closure = ClosureState.NotApplicable;
                var hood = HoodState.NotApplicable;
                var sleeves = SleeveState.NotApplicable;
                var collar = CollarState.NotApplicable;
                var vents = VentState.NotApplicable;

                if (caps.HasClosure)
                {
                    if (!opts.AllowStateAdjustments)
                        closure = ClosureState.Closed;
                    else if (isRainy || isCold)
                        closure = ClosureState.Closed;
                    else if (isWarmIndoor || (isMild && isHighExertion))
                        closure = ClosureState.Open;
                    else if (isMild || isHighExertion)
                        closure = ClosureState.PartiallyOpen;
                    else
                        closure = ClosureState.Closed;
                }

                if (caps.HasHood)
                {
                    bool wantHoodUp = opts.AllowStateAdjustments &&
                                      (isRainy || (env.AirTemperatureC <= 0.0 && env.AirSpeedMs >= 4.0)) &&
                                      !hasHoodBlockingHeadwear;
                    hood = wantHoodUp ? HoodState.Up : HoodState.Down;
                }

                if (caps.HasRollableSleeves)
                    sleeves = opts.AllowStateAdjustments && isWarmIndoor && isHighExertion ? SleeveState.Rolled : SleeveState.Full;

                if (caps.HasCollar)
                    collar = opts.AllowStateAdjustments && isCold && env.AirSpeedMs >= 4.0 ? CollarState.Up : CollarState.Down;

                if (caps.HasVents)
                    vents = opts.AllowStateAdjustments && (isHighExertion || isWarmIndoor) ? VentState.Open : VentState.Closed;

                states[g.InstanceId] = new GarmentState(
                    g.InstanceId,
                    WearStatus.Worn,
                    closure,
                    hood,
                    sleeves,
                    collar,
                    vents);
            }

            if (carriedCount > maxCarriedCount) maxCarriedCount = carriedCount;
            if (carriedMass > maxCarriedMass) maxCarriedMass = carriedMass;
            phaseStates.Add(new OutfitState(states));
        }

        // Validate every adjacent phase pair via CA-02 StateTransitionValidator (#92)
        int totalActions = 0;
        int totalDonned = 0;
        int totalDoffed = 0;
        int totalAdjustments = 0;

        var readOnlyCaps = new ReadOnlyDictionary<string, ClothingStateCapabilities>(capsByInstance);

        if (phaseStates.Count > 0)
        {
            var initialCheck = StateTransitionValidator.ValidateTransition(phaseStates[0], phaseStates[0], readOnlyCaps);
            if (!initialCheck.IsValid)
                errors.AddRange(initialCheck.Errors.Select(e => $"[Phase 0] {e}"));
        }

        for (int i = 1; i < phaseStates.Count; i++)
        {
            var transition = StateTransitionValidator.ValidateTransition(phaseStates[i - 1], phaseStates[i], readOnlyCaps);
            if (!transition.IsValid)
            {
                errors.AddRange(transition.Errors.Select(e => $"[Phase {i - 1}->{i}] {e}"));
                continue;
            }
            totalActions += transition.TransitionActionCount;
            totalDonned += transition.LayersDonned;
            totalDoffed += transition.LayersDoffed;
            totalAdjustments += transition.AdjustmentCount;
        }

        return new PlannedOutfitSchedule(
            errors.Count == 0,
            new ReadOnlyCollection<GarmentInstance>(kitGarments.ToList()),
            new ReadOnlyCollection<OutfitState>(phaseStates),
            readOnlyCaps,
            new TransitionPlanSummary(totalActions, totalDonned, totalDoffed, totalAdjustments, maxCarriedCount, maxCarriedMass),
            new ReadOnlyCollection<string>(errors));
    }

    /// <summary>
    /// Validates an explicitly supplied multi-phase OutfitState schedule against StateTransitionValidator
    /// and carried-item / mass limits (#92, #150).
    /// </summary>
    public static PlannedOutfitSchedule ValidateExplicitSchedule(
        ModularGarmentCatalog catalog,
        IReadOnlyList<GarmentInstance> kitGarments,
        IReadOnlyList<OutfitState> phaseStates,
        TransitionPlanningOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(kitGarments);
        ArgumentNullException.ThrowIfNull(phaseStates);
        if (phaseStates.Count == 0)
            throw new ArgumentException("At least one outfit state is required.", nameof(phaseStates));

        var opts = options ?? new TransitionPlanningOptions();
        var capsByInstance = new Dictionary<string, ClothingStateCapabilities>(StringComparer.Ordinal);
        var massByInstance = new Dictionary<string, double>(StringComparer.Ordinal);

        foreach (var g in kitGarments)
        {
            var entry = catalog.GetEntry(g.Variant.ArchetypeId);
            capsByInstance[g.InstanceId] = g.Variant.EffectiveCapabilities ?? entry.Archetype.Capabilities;
            massByInstance[g.InstanceId] = entry.ThermalParameters.GarmentMass.Quantity?.Value ?? 0.0;
        }

        var readOnlyCaps = new ReadOnlyDictionary<string, ClothingStateCapabilities>(capsByInstance);
        var errors = new List<string>();
        int totalActions = 0, totalDonned = 0, totalDoffed = 0, totalAdjustments = 0;
        int maxCarriedCount = 0;
        double maxCarriedMass = 0.0;

        for (int i = 0; i < phaseStates.Count; i++)
        {
            var st = phaseStates[i];
            int carried = st.CarriedInstanceIds.Count;
            double carriedMass = st.CarriedInstanceIds.Sum(id => massByInstance.GetValueOrDefault(id));
            if (carried > maxCarriedCount) maxCarriedCount = carried;
            if (carriedMass > maxCarriedMass) maxCarriedMass = carriedMass;

            if (carried > opts.MaxCarriedItems)
                errors.Add($"[Phase {i}] Carried item count ({carried}) exceeds MaxCarriedItems ({opts.MaxCarriedItems}).");
            if (carriedMass > opts.MaxCarriedMassKg + 1e-9)
                errors.Add($"[Phase {i}] Carried mass ({carriedMass:0.00} kg) exceeds MaxCarriedMassKg ({opts.MaxCarriedMassKg:0.00} kg).");

            var prev = i == 0 ? st : phaseStates[i - 1];
            var check = StateTransitionValidator.ValidateTransition(prev, st, readOnlyCaps);
            if (!check.IsValid)
            {
                errors.AddRange(check.Errors.Select(e => $"[Phase {i}] {e}"));
                continue;
            }
            if (i > 0)
            {
                totalActions += check.TransitionActionCount;
                totalDonned += check.LayersDonned;
                totalDoffed += check.LayersDoffed;
                totalAdjustments += check.AdjustmentCount;
            }
        }

        return new PlannedOutfitSchedule(
            errors.Count == 0,
            new ReadOnlyCollection<GarmentInstance>(kitGarments.ToList()),
            new ReadOnlyCollection<OutfitState>(phaseStates.ToList()),
            readOnlyCaps,
            new TransitionPlanSummary(totalActions, totalDonned, totalDoffed, totalAdjustments, maxCarriedCount, maxCarriedMass),
            new ReadOnlyCollection<string>(errors));
    }

    /// <summary>
    /// Converts a valid PlannedOutfitSchedule into TransientSimulationPhase inputs for CA-05 (#119).
    /// </summary>
    public static IReadOnlyList<TransientSimulationPhase> BuildTransientSimulationPhases(
        ModularGarmentCatalog catalog,
        PlannedOutfitSchedule schedule,
        IReadOnlyList<OptimizationPhaseSpec> phases,
        double timeStepSec,
        out PhysicsApplicabilityStatus worstPhysicsApplicability,
        out IReadOnlyList<string> physicsUnsupportedReasons,
        string? weatherDatasetIdentity = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(phases);
        if (!schedule.IsValid)
            throw new InvalidOperationException($"Cannot build transient simulation phases from invalid schedule: {string.Join("; ", schedule.Errors)}");
        if (schedule.PhaseStates.Count != phases.Count)
            throw new ArgumentException("Schedule phase count must match scenario phase count.");

        var simPhases = new List<TransientSimulationPhase>(phases.Count);
        var worst = PhysicsApplicabilityStatus.ResearchOnly;
        var unsupported = new List<string>();

        for (int i = 0; i < phases.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var ph = phases[i];
            var state = schedule.PhaseStates[i];

            var physics = ClothingPhysicsEngine.Evaluate(catalog, schedule.KitGarments, state, ph.Environment);
            if (physics.Applicability != PhysicsApplicabilityStatus.ResearchOnly)
            {
                worst = PhysicsApplicabilityStatus.Unsupported;
                unsupported.AddRange(physics.UnsupportedReasons.Select(reason => $"Phase '{ph.PhaseId}': {reason}"));
                continue;
            }

            try
            {
                var stepInput = ClothingPhysiologyCoupler.BuildCoupledStepInput(
                    physics, ph.Environment, ph.Activity, timeStepSec: timeStepSec, weatherDatasetIdentity: weatherDatasetIdentity);
                simPhases.Add(new TransientSimulationPhase(ph.PhaseId, ph.DurationSec, stepInput, state));
            }
            catch (ArgumentOutOfRangeException ex)
            {
                worst = PhysicsApplicabilityStatus.Unsupported;
                unsupported.Add($"Physiological solver applicability exceeded in phase '{ph.PhaseId}': {ex.Message}");
            }
        }

        worstPhysicsApplicability = worst;
        physicsUnsupportedReasons = new ReadOnlyCollection<string>(unsupported.Distinct(StringComparer.Ordinal).ToList());
        return new ReadOnlyCollection<TransientSimulationPhase>(simPhases);
    }
}

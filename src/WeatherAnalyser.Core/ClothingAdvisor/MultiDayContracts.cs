using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor;

public enum ExposureEnvironmentKind
{
    Indoor = 0,
    Outdoor = 1,
    TransitMixed = 2
}

public sealed record ScenarioPhase
{
    public string PhaseId { get; }
    public string Label { get; }
    public int DurationMinutes { get; }
    public double ActivityMet { get; }
    public ExposureEnvironmentKind EnvironmentKind { get; }
    public string? WeatherSliceId { get; }

    public ScenarioPhase(
        string phaseId,
        string label,
        int durationMinutes,
        double activityMet,
        ExposureEnvironmentKind environmentKind,
        string? weatherSliceId = null)
    {
        if (string.IsNullOrWhiteSpace(phaseId))
            throw new ArgumentException("PhaseId is required.", nameof(phaseId));
        if (string.IsNullOrWhiteSpace(label))
            throw new ArgumentException("Label is required.", nameof(label));
        if (durationMinutes <= 0)
            throw new ArgumentOutOfRangeException(nameof(durationMinutes), "DurationMinutes must be positive.");
        if (!double.IsFinite(activityMet) || activityMet <= 0.0)
            throw new ArgumentOutOfRangeException(nameof(activityMet), "ActivityMet must be finite and positive.");
        if (!Enum.IsDefined(environmentKind))
            throw new ArgumentOutOfRangeException(nameof(environmentKind));

        PhaseId = phaseId;
        Label = label;
        DurationMinutes = durationMinutes;
        ActivityMet = activityMet;
        EnvironmentKind = environmentKind;
        WeatherSliceId = weatherSliceId;
    }
}

public sealed record DayScenario
{
    public int DayIndex { get; }
    public DateOnly LocalDate { get; }
    public IReadOnlyList<ScenarioPhase> Phases { get; }
    public string? ContextTag { get; }

    public DayScenario(
        int dayIndex,
        DateOnly localDate,
        IReadOnlyList<ScenarioPhase> phases,
        string? contextTag = null)
    {
        if (dayIndex < 0)
            throw new ArgumentOutOfRangeException(nameof(dayIndex), "DayIndex must be non-negative.");
        if (phases is null || phases.Count == 0)
            throw new ArgumentException("DayScenario must contain at least one phase.", nameof(phases));

        var phaseIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in phases)
        {
            if (!phaseIds.Add(p.PhaseId))
                throw new ArgumentException($"Duplicate PhaseId '{p.PhaseId}' in DayScenario {dayIndex}.", nameof(phases));
        }

        DayIndex = dayIndex;
        LocalDate = localDate;
        Phases = new ReadOnlyCollection<ScenarioPhase>(phases.ToList());
        ContextTag = contextTag;
    }

    public int TotalDurationMinutes => Phases.Sum(p => p.DurationMinutes);
}

/// <summary>
/// Pure multi-day scenario contract (#95). Explicitly represents multi-day trips and
/// daily phase sequences without implementing luggage/packing optimization (deferred per design v0.3).
/// </summary>
public sealed record MultiDayPlan
{
    public string PlanId { get; }
    public ClothingAdvisorVersionStamp VersionStamp { get; }
    public IReadOnlyList<DayScenario> Days { get; }
    public IReadOnlyList<GarmentInstance> AvailablePool { get; }

    public MultiDayPlan(
        string planId,
        ClothingAdvisorVersionStamp versionStamp,
        IReadOnlyList<DayScenario> days,
        IReadOnlyList<GarmentInstance> availablePool)
    {
        if (string.IsNullOrWhiteSpace(planId))
            throw new ArgumentException("PlanId is required.", nameof(planId));
        VersionStamp = versionStamp ?? throw new ArgumentNullException(nameof(versionStamp));
        if (days is null || days.Count == 0)
            throw new ArgumentException("MultiDayPlan must include at least one DayScenario.", nameof(days));
        ArgumentNullException.ThrowIfNull(availablePool);

        var seenDays = new HashSet<int>();
        foreach (var day in days)
        {
            if (!seenDays.Add(day.DayIndex))
                throw new ArgumentException($"Duplicate DayIndex {day.DayIndex} in MultiDayPlan '{planId}'.", nameof(days));
        }

        var seenGarments = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in availablePool)
        {
            if (!seenGarments.Add(g.InstanceId))
                throw new ArgumentException($"Duplicate GarmentInstance '{g.InstanceId}' in AvailablePool.", nameof(availablePool));
        }

        PlanId = planId;
        Days = new ReadOnlyCollection<DayScenario>(days.OrderBy(d => d.DayIndex).ToList());
        AvailablePool = new ReadOnlyCollection<GarmentInstance>(availablePool.ToList());
    }
}

public sealed record DayOutfitSchedule
{
    public int DayIndex { get; }
    public IReadOnlyDictionary<string, OutfitState> OutfitStateByPhaseId { get; }

    public DayOutfitSchedule(int dayIndex, IReadOnlyDictionary<string, OutfitState> outfitStateByPhaseId)
    {
        ArgumentNullException.ThrowIfNull(outfitStateByPhaseId);
        DayIndex = dayIndex;
        OutfitStateByPhaseId = new ReadOnlyDictionary<string, OutfitState>(
            new Dictionary<string, OutfitState>(outfitStateByPhaseId, StringComparer.Ordinal));
    }
}

public sealed record MultiDayScheduleValidationResult(
    bool IsValid,
    int TotalTransitionActions,
    IReadOnlyList<string> Errors);

public sealed record MultiDaySchedule
{
    public string PlanId { get; }
    public ClothingAdvisorVersionStamp VersionStamp { get; }
    public IReadOnlyList<DayOutfitSchedule> DaySchedules { get; }

    public MultiDaySchedule(string planId, ClothingAdvisorVersionStamp versionStamp, IReadOnlyList<DayOutfitSchedule> daySchedules)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planId);
        ArgumentNullException.ThrowIfNull(daySchedules);
        PlanId = planId;
        VersionStamp = versionStamp ?? throw new ArgumentNullException(nameof(versionStamp));
        DaySchedules = new ReadOnlyCollection<DayOutfitSchedule>(daySchedules.ToList());
    }

    public MultiDayScheduleValidationResult ValidateAgainst(
        MultiDayPlan plan,
        IReadOnlyDictionary<string, ClothingStateCapabilities> capabilitiesByInstance)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(capabilitiesByInstance);

        var errors = new List<string>();
        int totalTransitions = 0;

        if (!string.Equals(PlanId, plan.PlanId, StringComparison.Ordinal))
            errors.Add($"Schedule PlanId '{PlanId}' does not match plan '{plan.PlanId}'.");
        if (VersionStamp != plan.VersionStamp)
            errors.Add("Schedule version stamp does not match the plan version stamp.");

        var poolIds = plan.AvailablePool.Select(g => g.InstanceId).ToHashSet(StringComparer.Ordinal);
        var planDays = plan.Days.Select(day => day.DayIndex).ToHashSet();
        var byDay = new Dictionary<int, DayOutfitSchedule>();
        foreach (var daySchedule in DaySchedules)
        {
            if (!planDays.Contains(daySchedule.DayIndex))
                errors.Add($"Unexpected DayOutfitSchedule for DayIndex {daySchedule.DayIndex}.");
            else if (!byDay.TryAdd(daySchedule.DayIndex, daySchedule))
                errors.Add($"Duplicate DayOutfitSchedule for DayIndex {daySchedule.DayIndex}.");
        }

        foreach (var day in plan.Days)
        {
            if (!byDay.TryGetValue(day.DayIndex, out var daySched))
            {
                errors.Add($"Missing DayOutfitSchedule for DayIndex {day.DayIndex}.");
                continue;
            }

            var phaseIds = day.Phases.Select(phase => phase.PhaseId).ToHashSet(StringComparer.Ordinal);
            foreach (var id in daySched.OutfitStateByPhaseId.Keys)
            {
                if (!phaseIds.Contains(id))
                    errors.Add($"Day {day.DayIndex}: unexpected OutfitState for phase '{id}'.");
            }

            OutfitState? prevState = null;
            foreach (var phase in day.Phases)
            {
                if (!daySched.OutfitStateByPhaseId.TryGetValue(phase.PhaseId, out var state))
                {
                    errors.Add($"Day {day.DayIndex}: missing OutfitState for phase '{phase.PhaseId}'.");
                    prevState = null;
                    continue;
                }

                var errorsBeforePhase = errors.Count;
                var phaseDescription = $"Day {day.DayIndex} phase '{phase.PhaseId}'";
                foreach (var (instId, garmentState) in state.StatesByInstance)
                {
                    if (!poolIds.Contains(instId))
                        errors.Add($"{phaseDescription}: garment '{instId}' is not in plan AvailablePool.");
                    else if (!capabilitiesByInstance.TryGetValue(instId, out var caps))
                        errors.Add($"{phaseDescription}: missing capabilities for garment '{instId}'.");
                    else
                    {
                        try { garmentState.ValidateAgainst(caps); }
                        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                        {
                            errors.Add($"{phaseDescription}: {ex.Message}");
                        }
                    }
                }
                if (errors.Count != errorsBeforePhase)
                {
                    prevState = null;
                    continue;
                }

                if (prevState is not null)
                {
                    var trans = StateTransitionValidator.ValidateTransition(prevState, state, capabilitiesByInstance);
                    if (!trans.IsValid)
                    {
                        foreach (var err in trans.Errors)
                            errors.Add($"Day {day.DayIndex} transition into '{phase.PhaseId}': {err}");
                    }
                    else
                    {
                        totalTransitions += trans.TransitionActionCount;
                    }
                }

                prevState = state;
            }
        }

        return new MultiDayScheduleValidationResult(
            errors.Count == 0,
            totalTransitions,
            new ReadOnlyCollection<string>(errors));
    }
}

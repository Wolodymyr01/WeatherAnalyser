using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor;

public enum WearStatus
{
    Worn = 0,
    Carried = 1,
    Unavailable = 2
}

public enum ClosureState
{
    NotApplicable = 0,
    Closed = 1,
    PartiallyOpen = 2,
    Open = 3
}

public enum HoodState
{
    NotApplicable = 0,
    Down = 1,
    Up = 2
}

public enum SleeveState
{
    NotApplicable = 0,
    Full = 1,
    Rolled = 2
}

public enum CollarState
{
    NotApplicable = 0,
    Down = 1,
    Up = 2
}

public enum VentState
{
    NotApplicable = 0,
    Closed = 1,
    Open = 2
}

public sealed record GarmentState(
    string InstanceId,
    WearStatus Status,
    ClosureState Closure = ClosureState.NotApplicable,
    HoodState Hood = HoodState.NotApplicable,
    SleeveState Sleeves = SleeveState.NotApplicable,
    CollarState Collar = CollarState.NotApplicable,
    VentState Vents = VentState.NotApplicable)
{
    public void ValidateAgainst(ClothingStateCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        if (string.IsNullOrWhiteSpace(InstanceId))
            throw new ArgumentException("InstanceId is required.", nameof(InstanceId));
        if (!Enum.IsDefined(Status) || !Enum.IsDefined(Closure) || !Enum.IsDefined(Hood)
            || !Enum.IsDefined(Sleeves) || !Enum.IsDefined(Collar) || !Enum.IsDefined(Vents))
            throw new InvalidOperationException($"Garment '{InstanceId}' contains an undefined state.");

        if (Status != WearStatus.Worn)
            return;

        if (!capabilities.HasClosure && Closure != ClosureState.NotApplicable)
            throw new InvalidOperationException($"Garment '{InstanceId}' does not support closure state '{Closure}'.");
        if (!capabilities.HasHood && Hood != HoodState.NotApplicable)
            throw new InvalidOperationException($"Garment '{InstanceId}' does not support hood state '{Hood}'.");
        if (!capabilities.HasRollableSleeves && Sleeves == SleeveState.Rolled)
            throw new InvalidOperationException($"Garment '{InstanceId}' does not support rolled sleeves.");
        if (!capabilities.HasCollar && Collar == CollarState.Up)
            throw new InvalidOperationException($"Garment '{InstanceId}' does not support raised collar.");
        if (!capabilities.HasVents && Vents == VentState.Open)
            throw new InvalidOperationException($"Garment '{InstanceId}' does not support open vents.");
    }
}

public sealed record OutfitState
{
    public IReadOnlyDictionary<string, GarmentState> StatesByInstance { get; }

    public OutfitState(IReadOnlyDictionary<string, GarmentState> statesByInstance)
    {
        ArgumentNullException.ThrowIfNull(statesByInstance);
        var copy = new Dictionary<string, GarmentState>(StringComparer.Ordinal);
        foreach (var (id, state) in statesByInstance)
        {
            if (!string.Equals(id, state.InstanceId, StringComparison.Ordinal))
                throw new ArgumentException($"Dictionary key '{id}' does not match GarmentState.InstanceId '{state.InstanceId}'.");
            copy[id] = state;
        }
        StatesByInstance = new ReadOnlyDictionary<string, GarmentState>(copy);
    }

    public IReadOnlyList<string> WornInstanceIds =>
        StatesByInstance.Values
            .Where(s => s.Status == WearStatus.Worn)
            .Select(s => s.InstanceId)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

    public IReadOnlyList<string> CarriedInstanceIds =>
        StatesByInstance.Values
            .Where(s => s.Status == WearStatus.Carried)
            .Select(s => s.InstanceId)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();
}

public sealed record StateTransitionValidationResult(
    bool IsValid,
    int TransitionActionCount,
    int LayersDonned,
    int LayersDoffed,
    int AdjustmentCount,
    IReadOnlyList<string> Errors);

/// <summary>
/// Validates simple garment state transitions across scenario phases (#92).
/// </summary>
public static class StateTransitionValidator
{
    public static StateTransitionValidationResult ValidateTransition(
        OutfitState from,
        OutfitState to,
        IReadOnlyDictionary<string, ClothingStateCapabilities> capabilitiesByInstance)
    {
        ArgumentNullException.ThrowIfNull(from);
        ArgumentNullException.ThrowIfNull(to);
        ArgumentNullException.ThrowIfNull(capabilitiesByInstance);

        var errors = new List<string>();
        int donned = 0;
        int doffed = 0;
        int adjustments = 0;

        var allIds = from.StatesByInstance.Keys
            .Union(to.StatesByInstance.Keys, StringComparer.Ordinal)
            .OrderBy(id => id, StringComparer.Ordinal);

        foreach (var id in allIds)
        {
            if (!from.StatesByInstance.TryGetValue(id, out var prev) ||
                !to.StatesByInstance.TryGetValue(id, out var next))
            {
                errors.Add($"Garment '{id}' must be present in both source and target outfit states.");
                continue;
            }

            if (!capabilitiesByInstance.TryGetValue(id, out var caps))
            {
                errors.Add($"Missing ClothingStateCapabilities for garment '{id}'.");
                continue;
            }

            try
            {
                prev.ValidateAgainst(caps);
                next.ValidateAgainst(caps);
            }
            catch (InvalidOperationException ex)
            {
                errors.Add(ex.Message);
                continue;
            }

            if (prev.Status == WearStatus.Unavailable && next.Status != WearStatus.Unavailable)
            {
                errors.Add($"Garment '{id}' is Unavailable and cannot transition to '{next.Status}'.");
                continue;
            }

            if (prev.Status != WearStatus.Unavailable && next.Status == WearStatus.Unavailable)
            {
                errors.Add($"Garment '{id}' cannot become Unavailable mid-scenario without an explicit pool change.");
                continue;
            }

            if (prev.Status == WearStatus.Carried && next.Status == WearStatus.Worn)
            {
                if (!caps.IsRemovableInTransit)
                    errors.Add($"Garment '{id}' cannot be donned in transit (IsRemovableInTransit == false).");
                else
                    donned++;
            }
            else if (prev.Status == WearStatus.Worn && next.Status == WearStatus.Carried)
            {
                if (!caps.IsRemovableInTransit)
                    errors.Add($"Garment '{id}' cannot be doffed in transit (IsRemovableInTransit == false).");
                else
                    doffed++;
            }
            else if (prev.Status == WearStatus.Worn && next.Status == WearStatus.Worn)
            {
                if (prev.Closure != next.Closure) adjustments++;
                if (prev.Hood != next.Hood) adjustments++;
                if (prev.Sleeves != next.Sleeves) adjustments++;
                if (prev.Collar != next.Collar) adjustments++;
                if (prev.Vents != next.Vents) adjustments++;
            }
        }

        return new StateTransitionValidationResult(
            errors.Count == 0,
            donned + doffed + adjustments,
            donned,
            doffed,
            adjustments,
            new ReadOnlyCollection<string>(errors));
    }
}

using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal enum AnalysisLoadState
{
    Idle,
    Loading,
    Ready,
    Stale,
    Cancelled,
    Error
}

/// <summary>
/// Immutable snapshot of the shared comparison session state (Issue #48).
/// Callers may safely capture and pass this snapshot to background exports or analytics without UI-thread races.
/// </summary>
internal sealed record AnalysisSessionSnapshot(
    long Revision,
    ArchiveProviderId Provider,
    City[] SelectedCities,
    YearRange RequestedRange,
    YearRange? AvailableRange,
    LocalWindow Window,
    int MonthIndex,
    ClimateCity[] Climate,
    OptionalAnalysis[] Optional,
    AnalysisLoadState LoadState,
    bool IsOfflineRestore,
    string? StatusMessage)
{
    internal static AnalysisSessionSnapshot Empty(ArchiveProviderId provider = ArchiveProviderId.OpenMeteoEra5) => new(
        Revision: 0,
        Provider: provider,
        SelectedCities: [],
        RequestedRange: HistoryLoader.RequestedRange(20, DateTimeOffset.UtcNow),
        AvailableRange: null,
        Window: new LocalWindow(new(17, 0), new(19, 0)),
        MonthIndex: 6,
        Climate: [],
        Optional: [],
        LoadState: AnalysisLoadState.Idle,
        IsOfflineRestore: false,
        StatusMessage: null);
}

/// <summary>
/// Explicit single owner of the shared immutable <see cref="AnalysisSessionSnapshot"/>.
/// Every state transition advances <see cref="AnalysisSessionSnapshot.Revision"/> and clones mutable arrays.
/// </summary>
internal sealed class AnalysisSessionStore : IDisposable
{
    private readonly object gate = new();
    private AnalysisSessionSnapshot current;
    private bool disposed;

    internal AnalysisSessionStore(ArchiveProviderId provider = ArchiveProviderId.OpenMeteoEra5) =>
        current = AnalysisSessionSnapshot.Empty(provider);

    internal event Action<AnalysisSessionSnapshot>? Changed;

    internal AnalysisSessionSnapshot Current
    {
        get { lock (gate) return current; }
    }

    internal long Revision => Current.Revision;

    internal AnalysisSessionSnapshot UpdateSelection(IReadOnlyList<City> cities, ArchiveProviderId? provider = null) =>
        Transition(s => s with
        {
            Provider = provider ?? s.Provider,
            SelectedCities = cities.ToArray(),
            LoadState = s.Climate.Length > 0 ? AnalysisLoadState.Stale : AnalysisLoadState.Idle
        });

    internal AnalysisSessionSnapshot UpdateParameters(YearRange requestedRange, LocalWindow window, int monthIndex) =>
        Transition(s => s with
        {
            RequestedRange = requestedRange,
            Window = window,
            MonthIndex = Math.Clamp(monthIndex, 0, 11),
            LoadState = s.Climate.Length > 0 ? AnalysisLoadState.Stale : s.LoadState
        });

    internal AnalysisSessionSnapshot BeginLoad(string? status = null) =>
        Transition(s => s with { LoadState = AnalysisLoadState.Loading, StatusMessage = status });

    internal AnalysisSessionSnapshot PublishComparison(
        YearRange requested,
        YearRange available,
        LocalWindow window,
        int monthIndex,
        IReadOnlyList<ClimateCity> climate,
        IReadOnlyList<OptionalAnalysis>? optional = null,
        ArchiveProviderId? provider = null,
        string? status = null) =>
        Transition(s => s with
        {
            Provider = provider ?? climate.FirstOrDefault()?.Dataset?.ProviderId ?? s.Provider,
            SelectedCities = climate.Select(c => c.City).ToArray(),
            RequestedRange = requested,
            AvailableRange = available,
            Window = window,
            MonthIndex = Math.Clamp(monthIndex, 0, 11),
            Climate = climate.ToArray(),
            Optional = optional?.ToArray() ?? [],
            LoadState = AnalysisLoadState.Ready,
            IsOfflineRestore = false,
            StatusMessage = status
        });

    internal AnalysisSessionSnapshot RestoreOffline(SavedAnalysis saved) =>
        Transition(s => s with
        {
            Provider = saved.Cities.FirstOrDefault()?.Dataset?.ProviderId ?? s.Provider,
            SelectedCities = saved.Cities.Select(c => c.City).ToArray(),
            RequestedRange = saved.Requested,
            AvailableRange = saved.Available,
            Window = saved.Window,
            MonthIndex = Math.Clamp(saved.Month, 0, 11),
            Climate = saved.Cities.ToArray(),
            Optional = saved.Optional?.ToArray() ?? [],
            LoadState = AnalysisLoadState.Ready,
            IsOfflineRestore = true,
            StatusMessage = null
        });

    internal AnalysisSessionSnapshot MarkCancelled(string? status = null) =>
        Transition(s => s with { LoadState = AnalysisLoadState.Cancelled, StatusMessage = status });

    internal AnalysisSessionSnapshot MarkError(string? status) =>
        Transition(s => s with { LoadState = AnalysisLoadState.Error, StatusMessage = status });

    private AnalysisSessionSnapshot Transition(Func<AnalysisSessionSnapshot, AnalysisSessionSnapshot> update)
    {
        AnalysisSessionSnapshot next;
        Action<AnalysisSessionSnapshot>? listeners;
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(AnalysisSessionStore));
            next = update(current) with { Revision = current.Revision + 1 };
            current = next;
            listeners = Changed;
        }
        listeners?.Invoke(next);
        return next;
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            Changed = null;
        }
    }
}

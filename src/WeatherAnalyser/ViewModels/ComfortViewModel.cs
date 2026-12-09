using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal sealed class ComfortViewModel : ViewModelBase
{
    private readonly LatestRequest request = new();
    private ComfortProfile? profile;
    private ComfortResult? result;
    private ClimateCity[]? baseSnapshot;
    private City[] resultCities = [];
    private bool isBusy;
    private bool isStale;
    private string statusText = "";

    internal ComfortProfile? Profile
    {
        get => profile;
        set
        {
            if (!SetField(ref profile, value)) return;
            request.Cancel();
            if (result is not null) IsStale = true;
        }
    }

    internal ComfortResult? Result => result;
    internal ClimateCity[]? BaseSnapshot => baseSnapshot;
    internal City[] ResultCities => resultCities;
    internal bool IsBusy { get => isBusy; private set => SetField(ref isBusy, value); }
    internal bool IsStale { get => isStale; private set => SetField(ref isStale, value); }
    internal string StatusText { get => statusText; set => SetField(ref statusText, value); }

    internal void Cancel() => request.Cancel();

    internal void ClearResult()
    {
        request.Cancel();
        result = null;
        resultCities = [];
        baseSnapshot = null;
        IsStale = false;
        OnPropertyChanged(nameof(Result));
        OnPropertyChanged(nameof(ResultCities));
        OnPropertyChanged(nameof(BaseSnapshot));
    }

    internal void RestoreOffline(ComfortResult restored, City[] cities, ClimateCity[]? sharedBaseSnapshot = null)
    {
        request.Cancel();
        profile = restored.Profile;
        result = restored;
        resultCities = cities.ToArray();
        baseSnapshot = sharedBaseSnapshot?.ToArray();
        IsStale = false;
        OnPropertyChanged(nameof(Profile));
        OnPropertyChanged(nameof(Result));
        OnPropertyChanged(nameof(BaseSnapshot));
        OnPropertyChanged(nameof(ResultCities));
    }

    internal void Invalidate()
    {
        request.Cancel();
        if (result is not null) IsStale = true;
    }

    internal async Task<bool> RunAsync(
        City[] cities,
        YearRange range,
        ComfortProfile activeProfile,
        ClimateCity[]? sharedBaseSnapshot,
        long capturedRevision,
        Func<long> currentRevision,
        Func<City[], YearRange, ComfortProfile, CancellationToken, Task<ComfortResult>> evaluate)
    {
        if (IsDisposed || cities.Length == 0 || !activeProfile.IsValid()) return false;
        var cityCopy = cities.ToArray();
        var baseCopy = sharedBaseSnapshot?.ToArray();
        using var op = request.Start(LifetimeToken);
        IsBusy = true;
        try
        {
            var computed = await evaluate(cityCopy, range, activeProfile, op.Token);
            if (!request.CanPublish(op) || IsDisposed || currentRevision() != capturedRevision)
                return false;
            result = computed;
            resultCities = cityCopy;
            baseSnapshot = baseCopy;
            IsStale = false;
            OnPropertyChanged(nameof(Result));
            OnPropertyChanged(nameof(BaseSnapshot));
            OnPropertyChanged(nameof(ResultCities));
            return true;
        }
        catch (OperationCanceledException) when (op.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            request.Finish(op);
            if (!IsDisposed) IsBusy = false;
        }
    }

    protected override void DisposeManaged() => request.Cancel();
}

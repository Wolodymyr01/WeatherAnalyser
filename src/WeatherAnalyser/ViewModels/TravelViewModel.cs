using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal sealed class TravelViewModel : ViewModelBase
{
    private readonly LatestRequest request = new();
    private ComfortProfile? profile;
    private ComfortProfile? resultProfile;
    private TravelResult? result;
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
            Invalidate();
        }
    }

    internal ComfortProfile? ResultProfile => resultProfile;
    internal TravelResult? Result => result;
    internal City[] ResultCities => resultCities;
    internal bool IsBusy { get => isBusy; private set => SetField(ref isBusy, value); }
    internal bool IsStale { get => isStale; private set => SetField(ref isStale, value); }
    internal string StatusText { get => statusText; set => SetField(ref statusText, value); }

    internal void Cancel() => request.Cancel();

    internal void Invalidate()
    {
        request.Cancel();
        if (result is not null) IsStale = true;
    }

    internal void ClearResult()
    {
        request.Cancel();
        result = null;
        resultProfile = null;
        resultCities = [];
        IsStale = false;
        OnPropertyChanged(nameof(Result));
        OnPropertyChanged(nameof(ResultProfile));
        OnPropertyChanged(nameof(ResultCities));
    }

    internal async Task<bool> RunAsync(
        City[] cities,
        YearRange startYears,
        ComfortProfile activeProfile,
        TravelSettings settings,
        long capturedRevision,
        Func<long> currentRevision,
        Func<City[], YearRange, ComfortProfile, TravelSettings, CancellationToken, Task<TravelResult>> calculate)
    {
        if (IsDisposed || cities.Length == 0 || !settings.IsValid(activeProfile)) return false;
        var cityCopy = cities.ToArray();
        using var op = request.Start(LifetimeToken);
        IsBusy = true;
        try
        {
            var computed = await calculate(cityCopy, startYears, activeProfile, settings, op.Token);
            if (!request.CanPublish(op) || IsDisposed || currentRevision() != capturedRevision)
                return false;
            result = computed;
            resultProfile = activeProfile;
            resultCities = cityCopy;
            IsStale = false;
            OnPropertyChanged(nameof(Result));
            OnPropertyChanged(nameof(ResultProfile));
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

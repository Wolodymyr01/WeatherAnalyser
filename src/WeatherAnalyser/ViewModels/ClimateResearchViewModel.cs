using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal sealed class ClimateResearchViewModel : ViewModelBase
{
    private readonly LatestRequest request = new();

    internal ExportContext? Result { get; private set; }
    internal bool IsBusy { get; private set; }

    internal void Invalidate()
    {
        request.Cancel();
        Result = null;
    }

    internal async Task<bool> RunAsync(Func<CancellationToken, Task<ExportContext>> calculate)
    {
        if (IsDisposed || IsBusy) return false;
        using var operation = request.Start(LifetimeToken);
        IsBusy = true;
        Result = null;
        try
        {
            var result = await calculate(operation.Token);
            if (!request.CanPublish(operation) || IsDisposed) return false;
            Result = result;
            return true;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            request.Finish(operation);
            IsBusy = false;
        }
    }

    internal void Cancel() => request.Cancel();

    protected override void DisposeManaged() => request.Cancel();
}

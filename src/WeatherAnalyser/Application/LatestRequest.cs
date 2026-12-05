namespace WeatherAnalyser;

/// <summary>Tracks the current operation on the presentation thread. Each caller disposes its own source.</summary>
internal sealed class LatestRequest
{
    private CancellationTokenSource? current;

    internal CancellationTokenSource Start(CancellationToken lifetime)
    {
        Cancel();
        current = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        return current;
    }

    internal void Cancel() => current?.Cancel();

    internal bool CanPublish(CancellationTokenSource request) =>
        ReferenceEquals(current, request) && !request.IsCancellationRequested;

    internal void Finish(CancellationTokenSource request)
    {
        if (ReferenceEquals(current, request)) current = null;
    }
}

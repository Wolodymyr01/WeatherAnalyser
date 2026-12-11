using System.Collections.ObjectModel;
using System.Diagnostics;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physiology;

public sealed record PhysiologyJobRequest(
    string JobId,
    IReadOnlyList<TransientSimulationPhase> Phases,
    AnthropometryProfile? Anthropometry = null,
    TransientSimulationPhase? PreConditioningPhase = null,
    bool RecordTrajectory = false,
    IReadOnlyDictionary<string, ClothingStateCapabilities>? CapabilitiesByInstance = null);

public sealed record PhysiologyJobOutcome(
    string JobId,
    bool IsSuccess,
    Jos3SimulationResult? Result,
    string? ErrorMessage,
    double ElapsedMs);

public sealed record PhysiologyBatchResult(
    IReadOnlyList<PhysiologyJobOutcome> Outcomes,
    double TotalElapsedMs,
    int SucceededCount,
    int FailedCount);

/// <summary>
/// CA-05.02 (#114): Bounded-concurrency physiology runtime lifecycle manager supporting
/// batching, CancellationToken cancellation, fault isolation, and recovery.
/// </summary>
public sealed class BoundedPhysiologyRuntime : IDisposable
{
    private readonly SemaphoreSlim _workerGate;
    private readonly object _lifecycle = new();
    private int _activeBatches;
    private bool _disposed;

    public int MaxWorkers { get; }
    public int MaxBatchSize { get; }

    public BoundedPhysiologyRuntime(int maxWorkers = 4, int maxBatchSize = 512)
    {
        if (maxWorkers <= 0 || maxWorkers > 64)
            throw new ArgumentOutOfRangeException(nameof(maxWorkers), "MaxWorkers must be in [1, 64].");
        if (maxBatchSize <= 0 || maxBatchSize > 10_000)
            throw new ArgumentOutOfRangeException(nameof(maxBatchSize), "MaxBatchSize must be in [1, 10000].");

        MaxWorkers = maxWorkers;
        MaxBatchSize = maxBatchSize;
        _workerGate = new SemaphoreSlim(maxWorkers, maxWorkers);
    }

    public async Task<PhysiologyBatchResult> ExecuteBatchAsync(
        IReadOnlyList<PhysiologyJobRequest> requests,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        if (requests.Count > MaxBatchSize)
            throw new ArgumentOutOfRangeException(nameof(requests), $"Batch size {requests.Count} exceeds MaxBatchSize ({MaxBatchSize}).");

        lock (_lifecycle)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _activeBatches++;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var totalSw = Stopwatch.StartNew();
            var queued = requests.ToArray();
            var outcomes = new PhysiologyJobOutcome[queued.Length];
            int next = -1;
            var workers = new Task[Math.Min(MaxWorkers, queued.Length)];
            for (int i = 0; i < workers.Length; i++)
                workers[i] = Task.Run(RunWorkerAsync, cancellationToken);

            await Task.WhenAll(workers).ConfigureAwait(false);
            int ok = outcomes.Count(o => o.IsSuccess);
            return new PhysiologyBatchResult(
                new ReadOnlyCollection<PhysiologyJobOutcome>(outcomes),
                totalSw.Elapsed.TotalMilliseconds,
                ok,
                outcomes.Length - ok);

            async Task RunWorkerAsync()
            {
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int index = Interlocked.Increment(ref next);
                    if (index >= queued.Length)
                        return;

                    await _workerGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    var req = queued[index];
                    var jobSw = Stopwatch.StartNew();
                    try
                    {
                        var result = TransientSimulationRunner.Run(req.Phases, req.Anthropometry,
                            req.PreConditioningPhase, req.CapabilitiesByInstance, req.RecordTrajectory, cancellationToken);
                        outcomes[index] = new PhysiologyJobOutcome(req.JobId, true, result, null, jobSw.Elapsed.TotalMilliseconds);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        outcomes[index] = new PhysiologyJobOutcome(req.JobId, false, null, ex.Message, jobSw.Elapsed.TotalMilliseconds);
                    }
                    finally
                    {
                        _workerGate.Release();
                    }
                }
            }
        }
        finally
        {
            lock (_lifecycle)
            {
                if (--_activeBatches == 0 && _disposed)
                    _workerGate.Dispose();
            }
        }
    }

    public void Dispose()
    {
        lock (_lifecycle)
        {
            if (_disposed)
                return;
            _disposed = true;
            if (_activeBatches == 0)
                _workerGate.Dispose();
        }
    }
}

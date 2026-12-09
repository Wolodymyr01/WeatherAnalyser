using WeatherAnalyser.Core;

namespace WeatherAnalyser;

internal sealed class RankingsViewModel : ViewModelBase
{
    private readonly LatestRequest request = new();
    private BulkRankingCity[] cities = [];
    private YearRange? range;
    private LocalWindow? window;
    private DateTimeOffset computedUtc;
    private int monthIndex;
    private RankingMetricKind activeMetric = RankingMetricKind.MeanTemp;
    private bool sortAscending;
    private RankingFilterSpec filter = new(null, null, false, null, null);
    private RankingCohortResult? cohort;
    private RankingRow[] allRows = [];
    private RankingRow[] displayedRows = [];
    private int? selectedCityId;
    private bool isBusy;
    private bool isStale;
    private string statusText = "";

    internal bool IsBusy { get => isBusy; private set => SetField(ref isBusy, value); }
    internal bool IsStale { get => isStale; private set => SetField(ref isStale, value); }
    internal string StatusText { get => statusText; private set => SetField(ref statusText, value); }
    internal int? SelectedCityId { get => selectedCityId; set => SetField(ref selectedCityId, value); }
    internal RankingCohortResult? Cohort => cohort;
    internal RankingRow[] AllRows => allRows;
    internal RankingRow[] DisplayedRows => displayedRows;
    internal BulkRankingCity[] Cities => cities;
    internal YearRange? Range => range;
    internal LocalWindow? Window => window;
    internal int MonthIndex => monthIndex;

    internal void Cancel() => request.Cancel();

    internal void Clear()
    {
        request.Cancel();
        cities = [];
        range = null;
        window = null;
        IsStale = false;
        ApplyDisplay(monthIndex, activeMetric, sortAscending, filter);
    }

    internal void MarkStale()
    {
        request.Cancel();
        if (cities.Length > 0) IsStale = true;
    }

    internal async Task<bool> RunAsync(
        IReadOnlyList<City> cachedCities,
        YearRange requestedRange,
        LocalWindow requestedWindow,
        int requestedMonthIndex,
        Func<IReadOnlyList<City>, YearRange, LocalWindow, IProgress<int>?, CancellationToken, Task<BulkRankingCity[]>> compute,
        IProgress<int>? progress = null)
    {
        if (IsDisposed || cachedCities.Count == 0) return false;
        using var op = request.Start(LifetimeToken);
        IsBusy = true;
        try
        {
            var results = await compute(cachedCities, requestedRange, requestedWindow, progress, op.Token);
            if (!request.CanPublish(op) || IsDisposed) return false;
            cities = results.ToArray();
            range = requestedRange;
            window = requestedWindow;
            monthIndex = Math.Clamp(requestedMonthIndex, 0, 11);
            computedUtc = DateTimeOffset.UtcNow;
            IsStale = false;
            ApplyDisplay(monthIndex, activeMetric, sortAscending, filter);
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

    internal RankingCohortResult? ApplyDisplay(
        int targetMonthIndex,
        RankingMetricKind metric,
        bool ascending,
        RankingFilterSpec activeFilter)
    {
        monthIndex = Math.Clamp(targetMonthIndex, 0, 11);
        activeMetric = metric;
        sortAscending = ascending;
        filter = activeFilter;
        if (cities.Length == 0)
        {
            cohort = null;
            allRows = [];
            displayedRows = [];
            return null;
        }

        cohort = RankingEngine.EvaluateCohort(cities, monthIndex, metric, ascending);
        allRows = cohort.Cities.Select(RankingRow.FromEvaluated).ToArray();
        var fieldName = MetricFieldName(metric);
        displayedRows = allRows
            .Where(row => activeFilter.Matches(row.City, row.Country, row.IsComplete, row.MetricValue(fieldName)))
            .ToArray();
        if (selectedCityId is int sid && !displayedRows.Any(row => row.CityId == sid))
            SelectedCityId = null;
        OnPropertyChanged(nameof(Cohort));
        OnPropertyChanged(nameof(AllRows));
        OnPropertyChanged(nameof(DisplayedRows));
        return cohort;
    }

    internal RankingSnapshot? CaptureSnapshot()
    {
        if (cities.Length == 0 || range is not { } r || window is not { } w) return null;
        return new RankingSnapshot(
            r,
            w,
            monthIndex,
            MetricFieldName(activeMetric),
            sortAscending,
            filter,
            isStale,
            cities.ToArray(),
            computedUtc);
    }

    internal static string MetricFieldName(RankingMetricKind metric) => metric switch
    {
        RankingMetricKind.MinTemp => nameof(RankingRow.MinTemp),
        RankingMetricKind.MaxTemp => nameof(RankingRow.MaxTemp),
        RankingMetricKind.TempSpread => nameof(RankingRow.TempSpread),
        RankingMetricKind.Rain => nameof(RankingRow.Rain),
        RankingMetricKind.Snow => nameof(RankingRow.Snow),
        RankingMetricKind.Clear => nameof(RankingRow.Clear),
        _ => nameof(RankingRow.MeanTemp)
    };

    protected override void DisposeManaged() => request.Cancel();
}

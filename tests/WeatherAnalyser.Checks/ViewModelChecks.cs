using WeatherAnalyser;
using WeatherAnalyser.Core;

internal static partial class Program
{
    private static async Task ViewModelAndSessionChecks()
    {
        // 1. AnalysisSessionStore: immutable snapshots, monotonic revisions, offline restore, and disposal
        using (var store = new AnalysisSessionStore(ArchiveProviderId.OpenMeteoEra5))
        {
            var snapshots = new List<AnalysisSessionSnapshot>();
            store.Changed += snapshots.Add;

            var initial = store.Current;
            Equal(0L, initial.Revision, "Initial session revision is 0");
            Equal(AnalysisLoadState.Idle, initial.LoadState, "Initial session state is Idle");

            var list = new List<City> { Warsaw };
            var s1 = store.UpdateSelection(list);
            list.Add(Lisbon); // Mutate caller list to prove snapshot isolation
            Equal(1L, s1.Revision, "Selection update advances revision");
            Equal(1, s1.SelectedCities.Length, "Session snapshot isolates caller list mutations");

            var range = new YearRange(2025, 2025);
            var window = new LocalWindow(new(17, 0), new(19, 0));
            var climate = ClimateAnalysis.Calculate(Fixture(Warsaw, range), range, window);
            var s2 = store.PublishComparison(range, range, window, 6, [climate]);
            Equal(AnalysisLoadState.Ready, s2.LoadState, "Published comparison marks state Ready");
            Equal(false, s2.IsOfflineRestore, "Live/cached comparison is not offline restore");

            // Rapid selection change marks existing comparison Stale
            var s3 = store.UpdateSelection([Warsaw, Lisbon]);
            Equal(AnalysisLoadState.Stale, s3.LoadState, "Selection change after Ready marks state Stale");
            Equal(3, snapshots.Count, "All state transitions notify subscribers");

            // Offline restore
            var saved = new SavedAnalysis(range, range, window, [climate], 6, Warsaw.Id, 20,
                TemperatureMeasure.Mean, TemperatureMeasure.Mean, TemperatureMeasure.Mean, 0, 0, 35);
            var s4 = store.RestoreOffline(saved);
            Equal(true, s4.IsOfflineRestore, "Offline restore sets IsOfflineRestore");
            Equal(AnalysisLoadState.Ready, s4.LoadState, "Offline restore marks state Ready");
        }

        // Disposed store rejects further mutations cleanly
        var disposedStore = new AnalysisSessionStore();
        disposedStore.Dispose();
        var storeDisposedRejected = false;
        try { disposedStore.UpdateSelection([Warsaw]); }
        catch (ObjectDisposedException) { storeDisposedRejected = true; }
        True(storeDisposedRejected, "Disposed AnalysisSessionStore rejects further transitions");

        // 2. RankingsViewModel: rapid overlapping requests cancel stale response, preserve valid snapshot, and dispose cleanly
        var range25 = new YearRange(2025, 2025);
        var win17 = new LocalWindow(new(17, 0), new(19, 0));
        var warsawClimate = ClimateAnalysis.Calculate(Fixture(Warsaw, range25, _ => new Hour(20f, 0f, 0f, 0f, 0)), range25, win17);
        var lisbonClimate = ClimateAnalysis.Calculate(Fixture(Lisbon, range25, _ => new Hour(27f, 0f, 0f, 0f, 0)), range25, win17);
        var warsawBulk = new BulkRankingCity(Warsaw, true, warsawClimate.Months.Select(MonthlyRankingAggregate.From).ToArray(),
            warsawClimate.Dataset, FromCache: false, "fp-warsaw");
        var lisbonBulk = new BulkRankingCity(Lisbon, true, lisbonClimate.Months.Select(MonthlyRankingAggregate.From).ToArray(),
            lisbonClimate.Dataset, FromCache: false, "fp-lisbon");

        using (var vm = new RankingsViewModel())
        {
            var slowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var slowRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var slowTask = vm.RunAsync([Warsaw], range25, win17, 6, async (_, _, _, _, token) =>
            {
                slowStarted.TrySetResult();
                await slowRelease.Task;
                token.ThrowIfCancellationRequested();
                return [warsawBulk];
            });
            await slowStarted.Task;

            // Start newer request while first is still in flight -> cancels slowTask and publishes newer result
            var fastPublished = await vm.RunAsync([Warsaw, Lisbon], range25, win17, 6,
                (_, _, _, _, _) => Task.FromResult(new[] { warsawBulk, lisbonBulk }));
            slowRelease.TrySetResult();
            var slowPublished = await slowTask;

            True(fastPublished, "Newer ranking request publishes");
            True(!slowPublished, "Superseded slow ranking request does not publish stale result");
            Equal(2, vm.DisplayedRows.Length, "Displayed rows reflect newer request only");
            Equal(Lisbon.Id, vm.DisplayedRows[0].CityId, "Lisbon ranks #1 in newer cohort");

            // MarkStale preserves valid snapshot while flagging stale
            vm.MarkStale();
            True(vm.IsStale, "MarkStale flags RankingsViewModel stale");
            var snap = vm.CaptureSnapshot();
            True(snap is not null && snap.IsStale && snap.Cities.Length == 2,
                "CaptureSnapshot preserves valid cities and stale flag");
        }

        // Disposal cancels in-flight ranking operation
        var disposedRankVm = new RankingsViewModel();
        var disposedStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedCancel = false;
        var inflightRank = disposedRankVm.RunAsync([Warsaw], range25, win17, 6, async (_, _, _, _, token) =>
        {
            disposedStarted.TrySetResult();
            try { await Task.Delay(5000, token); }
            catch (OperationCanceledException) { observedCancel = true; throw; }
            return [warsawBulk];
        });
        await disposedStarted.Task;
        disposedRankVm.Dispose();
        var publishedAfterDispose = await inflightRank;
        True(observedCancel && !publishedAfterDispose, "Disposing RankingsViewModel cancels in-flight work and does not publish");

        // 3. TravelViewModel: stale session revision rejects obsolete result
        var profile = new ComfortProfile(
            Guid.Parse("11111111-1111-1111-1111-111111111111"),
            "Warm Evening", win17, ComfortWindowMode.EveryHour, 100,
            [new ComfortLevel(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Ideal",
                [new ComfortClause([new ComfortRule(ComfortVariable.Temperature, 18, 26)])])]);
        var travelSettings = new TravelSettings(7, new(2025, 6, 1), new(2025, 6, 15), 1, 5);
        using (var travelVm = new TravelViewModel())
        {
            long revision = 1;
            var staleAccepted = await travelVm.RunAsync([Warsaw], range25, profile, travelSettings,
                capturedRevision: 1,
                currentRevision: () => revision,
                calculate: (_, _, _, _, _) =>
                {
                    revision = 2; // Simulate city/period change mid-flight
                    return Task.FromResult(new TravelResult(range25, travelSettings, []));
                });
            True(!staleAccepted && travelVm.Result is null, "TravelViewModel discards result when session revision changed mid-flight");

            var freshAccepted = await travelVm.RunAsync([Warsaw], range25, profile, travelSettings,
                capturedRevision: 2,
                currentRevision: () => revision,
                calculate: (_, _, _, _, _) => Task.FromResult(new TravelResult(range25, travelSettings, [])));
            True(freshAccepted && travelVm.Result is not null && !travelVm.IsStale,
                "TravelViewModel publishes matching-revision result");
            travelVm.Invalidate();
            True(travelVm.IsStale, "TravelViewModel.Invalidate marks existing result stale");
        }

        // 4. ComfortViewModel: offline restore + stale rejection + AsyncRelayCommand non-reentrancy
        using (var comfortVm = new ComfortViewModel())
        {
            var offlineComfort = new ComfortResult(profile, range25, []);
            comfortVm.RestoreOffline(offlineComfort, [Warsaw], [warsawClimate]);
            True(comfortVm.Result is not null && !comfortVm.IsStale && comfortVm.BaseSnapshot?.Length == 1,
                "ComfortViewModel restores offline comfort result and base snapshot");

            var cmdGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var invocations = 0;
            var cmd = new AsyncRelayCommand(async () =>
            {
                Interlocked.Increment(ref invocations);
                await cmdGate.Task;
            });
            var firstRun = cmd.ExecuteAsync();
            True(cmd.IsRunning && !cmd.CanExecute(null), "AsyncRelayCommand disables re-entrant execution while running");
            await cmd.ExecuteAsync(); // Should be ignored while running
            cmdGate.TrySetResult();
            await firstRun;
            Equal(1, invocations, "AsyncRelayCommand ran exactly once despite re-entrant trigger");
            True(!cmd.IsRunning && cmd.CanExecute(null), "AsyncRelayCommand re-enables after completion");
        }

        // 5. #57 NavigationCatalog: task-oriented mapping & extensible slot registration
        var nav = NavigationCatalog.CreateDefault();
        foreach (var task in Enum.GetValues<NavigationTask>())
            True(nav.SlotsForTask(task).Length >= 1, $"Navigation task '{task}' has at least one active slot");
        Equal(NavigationTask.Overview, nav.TaskForTab("TemperatureTab"), "TemperatureTab maps to Overview task");
        Equal(NavigationTask.Compare, nav.TaskForTab("StatisticsTab"), "StatisticsTab maps to Compare task");
        Equal(NavigationTask.Explore, nav.TaskForTab("RankingsTab"), "RankingsTab maps to Explore task");
        Equal(NavigationTask.Plan, nav.TaskForTab("TravelComfortTab"), "TravelComfortTab maps to Plan task");
        Equal(NavigationTask.Research, nav.TaskForTab("HelpTab"), "HelpTab maps to Research task");
        True(nav.SlotsForTask(NavigationTask.Compare).Any(s => s.Id == "compare.stability" && s.ExporterViewId == "stability"),
            "Stability has a task destination without adding a top-level tab");
    }
}

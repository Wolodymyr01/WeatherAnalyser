namespace WeatherAnalyser;

internal enum NavigationTask
{
    Overview,
    Compare,
    Explore,
    Plan,
    Research
}

/// <summary>
/// Declarative navigation slot belonging to a user task (Issue #57).
/// Future modules (#52, #58-#61) register into existing task groups instead of expanding top-level tab count.
/// </summary>
internal sealed record NavigationSlot(
    string Id,
    NavigationTask Task,
    string Label,
    string TargetTabName,
    string? SubModeControlName = null,
    string? ExporterViewId = null,
    string? Shortcut = null);

internal sealed class NavigationCatalog
{
    private readonly List<NavigationSlot> slots = [];

    internal static NavigationCatalog Default { get; } = CreateDefault();

    internal static NavigationCatalog CreateDefault()
    {
        var catalog = new NavigationCatalog();
        // Overview
        catalog.Register(new("overview.temperature", NavigationTask.Overview, "Temperature", "TemperatureTab", ExporterViewId: "temperature", Shortcut: "Ctrl+1"));
        catalog.Register(new("overview.precipitation", NavigationTask.Overview, "Precipitation & Sky", "PrecipitationTab", ExporterViewId: "optional"));
        catalog.Register(new("overview.passport", NavigationTask.Overview, "Climate passport", "RankingsTab", "ClimateResearchMode", "passport"));
        // Compare
        catalog.Register(new("compare.risk", NavigationTask.Compare, "Risk & Extremes", "RiskTab", ExporterViewId: "extremes"));
        catalog.Register(new("compare.statistics", NavigationTask.Compare, "Statistics & Trends", "StatisticsTab", ExporterViewId: "trends", Shortcut: "Ctrl+2"));
        catalog.Register(new("compare.provider-diagnostics", NavigationTask.Compare, "Provider comparison", "RankingsTab", "ClimateResearchMode", "provider-diagnostics"));
        catalog.Register(new("compare.stability", NavigationTask.Compare, "Climate stability", "RankingsTab", "ClimateResearchMode", "stability"));
        // Explore
        catalog.Register(new("explore.rankings", NavigationTask.Explore, "Explore & Rank", "RankingsTab", "ExploreMetricsMode", ExporterViewId: "rankings", Shortcut: "Ctrl+3"));
        catalog.Register(new("explore.comfort-rankings", NavigationTask.Explore, "Comfort Rankings", "RankingsTab", "ComfortRankingMode", ExporterViewId: "comfort"));
        catalog.Register(new("explore.analogues", NavigationTask.Explore, "Climate analogues", "RankingsTab", "ClimateResearchMode", "analogues"));
        catalog.Register(new("explore.discovery", NavigationTask.Explore, "Multi-criteria discovery", "RankingsTab", "ClimateResearchMode", "discovery"));
        // Plan
        catalog.Register(new("plan.travel", NavigationTask.Plan, "Travel Planner", "TravelComfortTab", "TravelPlannerMode", ExporterViewId: "travel", Shortcut: "Ctrl+4"));
        catalog.Register(new("plan.comfort", NavigationTask.Plan, "Comfort Profile", "TravelComfortTab", "ComfortComparisonMode", ExporterViewId: "comfort"));
        // Research
        catalog.Register(new("research.help", NavigationTask.Research, "Help & About", "HelpTab", Shortcut: "Ctrl+5"));
        catalog.Register(new("research.whats-new", NavigationTask.Research, "What's New & About", "HelpTab"));
        catalog.Register(new("research.cache", NavigationTask.Research, "Data & cache", "HelpTab"));
        return catalog;
    }

    internal IReadOnlyList<NavigationSlot> All => slots;

    internal void Register(NavigationSlot slot)
    {
        if (slots.Any(existing => string.Equals(existing.Id, slot.Id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Navigation slot '{slot.Id}' is already registered.");
        slots.Add(slot);
    }

    internal NavigationSlot[] SlotsForTask(NavigationTask task) =>
        slots.Where(s => s.Task == task).ToArray();

    internal NavigationTask? TaskForTab(string? tabName) =>
        slots.Where(s => string.Equals(s.TargetTabName, tabName, StringComparison.Ordinal))
            .OrderByDescending(s => s.Shortcut is not null).FirstOrDefault()?.Task;

    internal NavigationSlot? PrimarySlotForTask(NavigationTask task) =>
        slots.FirstOrDefault(s => s.Task == task && s.Shortcut is not null) ?? slots.FirstOrDefault(s => s.Task == task);
}

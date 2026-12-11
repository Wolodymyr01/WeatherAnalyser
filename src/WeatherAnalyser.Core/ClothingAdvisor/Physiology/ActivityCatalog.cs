using System.Collections.ObjectModel;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;

namespace WeatherAnalyser.Core.ClothingAdvisor.Physiology;

public sealed record ActivityDefinition(
    string Id,
    string DisplayName,
    string ShortDescription,
    double MetabolicRateMet,
    double MetabolicRateWPerM2,
    double PhysicalActivityRatio,
    double NominalWalkingSpeedMs,
    BodyPosture DefaultPosture,
    ParameterProvenance Provenance,
    string? CatalogVersion = null);

/// <summary>
/// CA-05.03 (#115): Versioned ISO 8996-aligned activity and MET catalog (activities-v1)
/// with deterministic phase-transition ramp helpers.
/// </summary>
public sealed class ActivityCatalog
{
    public const string DefaultVersion = "activities-v1";

    private readonly ReadOnlyDictionary<string, ActivityDefinition> _byId;

    public string Version { get; }
    public IReadOnlyList<ActivityDefinition> Activities { get; }

    public static ActivityCatalog DefaultV1 { get; } = CreateDefaultV1();

    public ActivityCatalog(string version, IReadOnlyList<ActivityDefinition> activities)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        ArgumentNullException.ThrowIfNull(activities);

        Version = version;
        var map = new Dictionary<string, ActivityDefinition>(StringComparer.Ordinal);
        foreach (var activity in activities)
        {
            var a = activity with { CatalogVersion = version };
            if (!map.TryAdd(a.Id, a))
                throw new ArgumentException($"Duplicate activity ID '{a.Id}'.", nameof(activities));
            if (!double.IsFinite(a.MetabolicRateMet) || a.MetabolicRateMet < 0.7 || a.MetabolicRateMet > 12.0)
                throw new ArgumentOutOfRangeException(nameof(activities), $"Activity '{a.Id}' MET out of range.");
            if (!double.IsFinite(a.PhysicalActivityRatio) || a.PhysicalActivityRatio < 1.0 || a.PhysicalActivityRatio > 8.0)
                throw new ArgumentOutOfRangeException(nameof(activities), $"Activity '{a.Id}' PAR out of range [1, 8].");
            if (!Enum.IsDefined(a.DefaultPosture) || !double.IsFinite(a.NominalWalkingSpeedMs) || a.NominalWalkingSpeedMs < 0 ||
                !double.IsFinite(a.MetabolicRateWPerM2) || Math.Abs(a.MetabolicRateWPerM2 - a.MetabolicRateMet * SiQuantity.MetToWPerM2) > 1e-6)
                throw new ArgumentException($"Activity '{a.Id}' has inconsistent metabolic units, posture, or speed.", nameof(activities));
        }
        Activities = new ReadOnlyCollection<ActivityDefinition>(map.Values.ToList());
        _byId = new ReadOnlyDictionary<string, ActivityDefinition>(map);
    }

    public ActivityDefinition Get(string id) =>
        _byId.TryGetValue(id, out var a)
            ? a
            : throw new KeyNotFoundException($"Unknown activity ID '{id}'.");

    /// <summary>
    /// Computes a bounded linear PAR transition between two activities over a transition ramp.
    /// </summary>
    public static double InterpolatePar(ActivityDefinition from, ActivityDefinition to, double fraction)
    {
        if (!double.IsFinite(fraction))
            throw new ArgumentOutOfRangeException(nameof(fraction));
        var f = Math.Clamp(fraction, 0.0, 1.0);
        return from.PhysicalActivityRatio + (to.PhysicalActivityRatio - from.PhysicalActivityRatio) * f;
    }

    private static ActivityCatalog CreateDefaultV1()
    {
        static ActivityDefinition Act(string id, string name, string desc, double met, double par, double walkMs, BodyPosture posture)
        {
            var prov = new ParameterProvenance(
                CatalogSourceRegistry.EngineeringBasisSourceId,
                "Engineering activity estimates expressed in ISO 8996:2021 metabolic rate units",
                "docs/clothing-advisor/ca-05-full-thermoregulation.md#activity-catalog",
                "met->W/m2",
                MeasurementScope.Ensemble,
                ProvenanceTier.D,
                new UncertaintyBound(met * SiQuantity.MetToWPerM2 * 0.85, met * SiQuantity.MetToWPerM2 * 1.15, UncertaintyKind.EngineeringSensitivityRange));
            return new ActivityDefinition(id, name, desc, met, met * SiQuantity.MetToWPerM2, par, walkMs, posture, prov);
        }

        return new ActivityCatalog(DefaultVersion,
        [
            Act("act.reclining_rest", "Reclining / Resting", "Quiet reclining rest at basal metabolic level", 0.85, 1.00, 0.0, BodyPosture.Lying),
            Act("act.seated_rest", "Seated Rest", "Quiet sitting at rest", 1.00, 1.10, 0.0, BodyPosture.Sitting),
            Act("act.office_sedentary", "Sedentary Office / Desk", "Light seated desk work or reading", 1.20, 1.25, 0.0, BodyPosture.Sitting),
            Act("act.standing_light", "Standing Light Activity", "Standing, waiting, or light indoor movement", 1.40, 1.45, 0.2, BodyPosture.Standing),
            Act("act.casual_stroll", "Casual Stroll (3 km/h)", "Relaxed level walking outdoors", 2.00, 2.00, 0.83, BodyPosture.Standing),
            Act("act.brisk_walk", "Brisk Walk (5 km/h)", "Steady commuting or fitness walk on level ground", 2.80, 2.60, 1.39, BodyPosture.Standing),
            Act("act.fast_walk", "Fast Walk (6 km/h)", "Energetic brisk walking", 3.60, 3.20, 1.67, BodyPosture.Standing),
            Act("act.hiking_flat", "Trail Hiking (Light Pack)", "Moderate trail walking with light daypack", 4.20, 3.80, 1.25, BodyPosture.Standing),
            Act("act.hiking_uphill", "Uphill Hiking / Steep Climb", "Sustained uphill exertion", 5.50, 4.80, 0.95, BodyPosture.Standing),
            Act("act.commute_cycling", "Commuter Cycling (16 km/h)", "Moderate urban bicycle commuting", 4.50, 4.00, 4.44, BodyPosture.Sitting),
            Act("act.jogging", "Easy Jogging (8 km/h)", "Steady aerobic jogging", 6.50, 5.60, 2.22, BodyPosture.Standing),
            Act("act.running", "Running (10+ km/h)", "High-intensity endurance running", 8.00, 6.80, 2.80, BodyPosture.Standing)
        ]);
    }
}

using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.FastModel;

public enum DatasetPartition
{
    Calibration = 0,
    Holdout = 1,
    TransitionHoldout = 2
}

public sealed record ReferenceOutfitTemplate(
    string OutfitId,
    string Label,
    IReadOnlyList<string> ArchetypeIds);

public sealed record ReferenceWeatherRegime(
    string RegimeId,
    string Label,
    ClothingPhysicsEnvironment Environment);

public sealed record ReferenceSimulationRecord(
    string ScenarioId,
    DatasetPartition Partition,
    string GroupKey,
    string RegimeId,
    string ActivityId,
    string OutfitId,
    double DurationSec,
    FastThermalPhaseInput PhaseInput,
    Jos3SimulationResult FullSimulation,
    ComfortAssessmentReport FullComfort,
    double FullScreeningDiscomfortScore,
    IReadOnlyList<FastThermalPhaseInput>? TransitionPhases = null)
{
    public IReadOnlyList<FastThermalPhaseInput> PhaseInputs => TransitionPhases ?? [PhaseInput];
}

public sealed record ReferenceSimulationDatasetResult(
    string DatasetVersion,
    string DatasetFingerprint,
    ClothingAdvisorVersionStamp VersionStamp,
    IReadOnlyList<ReferenceSimulationRecord> Records,
    int CalibrationCount,
    int HoldoutCount,
    IReadOnlyList<string> Limitations,
    AnthropometryProfile? Anthropometry = null,
    SensationPreferenceInterval? PreferenceTarget = null)
{
    public IReadOnlyList<ReferenceSimulationRecord> CalibrationRecords =>
        Records.Where(r => r.Partition == DatasetPartition.Calibration).ToList();

    public IReadOnlyList<ReferenceSimulationRecord> HoldoutRecords =>
        Records.Where(r => r.Partition == DatasetPartition.Holdout).ToList();

    public IReadOnlyList<ReferenceSimulationRecord> TransitionHoldoutRecords =>
        Records.Where(r => r.Partition == DatasetPartition.TransitionHoldout).ToList();
}

/// <summary>
/// CA-08.02 (#136): Generates a versioned, deterministic reference simulation dataset evaluated
/// with the full CA-04 -> CA-05 (JOS-3) -> CA-06 (Comfort) pipeline, cleanly split into disjoint
/// Calibration and Holdout partitions.
/// </summary>
public static class ReferenceSimulationDataset
{
    public const double DefaultDurationSec = 1800.0; // 30 minutes
    public const double DefaultSimulationDtSec = 60.0;

    public static IReadOnlyList<ReferenceWeatherRegime> DefaultWeatherRegimes { get; } = Array.AsReadOnly<ReferenceWeatherRegime>(
    [
        new("wx.cold_windy", "Cold Windy (-6 C, 5 m/s)",
            new ClothingPhysicsEnvironment(-6.0, -8.0, 70.0, 5.0, 0.0, 0.0, new GroundContactCondition(-4.0, GroundSurfaceType.DryPavement, FootActivityMode.Walking))),
        new("wx.cold_wet", "Cold Wet (2 C, 3 m/s, rain)",
            new ClothingPhysicsEnvironment(2.0, 2.0, 90.0, 3.0, 0.0, 3.0, new GroundContactCondition(2.0, GroundSurfaceType.WetPavement, FootActivityMode.Walking))),
        new("wx.cool_overcast", "Cool Overcast (10 C, 2 m/s)",
            new ClothingPhysicsEnvironment(10.0, 10.0, 65.0, 2.0, 0.0, 0.0, new GroundContactCondition(10.0, GroundSurfaceType.DryPavement, FootActivityMode.Walking))),
        new("wx.mild_sunny", "Mild Sunny (18 C, MRT 26 C)",
            new ClothingPhysicsEnvironment(18.0, 26.0, 50.0, 1.2, 0.0, 0.0, new GroundContactCondition(18.0, GroundSurfaceType.DryPavement, FootActivityMode.Walking))),
        new("wx.warm_humid", "Warm Humid (27 C, 75% RH)",
            new ClothingPhysicsEnvironment(27.0, 31.0, 75.0, 0.8, 0.0, 0.0, new GroundContactCondition(26.0, GroundSurfaceType.DryPavement, FootActivityMode.Walking))),
        new("wx.hot_dry", "Hot Sunny (33 C, MRT 44 C)",
            new ClothingPhysicsEnvironment(33.0, 44.0, 35.0, 1.5, 0.0, 0.0, new GroundContactCondition(35.0, GroundSurfaceType.DryPavement, FootActivityMode.Walking)))
    ]);

    public static IReadOnlyList<ReferenceOutfitTemplate> DefaultOutfits { get; } = Array.AsReadOnly<ReferenceOutfitTemplate>(
    [
        new("outfit.summer_light", "Summer Tee + Shorts + Sneakers",
            ["top.tshirt_crew", "trousers.shorts_casual", "socks.ankle_athletic", "footwear.canvas_sneakers"]),
        new("outfit.casual_mild", "Long-Sleeve Tee + Chinos + Sneakers",
            ["top.long_sleeve_tee", "trousers.chinos", "socks.crew_cotton", "footwear.leather_sneakers"]),
        new("outfit.autumn_layered", "Tee + Sweater + Jeans + Chelsea Boots",
            ["top.tshirt_crew", "mid.sweater_crew_mid", "trousers.jeans_mid", "socks.crew_cotton", "footwear.chelsea_boots"]),
        new("outfit.rain_commute", "Tee + Fleece + Rain Shell + Softshell Pants + Hiking Boots",
            ["top.tshirt_crew", "mid.fleece_micro_100", "outer.rain_shell_3l", "trousers.hiking_softshell", "socks.merino_hiking_heavy", "footwear.hiking_boots_wp"]),
        new("outfit.winter_full", "Thermal Base + Fleece + Parka + Winter Pants + Winter Boots + Beanie + Gloves",
            ["base.thermal_top_mid", "mid.fleece_fullzip_200", "outer.winter_parka_mid", "trousers.fleece_lined_winter", "socks.merino_hiking_heavy", "footwear.winter_boots_mid", "acc.beanie_heavy_wool", "acc.gloves_fleece"]),
        new("outfit.winter_bare_extremities", "Tee + Parka + Jeans + Sneakers (bare hands/head for local cold stress)",
            ["top.tshirt_crew", "outer.winter_parka_mid", "trousers.jeans_mid", "socks.ankle_athletic", "footwear.canvas_sneakers"])
    ]);

    public static IReadOnlyList<string> DefaultActivityIds { get; } = Array.AsReadOnly(
    [
        "act.standing_light",
        "act.brisk_walk"
    ]);

    public static ReferenceSimulationDatasetResult GenerateDefaultV1(
        ModularGarmentCatalog? catalog = null,
        AnthropometryProfile? anthropometry = null,
        SensationPreferenceInterval? preferenceTarget = null,
        double durationSec = DefaultDurationSec,
        double simulationDtSec = DefaultSimulationDtSec,
        CancellationToken cancellationToken = default)
    {
        var cat = catalog ?? DefaultModularCatalog.V1;
        var profile = anthropometry ?? AnthropometryProfile.ReferenceAdultV1;
        var target = preferenceTarget ?? PreferenceIntervalEvaluator.FromPreset(ComfortPreset.Neutral);
        var activities = ActivityCatalog.DefaultV1;

        var records = new List<ReferenceSimulationRecord>();
        var stamp = ClothingAdvisorVersionStamp.DefaultV1(cat.Version, OutfitPhysicsEvaluation.PhysicsVersion, Jos3Solver.CurrentModelVersion);
        // Ensure AnthropometryProfileId reflects supplied profile
        stamp = new ClothingAdvisorVersionStamp(
            stamp.SpecVersion,
            cat.Anatomy.Version,
            stamp.CatalogVersion,
            stamp.PhysicsVersion,
            stamp.PhysiologyModelVersion,
            stamp.GarmentSourceRegistryVersion,
            profile.ProfileId,
            FastModelVersions.ReferenceDatasetVersion,
            stamp.AvailabilityProfileVersion);

        // Deterministic disjoint partition by (Regime, Activity) group so every holdout group contains
        // a complete set of outfits for unbiased candidate-recall evaluation!
        // Calibration groups (7): cold_windy/standing, cold_wet/walk, cool_overcast/standing, mild_sunny/walk,
        //                         warm_humid/standing, hot_dry/walk, cool_overcast/walk
        // Holdout groups (5):     cold_windy/walk, cold_wet/standing, mild_sunny/standing, warm_humid/walk, hot_dry/standing
        var holdoutGroups = new HashSet<string>(StringComparer.Ordinal)
        {
            "wx.cold_windy|act.brisk_walk",
            "wx.cold_wet|act.standing_light",
            "wx.mild_sunny|act.standing_light",
            "wx.warm_humid|act.brisk_walk",
            "wx.hot_dry|act.standing_light"
        };

        foreach (var regime in DefaultWeatherRegimes)
        {
            foreach (var actId in DefaultActivityIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var activity = activities.Get(actId);
                var groupKey = $"{regime.RegimeId}|{actId}";
                var partition = holdoutGroups.Contains(groupKey) ? DatasetPartition.Holdout : DatasetPartition.Calibration;

                var env = regime.Environment with { WalkingSpeedMs = activity.NominalWalkingSpeedMs };

                foreach (var outfit in DefaultOutfits)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var garments = ResolveOutfit(cat, outfit);
                    var scenarioId = $"{regime.RegimeId}__{actId}__{outfit.OutfitId}";
                    AddScenario(scenarioId, groupKey, partition, regime.RegimeId, actId, outfit.OutfitId, garments,
                        [("exposure", durationSec, env, activity)]);
                }
            }
        }

        // Keep transition and asymmetry diagnostics out of both affine fitting and the steady-exposure holdout.
        var indoor = new ClothingPhysicsEnvironment(22, 22, 50, 0.1);
        var desk = activities.Get("act.office_sedentary");
        var walking = activities.Get("act.brisk_walk");
        var oneGlove = VariantGeometryResolver.TryResolve(cat, "acc.gloves_knit_wool", asymmetricSideOverride: BodySide.Right).Variant;
        if (oneGlove is not null)
        {
            foreach (var template in DefaultOutfits.Take(4))
            {
                var glovesSlot = cat.GetEntry(oneGlove.ArchetypeId).Archetype.DefaultSlot;
                var garments = ResolveOutfit(cat, template).Append(new GarmentInstance("ref-right-glove", oneGlove, glovesSlot)).ToArray();
                var outdoor = DefaultWeatherRegimes[0].Environment with { WalkingSpeedMs = walking.NominalWalkingSpeedMs };
                AddScenario($"transition__{template.OutfitId}", "transition|cold-commute", DatasetPartition.TransitionHoldout,
                    "wx.indoor_outdoor", walking.Id, template.OutfitId, garments,
                    [("indoors", durationSec / 3, indoor, desk), ("commute", durationSec, outdoor, walking),
                     ("recovery", durationSec / 2, indoor, desk)]);
            }
        }

        var hashBytes = SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            Schema = FastModelVersions.ReferenceDatasetVersion,
            Versions = stamp,
            Materials = cat.Materials.Version,
            Comfort = ComfortAssessmentReport.CurrentVersion,
            ActivityCatalog = activities.Version,
            Profile = profile,
            Target = target,
            Dt = simulationDtSec,
            Records = records.Select(r => new
            {
                r.ScenarioId, r.Partition, r.GroupKey, r.OutfitId,
                Phases = r.PhaseInputs.Select(p => new
                {
                    p.PhaseId, p.DurationSec, p.Environment, p.Activity,
                    Segments = p.Physics.Segments.OrderBy(s => s.Key).Select(s => s.Value)
                }),
                FinalCore = r.FullSimulation.FinalStep.TCentralBloodC,
                FinalSkin = r.FullSimulation.FinalStep.TSkinBySegmentC.OrderBy(s => s.Key),
                FinalWettedness = r.FullSimulation.FinalStep.WetMean,
                FinalSensation = r.FullComfort.FinalGlobalComfort?.OverallSensation,
                r.FullComfort.Duration, r.FullComfort.Risk.PolicyVersion, r.FullScreeningDiscomfortScore
            })
        }));
        var fingerprint = Convert.ToHexString(hashBytes);

        var calCount = records.Count(r => r.Partition == DatasetPartition.Calibration);
        var holdCount = records.Count(r => r.Partition == DatasetPartition.Holdout);

        var limitations = new List<string>
        {
            "Reference dataset uses deterministic synthetic weather/activity/outfit scenarios evaluated by JOS-3 (research-only), not independent human chamber measurements.",
            "The steady-exposure holdout uses disjoint (weather regime, activity) groups. An additional holdout covers a staged commute with asymmetric clothing."
        };

        return new ReferenceSimulationDatasetResult(
            FastModelVersions.ReferenceDatasetVersion,
            fingerprint,
            stamp,
            new ReadOnlyCollection<ReferenceSimulationRecord>(records),
            calCount,
            holdCount,
            new ReadOnlyCollection<string>(limitations),
            profile,
            target);

        void AddScenario(string scenarioId, string group, DatasetPartition partition, string regimeId, string activityId,
            string outfitId, IReadOnlyList<GarmentInstance> garments,
            IReadOnlyList<(string Id, double Seconds, ClothingPhysicsEnvironment Environment, ActivityDefinition Activity)> boundaries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var phases = boundaries.Select(b => new FastThermalPhaseInput(b.Id, b.Seconds,
                ClothingPhysicsEngine.Evaluate(cat, garments, null, b.Environment), b.Environment, b.Activity)).ToArray();
            if (phases.Any(p => p.Physics.Applicability != PhysicsApplicabilityStatus.ResearchOnly))
                return;
            var simulation = TransientSimulationRunner.Run(phases.Select(p => new TransientSimulationPhase(p.PhaseId, p.DurationSec,
                ClothingPhysiologyCoupler.BuildCoupledStepInput(p.Physics, p.Environment, p.Activity, simulationDtSec,
                    weatherDatasetIdentity: FastModelVersions.ReferenceDatasetVersion))).ToArray(),
                profile, cancellationToken: cancellationToken);
            var report = ComfortAssessmentEngine.Evaluate(simulation, target);
            var score = FastSegmentedEstimator.ComputeScreeningDiscomfortScore(report);
            if (double.IsFinite(score))
                records.Add(new ReferenceSimulationRecord(scenarioId, partition, group, regimeId, activityId, outfitId,
                    simulation.TotalDurationSec, phases[0], simulation, report, score, phases.Length > 1 ? Array.AsReadOnly(phases) : null));
        }
    }

    public static IReadOnlyList<GarmentInstance> ResolveOutfit(ModularGarmentCatalog catalog, ReferenceOutfitTemplate template)
    {
        var list = new List<GarmentInstance>(template.ArchetypeIds.Count);
        for (var i = 0; i < template.ArchetypeIds.Count; i++)
        {
            var archId = template.ArchetypeIds[i];
            var entry = catalog.GetEntry(archId);
            var resolved = VariantGeometryResolver.TryResolve(catalog, archId);
            if (!resolved.IsValid || resolved.Variant is null)
                throw new InvalidOperationException($"Failed to resolve '{archId}' in '{template.OutfitId}': {string.Join(", ", resolved.Failures)}");
            list.Add(new GarmentInstance($"{template.OutfitId}.{i}", resolved.Variant, entry.Archetype.DefaultSlot, i));
        }
        return list;
    }
}

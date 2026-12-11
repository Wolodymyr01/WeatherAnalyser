using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using WeatherAnalyser.Core.ClothingAdvisor.Catalog;
using WeatherAnalyser.Core.ClothingAdvisor.Comfort;
using WeatherAnalyser.Core.ClothingAdvisor.Physics;
using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.FastModel;

public sealed record FastCacheStatistics(
    string CacheVersion,
    int MaxEntries,
    int CurrentCount,
    long Hits,
    long Misses,
    long Evictions)
{
    public double HitRate => Hits + Misses > 0 ? (double)Hits / (Hits + Misses) : 0.0;
}

/// <summary>
/// CA-08.04 (#138): Deterministic, version-keyed SHA-256 cache key covering all version stamps (#94),
/// estimator/calibration versions, anthropometry, garment composition &amp; states, phase environments,
/// activities, and preference interval.
/// </summary>
public static class FastCacheKey
{
    public static string Compute(
        ClothingAdvisorVersionStamp versionStamp,
        string estimatorVersion,
        FastCalibrationParameters calibration,
        AnthropometryProfile anthropometry,
        SensationPreferenceInterval preferenceTarget,
        IReadOnlyList<GarmentInstance> garments,
        OutfitState? outfitState,
        IReadOnlyList<FastThermalPhaseInput> phases,
        ModularGarmentCatalog catalog,
        IReadOnlyList<OutfitState>? phaseStates = null)
    {
        ArgumentNullException.ThrowIfNull(versionStamp);
        ArgumentException.ThrowIfNullOrWhiteSpace(estimatorVersion);
        ArgumentNullException.ThrowIfNull(calibration);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(anthropometry);
        ArgumentNullException.ThrowIfNull(preferenceTarget);
        ArgumentNullException.ThrowIfNull(garments);
        ArgumentNullException.ThrowIfNull(phases);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        // 1. All version stamps (any version bump immediately invalidates cache)
        AppendString(hash, FastModelVersions.CacheVersion);
        AppendString(hash, versionStamp.SpecVersion);
        AppendString(hash, versionStamp.AnatomyVersion);
        AppendString(hash, versionStamp.CatalogVersion);
        AppendString(hash, versionStamp.PhysicsVersion);
        AppendString(hash, versionStamp.PhysiologyModelVersion);
        AppendString(hash, versionStamp.GarmentSourceRegistryVersion);
        AppendString(hash, versionStamp.AnthropometryProfileId);
        AppendString(hash, versionStamp.WeatherDatasetIdentity ?? string.Empty);
        AppendString(hash, versionStamp.AvailabilityProfileVersion ?? string.Empty);
        AppendString(hash, estimatorVersion);
        AppendString(hash, catalog.Version);
        AppendString(hash, catalog.Materials.Version);
        AppendString(hash, catalog.Anatomy.Version);
        AppendString(hash, calibration.CalibrationVersion);
        AppendString(hash, calibration.ReferenceDatasetVersion);
        AppendDouble(hash, calibration.PruningSafetyMargin);
        foreach (var group in Enum.GetValues<FastSegmentGroup>())
            AppendCorrection(hash, calibration.SkinCorrectionsByGroup[group]);
        AppendCorrection(hash, calibration.CoreCorrection);
        AppendCorrection(hash, calibration.WettednessCorrection);

        // 2. Anthropometry numeric values
        AppendString(hash, anthropometry.ProfileId);
        AppendDouble(hash, anthropometry.HeightM);
        AppendDouble(hash, anthropometry.WeightKg);
        AppendDouble(hash, anthropometry.BodyFatPct);
        AppendInt32(hash, anthropometry.AgeYears);
        AppendInt32(hash, (int)anthropometry.Sex);
        AppendDouble(hash, anthropometry.CardiacIndexLPerMinM2);
        AppendInt32(hash, (int)anthropometry.BsaEquation);
        AppendInt32(hash, (int)anthropometry.BmrEquation);

        // 3. Preference interval
        AppendInt32(hash, (int)preferenceTarget.Preset);
        AppendString(hash, preferenceTarget.Label);
        AppendDouble(hash, preferenceTarget.MinSensation);
        AppendDouble(hash, preferenceTarget.MaxSensation);
        AppendDouble(hash, preferenceTarget.ColdDeviationWeight);
        AppendDouble(hash, preferenceTarget.WarmDeviationWeight);
        AppendDouble(hash, preferenceTarget.MaxAllowedLocalDeviation);

        // 4. Canonical sorted garment composition + states
        var sortedGarments = garments
            .OrderBy(g => g.Slot)
            .ThenBy(g => g.LayerRank)
            .ThenBy(g => g.Variant.ArchetypeId, StringComparer.Ordinal)
            .ThenBy(g => g.Variant.AssemblyId ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(g => g.InstanceId, StringComparer.Ordinal)
            .ToArray();

        AppendInt32(hash, sortedGarments.Length);
        foreach (var g in sortedGarments)
        {
            AppendString(hash, g.Variant.ArchetypeId);
            AppendString(hash, g.InstanceId);
            AppendString(hash, g.Variant.CanonicalKey);
            AppendString(hash, g.Variant.CatalogVersion ?? string.Empty);
            AppendString(hash, g.Variant.AssemblyId ?? string.Empty);
            if (g.Variant.EffectiveCapabilities is { } caps)
            {
                AppendInt32(hash, 1);
                AppendInt32(hash, caps.HasClosure ? 1 : 0);
                AppendInt32(hash, caps.HasHood ? 1 : 0);
                AppendInt32(hash, caps.HasRollableSleeves ? 1 : 0);
                AppendInt32(hash, caps.HasCollar ? 1 : 0);
                AppendInt32(hash, caps.HasVents ? 1 : 0);
                AppendInt32(hash, caps.IsRemovableInTransit ? 1 : 0);
            }
            else
                AppendInt32(hash, 0);
            AppendInt32(hash, g.Variant.EffectiveCoverage.CoverageBySubzone.Count);
            foreach (var (zone, fraction) in g.Variant.EffectiveCoverage.CoverageBySubzone.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                AppendString(hash, zone);
                AppendDouble(hash, fraction);
            }
            AppendInt32(hash, (int)g.Slot);
            AppendInt32(hash, g.LayerRank);
        }

        // 5. Phase sequence (exact inputs, including values near applicability boundaries)
        AppendInt32(hash, phases.Count);
        if (phaseStates is not null && phaseStates.Count != phases.Count)
            throw new ArgumentException("Outfit states must align with phases.", nameof(phaseStates));
        for (int i = 0; i < phases.Count; i++)
        {
            var p = phases[i];
            AppendState(phaseStates is null ? outfitState : phaseStates[i]);
            AppendString(hash, p.PhaseId);
            AppendDouble(hash, p.DurationSec);
            AppendString(hash, p.Activity.Id);
            AppendString(hash, p.Activity.CatalogVersion ?? string.Empty);
            AppendDouble(hash, p.Activity.PhysicalActivityRatio);
            AppendDouble(hash, p.Activity.NominalWalkingSpeedMs);
            AppendInt32(hash, (int)p.Activity.DefaultPosture);
            AppendDouble(hash, p.Environment.AirTemperatureC);
            AppendDouble(hash, p.Environment.MeanRadiantTemperatureC);
            AppendDouble(hash, p.Environment.RelativeHumidityPct);
            AppendDouble(hash, p.Environment.AirSpeedMs);
            AppendDouble(hash, p.Environment.WalkingSpeedMs);
            AppendDouble(hash, p.Environment.PrecipitationRateMmPerHr);
            AppendDouble(hash, p.Environment.ReferenceSkinTemperatureC);
            if (p.Environment.GroundContact is { } gc)
            {
                AppendInt32(hash, (int)gc.SurfaceType);
                AppendInt32(hash, (int)gc.ActivityMode);
                AppendDouble(hash, gc.GroundTemperatureC);
                AppendDouble(hash, gc.StandingWaterDepthM);
            }
            else
            {
                AppendInt32(hash, -1);
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset());

        void AppendState(OutfitState? state)
        {
            AppendInt32(hash, state?.StatesByInstance.Count ?? 0);
            if (state is null)
                return;
            foreach (var item in state.StatesByInstance.Values.OrderBy(item => item.InstanceId, StringComparer.Ordinal))
            {
                AppendString(hash, item.InstanceId);
                AppendInt32(hash, (int)item.Status);
                AppendInt32(hash, (int)item.Closure);
                AppendInt32(hash, (int)item.Hood);
                AppendInt32(hash, (int)item.Vents);
                AppendInt32(hash, (int)item.Sleeves);
                AppendInt32(hash, (int)item.Collar);
            }
        }
    }

    private static void AppendCorrection(IncrementalHash hash, AffineCorrection correction)
    {
        AppendDouble(hash, correction.Scale);
        AppendDouble(hash, correction.Bias);
    }

    private static void AppendInt32(IncrementalHash hash, int value)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(buf, value);
        hash.AppendData(buf);
    }

    private static void AppendDouble(IncrementalHash hash, double value)
    {
        Span<byte> buf = stackalloc byte[8];
        var bits = double.IsNaN(value) ? 0x7FF8000000000000L : BitConverter.DoubleToInt64Bits(value);
        BinaryPrimitives.WriteInt64LittleEndian(buf, bits);
        hash.AppendData(buf);
    }

    private static void AppendString(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        AppendInt32(hash, bytes.Length);
        hash.AppendData(bytes);
    }
}

/// <summary>
/// CA-08.04 (#138): Thread-safe, memory-bounded LRU cache for FastThermalEstimate results keyed by version stamps.
/// </summary>
public sealed class FastEvaluationCache
{
    public const int DefaultMaxEntries = 4096;

    private readonly Lock _gate = new();
    private readonly int _maxEntries;
    private readonly Dictionary<string, LinkedListNode<(string Key, FastThermalEstimate Value)>> _map;
    private readonly LinkedList<(string Key, FastThermalEstimate Value)> _lru = new();
    private long _hits;
    private long _misses;
    private long _evictions;

    public FastEvaluationCache(int maxEntries = DefaultMaxEntries)
    {
        if (maxEntries < 1)
            throw new ArgumentOutOfRangeException(nameof(maxEntries), "MaxEntries must be at least 1.");
        _maxEntries = maxEntries;
        _map = new Dictionary<string, LinkedListNode<(string, FastThermalEstimate)>>(Math.Min(maxEntries, 1024), StringComparer.Ordinal);
    }

    public bool TryGet(string key, out FastThermalEstimate? estimate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                _hits++;
                estimate = node.Value.Value;
                return true;
            }
            _misses++;
            estimate = null;
            return false;
        }
    }

    public void Set(string key, FastThermalEstimate estimate)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(estimate);

        lock (_gate)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                existing.Value = (key, estimate);
                _lru.Remove(existing);
                _lru.AddFirst(existing);
                return;
            }

            if (_map.Count >= _maxEntries && _lru.Last is { } oldest)
            {
                _lru.RemoveLast();
                _map.Remove(oldest.Value.Key);
                _evictions++;
            }

            var node = new LinkedListNode<(string, FastThermalEstimate)>((key, estimate));
            _lru.AddFirst(node);
            _map[key] = node;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear();
            _lru.Clear();
        }
    }

    public FastCacheStatistics GetStatistics()
    {
        lock (_gate)
        {
            return new FastCacheStatistics(
                FastModelVersions.CacheVersion,
                _maxEntries,
                _map.Count,
                _hits,
                _misses,
                _evictions);
        }
    }
}

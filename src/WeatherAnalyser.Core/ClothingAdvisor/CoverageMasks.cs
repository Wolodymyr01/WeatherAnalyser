using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor;

public sealed record SubzoneCoverageEntry(string SubzoneId, double CoverageFraction);

public readonly record struct CoverageFractionBounds(double Minimum, double Maximum)
{
    public bool IsExact => Maximum - Minimum <= CoverageMask.ZeroTolerance;
}

public sealed record SegmentCoverageSummary(
    PhysiologicalSegmentId SegmentId,
    double CoveredAreaFraction,
    double UncoveredAreaFraction,
    IReadOnlyList<SubzoneCoverageEntry> CoveredSubzones);

/// <summary>
/// Immutable, validated garment coverage mask over asymmetric body subzones (#89).
/// Stores coverage fractions in (0, 1] per covered subzone ID.
/// </summary>
public sealed class CoverageMask
{
    public const double ZeroTolerance = 1e-12;

    private readonly ReadOnlyDictionary<string, double> _coverageBySubzone;
    private readonly AnatomyCatalog? _anatomy;

    public IReadOnlyDictionary<string, double> CoverageBySubzone => _coverageBySubzone;
    public bool IsEmpty => _coverageBySubzone.Count == 0;

    public static CoverageMask Empty { get; } = new(null, new Dictionary<string, double>(StringComparer.Ordinal));

    private CoverageMask(AnatomyCatalog? anatomy, Dictionary<string, double> normalized)
    {
        _anatomy = anatomy;
        _coverageBySubzone = new ReadOnlyDictionary<string, double>(normalized);
    }

    public static CoverageMask Create(AnatomyCatalog anatomy, IReadOnlyDictionary<string, double> coverageBySubzone)
    {
        ArgumentNullException.ThrowIfNull(anatomy);
        ArgumentNullException.ThrowIfNull(coverageBySubzone);

        var normalized = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (subzoneId, fraction) in coverageBySubzone)
        {
            _ = anatomy.GetSubzone(subzoneId);
            if (!double.IsFinite(fraction) || fraction < 0.0 || fraction > 1.0)
                throw new ArgumentOutOfRangeException(
                    nameof(coverageBySubzone),
                    $"Coverage fraction for '{subzoneId}' must be finite in [0, 1], got {fraction}.");

            if (fraction > ZeroTolerance)
                normalized[subzoneId] = fraction;
        }

        return new CoverageMask(anatomy, normalized);
    }

    public double GetSubzoneCoverage(string subzoneId) =>
        _coverageBySubzone.TryGetValue(subzoneId, out var value) ? value : 0.0;

    public double TotalCoveredWholeBodyFraction(AnatomyCatalog anatomy)
    {
        ValidateAnatomy(anatomy);
        double total = 0.0;
        foreach (var (id, frac) in _coverageBySubzone)
            total += anatomy.GetSubzone(id).WholeBodyAreaFraction * frac;
        return total;
    }

    public CoverageFractionBounds GetIntersectionBounds(CoverageMask other, string subzoneId)
    {
        ValidateCombination(other, subzoneId);
        var left = GetSubzoneCoverage(subzoneId);
        var right = other.GetSubzoneCoverage(subzoneId);
        var maximum = Math.Min(left, right);
        var minimum = Math.Max(left, right) == 1.0 ? maximum : Math.Clamp(left + right - 1.0, 0.0, maximum);
        return new CoverageFractionBounds(minimum, maximum);
    }

    public CoverageFractionBounds GetUnionBounds(CoverageMask other, string subzoneId)
    {
        ValidateCombination(other, subzoneId);
        var left = GetSubzoneCoverage(subzoneId);
        var right = other.GetSubzoneCoverage(subzoneId);
        return new CoverageFractionBounds(Math.Max(left, right), Math.Min(1.0, left + right));
    }

    internal void ValidateAnatomy(AnatomyCatalog anatomy)
    {
        ArgumentNullException.ThrowIfNull(anatomy);
        if (_anatomy is not null && !ReferenceEquals(_anatomy, anatomy))
            throw new ArgumentException("Coverage masks must use the same anatomy catalog instance.", nameof(anatomy));
    }

    private void ValidateCombination(CoverageMask other, string subzoneId)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (_anatomy is not null)
            other.ValidateAnatomy(_anatomy);
        _ = (_anatomy ?? other._anatomy)?.GetSubzone(subzoneId);
    }

    /// <summary>
    /// Projects subzone-level coverage onto the 17 JOS-3 physiological segments using exact
    /// within-segment area weights (preserving covered vs uncovered fractions for parallel heat paths).
    /// </summary>
    public IReadOnlyDictionary<PhysiologicalSegmentId, SegmentCoverageSummary> ProjectToPhysiologicalSegments(
        AnatomyCatalog anatomy)
    {
        ValidateAnatomy(anatomy);
        var result = new Dictionary<PhysiologicalSegmentId, SegmentCoverageSummary>(17);

        foreach (var segment in anatomy.Segments)
        {
            var subzones = anatomy.GetSubzonesForSegment(segment.Id);
            double covered = 0.0;
            var entries = new List<SubzoneCoverageEntry>();

            foreach (var subzone in subzones)
            {
                var cov = GetSubzoneCoverage(subzone.Id);
                if (cov > ZeroTolerance)
                {
                    covered += subzone.WithinSegmentAreaFraction * cov;
                    entries.Add(new SubzoneCoverageEntry(subzone.Id, cov));
                }
            }

            covered = Math.Clamp(covered, 0.0, 1.0);
            result[segment.Id] = new SegmentCoverageSummary(
                segment.Id,
                covered,
                Math.Max(0.0, 1.0 - covered),
                entries.AsReadOnly());
        }

        return new ReadOnlyDictionary<PhysiologicalSegmentId, SegmentCoverageSummary>(result);
    }
}

public sealed class CoverageMaskBuilder
{
    private readonly AnatomyCatalog _anatomy;
    private readonly Dictionary<string, double> _values = new(StringComparer.Ordinal);

    public CoverageMaskBuilder(AnatomyCatalog anatomy)
    {
        _anatomy = anatomy ?? throw new ArgumentNullException(nameof(anatomy));
    }

    public CoverageMaskBuilder AddSubzone(string subzoneId, double coverageFraction = 1.0)
    {
        _ = _anatomy.GetSubzone(subzoneId);
        if (!double.IsFinite(coverageFraction) || coverageFraction < 0.0 || coverageFraction > 1.0)
            throw new ArgumentOutOfRangeException(nameof(coverageFraction), "Coverage must be finite in [0, 1].");

        if (coverageFraction <= CoverageMask.ZeroTolerance)
            _values.Remove(subzoneId);
        else
            _values[subzoneId] = coverageFraction;
        return this;
    }

    public CoverageMaskBuilder AddBilateral(string sideTemplate, double coverageFraction = 1.0)
    {
        var (leftId, rightId) = _anatomy.ResolveBilateral(sideTemplate);
        AddSubzone(leftId, coverageFraction);
        AddSubzone(rightId, coverageFraction);
        return this;
    }

    public CoverageMaskBuilder AddSegment(PhysiologicalSegmentId segmentId, double coverageFraction = 1.0)
    {
        foreach (var subzone in _anatomy.GetSubzonesForSegment(segmentId))
            AddSubzone(subzone.Id, coverageFraction);
        return this;
    }

    public CoverageMask Build() => CoverageMask.Create(_anatomy, _values);
}

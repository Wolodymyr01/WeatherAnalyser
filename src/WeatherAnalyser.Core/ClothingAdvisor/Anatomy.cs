using System.Collections.ObjectModel;
using System.Text.RegularExpressions;

namespace WeatherAnalyser.Core.ClothingAdvisor;

/// <summary>
/// Canonical 17 physiological body segments matching JOS-3 (sci-spec-v1).
/// </summary>
public enum PhysiologicalSegmentId
{
    Head = 0,
    Neck = 1,
    Chest = 2,
    Back = 3,
    Pelvis = 4,
    LShoulder = 5,
    LArm = 6,
    LHand = 7,
    RShoulder = 8,
    RArm = 9,
    RHand = 10,
    LThigh = 11,
    LLeg = 12,
    LFoot = 13,
    RThigh = 14,
    RLeg = 15,
    RFoot = 16
}

public enum BodySide
{
    Midline = 0,
    Left = 1,
    Right = 2
}

public sealed record PhysiologicalSegment(
    PhysiologicalSegmentId Id,
    BodySide Side,
    PhysiologicalSegmentId? BilateralPair,
    double ReferenceBsaM2,
    double ReferenceAreaFraction);

public sealed record BodySubzone(
    string Id,
    string DisplayName,
    PhysiologicalSegmentId ParentSegment,
    BodySide Side,
    string? BilateralPairId,
    double WithinSegmentAreaFraction,
    double WholeBodyAreaFraction,
    double ReferenceBsaM2);

/// <summary>
/// Versioned asymmetric anatomy catalog partitioning the 17 JOS-3 physiological segments
/// into 48 area-conserving garment subzones (anatomy-v1).
/// </summary>
public sealed class AnatomyCatalog
{
    public const string DefaultVersion = "anatomy-v1";
    public const double AreaConservationTolerance = 1e-9;

    // The reference oracle publishes parent areas and fractions to six decimal places.
    private const double ReferenceFractionTolerance = 1e-6;
    private static readonly Regex StableIdRegex = new(@"\A[a-z0-9]+(\.[a-z0-9_]+)+\z", RegexOptions.Compiled);

    private readonly Dictionary<PhysiologicalSegmentId, PhysiologicalSegment> _segmentsById;
    private readonly Dictionary<string, BodySubzone> _subzonesById;
    private readonly Dictionary<PhysiologicalSegmentId, IReadOnlyList<BodySubzone>> _subzonesBySegment;

    public string Version { get; }
    public double TotalReferenceBsaM2 { get; }
    public IReadOnlyList<PhysiologicalSegment> Segments { get; }
    public IReadOnlyList<BodySubzone> Subzones { get; }

    public static AnatomyCatalog DefaultV1 { get; } = CreateDefaultV1();

    public AnatomyCatalog(
        string version,
        IReadOnlyList<PhysiologicalSegment> segments,
        IReadOnlyList<BodySubzone> subzones)
    {
        if (string.IsNullOrWhiteSpace(version))
            throw new ArgumentException("Anatomy version is required.", nameof(version));
        ArgumentNullException.ThrowIfNull(segments);
        ArgumentNullException.ThrowIfNull(subzones);

        Version = version;
        Segments = new ReadOnlyCollection<PhysiologicalSegment>(segments.ToList());
        Subzones = new ReadOnlyCollection<BodySubzone>(subzones.ToList());
        _segmentsById = Segments.ToDictionary(s => s.Id);
        _subzonesById = new Dictionary<string, BodySubzone>(StringComparer.Ordinal);

        if (!Enum.GetValues<PhysiologicalSegmentId>().All(_segmentsById.ContainsKey) || _segmentsById.Count != 17)
            throw new ArgumentException("The catalog must contain exactly the 17 JOS-3 physiological segments.", nameof(segments));

        TotalReferenceBsaM2 = Segments.Sum(s => s.ReferenceBsaM2);
        foreach (var segment in Segments)
        {
            if (!Enum.IsDefined(segment.Side) || !double.IsFinite(segment.ReferenceBsaM2)
                || segment.ReferenceBsaM2 <= 0.0 || !double.IsFinite(segment.ReferenceAreaFraction)
                || segment.ReferenceAreaFraction is <= 0.0 or > 1.0)
                throw new ArgumentException($"Segment '{segment.Id}' has invalid reference areas or side.", nameof(segments));

            if (!double.IsFinite(TotalReferenceBsaM2) ||
                Math.Abs(segment.ReferenceBsaM2 / TotalReferenceBsaM2 - segment.ReferenceAreaFraction) > ReferenceFractionTolerance)
                throw new ArgumentException($"Segment '{segment.Id}' reference areas disagree.", nameof(segments));

            if (segment.Side == BodySide.Midline && segment.BilateralPair is null)
                continue;
            if (segment.Side == BodySide.Midline || segment.BilateralPair is not { } pair
                || !_segmentsById.TryGetValue(pair, out var mirror) || mirror.BilateralPair != segment.Id
                || mirror.Side == segment.Side || mirror.Side == BodySide.Midline
                || Math.Abs(mirror.ReferenceBsaM2 - segment.ReferenceBsaM2) > AreaConservationTolerance
                || Math.Abs(mirror.ReferenceAreaFraction - segment.ReferenceAreaFraction) > AreaConservationTolerance)
                throw new ArgumentException($"Segment '{segment.Id}' must have a reciprocal mirror with matching reference areas.", nameof(segments));
        }

        foreach (var subzone in Subzones)
        {
            if (!StableIdRegex.IsMatch(subzone.Id))
                throw new ArgumentException($"Invalid stable subzone ID '{subzone.Id}'.", nameof(subzones));
            if (!_subzonesById.TryAdd(subzone.Id, subzone))
                throw new ArgumentException($"Duplicate subzone ID '{subzone.Id}'.", nameof(subzones));
            if (subzone.WithinSegmentAreaFraction is <= 0.0 or > 1.0 || !double.IsFinite(subzone.WithinSegmentAreaFraction))
                throw new ArgumentException($"Subzone '{subzone.Id}' has invalid WithinSegmentAreaFraction.", nameof(subzones));
            if (!_segmentsById.TryGetValue(subzone.ParentSegment, out var parent))
                throw new ArgumentException($"Subzone '{subzone.Id}' references unknown parent segment '{subzone.ParentSegment}'.", nameof(subzones));
            if (!Enum.IsDefined(subzone.Side) || (parent.Side != BodySide.Midline && subzone.Side != parent.Side))
                throw new ArgumentException($"Subzone '{subzone.Id}' has a side inconsistent with its parent.", nameof(subzones));
            if (!double.IsFinite(subzone.WholeBodyAreaFraction) || !double.IsFinite(subzone.ReferenceBsaM2)
                || subzone.WholeBodyAreaFraction <= 0.0 || subzone.ReferenceBsaM2 <= 0.0
                || Math.Abs(subzone.WholeBodyAreaFraction - parent.ReferenceAreaFraction * subzone.WithinSegmentAreaFraction) > AreaConservationTolerance
                || Math.Abs(subzone.ReferenceBsaM2 - parent.ReferenceBsaM2 * subzone.WithinSegmentAreaFraction) > AreaConservationTolerance)
                throw new ArgumentException($"Subzone '{subzone.Id}' areas do not agree with its parent and area fraction.", nameof(subzones));
        }

        // Verify bilateral pairing symmetry
        foreach (var subzone in Subzones)
        {
            if (subzone.BilateralPairId is null)
            {
                if (subzone.Side != BodySide.Midline)
                    throw new ArgumentException($"Non-midline subzone '{subzone.Id}' must declare a BilateralPairId.", nameof(subzones));
                continue;
            }

            if (!_subzonesById.TryGetValue(subzone.BilateralPairId, out var mirror))
                throw new ArgumentException($"Subzone '{subzone.Id}' references missing bilateral pair '{subzone.BilateralPairId}'.", nameof(subzones));
            if (!string.Equals(mirror.BilateralPairId, subzone.Id, StringComparison.Ordinal))
                throw new ArgumentException($"Asymmetric bilateral pairing between '{subzone.Id}' and '{mirror.Id}'.", nameof(subzones));
            if (subzone.Side == mirror.Side || subzone.Side == BodySide.Midline || mirror.Side == BodySide.Midline)
                throw new ArgumentException($"Bilateral pair '{subzone.Id}' / '{mirror.Id}' must be Left and Right.", nameof(subzones));
            var parent = _segmentsById[subzone.ParentSegment];
            if (mirror.ParentSegment != (parent.BilateralPair ?? parent.Id))
                throw new ArgumentException($"Bilateral subzone '{subzone.Id}' must mirror within its paired parent.", nameof(subzones));
            if (Math.Abs(subzone.WithinSegmentAreaFraction - mirror.WithinSegmentAreaFraction) > AreaConservationTolerance)
                throw new ArgumentException($"Bilateral pair '{subzone.Id}' / '{mirror.Id}' must have equal WithinSegmentAreaFraction.", nameof(subzones));
        }

        // Verify exact area conservation per physiological segment
        _subzonesBySegment = Subzones
            .GroupBy(z => z.ParentSegment)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<BodySubzone>)new ReadOnlyCollection<BodySubzone>(g.ToList()));

        foreach (var segment in Segments)
        {
            if (!_subzonesBySegment.TryGetValue(segment.Id, out var list) || list.Count == 0)
                throw new ArgumentException($"Physiological segment '{segment.Id}' has no subzones.", nameof(subzones));

            var withinSum = list.Sum(z => z.WithinSegmentAreaFraction);
            if (Math.Abs(withinSum - 1.0) > AreaConservationTolerance)
                throw new ArgumentException(
                    $"Subzones of segment '{segment.Id}' sum to {withinSum:R} instead of 1.0.",
                    nameof(subzones));
        }

    }

    public bool TryGetSubzone(string subzoneId, out BodySubzone subzone) =>
        _subzonesById.TryGetValue(subzoneId, out subzone!);

    public BodySubzone GetSubzone(string subzoneId) =>
        _subzonesById.TryGetValue(subzoneId, out var subzone)
            ? subzone
            : throw new KeyNotFoundException($"Unknown body subzone ID '{subzoneId}'.");

    public PhysiologicalSegment GetSegment(PhysiologicalSegmentId segmentId) => _segmentsById[segmentId];

    public IReadOnlyList<BodySubzone> GetSubzonesForSegment(PhysiologicalSegmentId segmentId) =>
        _subzonesBySegment[segmentId];

    /// <summary>
    /// Expands a list of subzone IDs into a symmetric set by automatically adding the bilateral
    /// mirror of any Left/Right subzone, while preserving midline subzones.
    /// </summary>
    public IReadOnlyList<string> ExpandSymmetric(IEnumerable<string> subzoneIds)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var id in subzoneIds)
        {
            var subzone = GetSubzone(id);
            result.Add(subzone.Id);
            if (subzone.BilateralPairId is not null)
                result.Add(subzone.BilateralPairId);
        }
        return result.ToList();
    }

    /// <summary>
    /// Resolves a bilateral template pattern containing "{side}" (e.g. "hand.{side}.fingers")
    /// into its canonical Left and Right subzone IDs.
    /// </summary>
    public (string LeftId, string RightId) ResolveBilateral(string sideTemplate)
    {
        if (string.IsNullOrWhiteSpace(sideTemplate) || !sideTemplate.Contains("{side}", StringComparison.Ordinal))
            throw new ArgumentException("Bilateral template must contain '{side}'.", nameof(sideTemplate));

        var leftId = sideTemplate.Replace("{side}", "left", StringComparison.Ordinal);
        var rightId = sideTemplate.Replace("{side}", "right", StringComparison.Ordinal);
        var left = GetSubzone(leftId);
        var right = GetSubzone(rightId);
        if (!string.Equals(left.BilateralPairId, right.Id, StringComparison.Ordinal))
            throw new ArgumentException($"Template '{sideTemplate}' did not resolve to a valid bilateral pair.");
        return (left.Id, right.Id);
    }

    private static AnatomyCatalog CreateDefaultV1()
    {
        // Exact JOS-3 reference adult BSA values from sci-spec-v1 (spec-metadata.json).
        var segments = new List<PhysiologicalSegment>
        {
            new(PhysiologicalSegmentId.Head, BodySide.Midline, null, 0.110057, 0.058887),
            new(PhysiologicalSegmentId.Neck, BodySide.Midline, null, 0.029015, 0.015525),
            new(PhysiologicalSegmentId.Chest, BodySide.Midline, null, 0.175091, 0.093683),
            new(PhysiologicalSegmentId.Back, BodySide.Midline, null, 0.161084, 0.086188),
            new(PhysiologicalSegmentId.Pelvis, BodySide.Midline, null, 0.221115, 0.118308),
            new(PhysiologicalSegmentId.LShoulder, BodySide.Left, PhysiologicalSegmentId.RShoulder, 0.096050, 0.051392),
            new(PhysiologicalSegmentId.LArm, BodySide.Left, PhysiologicalSegmentId.RArm, 0.063033, 0.033726),
            new(PhysiologicalSegmentId.LHand, BodySide.Left, PhysiologicalSegmentId.RHand, 0.050026, 0.026767),
            new(PhysiologicalSegmentId.RShoulder, BodySide.Right, PhysiologicalSegmentId.LShoulder, 0.096050, 0.051392),
            new(PhysiologicalSegmentId.RArm, BodySide.Right, PhysiologicalSegmentId.LArm, 0.063033, 0.033726),
            new(PhysiologicalSegmentId.RHand, BodySide.Right, PhysiologicalSegmentId.LHand, 0.050026, 0.026767),
            new(PhysiologicalSegmentId.LThigh, BodySide.Left, PhysiologicalSegmentId.RThigh, 0.209109, 0.111884),
            new(PhysiologicalSegmentId.LLeg, BodySide.Left, PhysiologicalSegmentId.RLeg, 0.112058, 0.059957),
            new(PhysiologicalSegmentId.LFoot, BodySide.Left, PhysiologicalSegmentId.RFoot, 0.056029, 0.029979),
            new(PhysiologicalSegmentId.RThigh, BodySide.Right, PhysiologicalSegmentId.LThigh, 0.209109, 0.111884),
            new(PhysiologicalSegmentId.RLeg, BodySide.Right, PhysiologicalSegmentId.LLeg, 0.112058, 0.059957),
            new(PhysiologicalSegmentId.RFoot, BodySide.Right, PhysiologicalSegmentId.LFoot, 0.056029, 0.029979),
        };
        var segMap = segments.ToDictionary(s => s.Id);
        var subzones = new List<BodySubzone>(48);

        void AddMidline(string id, string name, PhysiologicalSegmentId parent, double withinFraction)
        {
            var seg = segMap[parent];
            subzones.Add(new BodySubzone(
                id,
                name,
                parent,
                BodySide.Midline,
                null,
                withinFraction,
                seg.ReferenceAreaFraction * withinFraction,
                seg.ReferenceBsaM2 * withinFraction));
        }

        void AddPair(
            string leftId,
            string rightId,
            string baseName,
            PhysiologicalSegmentId leftParent,
            PhysiologicalSegmentId rightParent,
            double withinFraction)
        {
            var leftSeg = segMap[leftParent];
            var rightSeg = segMap[rightParent];
            subzones.Add(new BodySubzone(
                leftId,
                $"Left {baseName}",
                leftParent,
                BodySide.Left,
                rightId,
                withinFraction,
                leftSeg.ReferenceAreaFraction * withinFraction,
                leftSeg.ReferenceBsaM2 * withinFraction));
            subzones.Add(new BodySubzone(
                rightId,
                $"Right {baseName}",
                rightParent,
                BodySide.Right,
                leftId,
                withinFraction,
                rightSeg.ReferenceAreaFraction * withinFraction,
                rightSeg.ReferenceBsaM2 * withinFraction));
        }

        // Subzone fractions are documented engineering estimates, kept separate from oracle segment areas.
        // Head (4)
        AddMidline("head.crown", "Head Crown & Scalp", PhysiologicalSegmentId.Head, 0.40);
        AddMidline("head.face", "Face", PhysiologicalSegmentId.Head, 0.36);
        AddPair("head.ear.left", "head.ear.right", "Ear", PhysiologicalSegmentId.Head, PhysiologicalSegmentId.Head, 0.12);

        // Neck (2)
        AddMidline("neck.anterior", "Anterior Neck", PhysiologicalSegmentId.Neck, 0.50);
        AddMidline("neck.posterior", "Posterior Neck", PhysiologicalSegmentId.Neck, 0.50);

        // Chest (3)
        AddMidline("torso.chest.upper", "Upper Chest", PhysiologicalSegmentId.Chest, 0.40);
        AddMidline("torso.chest.lower", "Lower Chest", PhysiologicalSegmentId.Chest, 0.30);
        AddMidline("torso.abdomen", "Abdomen", PhysiologicalSegmentId.Chest, 0.30);

        // Back (3)
        AddMidline("torso.back.upper", "Upper Back", PhysiologicalSegmentId.Back, 0.40);
        AddMidline("torso.back.mid", "Mid Back", PhysiologicalSegmentId.Back, 0.30);
        AddMidline("torso.back.lower", "Lower Back", PhysiologicalSegmentId.Back, 0.30);

        // Pelvis (4)
        AddMidline("pelvis.anterior", "Anterior Pelvis", PhysiologicalSegmentId.Pelvis, 0.35);
        AddMidline("pelvis.posterior", "Posterior Pelvis", PhysiologicalSegmentId.Pelvis, 0.35);
        AddPair("pelvis.hip.left", "pelvis.hip.right", "Hip", PhysiologicalSegmentId.Pelvis, PhysiologicalSegmentId.Pelvis, 0.15);

        // Shoulders & Upper Arms (4)
        AddPair("shoulder.left.deltoid", "shoulder.right.deltoid", "Shoulder Deltoid",
            PhysiologicalSegmentId.LShoulder, PhysiologicalSegmentId.RShoulder, 0.45);
        AddPair("arm.left.upper", "arm.right.upper", "Upper Arm",
            PhysiologicalSegmentId.LShoulder, PhysiologicalSegmentId.RShoulder, 0.55);

        // Forearms & Wrists (4)
        AddPair("arm.left.forearm", "arm.right.forearm", "Forearm",
            PhysiologicalSegmentId.LArm, PhysiologicalSegmentId.RArm, 0.75);
        AddPair("arm.left.wrist", "arm.right.wrist", "Wrist",
            PhysiologicalSegmentId.LArm, PhysiologicalSegmentId.RArm, 0.25);

        // Hands (6)
        AddPair("hand.left.palm", "hand.right.palm", "Palm",
            PhysiologicalSegmentId.LHand, PhysiologicalSegmentId.RHand, 0.30);
        AddPair("hand.left.dorsum", "hand.right.dorsum", "Hand Dorsum",
            PhysiologicalSegmentId.LHand, PhysiologicalSegmentId.RHand, 0.30);
        AddPair("hand.left.fingers", "hand.right.fingers", "Fingers",
            PhysiologicalSegmentId.LHand, PhysiologicalSegmentId.RHand, 0.40);

        // Thighs & Knees (6)
        AddPair("thigh.left.upper", "thigh.right.upper", "Upper Thigh",
            PhysiologicalSegmentId.LThigh, PhysiologicalSegmentId.RThigh, 0.45);
        AddPair("thigh.left.lower", "thigh.right.lower", "Lower Thigh",
            PhysiologicalSegmentId.LThigh, PhysiologicalSegmentId.RThigh, 0.35);
        AddPair("thigh.left.knee", "thigh.right.knee", "Knee",
            PhysiologicalSegmentId.LThigh, PhysiologicalSegmentId.RThigh, 0.20);

        // Lower Legs & Ankles (6)
        AddPair("leg.left.shin", "leg.right.shin", "Shin",
            PhysiologicalSegmentId.LLeg, PhysiologicalSegmentId.RLeg, 0.40);
        AddPair("leg.left.calf", "leg.right.calf", "Calf",
            PhysiologicalSegmentId.LLeg, PhysiologicalSegmentId.RLeg, 0.40);
        AddPair("leg.left.ankle", "leg.right.ankle", "Ankle",
            PhysiologicalSegmentId.LLeg, PhysiologicalSegmentId.RLeg, 0.20);

        // Feet (6)
        AddPair("foot.left.sole", "foot.right.sole", "Foot Sole",
            PhysiologicalSegmentId.LFoot, PhysiologicalSegmentId.RFoot, 0.35);
        AddPair("foot.left.instep", "foot.right.instep", "Foot Instep",
            PhysiologicalSegmentId.LFoot, PhysiologicalSegmentId.RFoot, 0.40);
        AddPair("foot.left.toes", "foot.right.toes", "Toes",
            PhysiologicalSegmentId.LFoot, PhysiologicalSegmentId.RFoot, 0.25);

        return new AnatomyCatalog(DefaultVersion, segments, subzones);
    }
}

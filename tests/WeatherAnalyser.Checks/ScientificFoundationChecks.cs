using System.IO;
using System.Text.Json;

internal static partial class Program
{
    private static void ScientificFoundationChecks()
    {
        var repoRoot = FindRepoRoot();
        var fixturesRoot = Path.Combine(repoRoot, "tests", "fixtures", "clothing-advisor");
        var specRoot = Path.Combine(fixturesRoot, "sci-spec-v1");

        // 1. Garment data sources registry (#85)
        using var garmentDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixturesRoot, "garment-sources-v1.json")));
        var garmentRoot = garmentDoc.RootElement;
        Equal("garment-sources-v1", garmentRoot.GetProperty("schemaVersion").GetString(), "Garment source registry version");

        var canonicalUnits = garmentRoot.GetProperty("canonicalUnits");
        True(Math.Abs(canonicalUnits.GetProperty("cloToSiFactor").GetDouble() - 0.155) < 1e-12, "1 clo == 0.155 m2*K/W");
        True(Math.Abs(canonicalUnits.GetProperty("lewisRatioKPerPa").GetDouble() - 0.0165) < 1e-12, "Lewis ratio == 0.0165 K/Pa");

        var tiers = garmentRoot.GetProperty("provenanceTiers").EnumerateArray().ToList();
        Equal(4, tiers.Count, "Provenance taxonomy has 4 tiers (A/B/C/D)");
        var expectedTiers = new[] { "A", "B", "C", "D" };
        for (var i = 0; i < expectedTiers.Length; i++)
        {
            Equal(expectedTiers[i], tiers[i].GetProperty("tier").GetString(), $"Provenance tier {expectedTiers[i]}");
            Equal(false, tiers[i].GetProperty("isStatisticalConfidenceInterval").GetBoolean(),
                $"Provenance tier {expectedTiers[i]} must not be conflated with a statistical confidence interval");
        }

        var sources = garmentRoot.GetProperty("sources").EnumerateArray().ToList();
        True(sources.Count >= 7, "Garment source registry lists the audited sources");
        var sourceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            var sourceId = source.GetProperty("id").GetString()!;
            True(sourceIds.Add(sourceId), $"Unique garment source ID {sourceId}");
            True(Uri.TryCreate(source.GetProperty("locator").GetString(), UriKind.Absolute, out var locator)
                && locator.Scheme == Uri.UriSchemeHttps, $"Garment source {sourceId} has an HTTPS locator");
            var quantities = source.GetProperty("parameters").EnumerateArray();
            var units = source.GetProperty("originalUnits");
            foreach (var quantity in quantities)
                True(!string.IsNullOrWhiteSpace(units.GetProperty(quantity.GetString()!).GetString()),
                    $"Garment source {sourceId} records units for {quantity}");
            True(source.GetProperty("missingParameters").GetArrayLength() > 0,
                $"Garment source {sourceId} records its coverage gaps");
        }
        var isoSource = sources.First(s => s.GetProperty("id").GetString() == "SRC-ISO9920");
        Equal("equations_and_citations_only_no_verbatim_tables",
            isoSource.GetProperty("redistributionPolicy").GetString(),
            "ISO 9920 redistribution policy forbids verbatim table copying");

        // 2. Scientific specification metadata & 17-segment JOS-3 BSA conservation (#87)
        using var metaDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(specRoot, "spec-metadata.json")));
        var metaRoot = metaDoc.RootElement;
        Equal("sci-spec-v1", metaRoot.GetProperty("specVersion").GetString(), "Scientific specification version");
        Equal("JOS-3", metaRoot.GetProperty("selectedStack").GetProperty("physiologicalModel").GetString(), "Selected physiological model is JOS-3");

        var si = metaRoot.GetProperty("siConstants");
        True(Math.Abs(si.GetProperty("cloToM2KPerW").GetDouble() - 0.155) < 1e-12, "Spec clo-to-SI factor");
        True(Math.Abs(si.GetProperty("metToWPerM2").GetDouble() - 58.15) < 1e-12, "Spec MET-to-W/m2 factor");
        True(Math.Abs(si.GetProperty("lewisRatioKPerPa").GetDouble() - 0.0165) < 1e-12, "Spec Lewis ratio");

        var refAdult = metaRoot.GetProperty("referenceAdult");
        var totalBsa = refAdult.GetProperty("totalBsaM2").GetDouble();
        True(totalBsa is > 1.5 and < 2.2, "Reference adult BSA is physically plausible");

        var segments = metaRoot.GetProperty("segments").EnumerateArray().ToList();
        Equal(17, segments.Count, "JOS-3 specification defines exactly 17 body segments");

        var segById = new Dictionary<string, (string? Pair, double Bsa, double Fraction)>(StringComparer.Ordinal);
        double bsaSum = 0.0;
        double fracSum = 0.0;
        foreach (var seg in segments)
        {
            var id = seg.GetProperty("id").GetString()!;
            var pair = seg.GetProperty("bilateralPair").ValueKind == JsonValueKind.Null
                ? null
                : seg.GetProperty("bilateralPair").GetString();
            var bsa = seg.GetProperty("bsaM2").GetDouble();
            var frac = seg.GetProperty("areaFraction").GetDouble();
            True(bsa > 0 && frac > 0, $"Segment {id} has strictly positive BSA and area fraction");
            True(segById.TryAdd(id, (pair, bsa, frac)), $"Unique segment ID {id}");
            True(Math.Abs(bsa / totalBsa - frac) <= 1e-6, $"Segment {id} area fraction agrees with BSA");
            bsaSum += bsa;
            fracSum += frac;
        }
        True(Math.Abs(bsaSum - totalBsa) < 1e-4, "Sum of 17 segment BSAs conserves reference adult total BSA");
        True(Math.Abs(fracSum - 1.0) <= 1e-5, "Sum of 17 segment area fractions equals 1.0");

        var bilateralCount = 0;
        foreach (var (id, info) in segById)
        {
            if (info.Pair is null) continue;
            bilateralCount++;
            True(segById.TryGetValue(info.Pair, out var mirror), $"Bilateral pair {info.Pair} exists for {id}");
            Equal(id, mirror.Pair, $"Bilateral pairing is symmetric for {id} <-> {info.Pair}");
            True(Math.Abs(info.Bsa - mirror.Bsa) < 1e-9, $"Bilateral pair {id}/{info.Pair} has identical reference BSA");
            True(Math.Abs(info.Fraction - mirror.Fraction) < 1e-9, $"Bilateral pair {id}/{info.Pair} has identical area fraction");
        }
        Equal(12, bilateralCount, "Exactly 12 segments (6 L/R pairs) are bilateral");

        // 3. Applicability envelopes & hard safety gates (#87)
        using var gatesDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(specRoot, "applicability-gates.json")));
        var gatesRoot = gatesDoc.RootElement;
        Equal("sci-spec-v1", gatesRoot.GetProperty("specVersion").GetString(), "Applicability gates spec version");
        Equal("research-only", gatesRoot.GetProperty("status").GetString(), "Unvalidated policy stays research-only");
        Equal(false, gatesRoot.GetProperty("safetyPolicy").GetProperty("enabled").GetBoolean(),
            "Research thresholds cannot be used for production safety decisions");

        var envelopes = gatesRoot.GetProperty("inputEnvelopes").EnumerateArray().ToList();
        True(envelopes.Count >= 7, "Applicability gates cover all 7 core simulation inputs");
        foreach (var env in envelopes)
        {
            var name = env.GetProperty("variable").GetString()!;
            var extMin = env.GetProperty("outerMin").GetDouble();
            var valMin = env.GetProperty("candidateMin").GetDouble();
            var valMax = env.GetProperty("candidateMax").GetDouble();
            var extMax = env.GetProperty("outerMax").GetDouble();
            True(extMin <= valMin && valMin < valMax && valMax <= extMax,
                $"Envelope bounds are ordered for {name}");
        }

        var safety = gatesRoot.GetProperty("safetyGates");
        var hypoFail = safety.GetProperty("coreHypothermiaFailC").GetDouble();
        var hypoWarn = safety.GetProperty("coreHypothermiaWarnC").GetDouble();
        var hyperWarn = safety.GetProperty("coreHyperthermiaWarnC").GetDouble();
        var hyperFail = safety.GetProperty("coreHyperthermiaFailC").GetDouble();
        True(hypoFail < hypoWarn && hypoWarn < hyperWarn && hyperWarn < hyperFail,
            "Core temperature safety thresholds are strictly ordered");

        var freezing = safety.GetProperty("extremityFreezingResearchCheckpointC").GetDouble();
        var numbness = safety.GetProperty("extremityNumbnessFailC").GetDouble();
        var coldPain = safety.GetProperty("extremityColdPainWarnC").GetDouble();
        True(freezing < numbness && numbness < coldPain,
            "Extremity cold safety thresholds are strictly ordered");

        // 4. Reference benchmarks, convergence & bilateral asymmetry (#83 + #87)
        using var benchDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(specRoot, "reference-benchmarks.json")));
        var benchRoot = benchDoc.RootElement;
        Equal("sci-spec-v1", benchRoot.GetProperty("specVersion").GetString(), "Reference benchmarks spec version");

        var tol = benchRoot.GetProperty("tolerances");
        var convRef = benchRoot.GetProperty("convergenceReference");
        True(convRef.GetProperty("dt60_vs_dt10_tSkinMeanDiffC").GetDouble() <= tol.GetProperty("convergenceMeanSkinDt60VsDt10C").GetDouble(),
            "Measured dt=60s vs dt=10s mean skin convergence satisfies tolerance gate");
        True(convRef.GetProperty("dt60_vs_dt10_maxSegmentSkinDiffC").GetDouble() <= tol.GetProperty("convergenceMaxSegmentDt60VsDt10C").GetDouble(),
            "Measured dt=60s vs dt=10s worst-segment convergence satisfies tolerance gate");
        True(convRef.GetProperty("dt30_vs_dt10_tSkinMeanDiffC").GetDouble() <= convRef.GetProperty("dt60_vs_dt10_tSkinMeanDiffC").GetDouble(),
            "Finer dt=30s improves mean skin convergence over dt=60s");
        var trajectory = convRef.GetProperty("dt60VsDt10MaxOverMinutes");
        True(trajectory.GetProperty("segmentSkinC").GetDouble() > tol.GetProperty("convergenceMaxSegmentDt60VsDt10C").GetDouble(),
            "The 60-second step has a documented transient convergence failure");
        var finerTrajectory = convRef.GetProperty("dt10VsDt5MaxOverMinutes");
        True(finerTrajectory.GetProperty("meanSkinC").GetDouble() <= tol.GetProperty("convergenceMeanSkinDt60VsDt10C").GetDouble()
            && finerTrajectory.GetProperty("segmentSkinC").GetDouble() <= tol.GetProperty("convergenceMaxSegmentDt60VsDt10C").GetDouble()
            && finerTrajectory.GetProperty("coreC").GetDouble() <= tol.GetProperty("convergenceCoreDt60VsDt10C").GetDouble(),
            "The 10-second step meets the research trajectory targets in this case");

        var cases = benchRoot.GetProperty("cases").EnumerateArray().ToList();
        Equal(5, cases.Count, "Reference benchmark suite contains all 5 deterministic cases");
        var checkpoints = benchRoot.GetProperty("transientCheckpoints").EnumerateArray().ToArray();
        True(checkpoints.Select(point => point.GetProperty("elapsedMin").GetInt32())
            .SequenceEqual(new[] { 1, 30, 31, 60, 61, 90 }), "Transient checkpoints bracket phase changes");
        foreach (var c in cases.Concat(checkpoints))
        {
            var id = c.TryGetProperty("id", out var caseId) ? caseId.GetString() : $"minute {c.GetProperty("elapsedMin")}";
            var tSkinMap = c.GetProperty("tSkinBySegmentC");
            Equal(17, tSkinMap.EnumerateObject().Count(), $"Benchmark {id} has 17 segment skin temperatures");
            foreach (var segId in segById.Keys)
            {
                var tSkin = tSkinMap.GetProperty(segId).GetDouble();
                True(double.IsFinite(tSkin) && tSkin is > 0.0 and < 45.0, $"Benchmark {id} segment {segId} skin temperature is finite and physical");
            }
            var heatStorage = c.GetProperty("qThermogenesisTotalW").GetDouble()
                - c.GetProperty("qRespirationW").GetDouble()
                - c.GetProperty("qSkinSensibleW").GetDouble()
                - c.GetProperty("qSkinLatentW").GetDouble();
            True(Math.Abs(heatStorage - c.GetProperty("netHeatStorageW").GetDouble()) <= 0.0021,
                $"Benchmark {id} closes the reported heat balance without subtracting activity heat twice");
        }
        var neutral = cases.Single(c => c.GetProperty("id").GetString() == "neutral_sedentary_60m");
        True(neutral.GetProperty("qWorkW").GetDouble() > 0, "Neutral regression exercises nonzero activity heat");

        var asymCase = cases.First(c => c.GetProperty("id").GetString() == "asymmetric_cold_left_hand_60m");
        var lHand = asymCase.GetProperty("tSkinBySegmentC").GetProperty("LHand").GetDouble();
        var rHand = asymCase.GetProperty("tSkinBySegmentC").GetProperty("RHand").GetDouble();
        True(lHand < numbness, "Asymmetric bare left hand reaches the research cold checkpoint (< 10 C)");
        True(rHand - lHand >= 10.0, "Gloved right hand stays at least 10 C warmer than bare left hand (no cross-segment clo transfer)");
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WeatherAnalyser.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate WeatherAnalyser.slnx from test output directory.");
    }
}

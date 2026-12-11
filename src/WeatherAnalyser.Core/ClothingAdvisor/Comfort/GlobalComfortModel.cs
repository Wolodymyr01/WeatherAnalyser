using System.Collections.ObjectModel;

namespace WeatherAnalyser.Core.ClothingAdvisor.Comfort;

/// <summary>
/// CA-06.02 (#122): Zhang et al. (2010) Parts II–III aligned local comfort (alliesthesia),
/// high-sensation-dominance overall sensation, and complaint-driven overall comfort.
/// Keeps global and local sensation/comfort outputs strictly distinct.
/// </summary>
public static class GlobalComfortModel
{
    public static GlobalComfortStepResult EvaluateStep(LocalSensationStepResult localSensation)
    {
        ArgumentNullException.ThrowIfNull(localSensation);

        var sMap = localSensation.LocalSensationBySegment;
        double overallSensation = ComputeOverallSensation(sMap);

        var localComfort = new Dictionary<PhysiologicalSegmentId, double>(17);
        var coldest = PhysiologicalSegmentId.Head;
        var warmest = PhysiologicalSegmentId.Head;
        var mostUncomfortable = PhysiologicalSegmentId.Head;
        double minSens = double.PositiveInfinity;
        double maxSens = double.NegativeInfinity;
        double minComfort = double.PositiveInfinity;

        foreach (var (segId, sLocal) in sMap)
        {
            if (sLocal < minSens) { minSens = sLocal; coldest = segId; }
            if (sLocal > maxSens) { maxSens = sLocal; warmest = segId; }

            double cLocal = ComputeLocalComfort(sLocal, overallSensation);
            localComfort[segId] = cLocal;
            if (cLocal < minComfort)
            {
                minComfort = cLocal;
                mostUncomfortable = segId;
            }
        }

        double overallComfort = ComputeComplaintDrivenOverallComfort(localComfort);
        double normDiscomfort = Math.Clamp(Math.Max(0.0, -overallComfort) / 4.0, 0.0, 1.0);

        return new GlobalComfortStepResult(
            localSensation.ElapsedTimeSec,
            overallSensation,
            overallComfort,
            normDiscomfort,
            new ReadOnlyDictionary<PhysiologicalSegmentId, double>(localComfort),
            coldest,
            warmest,
            mostUncomfortable,
            minComfort);
    }

    /// <summary>
    /// High-sensation-dominance overall sensation (Zhang Part III): extreme local sensations
    /// carry disproportionately higher weight than neutral segments, preventing dilution of cold extremities.
    /// </summary>
    public static double ComputeOverallSensation(IReadOnlyDictionary<PhysiologicalSegmentId, double> localSensations)
    {
        double weightedSum = 0.0;
        double weightTotal = 0.0;

        foreach (var s in localSensations.Values)
        {
            // Smooth dominance weight: neutral (0) has weight 0.25, extreme (|s|=4) has weight ~4.25
            double w = 0.25 + 0.25 * s * s;
            weightedSum += w * s;
            weightTotal += w;
        }

        double weightedMean = weightTotal > 0.0 ? weightedSum / weightTotal : 0.0;

        // If any extreme segment diverges strongly from the weighted mean, pull overall sensation toward it
        double minS = localSensations.Values.Min();
        double maxS = localSensations.Values.Max();
        double extreme = Math.Abs(minS) >= Math.Abs(maxS) ? minS : maxS;
        double overall = Math.Abs(extreme) > 2.5
            ? 0.65 * weightedMean + 0.35 * extreme
            : weightedMean;

        return Math.Clamp(overall, -4.0, 4.0);
    }

    /// <summary>
    /// Alliesthesia-aware local comfort C_local in [-4, +4] as a function of (S_local, S_overall).
    /// Mild opposite-sign local sensation (e.g., cool breeze on warm skin) feels pleasant;
    /// same-sign or extreme local sensation drops sharply into discomfort.
    /// </summary>
    public static double ComputeLocalComfort(double sLocal, double sOverall)
    {
        const double neutralComfort = 2.5;
        double absLocal = Math.Abs(sLocal);

        // Quadratic discomfort growth away from neutral
        double baseComfort = neutralComfort - 0.42 * absLocal * absLocal;

        // Alliesthesia coupling: opposite sign with mild local sensation adds pleasantness; same sign deepens discomfort
        if (sLocal * sOverall < 0.0 && absLocal <= 1.8)
        {
            double relief = 0.45 * Math.Min(absLocal, 1.2) * Math.Min(Math.Abs(sOverall), 2.0);
            baseComfort += relief;
        }
        else if (sLocal * sOverall > 0.0)
        {
            double compound = 0.18 * absLocal * Math.Min(Math.Abs(sOverall), 2.5);
            baseComfort -= compound;
        }

        return Math.Clamp(baseComfort, -4.0, 4.0);
    }

    /// <summary>
    /// Complaint-driven overall comfort (Zhang Part III): governed primarily by the two most
    /// uncomfortable distinct segments. Severe local discomfort cannot be erased by torso comfort.
    /// </summary>
    public static double ComputeComplaintDrivenOverallComfort(IReadOnlyDictionary<PhysiologicalSegmentId, double> localComfort)
    {
        var sorted = localComfort.Values.OrderBy(v => v).ToArray();
        if (sorted.Length == 0)
            return 0.0;
        if (sorted.Length == 1)
            return sorted[0];

        double cMin1 = sorted[0];
        double cMin2 = sorted[1];
        double cMax = sorted[^1];

        double overall = cMin1 < -1.5
            ? 0.65 * cMin1 + 0.35 * cMin2
            : 0.50 * cMin1 + 0.35 * cMin2 + 0.15 * cMax;

        return Math.Clamp(overall, -4.0, 4.0);
    }
}

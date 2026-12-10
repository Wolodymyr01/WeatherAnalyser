using WeatherAnalyser.Core.ClothingAdvisor.Physiology;

namespace WeatherAnalyser.Core.ClothingAdvisor.Comfort;

/// <summary>
/// CA-06.04 (#124): Integrates transient trajectory discomfort across multi-phase exposures,
/// capturing peak discomfort, normalized average intensity, unnormalized discomfort-minutes,
/// and worst-segment continuous persistence duration.
/// </summary>
public static class DurationDiscomfortIntegrator
{
    public const double LocalDiscomfortPersistenceThreshold = -1.0;
    public const double ExtremityColdPersistenceSkinC = 15.0;

    public static DurationDiscomfortSummary Integrate(
        IReadOnlyList<Jos3StepOutput> physiologyTrajectory,
        IReadOnlyList<GlobalComfortStepResult> comfortTrajectory)
    {
        ArgumentNullException.ThrowIfNull(physiologyTrajectory);
        ArgumentNullException.ThrowIfNull(comfortTrajectory);
        if (physiologyTrajectory.Count == 0 || physiologyTrajectory.Count != comfortTrajectory.Count)
            throw new ArgumentException("Physiology and comfort trajectories must be non-empty and equal length.");

        double totalSec = 0.0;
        double peakOverallDiscomfort = 0.0;
        double peakOverallAtSec = comfortTrajectory[0].ElapsedTimeSec;

        double peakLocalDiscomfort = 0.0;
        var peakLocalSeg = PhysiologicalSegmentId.Head;
        double peakLocalAtSec = comfortTrajectory[0].ElapsedTimeSec;

        double unnormalizedDiscomfortSec = 0.0;

        var currentStreakSec = new Dictionary<PhysiologicalSegmentId, double>(17);
        var maxStreakSec = new Dictionary<PhysiologicalSegmentId, double>(17);
        foreach (var seg in Enum.GetValues<PhysiologicalSegmentId>())
        {
            currentStreakSec[seg] = 0.0;
            maxStreakSec[seg] = 0.0;
        }

        for (int k = 0; k < comfortTrajectory.Count; k++)
        {
            var phys = physiologyTrajectory[k];
            var comf = comfortTrajectory[k];
            double dtSec = phys.TimeStepSec;
            if (!double.IsFinite(dtSec) || dtSec <= 0.0 ||
                !double.IsFinite(phys.ElapsedTimeSec) || !double.IsFinite(comf.ElapsedTimeSec) ||
                Math.Abs(phys.ElapsedTimeSec - (totalSec + dtSec)) > 1e-6 ||
                Math.Abs(phys.ElapsedTimeSec - comf.ElapsedTimeSec) > 1e-6)
                throw new ArgumentException("Duration integration requires complete, aligned exposure samples.");
            totalSec += dtSec;

            double overallDiscomfort = Math.Max(0.0, -comf.OverallComfort);
            if (overallDiscomfort > peakOverallDiscomfort)
            {
                peakOverallDiscomfort = overallDiscomfort;
                peakOverallAtSec = comf.ElapsedTimeSec;
            }
            unnormalizedDiscomfortSec += overallDiscomfort * dtSec;

            foreach (var (segId, cLocal) in comf.LocalComfortBySegment)
            {
                double localDiscomfort = Math.Max(0.0, -cLocal);
                if (localDiscomfort > peakLocalDiscomfort)
                {
                    peakLocalDiscomfort = localDiscomfort;
                    peakLocalSeg = segId;
                    peakLocalAtSec = comf.ElapsedTimeSec;
                }

                bool inDiscomfort = cLocal < LocalDiscomfortPersistenceThreshold ||
                                    phys.TSkinBySegmentC[segId] < ExtremityColdPersistenceSkinC;
                if (inDiscomfort)
                {
                    currentStreakSec[segId] += dtSec;
                    if (currentStreakSec[segId] > maxStreakSec[segId])
                        maxStreakSec[segId] = currentStreakSec[segId];
                }
                else
                {
                    currentStreakSec[segId] = 0.0;
                }
            }
        }

        double totalMin = totalSec / 60.0;
        double unnormalizedMin = unnormalizedDiscomfortSec / 60.0;
        double normalizedIntensity = totalSec > 0.0
            ? Math.Clamp(unnormalizedDiscomfortSec / (4.0 * totalSec), 0.0, 1.0)
            : 0.0;

        PhysiologicalSegmentId? worstPersistSeg = null;
        double maxPersistSec = 0.0;
        foreach (var (segId, streak) in maxStreakSec)
        {
            if (streak > maxPersistSec)
            {
                maxPersistSec = streak;
                worstPersistSeg = segId;
            }
        }

        return new DurationDiscomfortSummary(
            totalMin,
            peakOverallDiscomfort,
            peakOverallAtSec,
            peakLocalDiscomfort,
            peakLocalSeg,
            peakLocalAtSec,
            normalizedIntensity,
            unnormalizedMin,
            maxPersistSec / 60.0,
            worstPersistSeg);
    }
}

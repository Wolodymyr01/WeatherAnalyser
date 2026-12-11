namespace WeatherAnalyser.Core.ClothingAdvisor.Comfort;

/// <summary>
/// CA-06.05 (#125): Named sensation presets and arbitrary asymmetric custom sensation intervals
/// on the 9-point Zhang scale [-4, +4]. Preference targets never override physiological safety.
/// </summary>
public static class PreferenceIntervalEvaluator
{
    public static SensationPreferenceInterval FromPreset(ComfortPreset preset) => preset switch
    {
        ComfortPreset.Neutral => new(ComfortPreset.Neutral, "Neutral", -0.5, 0.5),
        ComfortPreset.SlightlyCool => new(ComfortPreset.SlightlyCool, "Slightly Cool", -1.2, -0.2),
        ComfortPreset.Cool => new(ComfortPreset.Cool, "Cool", -2.0, -0.8),
        ComfortPreset.SlightlyWarm => new(ComfortPreset.SlightlyWarm, "Slightly Warm", 0.2, 1.2),
        ComfortPreset.Warm => new(ComfortPreset.Warm, "Warm", 0.8, 2.0),
        ComfortPreset.ActiveCool => new(ComfortPreset.ActiveCool, "Active / Brisk Cool", -1.5, 0.0, coldDeviationWeight: 1.2, warmDeviationWeight: 0.9),
        _ => throw new ArgumentOutOfRangeException(nameof(preset), "Use CreateCustom for ComfortPreset.Custom.")
    };

    public static SensationPreferenceInterval CreateCustom(
        string label,
        double minSensation,
        double maxSensation,
        double coldDeviationWeight = 1.0,
        double warmDeviationWeight = 1.0,
        double maxAllowedLocalDeviation = 2.0) =>
        new(ComfortPreset.Custom, label, minSensation, maxSensation, coldDeviationWeight, warmDeviationWeight, maxAllowedLocalDeviation);

    public static PreferenceIntervalEvaluation Evaluate(
        SensationPreferenceInterval target,
        LocalSensationStepResult localSensation,
        GlobalComfortStepResult globalComfort)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(localSensation);
        ArgumentNullException.ThrowIfNull(globalComfort);

        double s = globalComfort.OverallSensation;
        double signedDeviation = 0.0;
        double weightedDist = 0.0;

        if (s < target.MinSensation)
        {
            signedDeviation = s - target.MinSensation; // negative (too cold)
            weightedDist = Math.Abs(signedDeviation) * target.ColdDeviationWeight;
        }
        else if (s > target.MaxSensation)
        {
            signedDeviation = s - target.MaxSensation; // positive (too warm)
            weightedDist = signedDeviation * target.WarmDeviationWeight;
        }

        bool within = Math.Abs(signedDeviation) <= 1e-12;
        double normPenalty = Math.Clamp(weightedDist / 4.0, 0.0, 1.0);

        double mid = 0.5 * (target.MinSensation + target.MaxSensation);
        bool exceedsLocal = localSensation.LocalSensationBySegment.Values
            .Any(ls => Math.Abs(ls - mid) > target.MaxAllowedLocalDeviation + 1e-12);

        return new PreferenceIntervalEvaluation(
            target,
            s,
            within,
            signedDeviation,
            normPenalty,
            exceedsLocal);
    }
}

namespace WeatherAnalyser.Core;

public sealed record NormalPlot(double[] Theoretical, double[] Observed, double Correlation,
    double LowerQuartile, double UpperQuartile)
{
    public static NormalPlot From(IEnumerable<double> values)
    {
        var sorted = values.Order().ToArray();
        if (sorted.Length < 3 || sorted[0] == sorted[^1]) return new([], sorted, double.NaN, double.NaN, double.NaN);
        var theoretical = Enumerable.Range(0, sorted.Length)
            .Select(index => NormalQuantile((index + .5) / sorted.Length)).ToArray();
        var mean = sorted.Average();
        var numerator = 0d;
        var sumX = 0d;
        var sumY = 0d;
        for (var i = 0; i < sorted.Length; i++)
        {
            var centered = sorted[i] - mean;
            numerator += centered * theoretical[i];
            sumX += theoretical[i] * theoretical[i];
            sumY += centered * centered;
        }
        return new(theoretical, sorted, numerator / Math.Sqrt(sumX * sumY),
            Summary.Quantile(sorted, .25), Summary.Quantile(sorted, .75));
    }

    // Abramowitz and Stegun 26.2.23, with absolute error below 0.00045.
    private static double NormalQuantile(double probability)
    {
        var tail = Math.Min(probability, 1 - probability);
        var t = Math.Sqrt(-2 * Math.Log(tail));
        var magnitude = t - (2.515517 + t * (.802853 + t * .010328)) /
            (1 + t * (1.432788 + t * (.189269 + t * .001308)));
        return probability < .5 ? -magnitude : magnitude;
    }
}

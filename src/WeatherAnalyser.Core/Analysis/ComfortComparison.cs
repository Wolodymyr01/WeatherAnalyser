namespace WeatherAnalyser.Core;

public sealed record ComfortShare(int Expected, int Eligible, int Matched, int Qualified, double? Percent,
    double? Low, double? High, double? Difference = null, double? DifferenceLow = null, double? DifferenceHigh = null);
public sealed record ComfortPeriod(int Index, ComfortShare[] Cities);
public sealed record ComfortCriterion(Guid LevelId, double Weight, double ScaleLow, double ScaleHigh,
    bool HigherIsBetter, double? MinimumShare);
public enum ComfortRankStatus { Ranked, InsufficientCoverage, NoCommonCoverage, Filtered }
public sealed record ComfortScore(ComfortCriterion Criterion, double Percent, double Normalized, double Contribution);
public sealed record ComfortRankRow(int CityId, ComfortRankStatus Status, double? Score = null,
    ComfortScore[]? Criteria = null, bool Pareto = false, double? Distance = null, double[]? MonthlyDifferences = null,
    Guid? FailedCriterion = null, int MatchedDays = 0);

public static class ComfortComparison
{
    public const int MinimumRankingCoveragePercent = 80;

    public static ComfortPeriod[] Calendar(ComfortResult result, int level, bool cumulative, bool seasonal,
        CancellationToken token = default)
    {
        var dates = result.Cities[0].Days.Select(day => day.Date).ToArray();
        return Enumerable.Range(1, seasonal ? 4 : 12).Select(index =>
        {
            token.ThrowIfCancellationRequested();
            var groups = Enumerable.Range(0, dates.Length).Where(i => Bucket(dates[i], seasonal) == index)
                .GroupBy(i => dates[i].Year + (seasonal && dates[i].Month == 12 ? 1 : 0))
                .Where(group => !seasonal || index != 1 || group.Key > result.Range.First && group.Key <= result.Range.Last)
                .Select(group => (group.Key, Indices: group.ToArray())).ToArray();
            var all = groups.SelectMany(group => group.Indices).ToArray();
            var participants = result.Cities.Where(city => all.Any(i => city.Days[i].LevelNumber.HasValue)).ToArray();
            var matched = groups.Select(group => (group.Key, Indices: group.Indices.Where(i =>
                participants.Length > 0 && participants.All(city => city.Days[i].LevelNumber.HasValue)).ToArray())).ToArray();
            var reference = result.Cities[0];
            var shares = result.Cities.Select(city => MakeShare(city, reference, all, matched, level, cumulative, token)).ToArray();
            return new ComfortPeriod(index, shares);
        }).ToArray();
    }

    private static int Bucket(DateOnly date, bool seasonal) => seasonal ? date.Month % 12 / 3 + 1 : date.Month;

    private static ComfortShare MakeShare(ComfortCity city, ComfortCity reference, int[] all, (int Year, int[] Indices)[] groups,
        int level, bool cumulative, CancellationToken token)
    {
        var eligible = all.Count(i => city.Days[i].LevelNumber.HasValue);
        if (eligible == 0) return new(all.Length, 0, 0, 0, null, null, null);
        var byYear = groups.Where(group => group.Indices.Length > 0)
            .Select(group => (group.Year, Hits: group.Indices.Count(i => Comfort.Qualifies(city.Days[i], level, cumulative)),
                Count: group.Indices.Length)).ToArray();
        var count = byYear.Sum(year => year.Count);
        var hits = byYear.Sum(year => year.Hits);
        if (count == 0) return new(all.Length, eligible, 0, 0, null, null, null);
        var percent = 100d * hits / count;
        var paired = city.CityId == reference.CityId || !all.Any(i => reference.Days[i].LevelNumber.HasValue) ? []
            : groups.Where(group => group.Indices.Length > 0).Select((group, i) =>
                (Hits: byYear[i].Hits - group.Indices.Count(j => Comfort.Qualifies(reference.Days[j], level, cumulative)),
                    Count: group.Indices.Length)).ToArray();
        var bounds = hits != 0 && hits != count ? Bootstrap(byYear.Select(year => (year.Hits, year.Count)).ToArray(), token) : default;
        var deltaBounds = paired.Any(year => year.Hits != 0) ? Bootstrap(paired, token) : default;
        return new(all.Length, eligible, count, hits, percent, bounds.Low, bounds.High,
            paired.Length == 0 ? null : 100d * paired.Sum(year => year.Hits) / count, deltaBounds.Low, deltaBounds.High);
    }

    private static (double? Low, double? High) Bootstrap((int Hits, int Count)[] byYear, CancellationToken token)
    {
        if (byYear.Length < 8) return default;
        var random = new Random(43013);
        var distribution = new double[1000];
        for (var draw = 0; draw < distribution.Length; draw++)
        {
            token.ThrowIfCancellationRequested();
            var sampleCount = 0;
            var sampleHits = 0;
            for (var sample = 0; sample < byYear.Length; sample++)
            {
                var year = byYear[random.Next(byYear.Length)];
                sampleCount += year.Count;
                sampleHits += year.Hits;
            }
            distribution[draw] = 100d * sampleHits / sampleCount;
        }
        Array.Sort(distribution);
        return (distribution[24], distribution[974]);
    }

    public static bool ValidCriteria(ComfortProfile profile, IReadOnlyList<ComfortCriterion> criteria) =>
        criteria.Count > 0 && criteria.Count <= profile.Levels.Length &&
        criteria.Select(item => item.LevelId).Distinct().Count() == criteria.Count &&
        criteria.All(item => profile.Levels.Any(level => level.Id == item.LevelId) &&
            double.IsFinite(item.Weight) && item.Weight is >= 0 and <= 100 &&
            item.ScaleLow >= 0 && item.ScaleHigh <= 100 && item.ScaleLow < item.ScaleHigh &&
            (!item.MinimumShare.HasValue || item.MinimumShare is >= 0 and <= 100)) &&
        criteria.Any(item => item.Weight > 0);

    public static ComfortRankRow[] Rank(ComfortResult result, IReadOnlyList<ComfortCriterion> criteria,
        int? referenceCityId, CancellationToken token = default)
    {
        if (!ValidCriteria(result.Profile, criteria)) throw new ArgumentException("Invalid comfort ranking criteria.", nameof(criteria));
        if (result.Cities.Length == 0) return [];
        var levelNumbers = criteria.Select(item => Array.FindIndex(result.Profile.Levels, level => level.Id == item.LevelId) + 1).ToArray();
        var rows = new List<ComfortRankRow>();
        var dates = result.Cities[0].Days.Select(day => day.Date).ToArray();
        var byMonth = Enumerable.Range(1, 12).Select(month => Enumerable.Range(0, dates.Length)
            .Where(i => dates[i].Month == month).ToArray()).ToArray();
        bool Enough(int count, int total) => (long)count * 100 >= (long)total * MinimumRankingCoveragePercent;
        var candidates = result.Cities.Where(city =>
        {
            token.ThrowIfCancellationRequested();
            if (byMonth.All(month => Enough(month.Count(i => city.Days[i].LevelNumber.HasValue), month.Length))) return true;
            rows.Add(new(city.CityId, ComfortRankStatus.InsufficientCoverage));
            return false;
        }).ToArray();
        var aligned = byMonth.Select(month => month.Where(i => candidates.All(city =>
            city.Days[i].LevelNumber.HasValue)).ToArray()).ToArray();
        if (aligned.Where((month, i) => !Enough(month.Length, byMonth[i].Length)).Any())
            return rows.Concat(candidates.Select(city => new ComfortRankRow(city.CityId, ComfortRankStatus.NoCommonCoverage))).ToArray();
        var all = aligned.SelectMany(month => month).ToArray();
        var weight = criteria.Sum(item => item.Weight);
        var reference = candidates.FirstOrDefault(city => city.CityId == referenceCityId);
        double Percent(ComfortCity city, int[] indices, int index) =>
            100d * indices.Count(i => Comfort.Qualifies(city.Days[i], levelNumbers[index], true)) / indices.Length;
        double Normalize(double value, ComfortCriterion criterion)
        {
            var normalized = 100 * Math.Clamp((value - criterion.ScaleLow) / (criterion.ScaleHigh - criterion.ScaleLow), 0, 1);
            return criterion.HigherIsBetter ? normalized : 100 - normalized;
        }
        foreach (var city in candidates)
        {
            token.ThrowIfCancellationRequested();
            var scores = criteria.Select((item, index) =>
            {
                var share = Percent(city, all, index);
                var normalized = Normalize(share, item);
                return new ComfortScore(item, share, normalized, normalized * item.Weight / weight);
            }).ToArray();
            var failed = scores.FirstOrDefault(item => item.Criterion.MinimumShare is double minimum && item.Percent < minimum);
            if (failed is not null)
            {
                rows.Add(new(city.CityId, ComfortRankStatus.Filtered, Criteria: scores,
                    FailedCriterion: failed.Criterion.LevelId, MatchedDays: all.Length));
                continue;
            }
            var differences = reference is null ? null : aligned.Select(month => Math.Sqrt(scores.Select((score, index) =>
            {
                var delta = Normalize(Percent(city, month, index), score.Criterion) -
                    Normalize(Percent(reference, month, index), score.Criterion);
                return delta * delta * score.Criterion.Weight / weight;
            }).Sum())).ToArray();
            rows.Add(new(city.CityId, ComfortRankStatus.Ranked, scores.Sum(score => score.Contribution), scores,
                Distance: differences is null ? null : Math.Sqrt(differences.Average(delta => delta * delta)),
                MonthlyDifferences: differences, MatchedDays: all.Length));
        }
        var ranked = rows.Where(row => row.Status == ComfortRankStatus.Ranked).ToArray();
        return ranked.Select(row => row with
        {
            Pareto = !ranked.Any(other => other.CityId != row.CityId && Dominates(other.Criteria!, row.Criteria!))
        }).OrderByDescending(row => row.Score).ThenBy(row => row.CityId)
            .Concat(rows.Where(row => row.Status != ComfortRankStatus.Ranked)).ToArray();
    }

    private static bool Dominates(ComfortScore[] first, ComfortScore[] second) =>
        first.Zip(second).All(pair => pair.First.Normalized >= pair.Second.Normalized) &&
        first.Zip(second).Any(pair => pair.First.Normalized > pair.Second.Normalized);
}

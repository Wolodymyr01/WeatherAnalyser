"""Independent statistical reference verification suite using pinned NumPy and SciPy (Issue #53).

Reads a versioned JSON fixture emitted by:
  dotnet run --project tests/WeatherAnalyser.Checks -- --export-stat-reference <json_path>

Compares WeatherAnalyser.Core outputs against independently implemented NumPy/SciPy calculations
with explicit estimand/parameterization alignment and documented tolerances.
"""
import json
import math
import sys
from collections import defaultdict
import numpy as np
from scipy import integrate, stats


def assert_close(label: str, actual: float, expected: float, tol: float) -> None:
    if actual is None or expected is None or not (math.isfinite(actual) and math.isfinite(expected)):
        raise AssertionError(f"{label}: non-finite comparison actual={actual!r} expected={expected!r}")
    diff = abs(actual - expected)
    if diff > tol:
        raise AssertionError(f"{label}: actual={actual:.12g} expected={expected:.12g} diff={diff:.3e} > tol={tol:.1e}")


def verify_summary(data: dict) -> None:
    std = data["SummaryStandard"]
    arr = np.array(std["Values"], dtype=np.float64)
    assert_close("Summary.Mean", std["Mean"], float(np.mean(arr)), 1e-12)
    assert_close("Summary.Sd (ddof=1)", std["Sd"], float(np.std(arr, ddof=1)), 1e-12)
    # WeatherAnalyser Summary.Quantile uses Type-7 linear interpolation (NumPy method='linear')
    assert_close("Summary.P10 (Type-7)", std["P10"], float(np.quantile(arr, 0.10, method="linear")), 1e-12)
    assert_close("Summary.Median (Type-7)", std["Median"], float(np.quantile(arr, 0.50, method="linear")), 1e-12)
    assert_close("Summary.P90 (Type-7)", std["P90"], float(np.quantile(arr, 0.90, method="linear")), 1e-12)
    # Adjusted Fisher-Pearson sample skewness (scipy.stats.skew(bias=False))
    assert_close("Summary.Skewness (bias=False)", std["Skewness"], float(stats.skew(arr, bias=False)), 1e-10)

    const = data["SummaryConstant"]
    assert_close("Constant.Sd", const["Sd"], 0.0, 1e-12)
    assert const["Skewness"] is None, "Constant series skewness must be null"

    single = data["SummarySingle"]
    assert single["Sd"] is None and single["Skewness"] is None, "Single-element SD/skewness must be null"


def verify_correlation(data: dict) -> None:
    corr = data["CorrelationPair"]
    x = np.array(corr["X"], dtype=np.float64)
    y = np.array(corr["Y"], dtype=np.float64)
    assert corr["Pairs"] == len(x) == len(y)
    ref_pearson = float(stats.pearsonr(x, y).statistic)
    ref_spearman = float(stats.spearmanr(x, y).statistic)
    assert_close("Correlation.Pearson", corr["Pearson"], ref_pearson, 1e-10)
    assert_close("Correlation.Spearman", corr["Spearman"], ref_spearman, 1e-10)


def verify_trends(data: dict) -> None:
    for name in ("TrendLinear", "TrendTies", "TrendConstant"):
        t = data[name]
        years = np.array(t["Years"], dtype=np.float64)
        vals = np.array(t["Values"], dtype=np.float64)
        ols_per_decade = float(stats.linregress(years, vals).slope) * 10.0
        sen_per_decade = float(stats.theilslopes(vals, years).slope) * 10.0
        assert_close(f"{name}.OLS", t["RegressionPerDecade"], ols_per_decade, 1e-9)
        assert_close(f"{name}.Sen", t["SenPerDecade"], sen_per_decade, 1e-9)
        if name != "TrendConstant":
            tau = float(stats.kendalltau(years, vals, variant="b").statistic)
            assert_close(f"{name}.KendallTau-b", t["KendallTau"], tau, 1e-10)

    small = data["TrendSmallTwoYears"]
    assert small["RegressionPerDecade"] is None and small["SenPerDecade"] is None, "2-year trend must be null"


def verify_normal_and_evt(data: dict) -> None:
    norm = data["NormalStandard"]
    # WeatherAnalyser applies 0.00001 C tolerance for AtOrAbove boundary
    boundary = norm["Threshold"] - 0.00001
    expected_day = float(100.0 * (1.0 - stats.norm.cdf(boundary, loc=norm["Mean"], scale=norm["Sd"])))
    assert_close("Normal.DayPercent", norm["DayPercent"], expected_day, 1e-4)
    rho = norm["Correlation"]
    z = (norm["Mean"] - boundary) / norm["Sd"]

    def joint(limit: float) -> float:
        if rho >= 1:
            return float(stats.norm.cdf(limit))
        return integrate.quad(lambda u: stats.norm.pdf(u) * stats.norm.cdf(
            (limit + math.sqrt(rho) * u) / math.sqrt(1 - rho)) ** 10, -9, 9)[0]

    assert_close("Normal.AllPercent", norm["AllPercent"], 100 * joint(z), 1e-4)
    assert_close("Normal.AnyPercent", norm["AnyPercent"], 100 * (1 - joint(-z)), 1e-4)

    # Independent L-moments GEV check (Hosking & Wallis 1997)
    evt = data["EvtGev35Years"]
    assert evt["Status"] == "Available"
    maxima = np.sort(np.array(evt["AnnualMaxima"], dtype=np.float64))
    n = len(maxima)
    idx = np.arange(n, dtype=np.float64)
    b0 = float(np.mean(maxima))
    b1 = float(np.sum(idx * maxima) / (n * (n - 1)))
    b2 = float(np.sum(idx * (idx - 1) * maxima) / (n * (n - 1) * (n - 2)))
    l1 = b0
    l2 = 2.0 * b1 - b0
    l3 = 6.0 * b2 - 6.0 * b1 + b0
    t3 = l3 / l2
    c = 2.0 / (3.0 + t3) - math.log(2.0) / math.log(3.0)
    k = 7.8590 * c + 2.9554 * c * c
    xi = -k  # standard GEV shape sign convention (xi = -k)
    gamma_val = math.gamma(1.0 + k)
    alpha = (l2 * k) / (gamma_val * (1.0 - 2.0 ** (-k))) if abs(k) > 1e-6 else l2 / math.log(2.0)
    mu = l1 - alpha * (1.0 - gamma_val) / k if abs(k) > 1e-6 else l1 - 0.5772156649015329 * alpha
    p10 = 1.0 - 1.0 / 10.0
    rl10 = mu + (alpha / xi) * ((-math.log(p10)) ** (-xi) - 1.0) if abs(xi) > 1e-6 else mu - alpha * math.log(-math.log(p10))
    assert_close("EVT.GEV.10Y", evt["ReturnLevel10Y"], rl10, 1e-2)

    assert data["EvtShort20Years"]["Status"] == "TooFewSamples"


def verify_gpd(data: dict) -> None:
    fixture = data["Gpd"]
    assert fixture["Status"] == "Available"
    values = np.asarray(fixture["DailyMaxima"], dtype=float)
    threshold = float(np.quantile(values, .95, method="linear"))
    assert_close("GPD.threshold", fixture["Threshold"], threshold, 1e-10)
    # This fixture places every exceedance away from the boundary and more than
    # three days from overlapping exceedances, so each peak is one cluster.
    peak_indices = np.flatnonzero(values > threshold)
    assert peak_indices[0] >= 3 and peak_indices[-1] < len(values) - 3
    assert np.all(np.diff(peak_indices) >= 4)
    excesses = values[peak_indices] - threshold
    assert fixture["Clusters"] == len(excesses)
    mean = float(np.mean(excesses))
    spread = float(np.abs(excesses[:, None] - excesses).sum() / (2 * len(excesses) * (len(excesses) - 1)))
    shape = 2 - mean / spread
    scale = mean * (1 - shape)
    assert_close("GPD.shape", fixture["Shape"], shape, 1e-10)
    assert_close("GPD.scale", fixture["Scale"], scale, 1e-10)
    probability = 1 + math.log(.9) / (len(excesses) / fixture["Years"])
    expected = stats.genpareto.ppf(probability, shape, loc=threshold, scale=scale)
    assert_close("GPD.10Y", fixture["ReturnLevel10Y"], float(expected), 1e-8)


def verify_empirical(data: dict) -> None:
    values = np.asarray(data["PersistentSamples"], dtype=float)
    fixture = data["EmpiricalPersistent"]
    means = values.mean(axis=1)
    independently_correlated = abs(stats.pearsonr(means[:-1], means[1:]).statistic) >= .2
    assert fixture["BlockYears"] == (2 if independently_correlated else 1)
    yearly_hits = np.count_nonzero(values >= data["NormalStandard"]["Threshold"] - 1e-5, axis=1)
    assert fixture["Events"] == yearly_hits.sum() and fixture["Observations"] == values.size
    assert_close("Empirical.percent", fixture["Percent"], 100 * yearly_hits.sum() / values.size, 1e-12)
    starts = np.random.default_rng(4118).integers(0, len(values), size=(30_000, len(values) // 2))
    block_hits = yearly_hits[starts] + yearly_hits[(starts + 1) % len(values)]
    low, high = 100 * np.quantile(block_hits.sum(axis=1) / values.size, [.025, .975])
    # Different seeded random streams and draw counts warrant a Monte Carlo tolerance.
    assert_close("Empirical.block.low", fixture["Low95"], float(low), 4.0)
    assert_close("Empirical.block.high", fixture["High95"], float(high), 4.0)
    assert data["EmpiricalShortFiveYears"]["Low95"] is None


def verify_backtest(data: dict) -> None:
    observations = defaultdict(lambda: defaultdict(list))
    for row in data["BacktestInput"]:
        segment = (row["Month"], min((row["Day"] - 1) // 10, 2))
        observations[segment][row["Year"]].append(row["Value"])

    predictions = []
    outcomes = []
    threshold = data["NormalStandard"]["Threshold"] - 1e-5
    for years in observations.values():
        hits = 0
        count = 0
        for index, (_, values) in enumerate(sorted(years.items())):
            actual = np.asarray(values) >= threshold
            if index >= 10:
                predictions.extend([hits / count] * len(actual))
                outcomes.extend(actual)
            hits += int(actual.sum())
            count += len(actual)
    p = np.asarray(predictions)
    y = np.asarray(outcomes, dtype=float)
    clipped = np.clip(p, 1e-6, 1 - 1e-6)
    fixture = data["BacktestSummary"]
    assert len(p) == fixture["CalibrationTotalCount"]
    assert_close("Backtest.Brier", fixture["CandidateBrier"], float(np.mean((p - y) ** 2)), 1e-10)
    assert_close("Backtest.LogLoss", fixture["CandidateLogLoss"],
                 float(-np.mean(y * np.log(clipped) + (1 - y) * np.log1p(-clipped))), 1e-10)
    bins = np.minimum((10 * p).astype(int), 9)
    for i, bin_stats in enumerate(fixture["CandidateCalibration"]):
        mask = bins == i
        assert bin_stats["Count"] == int(mask.sum())
        if mask.any():
            assert_close(f"Calibration[{i}].prediction", bin_stats["MeanPrediction"], float(p[mask].mean()), 1e-10)
            assert_close(f"Calibration[{i}].observed", bin_stats["Observed"], float(y[mask].mean()), 1e-10)


def main() -> int:
    if len(sys.argv) != 2:
        print("Usage: python tests/verify_stat_reference.py <stat_reference_json>", file=sys.stderr)
        return 2

    with open(sys.argv[1], "r", encoding="utf-8") as f:
        data = json.load(f)

    assert data["FixtureVersion"] == 2, f"Unsupported fixture version: {data['FixtureVersion']}"
    verify_summary(data)
    verify_correlation(data)
    verify_trends(data)
    verify_normal_and_evt(data)
    verify_gpd(data)
    verify_empirical(data)
    verify_backtest(data)
    print(f"Independent NumPy/SciPy statistical reference check passed (fixture v{data['FixtureVersion']}, app {data['AppVersion']}).")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

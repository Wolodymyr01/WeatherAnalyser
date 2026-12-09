# Independent Statistical Reference Suite (Issue #53)

WeatherAnalyser cross-checks its pure-C# statistical kernel against an independent, test-only Python (`NumPy` + `SciPy`) reference oracle in CI. Python is **never** a runtime dependency of the desktop application or CLI.

## Commands

```powershell
# Export versioned deterministic statistical fixture JSON from WeatherAnalyser.Core
dotnet run --project tests/WeatherAnalyser.Checks -- --export-stat-reference artifacts/stat-reference.json

# Verify against pinned NumPy/SciPy reference implementation
python -m pip install -r tests/requirements-stat-ref.txt
python tests/verify_stat_reference.py artifacts/stat-reference.json
```

## Estimands, Parameterizations & Tolerances (Fixture v2)

| Domain | C# Kernel | Independent Reference Estimand | Tolerance |
| :--- | :--- | :--- | :--- |
| **Summary & Quantiles** | `Summary.From`, `Summary.Quantile` | `np.mean`, `np.std(ddof=1)`, Type-7 `np.quantile(..., method="linear")`, adjusted Fisher–Pearson `scipy.stats.skew(bias=False)` | `1e-12` (skew `1e-10`) |
| **Correlation** | `TemperatureCorrelation.CalculatePair` | `scipy.stats.pearsonr`, `scipy.stats.spearmanr` on aligned anomaly pairs | `1e-10` |
| **Linear & Nonparametric Trends** | `ClimateTrends.Calculate` | `scipy.stats.linregress` × 10, `scipy.stats.theilslopes` × 10, tie-adjusted `scipy.stats.kendalltau(variant="b")` | `1e-9` (τ `1e-10`) |
| **Normal & Joint Probability** | `TemperatureProbability.Calculate` | SciPy marginal normal CDF and adaptive one-dimensional integration of the conditional joint Gaussian probability | `1e-4` percentage points |
| **Autocorrelation & Block Bootstrap** | `EmpiricalProbability.Calculate` | SciPy lag-one Pearson correlation on yearly means and independently seeded NumPy circular two-year blocks, with a short-history availability check | Exact counts and block selection, four percentage points for Monte Carlo endpoints |
| **Extreme Value Theory (GEV)** | `ExtremeValue.Calculate` | Independent Hosking & Wallis (1997) L-moments GEV fit & 10-year return level + `< 30`-year `TooFewSamples` guard | `1e-2` °C |
| **Extreme Value Theory (GPD)** | `ExtremeValue.Calculate` | Type-7 threshold, separated synthetic clusters, pairwise absolute-difference L-moment, SciPy GPD quantile under the fitted annual cluster rate | `1e-8` °C for the 10-year return level |
| **Backtesting & Calibration** | `ProbabilityBacktest.Calculate` | Independently grouped chronological observations, outcome-weighted empirical Brier score and clipped log loss, ten-bin calibration counts and means | Exact counts, `1e-10` for scores and bin means |

## Runtime Budget & Limitations

- The fixture exporter and verifier run offline once the pinned NumPy and SciPy packages are installed. Candidate CI records the run against its commit.
- **Methodological caveat**: Agreement with NumPy/SciPy confirms numerical and parameterization correctness of the C# implementation; it does **not** by itself validate meteorological or stationarity assumptions (e.g., Gaussianity or stationary GEV/GPD return levels under a changing climate).

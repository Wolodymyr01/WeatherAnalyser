# WeatherAnalyser

WeatherAnalyser is a Windows desktop application (WPF / .NET 10) for comparing historical climate patterns across up to four cities using Open-Meteo's ERA5 reanalysis archive, downloaded on demand and cached locally.

## Features

- **City search & local cache**: Browse recent and cached cities grouped by country, filter locally as you type, or search Open-Meteo. Downloaded hourly data is stored in compressed, resumable UTC chunks under `%LOCALAPPDATA%\WeatherAnalyser` with a configurable 1–100 city limit.
- **Local-time windows and historical periods**: Analyse a city-local time window or all local hours, using the latest 20 or 30 complete years or an inclusive custom year range.
- **Temperature & baseline comparisons**: Interactive 10-day period charts (min, mean, max) with drag-to-zoom, sortable monthly statistics, and half-year mean difference tables relative to a chosen baseline city.
- **Thresholds & distributions**: Yearly and monthly threshold-crossing counts, histograms, normal Q–Q plots with skewness and correlation diagnostics, and positive rain/snow distributions.
- **Climate trends**: Annual and seasonal temperature series, selectable reference normals, rolling means, and regression and Sen slopes with Mann–Kendall diagnostics.
- **Probability**: Normal-model and observed threshold probabilities for a single day, at least one day, and every day in each calendar segment, with bootstrap intervals and chronological model backtesting.
- **Precipitation & weather types**: Full-day rain, snowfall, and total precipitation charts and tables, plus hourly WMO weather-type shares.
- **Optional weather variables**: Download humidity, dew point, wind speed and gusts, apparent temperature, cloud cover, solar energy, and bright sunshine when needed. Compare monthly values and inspect coverage across cached cities.
- **Weather comfort**: Define ordered preference levels, compare their historical frequency, and rank cached cities by the levels you care about.
- **Extreme weather and travel**: Explore historical extremes and spells, check fitted return levels, and compare trip start dates against an editable comfort profile.
- **Offline rankings & saved analyses**: Rank all cached cities by selected metrics without network access, and save/load `.weatheranalysis` files to share or reopen comparisons offline.
- **Light & dark themes**: Switchable theme persisted across restarts alongside recent cities and view settings.

## Getting Started

### Prerequisites

- Windows x64
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (see [global.json](global.json))

### Run from source

```powershell
dotnet run --project src/WeatherAnalyser
```

### Install on Windows

Build or obtain the x64 MSI installer (`artifacts/installer/WeatherAnalyser-Setup-x64.msi`), which bundles the .NET runtime and installs **WeatherAnalyser** for all users.

## Usage Notes

1. **Select cities**: Browse recent/cached cities or click **Search Open-Meteo** to find new ones, then click **Add selected city** (up to 4 cities).
2. **Download & analyse**: Choose a 20- or 30-year period, review the estimated HTTP requests and weighted quota calls, and click **Analyse cities**. Interrupted downloads can be resumed; **Use cached years** opens an available shared period offline.
3. **Time window**: Enter start/end times in 24-hour `HH:mm` format (e.g. `17:00`–`19:00` includes the `17:00` and `18:00` local-time samples) or check **All local hours**, then click **Apply temperature window**.
4. **Statistics → Trends**: Pick a daily temperature statistic, annual or seasonal periods, reference years, and a trailing window. Switch between actual temperatures and anomalies, or select a city to see valid and expected days.
5. **Probability tab**: Pick an analysed city, daily statistic, crossing condition (`≥` or `≤`), and up to five thresholds. **Normal estimates** shows the Gaussian baseline. **Compare with observations** shows the observed frequency and interval for one applied threshold and event. **Backtesting** evaluates the selected threshold on held-out years.
6. **Optional weather downloads**: Choose groups before the first analysis or select **Download missing data** after the base archive is cached. The cost preview counts requests for missing ranges only. While a download runs, select **Analyse cached cities** to compare the complete years already stored for the selected cities. **Stop download** keeps completed chunks for later. The optional analysis tabs appear when the displayed comparison has observations for the group.
7. **Comfort**: Create a profile and order your preference levels from highest to lowest. Use the temperature example as an editable starting point. Select **Analyse cached cities** for monthly or seasonal frequencies. Under **Comfort rankings**, set criterion weights, scoring bounds and minimum shares, then rank cities from the local cache.

## Extreme weather and travel methods

- **Extremes** uses full city-local days. Daily minima and maxima require all expected hourly temperature samples. Daily total precipitation uses the archive's preceding-hour totals, divided by overlap at local midnight and rounded to six decimal places after summing. The split assumes a uniform contribution within the hour. Missing days remain unknown. Annual values require complete days for the relevant variable, and Rx5day requires every trailing five-day window ending in that year. An unset first-year Rx5day can indicate missing December lookback.
- **Annual indices** include maximum daily high (TXx), minimum daily low (TNn), counts of daily lows below 0 °C or above 20 °C, the longest dry and wet portions of runs in the year, and maximum one-day and trailing five-day total precipitation. A wet day has at least 1 mm. The configurable heatwave count is the number of dates belonging to observed runs strictly above the chosen daily high for at least the chosen number of days. This threshold-based index is separate from the percentile-based Climdex warm-spell index. The event lists retain cross-year runs and mark durations next to a gap or archive edge as uncertain. An observed heatwave count can be a lower bound when a run is cut short by missing data.
- **Return levels** use complete annual maxima for the GEV fit (TXx or Rx1day) and declustered daily excesses for GPD. Peaks need three consecutive days at or below the threshold to separate clusters and confirm their edges. The GPD fit uses the 95th daily percentile, with thresholds for precipitation computed from wet days. It shows sensitivity at the 90th and 97th percentiles. GPD annual return levels use a stationary Poisson cluster rate over eligible years. Both fits use L-moments, at least 30 complete years, and GPD also requires at least 30 confirmed clusters. Fits need a supported shape (absolute value at most 0.5), at least 0.90 quantile-plot correlation, and 80% successful bootstrap replicates at the displayed horizon. The correlation is a screening check. The app caps fitted horizons at the smaller of 20 years and half the available complete years, and shows empirical quantiles up to the sample length. Intervals use 300 reproducible year resamples, in circular two-year blocks for consecutive years. Estimates assume a stationary historical climate and can be sensitive to record length, trends, and threshold choice.
- **Travel planner** reuses a saved comfort profile. Specify inclusive start dates in MM-DD format, trip length in consecutive local days, and a minimum number of days at the selected comfort level or better. Optional wet or hot limits count days at or above their full-day thresholds. Each trip must have valid comfort outcomes and any requested daily limits throughout. December departures belong to their start year and require coverage through the final day. The app uses shared start years across all rankable city/date candidates, with February 29 compared separately. At least three shared years are required. Dates with too little individual or shared coverage are listed with their counts. Intervals use 1,000 reproducible whole-year resamples shared across candidates, using circular two-year blocks for at least 20 consecutive shared years. Intervals require eight shared years and both hits and misses. These are historical frequencies, which may change over time.

## Comfort methods

- Each level has one or more numbered groups. Every rule within a group must match at the **same hourly timestamp**, and any group can qualify that hour. Bounds are inclusive and can be open at either end. A city-local day qualifies when the profile's selected number or fraction of its hours matches. An overnight window belongs to the date it starts. Fractional thresholds round the required number of hours up.
- Every eligible day is assigned once to its highest qualifying level. A complete day below all levels is a valid outcome. A day with no expected samples or a missing value for any referenced variable is unavailable, including for OR rules. Rain and bright sunshine thresholds use the reported preceding-hour amounts, and irradiance uses the preceding-hour mean in W/m². The sample is assigned by its timestamp. These rules do not calculate a local-window total.
- The calendar shows either the exact level or that level and all better levels. Its denominator is the number of eligible local dates shared by cities that have eligible days in that calendar bucket. Winter is dated by its January year, and winters that cross the selected range's boundaries are omitted. Counts disclose expected, eligible and matched dates and matched years. The first selected city is the reference for paired differences. Percentile intervals use 1,000 fixed-seed draws of years with matched dates, with both cities kept together in each draw. Intervals require eight matched years and variation between yearly rates. The dashboard explains unavailable intervals, including at observed frequencies of 0% and 100%. These historical extremes still have uncertainty.
- Ranking requires 80% coverage in every calendar month both individually and on the common set of dates. If the common set falls short, the app removes one city at a time, keeping an individually eligible reference city. It prefers removals that recover the most needed dates across deficient months, then cities with the most gaps in those months. Stable city IDs break remaining ties. The resulting cohort supplies one denominator for all scores and distances. Excluded cities and failed hard filters remain listed with a reason. Each criterion uses the share of days at the selected level or better, clamped to its scoring bounds and mapped to 0–100 in the chosen direction. The final score is the weighted mean. Pareto alternatives use the normalized criteria and are unbeaten across them. Similarity is the weighted root-mean-square difference in the normalized monthly signatures from the reference city. Zero distance means identical signatures on these criteria.
- Save a reusable profile as a `.weathercomfort` file and save standalone outcomes as a `.comfortresults` file. A new combined `.weatheranalysis` includes comfort results only when the city order, available period, and dataset identities match and the comfort calculation used the same loaded base comparison. Recalculating the base comparison makes the previous comfort result a separate snapshot. Saved comfort results reopen without downloading data. Profile editing and ranking require no cache migration.

## Optional weather methods

- Humidity at 2 m and total cloud cover use %, dew point and apparent temperature use °C, and wind at 10 m uses km/h. Each day uses the mean of valid hourly samples, or the maximum for gusts. Apparent temperature is supplied by [Open-Meteo's model](https://github.com/open-meteo/open-meteo/blob/main/Sources/App/Helper/Meteorology.swift), which adjusts air temperature for vapour pressure, wind, and available solar radiation.
- Solar energy integrates preceding-hour mean shortwave irradiance (W/m²) over time and reports the daily total in MJ/m². Bright sunshine sums provider estimates of time above the direct normal irradiance threshold of 120 W/m² and displays hours per day. For intervals crossing local midnight, attribute energy and sunshine duration in proportion to overlap. This assumes uniform contribution within the hour. Cloud cover includes all local hours.
- Optional measures use full historical city-local days. An eligible day has complete valid coverage for its variable. Monthly values give each eligible day equal weight. Within each calendar month, cities with eligible days use matching dates across years. A city without eligible days or with no matching dates shows a missing result. Coverage details show eligible and aligned days plus expected, present, and valid observations. A split hourly interval contributes to the observation count of both days. A valid zero remains visible.
- Optional groups use separate files within each city's cache. Existing base archives require no migration. New analysis files store optional results, coverage, and selection IDs for offline reopening. Older analyses load with their original results. Archive availability and coverage can vary by location and date. The app uses the pinned ERA5 model and compatible grid throughout.

## Climate statistics and probability methods

- **Trends** use the mean of daily minima, means, or maxima in the selected local window. The daily statistic uses a complete finite hourly window. Annual and seasonal points require every calendar date in the period to have a daily statistic. A window with no actual samples on a spring clock-change date leaves a missing daily statistic, as does a winter whose December is outside the available history. Winter belongs to the year containing January. A reference normal gives equal weight to eligible seasons or years and requires at least three. Anomalies subtract that normal. The trailing mean requires consecutive complete periods and uses the selected 2–30-year window. Linear regression and Sen's median pairwise slope use actual calendar years, require three complete periods, and report °C per decade. Mann–Kendall reports the signed pair count and tie-adjusted τ. Serial dependence can affect inference, so the interface presents descriptive trend diagnostics. ERA5 trends do not establish attribution.
- **City comparisons** use the same complete reference years for every normal and the same complete analysis years for each city's trend fit. The series still shows each city's available complete periods and gaps.
- **Historical probabilities** use days 1–10, 11–20, and 21 through the end of the month. Daily estimates divide qualifying days by valid days. Any-day and all-days estimates divide qualifying periods by complete year-segments, including 29 February when applicable. Each estimate requires three eligible years. Observations and models use the same inclusive threshold boundaries with a 0.00001 °C tolerance for archive rounding. Values within that tolerance qualify in both directions. The normal baseline uses the period mean and sample standard deviation with an equicorrelated Gaussian model for multi-day events.
- **Uncertainty** uses fixed-seed percentile intervals from 1,000 resamples of whole years. For a history of at least 20 years, use circular two-year blocks when at least 12 adjacent complete year pairs have an absolute lag-one correlation of at least 0.2 in their segment mean temperatures. Otherwise resample single years. The 95% interval requires at least eight eligible years and both hits and misses. Observed frequencies and intervals describe the selected archive and period. Changing climate and longer-range dependence can limit their relevance to future conditions.
- **Backtesting** starts with ten calendar years and expands training by one year before each successive held-out year. For a given calendar segment, the daily forecast is constant within that segment and each valid held-out day receives one score. Any-day and all-days each receive one score per complete held-out segment. The normal model uses the held-out segment's known length. The empirical baseline pools earlier eligible samples. Gaussian KDE uses a training-only bandwidth of `1.06 × SD × n^(-1/5)`. The skew-normal uses training moments and skips unsupported or near-boundary fits. Both daily alternatives require at least 30 nonconstant observations. The Gaussian AR(1) candidate simulates 1,024 stationary paths for each joint forecast using training data. It requires eight complete training segments and an absolute estimated lag-one coefficient from 0.2 to below 0.98. These are exploratory eligibility rules.
- **Model comparison** pairs each candidate with normal on identical held-out outcomes. Brier and natural-log loss are outcome-weighted. Log loss clips forecasts to `[0.000001, 0.999999]`. Calibration uses ten equal-width bins and reports the mean forecast, observed frequency, and sample count per populated bin. A candidate is flagged if both scores improve overall and in a majority of at least five scored years. The normal baseline remains the default. Candidate differences on distinct eligible subsets should be read against each candidate's matched normal scores. Sparse events and finite simulation limit precision. Choosing a threshold after inspecting the evaluations reduces the value of those scores as independent evidence.
- **Offline and saved analyses** compute all results from the loaded city series. Trend controls are stored as optional settings in `.weatheranalysis` files. Older files use the default annual mean, available reference years, and a five-year trailing window. Reopening or recomputing statistics requires no cache or file migration.

> **Note on data & quotas**: ERA5 is gridded reanalysis derived from a weather model; reported grid coordinates appear under **Cache**. Archive lag and local day boundaries can delay the newest full calendar year until early January.

## Historical periods, coverage, and cache

- Use **Custom years** and **Apply years** to preview a range and its archive cost. New requests start at 1941 because the ERA5 archive starts in 1940 and city-local windows need UTC boundary data. The latest selectable year includes a seven-day allowance for archive lag and boundary data. An offline or interrupted comparison uses the longest contiguous run of complete, compatible years shared by all selected cities. Ties use the most recent run. Ranking compares every city against the same requested period and leaves incomplete cities unranked.
- **Cache → Observation coverage** shows counts for the selected month across the displayed years. Expected timestamps come from the hourly UTC grid. Present timestamps have an archive row, and valid observations meet the variable's rules. Temperature uses the selected local window with both repeated autumn hours and only real spring-transition hours. A daily temperature result requires a complete window. All other variables use full local months. Each precipitation total requires complete valid coverage for its own variable. When an accumulation crosses a local month boundary, it counts as one contributing interval in each month and its amount is allocated in proportion to overlap. Weather shares use valid codes. Older saved analyses can be reopened offline and display a dash for coverage they did not store.
- New cache writes use `era5-v2` and record the Open-Meteo ERA5 identity, reported grid, resolution, variable set and units, and dataset schema. Compatible `era5-v1` files remain readable and are preserved on disk. A legacy city evicted from the active cache is marked as retired so its old files do not reappear in the app. Retained legacy files still use disk space. Corrupt chunks are excluded when read and can be replaced by a download. If a provider grid changes, affected chunks cannot be merged. Back up or move the affected city cache before redownloading a consistent history.
- Local logs are written to `%LOCALAPPDATA%\WeatherAnalyser\Logs`. Logs roll daily or at 5 MiB and retain up to 14 files. If the directory is unavailable, the desktop can still run.

## Build and Verify

```powershell
dotnet build WeatherAnalyser.slnx
dotnet run --project tests/WeatherAnalyser.Checks
dotnet run --project tests/WeatherAnalyser.Checks -- --ui artifacts/ui-checks
dotnet run --project tests/WeatherAnalyser.Checks -- --live
.\packaging\Build-Installer.ps1
```

- `tests/WeatherAnalyser.Checks` runs core unit, archive contract, and cache/resume checks offline.
- `--ui` renders the desktop UI with synthetic fixtures and writes screenshots.
- `--live` sends small live verification requests to Open-Meteo.
- `Build-Installer.ps1` publishes a self-contained `win-x64` build and packages the WiX MSI installer.

## Data Sources

- [Open-Meteo Historical Weather API](https://open-meteo.com/en/docs/historical-weather-api)
- [Open-Meteo Geocoding API](https://open-meteo.com/en/docs/geocoding-api)
- [Open-Meteo Usage & Pricing](https://open-meteo.com/en/pricing)

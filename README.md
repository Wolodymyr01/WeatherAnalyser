# WeatherAnalyser

WeatherAnalyser is a Windows desktop application (WPF / .NET 10) for comparing historical climate patterns across up to four cities using Open-Meteo's ERA5 reanalysis archive, downloaded on demand and cached locally.

## Features

- **City search & local cache**: Browse recent and cached cities grouped by country, filter locally as you type, or search Open-Meteo. Downloaded hourly data is stored in compressed, resumable UTC chunks under `%LOCALAPPDATA%\WeatherAnalyser` with a configurable 1–100 city limit.
- **Local-time windows and historical periods**: Analyse a city-local time window or all local hours, using the latest 20 or 30 complete years or an inclusive custom year range.
- **Temperature & baseline comparisons**: Interactive 10-day period charts (min, mean, max) with drag-to-zoom, sortable monthly statistics, and half-year mean difference tables relative to a chosen baseline city.
- **Thresholds & distributions**: Yearly and monthly threshold-crossing counts, histograms, normal Q–Q plots with skewness and correlation diagnostics, and positive rain/snow distributions.
- **Probability**: Normal-model threshold probabilities (single day, at least one day, and every day in each 10-day period) using each period's mean, standard deviation, and within-period correlation.
- **Precipitation & weather types**: Full-day rain, snowfall, and total precipitation charts and tables, plus hourly WMO weather-type shares.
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
4. **Probability tab**: Pick an analysed city, daily statistic, crossing condition (`≥` or `≤`), and up to five thresholds. For each of the 36 calendar periods (days 1–10, 11–20, 21–end), single-day probability is estimated from the period's mean and standard deviation, and multi-day probabilities (*At least one* and *Every day*) account for within-period correlation across complete years.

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

# WeatherAnalyser

WeatherAnalyser is a Windows desktop application (WPF / .NET 10) for comparing historical climate patterns across up to four cities using Open-Meteo's ERA5 reanalysis archive, downloaded on demand and cached locally.

## Features

- **City search & local cache**: Browse recent and cached cities grouped by country, filter locally as you type, or search Open-Meteo. Downloaded hourly data is stored in compressed, resumable UTC chunks under `%LOCALAPPDATA%\WeatherAnalyser` with a configurable 1–100 city limit.
- **Custom local-time windows**: Analyse any 24-hour local-time window (including overnight windows and DST/historical offset transitions via Windows ICU) or all local hours across the latest 20 or 30 complete calendar years.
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

# Alternative Archive Providers Evaluation & Bias Notes (Issue #30)

## 1. Provider Evaluation Summary

| Provider / Dataset | Resolution | Temporal Range | Auth & Quota | Implemented Status | Key Tradeoffs |
|---|---|---|---|---|---|
| **Open-Meteo ERA5** *(default)* | `0.25°` (~28 km) | 1940–present (hourly UTC) | Free, no API key, weighted call budget | Production baseline (`era5-v2`) | Global land+sea coverage; smooths steep terrain and narrow coastlines |
| **Open-Meteo ERA5-Land** | `0.1°` (~9 km) | 1950–present (hourly UTC) | Free, no API key, same weighted budget | **Implemented validated adapter (`era5-land-v1`)** | ~2.5× finer spatial resolution and better orography; land-only mask (coastal/small islands can have missing cells) |
| **Station Data (NOAA ISD / Meteostat)** | Point weather station | Station-specific | Bulk/station ID lookup; no single uniform hourly QC | Evaluated, deferred | True local measurements, but frequent station relocations, sensor gaps, missing snowfall/solar, and non-uniform WMO codes require explicit QC and station-distance metadata |
| **Copernicus CDS (ERA5 / ERA5-Land NetCDF/GRIB)** | `0.25°` / `0.1°` | 1940–present | Requires personal CDS account + API token + async job queue | Evaluated, deferred | Ideal for bulk regional gridded downloads (see `#26`), but adds credential management, queue latency, and NetCDF/GRIB decoding dependencies |
| **CMIP6 Climate Projections** | `0.25°–1.0°` | Historical + SSP scenarios (2015–2100) | Open-Meteo Climate API (daily) | **Strictly separated** (`ClimateProjectionIdentity`) | Scenario-based model projections are **not** historical observations and must never be mixed into `WeatherCache` or empirical probability baselines |

---

## 2. Validated ERA5-Land Adapter & Cache Isolation

- `OpenMeteoArchiveAdapter` queries `models=era5_land` and enforces ERA5-Land's `1950` start year (`FirstSupportedYearFor(ArchiveProviderId.OpenMeteoEra5Land) == 1950`) and rejects all-null sea-masked responses.
- ERA5-Land chunks are stored under `%LOCALAPPDATA%\WeatherAnalyser\era5-land-v1\<cityId>\`, completely isolated from `era5-v2` and legacy `era5-v1`.
- `DatasetIdentity` records `Model = "ERA5-Land"` and `ResolutionDegrees = 0.1`. `CityHistory.CoversYear` rejects any attempt to mix `ERA5` and `ERA5-Land` chunks in the same city series, and `AnalyticalCache` keys include `DatasetIdentity` so rankings never cross-contaminate across providers.

---

## 3. Matched-Observation Bias Diagnostics (`ProviderComparison`)

When comparing `ERA5` (`0.25°`) and `ERA5-Land` (`0.1°`) for the same city, `ProviderComparison.Compare` aligns strictly on identical UTC timestamps and complete matched local days (never imputing missing values) and reports:
- **Grid distance (km)** and **elevation difference (m)** between the two reported grid centers
- **Hourly temperature**, **daily mean temperature**, and **daily precipitation** paired `Mean Bias (Candidate − Reference)`, `MAE`, `RMSE`, Pearson `r`, and `P10 / Median / P90` differences

### Expected Physical Bias Mechanisms
1. **Orographic / elevation lapse-rate bias:** Because ERA5-Land's `0.1°` grid resolves valleys and foothills better than ERA5's `0.25°` grid, elevation differences of 100–400 m in mountainous or foothill cities commonly produce systematic temperature offsets of ~0.6–2.5 °C (standard environmental lapse rate ~6.5 °C/km).
2. **Coastal land-sea contrast:** ERA5 `0.25°` cells near coasts can blend marine air with land, dampening diurnal temperature range compared to land-only `0.1°` ERA5-Land cells.
3. **Precipitation extremes:** Finer spatial averaging in ERA5-Land reduces areal dilution of convective rainfall peaks compared to `0.25°` cells.

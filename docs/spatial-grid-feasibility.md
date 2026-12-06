# Spatial Grid Analytics Feasibility Study (Issue #26)

**Status:** Feasibility study & isolated prototype complete — **awaiting owner review before any production raster layer implementation.**

---

## 1. Objective

Evaluate the technical, quota, storage, and meteorological feasibility of adding gridded regional climate layers to WeatherAnalyser using Open-Meteo's ERA5 reanalysis archive (`0.25° × 0.25°`), and establish a clear decision gate before implementing production raster layers.

---

## 2. Quantitative Quota, Download Time & Storage Analysis

All estimates below are computed deterministically by `SpatialGridFeasibility.Evaluate` using the app's exact `OpenMeteoClient.EstimateArchiveCalls` weighting (`max(1, fields/10 * max(1, days/14))`) and Open-Meteo free-tier limits (`600/min`, `5,000/hr`, `10,000/day`, `300,000/month`).

### 2.1 Base variables only (5 fields, 30-year period = 30 full years + 2 UTC boundary slices ≈ 393 weighted calls/cell)

| Region | Grid Step | Cells | Approx. Spacing (N–S × E–W) | Weighted Calls | % of Daily Free Quota | Min. Download Time (Free Tier) | Raw Hourly Cache (`.hours.gz`) | Derived Monthly Grid | Feasibility Tier |
|---|---:|---:|---|---:|---:|---:|---:|---:|---|
| Metro / local (`2° × 2°`, Warsaw) | `0.25°` | 81 | 28 × 17 km | ~31,833 | 318% | 3.2 days | ~486 MiB | ~0.20 MiB | Quota-constrained |
| Country — Poland (`6° × 10°`) | `1.00°` | 77 | 111 × 68 km | ~30,261 | 303% | 3.0 days | ~462 MiB | ~0.19 MiB | Quota-constrained |
| Country — Poland (`6° × 10°`) | `0.25°` | 1,025 | 28 × 17 km | ~402,825 | 4,028% | 40.3 days (>1 mo) | ~6.0 GiB | ~2.56 MiB | **Infeasible on free API** |
| Central/Western Europe (`15° × 20°`) | `0.25°` | 4,941 | 28 × 18 km | ~1,941,813 | 19,418% | 194 days (>6 mo) | ~29.0 GiB | ~12.4 MiB | **Infeasible on free API** |
| Continental Europe (`35° × 45°`) | `0.25°` | 25,521 | 28 × 16 km | ~10,029,753 | 100,298% | 1,003 days (>2.7 yr) | ~150 GiB | ~63.8 MiB | **Infeasible on free API** |

### 2.2 Adding Optional Variable Groups (#15)
Adding all 4 optional variable groups (`Humidity`, `Wind`, `ApparentTemperature`, `SolarAndCloud`) roughly **triples** HTTP requests and weighted calls (~900–1,100 weighted calls/cell for 30 years) and increases raw hourly storage to ~0.68 MiB/cell/year (~20 MiB/cell for 30 years).

---

## 3. Resolution, Meteorological & Interpolation Limits

1. **ERA5 `0.25°` resolution (~17–28 km):**
   - Represents grid-cell averages, not point station measurements.
   - Smooths over steep terrain (Alps, Carpathians, coastal cliffs), urban heat islands, and sharp land–sea transitions.
   - `cell_selection=land` snaps coastal queries to land cells, which can distort coastal grids if sea cells are not explicitly masked.
2. **Why interpolating sparse cached cities is discouraged:**
   - Naive IDW, bilinear, or ordinary kriging across a user's sparse cached cities (typically 5–50 cities scattered across Europe or the world) produces visually plausible but meteorologically misleading surfaces: it ignores elevation lapse rates (~6.5 °C/km), rain shadows, and coastlines, creating false precision between distant points.
   - Any future gridded visualization should display **discrete native grid cells** (with explicit sea/missing masks and grid elevation in tooltips), never smooth contours hallucinated from sparse city points.
3. **Multi-timezone bounding boxes:**
   - WeatherAnalyser's city comparisons use historical IANA city-local windows (e.g., `17:00–19:00 local`). A regional grid spanning multiple time zones cannot share one IANA clock without either (a) mapping every grid cell to a timezone polygon, (b) using local solar time, or (c) restricting gridded layers to full UTC/solar days.

---

## 4. Storage Architecture Inflection Point

- For **≤100 cached cities** (`#24`), versioned atomic JSON files in `analytics-v1/` are tiny (<500 KB total) and warm loads complete in a few milliseconds with zero new dependencies.
- If gridded regional analytics were later introduced at **1,000–25,000+ cells**, per-cell files would create tens of thousands of tiny files on NTFS and raw hourly storage would exceed tens of gigabytes. At that scale, **pre-aggregated monthly/seasonal columnar tiles (Parquet/DuckDB or SQLite R-tree tiles)** sourced from a bulk gridded provider would be justified.

---

## 5. Isolated Prototype Summary

An isolated diagnostic prototype in `tests/WeatherAnalyser.Checks/GeographicChecks.cs` renders a synthetic `0.25°` regional cell grid over Central Europe (including elevation-adjusted temperature gradient, sea-cell masking, and missing-data cells) to `artifacts/ui-checks/grid-prototype.png` (when `--ui` is run) without adding any unapproved UI controls to the desktop app.

---

## 6. Review Gate & Recommended Options

Per `#26`, production raster layers are **not implemented** until reviewed. Recommended options:

- **Option A (Recommended): Defer regional raster layers until `#30` (Alternative archive providers).** Open-Meteo's point-oriented REST API is structurally unsuited for regional 30-year grids under free-tier quotas (even one medium country exceeds a full month's quota). Bulk gridded providers (e.g., Copernicus CDS / ERA5 Zarr / pre-computed climatology tiles) eliminate the per-cell HTTP/quota bottleneck.
- **Option B: Small-region coarse grid (`0.5°–1.0°`, hard cap ≤64 cells) with explicit quota warning.** Feasible for 1–5 year snapshots or coarse country overviews, but limited analytical value compared to the interactive cached-city map (`#25`).
- **Option C: Stay city-point focused.** Rely on `#24` (analytical cache) + `#25` (interactive cached-city map with linked rankings and filters) for geographic analytics.

# Bulk Spatial Data Ingestion & Regional Analysis Architecture — Go/No-Go Decision (Issue #62)

**Epic**: [#43 — Spatial datasets and climate projection readiness](https://github.com/Wolodymyr01/WeatherAnalyser/issues/43)  
**Decision for Stable 1.0**: **NO-GO for production raster/regional ingestion in 1.0.** Keep 1.0 focused on point-location city archives (`era5-v2`, `era5-land-v1`) and the existing offline vector city map. Revisit as a separately scoped post-1.0 milestone.

---

## 1. Bulk Gridded Source Comparison

| Source | Spatial / Temporal Resolution | Licensing & Auth | Download & Storage Cost (Europe 20y) | Offline Desktop Suitability |
| :--- | :--- | :--- | :--- | :--- |
| **Open-Meteo Point Archive API** *(current)* | `0.25°` / `0.1°` hourly UTC | CC BY 4.0 (non-commercial free tier, 10k weighted calls/day) | Infeasible for regional grids (`SpatialGridFeasibility`: continental Europe exceeds free quota by >100×) | Excellent for 1–100 cached cities; unsuitable for dense regional rasters |
| **Copernicus CDS (ERA5 / ERA5-Land gridded subset)** | `0.25°` / `0.1°` regular-grid products, hourly UTC | Follow the product licence and CDS access requirements. [ERA5-Land dataset and licence](https://cds.climate.copernicus.eu/datasets/reanalysis-era5-land?tab=overview) | ~120 GB / ~740 GB float32 payload before compression and masks for the example below. Downloads depend on the requested subset. | Account and format support add desktop and installer complexity. |
| **ARCO-ERA5 (Cloud-Optimized Zarr)** | `0.25°` hourly UTC in the analysis-ready grid | Public GCS access under Copernicus data terms. [Dataset layout and attribution](https://github.com/google-research/arco-era5/blob/main/README.md) | ~120 GB float32 payload for the example below. The published time-one, full-grid chunk layout may add substantial read amplification for a small region. | Candidate for a measured post-1.0 pilot with a suitable Zarr reader and a tile budget. |

The storage example covers 35–72°N and 12°W–45°E, with five float32 variables, hourly samples and a 20-year period. At 0.25° that is about 34,000 cells × 175,000 hours × 20 bytes, or about 120 GB before compression. At 0.1° it is about 212,000 cells, or about 740 GB. These estimates describe the uncompressed payload. Measure downloaded bytes, cache size and compute time with a small region and the actual source chunk layout before committing to a regional product.

## 2. Proposed Post-1.0 Spatial Grid Schema & Aggregation Rules

If approved post-1.0:
- **Storage namespace**: Provider- and grid-isolated `%LOCALAPPDATA%\WeatherAnalyser\spatial-v1\<provider>\<region-id>\` with explicit bounding box, CRS (`WGS84` regular lat/lon grid), land-sea mask hash, and chunked `float32` + NaN missingness.
- **Area weighting**: Regional averages MUST weight valid grid cells by $\cos(\text{lat}_i)$ so high-latitude cells are not over-represented.
- **Missingness & coastlines**: Sea-masked or missing cells remain `NaN` and are excluded from denominators with explicit `valid_cells / total_land_cells` disclosure. **Never interpolate or extrapolate across unsampled cells without a validated method.**
- **Timezone attribution**: Regional grids store UTC timestamps; regional daily/monthly aggregation uses either UTC calendar days (disclosed explicitly) or per-cell local solar/IANA zones.
- **Performance budget**: Regional pre-aggregation must stay under 500 MiB RAM and < 3 s for 20-year seasonal maps using tiled derived summaries.

## 3. Contrast with Current 1.0 City Map

The 1.0 **Rankings** map plots discrete cached cities at their exact WGS84 coordinates with reported ERA5/ERA5-Land grid center provenance. It makes **no claim** of continuous regional coverage between cities.

## 4. Go/No-Go Rationale

- Adding NetCDF/Zarr native dependencies, multi-gigabyte regional downloads, and regional polygon masking would destabilize 1.0 packaging and offline simplicity without being required for WeatherAnalyser's core city comparison/ranking/travel workflows.
- **Recommendation**: Defer production spatial rasters to a post-1.0 epic (starting with ARCO-ERA5 Zarr evaluation in a dedicated optional module).

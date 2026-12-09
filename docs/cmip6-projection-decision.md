# CMIP6 Climate Projection Compatibility & Isolation Assessment — Go/No-Go Decision (Issue #63)

**Epic**: [#43 — Spatial datasets and climate projection readiness](https://github.com/Wolodymyr01/WeatherAnalyser/issues/43)  
**Decision for Stable 1.0**: **NO-GO for production CMIP6 projection UI/scoring in 1.0.** Preserve the strict domain boundary (`ClimateProjectionIdentity` vs `DatasetIdentity`) and defer production projection workflows to a separately scoped post-1.0 release.

---

## 1. Source & Ensemble Evaluation

| Source | Models & Scenarios | Resolution & Horizon | Bias & Licensing | Assessment |
| :--- | :--- | :--- | :--- | :--- |
| **Open-Meteo Climate API (CMIP6 HighResMIP)** | Seven models under the API's published HighResMIP experiment. Its documented forcing is close to RCP8.5. The API does not expose a selectable SSP ensemble. | Daily, 1950 through the documented 2050 endpoint. Native grids vary. | Downscaled and bias-corrected to ERA5-Land by default. Preserve the correction setting and attribution. | Candidate for point-based exploration. Daily aggregates cannot supply the hourly profiles needed by Comfort and Travel. [API contract](https://open-meteo.com/en/docs/climate-api) |
| **NASA NEX-GDDP-CMIP6 v2** | 35 models in the technical note, with `SSP1-2.6`, `SSP2-4.5`, `SSP3-7.0`, and `SSP5-8.5`. Verify model, member, variable, and scenario availability for the specific files. | Daily `0.25°`, historical experiment 1950–2014 and scenario experiment 2015–2100. | Bias-Correction Spatial Disaggregation. Read each NetCDF file's `cmip6_license` before redistribution. | Candidate for a scenario ensemble using the post-1.0 bulk data design. [NASA technical note](https://www.nccs.nasa.gov/sites/default/files/NEX-GDDP-CMIP6-v2-Tech_Note.pdf) |

This assessment uses the published data contracts. A future validation fixture should include one city, one variable, a historical reference slice and a scenario slice from the same labelled model and member. Compare units, calendar and missingness before computing deltas, and test that scenario files cannot enter historical scores.

## 2. Mandatory Scientific & Architectural Isolation Rules

If CMIP6 projections are implemented post-1.0, the following invariants are **non-negotiable**:
1. **Strict identity separation**: Projections MUST use `ClimateProjectionIdentity` (recording `Provider`, `Model`, `ExperimentScenario`, grid, resolution, variables) and NEVER enter `WeatherCache` (`era5-v2` / `era5-land-v1`), `ClimateCity`, or `AnalysisManifest` historical sources.
2. **Never merge into historical baselines or scores**: Future scenario outputs must NEVER be blended with ERA5 reanalysis in empirical probability baselines, Comfort/Travel historical frequencies, or city rankings.
3. **Ensemble & scenario uncertainty**: Single-GCM outputs are not actionable projections. Any future UI must display multi-model ensemble spread (e.g., median + 10th–90th percentile across ≥ 5 GCMs), explicit SSP scenario label, and delta relative to a matched model historical reference period (e.g., 1991–2020) rather than raw uncorrected temperatures.
4. **Daily vs hourly contract**: CMIP6 projections are daily (`Tmin`, `Tmean`, `Tmax`, `Precip`), so hourly local-time window features (`17:00–19:00`) cannot be simulated from daily CMIP6 without explicit disaggregation assumptions.

## 3. Go/No-Go Rationale

- Delivering a scientifically honest CMIP6 projection workflow requires multi-model ensemble downloads, bias-correction provenance, and dedicated daily-only scenario UI — all dependent on bulk gridded infrastructure (`#62`) and outside the 1.0 historical reanalysis mission.
- **Recommendation**: Keep `ClimateProjectionIdentity` as the enforced boundary in 1.0 and scope a dedicated post-1.0 Climate Projections epic after `#62`.

# CA-08 — Fast Thermal Approximation (`fast-estimator-v1` / `fast-calibration-v1`, Epic #75)

- **Epic**: [#75](https://github.com/Wolodymyr01/WeatherAnalyser/issues/75) (`[Epic][CA-08][1.2] Fast thermal approximation`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Child Tasks**: `#135`, `#136`, `#137`, `#138`, `#139`
- **Namespace**: `WeatherAnalyser.Core.ClothingAdvisor.FastModel` (`src/WeatherAnalyser.Core/ClothingAdvisor/FastModel/`)
- **Versions**: `fast-estimator-v1`, `fast-ref-dataset-v2`, `fast-calibration-v1`, `fast-cache-v3`
- **Verification**: [ClothingAdvisorFastModelChecks.cs](../../tests/WeatherAnalyser.Checks/ClothingAdvisorFastModelChecks.cs) & [calibration-and-benchmark-spec.json](../../tests/fixtures/clothing-advisor/fast-model-v1/calibration-and-benchmark-spec.json)

---

## 1. Module Overview

| Issue | File | Responsibility | Key Invariants |
| :--- | :--- | :--- | :--- |
| `#135` | `FastModelContracts.cs`, `FastSegmentedEstimator.cs` | Physics-informed 17-segment reduced-order thermal estimator | Consumes CA-04 local dry/ground conductances and total evaporative resistances directly (no duplicated air-film term); models per-segment vasomotor tone and first-order thermal inertia across multi-phase durations; reuses CA-06 `LocalSensationModel`, `GlobalComfortModel`, and `PreferenceIntervalEvaluator` directly; fails closed on unsupported inputs; explicitly marks `IsFullPhysiologySimulation = false` and `IsProductionRiskEligible = false`. |
| `#136` | `ReferenceSimulationDataset.cs` | Versioned full-JOS-3 reference dataset (`fast-ref-dataset-v2`) | Fingerprints phase boundaries, projected thermal properties, version stamps, profile, preference and reference targets. Includes a separate asymmetric indoor–outdoor transition holdout. |
| `#137` | `FastModelCalibrator.cs` | Recall-oriented regularized calibration (`fast-calibration-v1`) | Fits ridge-regularized affine corrections per anatomical group (`HeadNeck`, `Torso`, `ProximalLimbs`, `Hands`, `Feet`), `Core`, and `Wettedness` strictly on the Calibration partition; sets `PruningSafetyMargin` from training P90 screening residual; reports holdout MAE, RMSE, Spearman rank correlation, and Top-K candidate recall on the disjoint Holdout partition. |
| `#138` | `FastEvaluationCache.cs`, `FastBatchEvaluator.cs` | Bounded LRU cache and parallel batch evaluator | Keys include actual calibration coefficients, PAR, garment state per phase and coverage, model and material identities, and exact numeric boundaries. Inference uses the same phase states and propagates cancellation. |
| `#139` | `PruningBenchmarkRunner.cs` | Exhaustive small-space pruning benchmark | Compares all 36 outfits per regime with an expanded shortlist using the calibrated margin and full-solver fallback. Reports recall, rank correlation, shortlist size and timing per regime. Timing stays diagnostic. |

---

## 2. Documented Assumptions & Limitations

1. **Screening proxy only**: `FastThermalEstimate` is a reduced-order screening approximation designed for candidate recall before full JOS-3 simulation in CA-09 (`#76`). It never replaces full physiology for final outfit evaluation or overrides `#126`/`#197` safety gates.
2. Calibration uses synthetic JOS-3 research simulations. Independent human validation remains in #196. Candidate screening uses endpoint discomfort, and the transition holdout reports a separate duration diagnostic based on duration-weighted phase endpoints. The diagnostic does not establish accuracy for all within-phase peaks.
3. The margin is a research heuristic fitted to residuals. The regression benchmark requires complete Top-1 and Top-3 recall on the three fixed cases. When the margin admits most candidates, screening can offer little speed benefit. Broader recall and latency evidence belong to #148 and #153. Production risk eligibility remains under #197.

# CA-02 — Clothing Advisor Domain and Contracts (Epic #69)

- **Epic**: [#69](https://github.com/Wolodymyr01/WeatherAnalyser/issues/69) (`[Epic][CA-02][1.1] Domain and contracts`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Child Tasks**: `#88`, `#89`, `#90`, `#91`, `#92`, `#93`, `#94`, `#95`
- **Namespace**: `WeatherAnalyser.Core.ClothingAdvisor` (`src/WeatherAnalyser.Core/ClothingAdvisor/`)
- **Verification**: `tests/WeatherAnalyser.Checks/ClothingAdvisorDomainChecks.cs`

---

## 1. Module Overview

| Issue | File | Responsibility | Key Invariants |
| :--- | :--- | :--- | :--- |
| `#88` | `Anatomy.cs` | 17 JOS-3 physiological segments + 48 asymmetric subzones (`anatomy-v1`) | Stable dot-delimited IDs; exact bilateral L/R symmetry; per-segment area conservation (`sum == 1.0 ± 1e-9`); whole-body BSA matches `sci-spec-v1` (`1.868970 m²`). |
| `#89` | `CoverageMasks.cs` | Immutable partial subzone masks and projection | A single mask has exact area fractions. Intersection and union of two masks return bounds when their placement is unknown. Masks in one operation share an anatomy catalog instance. |
| `#90` | `GarmentTaxonomy.cs` | `GarmentFamily` → `GarmentArchetype` → `GarmentVariant` → `GarmentInstance` | Archetypes validate modifiers before issuing immutable variants. Canonical keys sort modifiers and escape value delimiters. Variants inherit base coverage until modifier-specific geometry is defined in #103. |
| `#91` | `RegionalLayerStacks.cs` | Inner-to-outer per-subzone stacks and segment rollups | Order uses slot, rank and instance ID. Covered and uncovered area bounds propagate to each segment. Same-slot diagnostics distinguish definite from possible overlap. |
| `#92` | `ClothingStates.cs` | `Worn`/`Carried`/`Unavailable`, closure/hood/sleeve/collar/vent states & transitions | Enforces capability checks (e.g., hoodless garment cannot set `HoodState.Up`); forbids `Unavailable -> Worn`; reports transition action counts for optimizer complexity. |
| `#93` | `CompatibilityContracts.cs` | Physical, hard and soft rule evaluation | Undefined categories and mismatched rule results are rejected. Unresolved geometry is reported separately from definite physical violations and cannot certify feasibility. Hard constraints surface only explicit relaxation suggestions. |
| `#94` | `ProvenanceAndVersioning.cs` | Units, source metadata, missing values, uncertainty and version stamps | Numeric values carry a quantity ID, defined canonical unit, reported unit, source locator, measurement scope and provenance tier. Distinct uncertainty kinds represent reported measurement uncertainty, reported statistical intervals, engineering sensitivity ranges and unreported uncertainty. |
| `#95` | `MultiDayContracts.cs` | Multi-day and multi-phase plans and schedules | Schedule versions must match the plan. Validate every phase's capabilities and pool membership, diagnose missing, extra or duplicate schedule entries, and count transitions between adjacent valid phases. |

---

## 2. Architectural Boundaries & Limitations

The 17 parent IDs, areas and mirror pairs follow the pinned `ref-adult-v1` oracle fixture. The 48 subzone splits are engineering estimates for catalog geometry. They preserve anatomical area but have no independent subzone measurement. The checks compare the parents directly to the scientific fixture and exercise the [one-glove case](../../tests/fixtures/clothing-advisor/domain-prep-v1/one-glove.json).

For two fractions `a` and `b`, overlap lies between `max(0, a+b-1)` and `min(a,b)`. Union lies between `max(a,b)` and `min(1,a+b)`. These bounds carry no assumptions about garment shape. Resolve placement in a later geometry contract when a downstream calculation requires exact overlap.

The version stamp preserves garment source registry and anthropometry identities in addition to the model, anatomy, catalog and weather inputs. #96 must confirm source IDs and reported units against the actual source on import before treating any catalog value as measured. The checks use synthetic values to exercise metadata round-trips.

- **Zero WPF / 3D / 1.0 coupling**: All contracts reside in `WeatherAnalyser.Core` with zero references to WPF, rendering engines, or 1.0 UI/cache pipelines.
- **Deferred scope**: Luggage/packing optimization (`#95`), garment physical coefficients (`CA-03` / `CA-04`), physiological solver (`CA-05`), and availability profile persistence (`CA-14`) are intentionally outside `CA-02` and consume these versioned contracts.

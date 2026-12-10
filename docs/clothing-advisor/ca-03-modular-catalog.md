# CA-03 — Modular Garment Catalog (Epic #70)

- **Epic**: [#70](https://github.com/Wolodymyr01/WeatherAnalyser/issues/70) (`[Epic][CA-03][1.1] Modular catalog`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Child Tasks**: `#96`, `#97`, `#98`, `#99`, `#100`, `#101`, `#102`, `#103`, `#104`
- **Namespace**: `WeatherAnalyser.Core.ClothingAdvisor.Catalog` (`src/WeatherAnalyser.Core/ClothingAdvisor/Catalog/`)
- **Versions**: `materials-v1`, `catalog-v1`, `anatomy-v1`, `garment-sources-v1`
- **Verification**: `tests/WeatherAnalyser.Checks/ClothingAdvisorCatalogChecks.cs`

---

## 1. Architecture & Module Map

| Issue | File | Deliverable | Key Invariants |
| :--- | :--- | :--- | :--- |
| `#96` | `MaterialContracts.cs`, `CatalogContracts.cs` | Fibers, fabrics, layered assemblies (`materials-v1`), construction profiles, garment thermal parameters, source registry, migration map | Strict separation of `MeasurementScope.Material` vs `MeasurementScope.Garment`; fiber blends conserve `1.0 ± 1e-6`; canonical SI units (`m²·K/W`, `m²·Pa/W`, `kg/m²`, `m`, `kg`, `L/(m²·s)`); missing values stay `null`. |
| `#97` | `BaseLayerCatalog.cs` | 24 archetypes (10 `Underwear`, 4 `BaseLayer`, 10 `Top`) | Accurate torso/arm/pelvis subzone masks; `SkinContact` vs `Base` slot assignment. |
| `#98` | `MidLayerCatalog.cs` | 18 archetypes (`MidLayer`) | `MidInner` vs `MidOuter` stacking; vests preserve bare-arm parallel heat paths. |
| `#99` | `OuterwearCatalog.cs` | 24 archetypes (`Outerwear`) | Waist/hip/mid-thigh/knee hem coverage; `LayerSlot.Shell` separates weather shells from `LayerSlot.Outer` insulation. |
| `#100` | `LowerAndFullBodyCatalog.cs` | 24 archetypes (11 `Trousers`, 4 `Skirt`, 5 `Dress`, 4 `Suit`) | Explicit `OpeningVentilationClass` for skirts/dresses; overtrousers/overskirts layer cleanly in `Shell`/`Outer`. |
| `#101` | `FootwearAndSocksCatalog.cs` | 22 archetypes (15 `Footwear`, 7 `Socks`) | `FootwearFitProfile` (toe-box volume, max sock thickness, shaft height, sole thickness/assembly, waterproof height) and `SockFitProfile` for `#103` and `#110`. |
| `#102` | `AccessoriesCatalog.cs` | 20 archetypes (`Accessory`: 8 head, 4 neck, 8 hands) | `HeadwearGeometryProfile` (hood-up blocking); partial subzone masks (e.g., fingerless gloves); asymmetric single-side support. |
| `#103` | `VariantAndCombinationRules.cs` | `VariantGeometryResolver` & `CatalogCompatibilityRules` | Resolved variants carry catalog version, assembly ID, effective capabilities and coverage. Material, wind and water options must match the same allowed assembly. Unsupported options return structured reasons. |
| `#104` | `CatalogCoverageAuditor.cs`, `DefaultModularCatalog.cs` | `CatalogCoverageAuditor` & `DefaultModularCatalog.V1` | Audits 132 archetypes, all 48 subzones, source tiers, missing quantities, migration targets and default variants. It reports declared individual options without a matching construction. Combinations are validated at resolution. |

---

## 2. Provenance Policy & Limitations {#provenance-policy}

Per [ca-01-04-garment-data-sources.md](ca-01-04-garment-data-sources.md) and [ca-01-05-license-audit.md](ca-01-05-license-audit.md):

1. **No verbatim copyrighted tables & no synthetic Tier A**: Literature entries in `garment-sources-v1.json` are currently `citation_only_until_dataset_rights_verified`. Accordingly, `catalog-v1` ships **zero** Tier `A` or `B` values and never distributes whole-ensemble values across body segments to fabricate local measurements.
2. **Tier D engineering estimates**: Initial numeric parameters in `materials-v1` and `catalog-v1` carry `SourceId = "SRC-CA03-ENG-V1"`, `ProvenanceTier.D`, and `UncertaintyKind.EngineeringSensitivityRange` with explicit `[min, max]` bounds. Engineering sensitivity ranges are **not** statistical confidence intervals.
3. **Explicit missingness (`null`)**: Unmeasured or physically inapplicable parameters remain `null` rather than `0` — notably:
   - Evaporative resistance (`r_e_cl` / `r_et`) on impermeable soles, footwear, accessories, and open-bottom skirts/dresses (pending dedicated local/ventilation models in `CA-04`).
   - Fabric air permeability on internal loft fills (governed by face/liner shell).
   - Sole–ground conduction coefficients and wet-degradation curves (deferred to `CA-04` `#108`, `#110`).
4. **Upgrade path**: When rights-cleared Tier `A`/`B` manikin or hotplate measurements are imported in future catalog revisions (`catalog-v2`), `CatalogSourceRegistry` and `CatalogCoverageAuditor` enforce that Tier `A`/`B` records cite a verified literature `SourceId` and preserve reported units and uncertainty kind.

---

## 3. Handoff to Downstream Epics

The resolver prefers the archetype's default assembly when it satisfies all requested modifiers, then tries the remaining allowed assemblies in catalog order. It matches textile options against the dominant fiber or named fabric construction of the outside fabric and barrier options against explicit assembly attributes. These rules select catalog records. They do not infer thermal coefficients from fiber names. An option with no matching construction remains a disclosed catalog gap.

- **`CA-04` (`#105`–`#112`, Clothing physics)**: Consumes the resolved assembly for local resistance, moisture and barriers, and the resolved capabilities for state changes. Garment area factors and footwear fit profiles remain archetype-level estimates.
- **`CA-09` (`#145`–`#146`, Optimizer)**: Consumes `VariantGeometryResolver` and `CatalogCompatibilityRules` via `CompatibilityEvaluator` so safety, physical feasibility, and hard availability constraints precede ranking.
- **`CA-10` (`#157`–`#165`, 3D assets)**: Links meshes and PBR materials via unique, audited `GarmentArchetype.VisualAssetKey` (`mesh.<archetype_id>`) without introducing any runtime dependency from `WeatherAnalyser.Core` to 3D rendering.

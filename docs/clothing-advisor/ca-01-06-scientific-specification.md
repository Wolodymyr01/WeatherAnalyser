# CA-01.06 — Clothing Advisor Scientific Specification (`sci-spec-v1`, Issue #87)

- **Issue**: [#87](https://github.com/Wolodymyr01/WeatherAnalyser/issues/87) (`[CA-01.06][1.1] Publish scientific specification`)
- **Parent Epic**: [#68](https://github.com/Wolodymyr01/WeatherAnalyser/issues/68) (`[CA-01][1.1] Scientific foundation`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Status**: Handoff candidate for #87 review. Research fixtures are ready for reproduction. Production calibration belongs to the downstream validation issues.
- **Specification Version**: `sci-spec-v1` (`1.0.0`)
- **Consolidates**:
  - [CA-01.01 Standards & Models (#82)](ca-01-01-standards-and-models.md)
  - [CA-01.02 Reference Runtime Spike (#83)](ca-01-02-reference-runtime-spike.md)
  - [CA-01.03 Local Comfort & Compensation (#84)](ca-01-03-local-comfort-and-compensation.md)
  - [CA-01.04 Garment Data Sources (#85)](ca-01-04-garment-data-sources.md)
  - [CA-01.05 License Audit (#86)](ca-01-05-license-audit.md)
- **Machine-Readable Fixtures**:
  - [spec-metadata.json](../../tests/fixtures/clothing-advisor/sci-spec-v1/spec-metadata.json)
  - [applicability-gates.json](../../tests/fixtures/clothing-advisor/sci-spec-v1/applicability-gates.json)
  - [reference-benchmarks.json](../../tests/fixtures/clothing-advisor/sci-spec-v1/reference-benchmarks.json)
  - [garment-sources-v1.json](../../tests/fixtures/clothing-advisor/garment-sources-v1.json)

---

## 1. Authoritative Scientific Stack (`sci-spec-v1`)

| Layer | Selected Method / Standard | Version Pin | Downstream Owner |
| :--- | :--- | :--- | :--- |
| **Thermoregulation (Full Model)** | **JOS-3** (17 asymmetric segments, 83 thermal nodes) | `JOS-3` (Takahashi et al., 2021); reference oracle `pythermalcomfort==3.0.0` | `CA-05` (`#113`–`#120`) |
| **Clothing Physics** | **ISO 9920** local series/parallel dry & evaporative resistance + wind/pumping corrections | `ISO 9920:2007 (+ Cor 1:2008)` | `CA-04` (`#105`–`#112`) |
| **Activity / Metabolic Rate** | **ISO 8996** SI watts & $\text{W/m}^2$ ($\text{MET} = 58.15\ \text{W/m}^2$) | `ISO 8996:2021` | `CA-05` (`#115`) |
| **Local & Global Perception** | **Zhang et al. (2009–2010)** UC Berkeley 9-point sensation & comfort + bounded compensation | Parts I–III (2009–2010) | `CA-06` (`#121`–`#125`) |
| **Safety Envelope Cross-Checks** | Research checkpoints plus **ISO 11079** (cold) and **ISO 7933** (heat strain) as separately scoped methods | `ISO 11079:2007`, `ISO 7933:2023` | `CA-06` (`#126`) |
| **Runtime Strategy to Verify** | Candidate C# JOS-3 in `WeatherAnalyser.Core` verified in CI against pinned Python `pythermalcomfort==3.0.0` oracle; optional external local worker interface | `.NET 10` / `pythermalcomfort==3.0.0` | `CA-05` (`#113`, `#114`) |

---

## 2. Canonical Reference Adult Defaults & Segment Conservation

All simulations without user-supplied anthropometry MUST use the versioned **JOS-3 Reference Adult (`ref-adult-v1`)**:
- `heightM = 1.72`, `weightKg = 74.43`, `fatPct = 15.0`, `ageYears = 20`, `sex = "male"`, `ci = 2.59`, total body surface area `BSA = 1.868970 m²`.
- The 17 JOS-3 segment surface-area fractions (stored in `spec-metadata.json`) sum to `1.0` within `1e-5`, with exact left/right symmetry across the 6 bilateral limb pairs (`Shoulder`, `Arm`, `Hand`, `Thigh`, `Leg`, `Foot`).
- Every garment subzone partition created in `CA-02.01` (`#88`) MUST conserve area per parent JOS-3 segment within `1e-6`.
- Local thermal and evaporative properties aggregate from subzones to each parent JOS-3 segment via **area-weighted parallel conductance** (never series averaging across uncovered/covered skin, never transferring clo across segments).

---

## 3. Applicability and physiological checkpoints

The machine-readable [research inputs](../../tests/fixtures/clothing-advisor/sci-spec-v1/applicability-gates.json) describe candidate engineering ranges for air and radiant temperature, humidity, local air speed, physical activity ratio, intrinsic dry insulation and duration. They record an inner candidate interval and outer research bounds in explicit units. The evidence covers five synthetic cases and one chamber comparison. A request inside the candidate interval still needs scenario-level validation. Arbitrary combinations, long exposures, other populations, wet clothing and independent local evaporative resistance remain outside the established evidence.

For research requests, reject missing, nonfinite or out-of-outer-bounds inputs as `Unsupported`. The outer endpoints are inclusive. Runs within those bounds remain `ResearchOnly` and can record whether the inner candidate interval was exceeded. A future production gate must identify a supported scenario and evidence version before reporting a scored result. #126 owns physiological eligibility independently of those input checks.

#126 must publish a separate activated policy before physiological warnings or rejection can influence recommendations. That policy must identify the population and output quantity, the node or validated proxy, inequality and equality behavior, sampling grid, duration rule and outcome precedence. Missing or unsupported physiological inputs must propagate an unsupported evaluation. Whole-body comfort cannot override localized risk.

The fixture uses 36.0 °C and 35.5 °C as ordered core cold checkpoints and 37.8 °C and 38.0 °C as core heat checkpoints. Hand and foot temperatures and mean wettedness have research checkpoints of their own. These numbers serve as boundary-test inputs. The current policy remains disabled. The evidence and limits of [ISO 11079](https://www.iso.org/standard/38900.html), [ISO 7933](https://www.iso.org/standard/78240.html) and [cold hand research](https://pubmed.ncbi.nlm.nih.gov/8900831/) must be evaluated for the quantities WeatherAnalyser predicts. Modelled whole-segment skin temperature alone cannot establish tissue freezing. Pelvis core requires separate validation as a proxy for rectal temperature.

## 4. Benchmark tolerances and convergence

[Reference fixtures](../../tests/fixtures/clothing-advisor/sci-spec-v1/reference-benchmarks.json) pin the five synthetic 60 s oracle runs and keep the chamber observations separate. #113 and #120 should compare matching histories, initial conditions, phase boundaries and output definitions before checking numerical parity. JOS-3 port parity uses these absolute limits:

| Quantity | Port parity | Candidate time-step target for a transient trajectory |
| --- | ---: | ---: |
| Head, chest and pelvis core and central blood | 0.05 °C | 0.05 °C |
| Mean skin | 0.10 °C | 0.10 °C |
| Individual skin segments | 0.20 °C | 0.30 °C |
| Mean wettedness | 0.02 | To establish in #118 |
| Whole-body heat flux outputs | 2.0 W | To establish in #118 |

The trajectory targets apply at shared output times, include phase changes and require a finer baseline. The 60 s run passes the skin endpoint targets against 10 s but exceeds all three trajectory targets. The 30 s run still exceeds the segment target at **0.33 °C**. The 10 s run meets the targets against 5 s in this case. Use 60 s for fixture parity and evaluate 10 s as a candidate transient step in #118. Verify convergence across the intended scenario set before enabling peak or duration-based results.

Net heat storage in the spike is the reported total thermogenesis less skin sensible, skin latent and respiratory heat losses. JOS-3 total thermogenesis already includes work-related metabolic heat. The reported storage is a flux residual in watts. An independent check of thermal energy conservation over time also needs model heat capacities and the change in node energy.

## 5. Provenance, Versioning & Mandatory Limitations Disclosure (`#181` Handoff)

1. **Every versioned input** (`sci-spec-v1`, `garment-sources-v1`, catalog version, weather dataset identity, anthropometry profile) MUST be recorded in simulation outputs and exported manifests (`#94`).
2. **Uncertainty honesty**: Provenance tiers `A/B/C/D` MUST be preserved end-to-end. Engineering `[min, max]` ranges for `Tier B/C/D` garment parameters are sensitivity intervals and MUST NEVER be labeled as statistical confidence intervals.
3. **Mandatory user-facing limitations** (propagated to `CA-12.06` `#181`):
   - Predictions are engineering thermal models for healthy adults, **not** medical advice or a guarantee of comfort or safety.
   - Gridded ERA5 and ERA5-Land reanalysis does not capture street-level wind tunnels, shading, or urban radiant microclimates.
   - Heavy rain wetting and prolonged cold-ground footwear conduction carry elevated uncertainty (`Provenance C/D`).
   - Metabolic rate and subjective sensation vary between individuals. Carry the estimation method and its applicability with each result.

---

## 6. Verification and handoff

The offline C# checks cover the fixture schema, source metadata, BSA, exact bilateral pairing, research-only policy, selected trajectory checkpoints, heat balance and asymmetric hand results. The Python verifier reruns the oracle in an isolated environment, checks the input fingerprint and package versions, and compares BSA, cases, checkpoints, convergence and the published chamber diagnostic. Its repeatability tolerance is separate from the port tolerances. [Reproduction commands](ca-01-02-reference-runtime-spike.md#1-reproduce-the-spike)

The versioned contract handoff to #69 consists of `sci-spec-v1`, the `ref-adult-v1` segment IDs and areas, and `garment-sources-v1` source identifiers, quantities and units. Treat the research-only fixtures as test inputs. See the [#69 kickoff](ca-02-kickoff.md) for the first implementation slice.

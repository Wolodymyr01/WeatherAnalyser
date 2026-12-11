# CA-05 — Full Thermoregulation (`jos3-cs-v1`, Epic #72)

- **Epic**: [#72](https://github.com/Wolodymyr01/WeatherAnalyser/issues/72) (`[Epic][CA-05][1.1] Full thermoregulation`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Child Tasks**: `#113`, `#114`, `#115`, `#116`, `#117`, `#118`, `#119`, `#120`
- **Namespace**: `WeatherAnalyser.Core.ClothingAdvisor.Physiology` (`src/WeatherAnalyser.Core/ClothingAdvisor/Physiology/`)
- **Versions**: `jos3-cs-v1`, `activities-v1`, `ref-adult-v1`, `sci-spec-v1`
- **Verification**: [ClothingAdvisorPhysiologyChecks.cs](../../tests/WeatherAnalyser.Checks/ClothingAdvisorPhysiologyChecks.cs) against [reference-benchmarks.json](../../tests/fixtures/clothing-advisor/sci-spec-v1/reference-benchmarks.json)

---

## 1. Upstream Attribution & Licensing (`#86` Compliance)

`Jos3Parameters.cs` and `Jos3Solver.cs` port the 85-node, 17-segment JOS-3 implementation in `pythermalcomfort==3.0.0`. The paper by Takahashi et al. (2020), *Thermoregulation Model JOS-3 with New Open Source Code*, Energy & Buildings, describes an 83-node model. The port follows the pinned implementation. [Upstream MIT license](pythermalcomfort-LICENSE.txt)

- **Zero external runtime dependencies**: Runs natively inside `WeatherAnalyser.Core` (.NET 10), eliminating CPython installer bloat and IPC failure modes while keeping `tools/thermal-spike` (`pythermalcomfort==3.0.0`) as an independent test oracle.

---

## 2. Module Overview

| Issue | File | Deliverable | Key Invariants |
| :--- | :--- | :--- | :--- |
| `#113` | `PhysiologyContracts.cs`, `Jos3Parameters.cs`, `Jos3Solver.cs` | Pure-C# 85-node, 17-segment JOS-3 model & `IPhysiologySolver` | Matches all 5 `reference-benchmarks.json` cases within `sci-spec-v1` port tolerances (`tCore ≤ 0.05 °C`, `tSkinMean ≤ 0.10 °C`, `tSkinSegment ≤ 0.20 °C`, `wetMean ≤ 0.02`, `heatFlux ≤ 2.0 W`). |
| `#114` | `PhysiologyRuntime.cs` | `BoundedPhysiologyRuntime` | Bounded worker concurrency (`SemaphoreSlim`), batch limits, `CancellationToken` propagation, per-job fault isolation, and clean post-fault/post-cancel recovery. |
| `#115` | `ActivityCatalog.cs` | Research activity catalog (`activities-v1`) | 12 engineering estimates with metabolic units (`W/m² = MET × 58.15`), independent PAR inputs, speed, posture and PAR ramp interpolation. |
| `#116` | `AnthropometryProfile.cs` | Versioned `ref-adult-v1` defaults & optional user anthropometry | Validates physiological ranges, computes DuBois/Takahira/Fujimoto BSA (`ref-adult-v1 = 1.868970 m²`), scales segment areas, capacities, conductances, and blood flow. |
| `#117` | `ClothingPhysiologyCoupler.cs` | CA-04 heat-exchange handoff | Uses projected air and ground conductances with separate sink temperatures and the subject's segment areas. Explicit evaporation combines intrinsic garment resistance with the JOS-3 convective boundary. Coupled phases carry catalog, material, activity, model, and supplied weather identity through to the result. |
| `#118` | `Jos3Solver.cs` | Vascular circulation, AVA, sweating, shivering, NST and energy balance | `NetHeatStorageW` retains the upstream flux convention using starting skin temperatures. `ImplicitEnergyBalanceResidualW` compares end-of-step dry exchange and other external heat terms with the node heat-capacity rate. |
| `#119` | `TransientSimulationRunner.cs` | Multi-phase runner and convergence | Checks initial and subsequent garment states, excludes conditioning from the exposure clock, and takes a final partial step at phase boundaries. Convergence compares every coarse sample against the fine grid. |
| `#120` | `ClothingAdvisorPhysiologyChecks.cs` | Reference checks and chamber diagnostic | Offline parity covers five oracle endpoints and six transient checkpoints. The chamber diagnostic replays three subjects and compares with five published observations separately. |

---

## 3. Activity Catalog & Limitations {#activity-catalog}

- `activities-v1` uses Tier D engineering estimates with a ±15% metabolic-rate sensitivity range. Each PAR is a separate estimate. Task #115 still needs activity-level source evidence and a documented mapping between MET and profile-specific basal metabolism.
- The research runner limits conditioning plus exposure to 24 h, with up to 86,400 steps or 20,000 recorded steps. Solver PAR is limited to [1, 8] because the implemented work term starts at basal metabolism. Shorter phases support transitions and numerical verification.
- Weather-derived boundary construction remains in #128–#130. Phase clothing resistance is evaluated upstream. Transient clothing moisture storage and validation of explicit evaporative and ground exchange remain open research work.
- The C# chamber replay produced a mean skin RMSE of 1.101 °C and a pelvis-core-versus-rectal RMSE of 0.216 °C across five time-matched observations. Independent local and outdoor measurements remain necessary for expanding physiological applicability. [Protocol and observation provenance](ca-01-02-reference-runtime-spike.md#published-chamber-comparison)

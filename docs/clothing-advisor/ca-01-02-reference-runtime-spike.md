# CA-01.02 — Reference Runtime Spike Report (Issue #83)

- **Issue**: [#83](https://github.com/Wolodymyr01/WeatherAnalyser/issues/83) (`[CA-01.02][1.1] Run reference runtime spike`)
- **Parent Epic**: [#68](https://github.com/Wolodymyr01/WeatherAnalyser/issues/68) (`[CA-01][1.1] Scientific foundation`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Document Version**: `1.0.0` (`ca-01-02-v1`)
- **Reproducible Harness**: [tools/thermal-spike/run_spike.py](../../tools/thermal-spike/run_spike.py), [tools/thermal-spike/cases.json](../../tools/thermal-spike/cases.json), [tools/thermal-spike/requirements-spike.txt](../../tools/thermal-spike/requirements-spike.txt)
- **Downstream Gates**: `#87` (Scientific specification), `#113` (Scientific model adapter), `#114` (Runtime lifecycle), `#118` (Time integration)

---

## 1. Reproduce the spike

The Windows AMD64 run used CPython 3.12.16 and the versions in [requirements-spike.txt](../../tools/thermal-spike/requirements-spike.txt). CI uses a dedicated Python 3.12 environment. The cases file records the input protocol and the report includes its canonical SHA-256, runtime versions and optional timings.

```powershell
python -m venv tools/thermal-spike/.venv
$oracle = "tools/thermal-spike/.venv/Scripts/python.exe"
& $oracle -m pip install --only-binary=:all: -r tools/thermal-spike/requirements-spike.txt
& $oracle tools/thermal-spike/run_spike.py --cases tools/thermal-spike/cases.json --out artifacts/thermal-spike.json
& $oracle tools/thermal-spike/verify_spike.py --report artifacts/thermal-spike.json --fixtures tests/fixtures/clothing-advisor/sci-spec-v1
```

Add `--skip-latency` for deterministic verification without a timing workload.

## 2. Reference Case Reproduction (JOS-3, Reference Adult: 1.72 m, 74.43 kg, 15% fat, 20 y, male, `dt = 60 s`)

| Case ID | Scenario Summary | $T_{\text{core,Head}}$ (°C) | $T_{\text{core,Pelvis}}$ (°C) | $\bar{T}_{\text{skin}}$ (°C) | $w_{\text{mean}}$ | $Q_{\text{therm}}$ (W) | $Q_{\text{sens}}$ (W) | $Q_{\text{lat}}$ (W) | $Q_{\text{res}}$ (W) | Key Local $T_{\text{skin}}$ Observations |
| :--- | :--- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | :--- |
| `neutral_sedentary_60m` | 25 °C, 50% RH, 0.1 m/s, 0.5 clo, PAR 1.2, 60m | 37.07 | 37.08 | 34.53 | 0.06 | 106.51 | 90.68 | 14.90 | 9.24 | Uniform neutral: Chest 34.32, L/R Hand 35.59, L/R Foot 34.96 |
| `cold_outdoor_walk_60m` | 2 °C, 70% RH, 2.0 m/s, segmented winter, PAR 2.2, 60m | 36.91 | 37.21 | 28.63 | 0.06 | 260.71 | 221.84 | 14.10 | 35.93 | Head 27.63, Chest 29.33, L/R Hand 20.45, L/R Foot 25.03 |
| `warm_humid_exercise_60m` | 32 °C / 35 °C rad, 75% RH, 0.5 m/s, summer, PAR 3.0, 60m | 37.77 | 37.75 | 35.64 | 0.70 | 263.91 | 37.01 | 204.48 | 11.26 | Strong evaporative dominance ($Q_{\text{lat}} = 204.5$ W); elevated core 37.77 °C |
| `asymmetric_cold_left_hand_60m` | 0 °C, 1.5 m/s, PAR 1.5, **LHand 0.0 clo vs RHand 1.0 clo**, 60m | 36.79 | 37.05 | 27.53 | 0.06 | 233.30 | 218.59 | 13.22 | 33.32 | **LHand 9.98 °C vs RHand 22.65 °C** ($\Delta = 12.67\ ^\circ\text{C}$); LArm 27.13 vs RArm 27.58 °C |
| `transient_indoor_outdoor_90m` | 30m indoor (22 °C) → 30m outdoor (0 °C, 3 m/s) → 30m indoor | 37.05 | 37.20 | 33.18 | 0.06 | 115.70 | 82.71 | 12.12 | 11.31 | Smooth recovery; Foot lags at 28.99 °C while Chest recovers to 33.83 °C |

### Key Implementation Findings from Reference Execution
1. **Upstream `pythermalcomfort==3.0.0` `dict_results()` quirk**: `model.dict_results()` returns string segment labels (e.g. `'head'`) in `t_skin_head` keys in v3.0.0. Callers MUST read the typed `model.results()` (`JOS3Output`) object (`r.t_skin.head[-1]`, `r.t_core.pelvis[-1]`, etc.).
2. **Energy-balance sign convention**: In `JOS3Output`, `q_thermogenesis_total` already includes muscular activity heat (`q_work`); do **not** subtract `q_work` a second time when computing net heat storage $S = Q_{\text{therm}} - Q_{\text{res}} - Q_{\text{skin,sens}} - Q_{\text{skin,lat}}$.
   - In `neutral_sedentary_60m`: $106.51 - 9.24 - 90.68 - 14.90 = -8.31\ \text{W}$ (mild residual cooling from default initial node temperatures toward 60-min steady state).
3. **Asymmetry & vascular coupling verified**: `asymmetric_cold_left_hand_60m` confirms independent left/right insulation inputs produce realistic localized cooling (`LHand = 9.98 °C` below the 10 °C research checkpoint while `RHand = 22.65 °C`) plus subtle upstream venous cooling in `LArm` vs `RArm`.

---

## 3. Time-Step Convergence (`transient_indoor_outdoor_90m`)

| Time Step (`dt`) | Final $\bar{T}_{\text{skin}}$ (°C) | $|\Delta \bar{T}_{\text{skin}}|$ vs `dt = 10 s` (°C) | Max Segment $|\Delta T_{\text{skin},i}|$ vs `dt = 10 s` (°C) |
| :---: | ---: | ---: | ---: |
| `60 s` | 33.18 | `0.05` | `0.25` |
| `30 s` | 33.21 | `0.02` | `0.10` |
| `10 s` | 33.23 | `0.00` (ref) | `0.00` (ref) |

At shared elapsed minutes 1–90, the 60 s run differs from the 10 s run by up to **0.24 °C mean skin**, **0.82 °C segment skin** and **0.06 °C core/blood**. At 30 s the corresponding maxima are **0.10 °C**, **0.33 °C** and **0.02 °C**. At 10 s against a 5 s run they are **0.03 °C**, **0.09 °C** and **0.01 °C**. Endpoints miss the largest discrepancies around transitions. Start #118 with 10 s as a candidate and verify time-step convergence, peak and duration behavior on the intended scenario set before using trajectories in scoring.

### Published chamber comparison

The spike replays the [upstream A-FIG.4 protocol](https://github.com/pythermalcomfort/pythermalcomfort/blob/v4.8.1/examples/calc_jos3.py) from [Stolwijk and Hardy (1966), Figure 4](https://pubmed.ncbi.nlm.nih.gov/5912770/) with the pinned 3.0.0 runtime. It compares three simulated subjects with five time-matched mean skin and rectal observations from the [upstream digitization](https://github.com/pythermalcomfort/pythermalcomfort/blob/v4.8.1/examples/jos3_output_example/human_subject_experiment_dataset_Stolwijk1966.csv). The case file records subject parameters, conditioning, chamber phases and inputs supplied by defaults. The initial comparison point follows 100 min of conditioning. Later points use 60 s simulation steps.

Mean skin RMSE was **1.10 °C** and simulated pelvis core versus measured rectal RMSE was **0.21 °C**. Skin temperature was higher than observed at every sampled point. Pelvis core is a proxy for rectal temperature, and five rounded digitized points provide a narrow diagnostic comparison. The reproduction checks track these results separately from port tolerances. They provide no basis for an outdoor or safety envelope.

## 4. Measured Batch Latency (`cold_outdoor_walk_60m`, `dt = 60 s`, Single-Threaded Python)

| Batch size | Total wall time | Per-evaluation p95 |
| ---: | ---: | ---: |
| 1 | 0.13 s | 127.02 ms |
| 10 | 0.91 s | 93.65 ms |
| 50 | 4.57 s | 93.40 ms |
| 200 | 18.51 s | 95.19 ms |

The 200-case single-threaded workload exceeded the provisional 15 s target. The per-evaluation p95 describes runs inside each batch. The table contains one total per batch size, so estimating batch p95 requires repeated batches.

## 5. Runtime Architecture Recommendation (`#113` & `#114` Handoff)

| Criterion | Option A: Pure-C# JOS-3 Port in `WeatherAnalyser.Core` + Python Test Oracle | Option B: Bundled Local Python Worker (`pythermalcomfort`) |
| :--- | :--- | :--- |
| **Installer / Footprint** | Can use the existing .NET runtime if the port has no extra dependencies. | Requires CPython and native dependencies. Measure the installed worker size in #114. |
| **Throughput & Cancellation** | Unmeasured. Use #113 to measure throughput and cancellation for the port. | ~93 ms / eval single-threaded Python; requires IPC process pool + crash/restart supervision (`#114`). |
| **Scientific Verification** | The future port must compare its outputs against the pinned oracle in CI. | The pinned runtime requires the typed result API because `dict_results()` has incorrect per-segment output. |
| **Licensing (`#86`)** | Preserve upstream notices and the provenance of any translated code. | Audit all notices for the exact wheels and CPython artifacts selected for distribution. |

Start #113 with a C# port in `WeatherAnalyser.Core` and measure accuracy, cancellation and throughput against the reference. Keep an optional local worker in scope for #114 if the comparison supports it.

---

## 6. Documented Limitations

- Benchmarks were measured on one AMD64 Windows 11 laptop CPU (`dt = 60 s`, 60-minute horizon); multi-hour and parallel workloads were outside the benchmark.
- Initial node temperatures used JOS-3 built-in neutral defaults without a custom pre-conditioning phase; `#118` must specify explicit pre-conditioning for cold/warm starting states.
- The pinned runtime accepts local insulation. Independent local evaporative resistance needs a verified adapter or model extension in #106–#111 and #113.

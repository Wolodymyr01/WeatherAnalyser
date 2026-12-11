# CA-06 — Comfort, Compensation and Independent Risk (`comfort-v1`, Epic #73)

- **Epic**: [#73](https://github.com/Wolodymyr01/WeatherAnalyser/issues/73) (`[Epic][CA-06][1.1] Comfort and compensation`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Child Tasks**: `#121`, `#122`, `#123`, `#124`, `#125`, `#126`, `#127`
- **Namespace**: `WeatherAnalyser.Core.ClothingAdvisor.Comfort` (`src/WeatherAnalyser.Core/ClothingAdvisor/Comfort/`)
- **Versions**: `comfort-v1`, `risk-policy-v1`, `sci-spec-v1`
- **Verification**: [ClothingAdvisorComfortChecks.cs](../../tests/WeatherAnalyser.Checks/ClothingAdvisorComfortChecks.cs) & [calibration-scenarios.json](../../tests/fixtures/clothing-advisor/comfort-v1/calibration-scenarios.json)

---

## 1. Module Overview

| Issue | File | Responsibility | Key Invariants |
| :--- | :--- | :--- | :--- |
| `#121` | `LocalSensationModel.cs` | 17-segment Zhang-aligned local sensation (`[-4, +4]`) | Static asymmetric logistic + dynamic (`dT_skin/dt`, `dT_core/dt`) terms; preserves independent Left/Right inputs; explicitly discloses missing `Face` and `Breath` sub-regions rather than double-counting `Head`. |
| `#122` | `GlobalComfortModel.cs` | Distinct overall sensation, alliesthesia local comfort & complaint-driven overall comfort | High-sensation-dominance overall sensation; alliesthesia local comfort $C_{\text{local},i}(S_{\text{local},i}, S_{\text{overall}})$; complaint-driven overall comfort governed by the two worst segments. |
| `#123` | `BoundedCompensationEvaluator.cs` | Bounded local/global compensation caps | Applies strict local caps across the exposure and retains the first observed time for each rule, side, and segment. Research-only and unsupported assessments block compensation. |
| `#124` | `DurationDiscomfortIntegrator.cs` | Peak and cumulative discomfort | Computes exposure-wide metrics for complete, aligned samples. Samples represent the interval ending at their elapsed timestamp. Endpoint-only results leave duration unset. |
| `#125` | `PreferenceIntervalEvaluator.cs` | Named presets & asymmetric custom intervals | Presets (`Neutral`, `SlightlyCool`, `Cool`, `SlightlyWarm`, `Warm`, `ActiveCool`) plus arbitrary asymmetric `[MinSensation, MaxSensation]` with asymmetric cold/warm penalty weights. |
| `#126` | `IndependentRiskEvaluator.cs` | Independent research risk screening (`risk-policy-v1`) | Returns `ResearchOnly` for valid research data and `Unsupported` for bad inputs. Strict thresholds produce diagnostic checkpoint severities. Findings identify side and segment and include the longest continuous interval when the trajectory is complete. |
| `#127` | `ComfortAssessmentEngine.cs`, `ClothingAdvisorComfortChecks.cs` | Unified assessment and regression checks | Covers five synthetic JOS-3 scenarios, strict threshold boundaries, early peaks, incomplete trajectories and unsupported inputs. Unsupported inputs yield no comfort or preference scores. |

---

## 2. Documented Limitations & Disclaimers

1. `comfort-v1` uses Zhang-inspired Tier D engineering approximations. The regression fixtures contain synthetic JOS-3 inputs. Independent local sensation and comfort observations are still needed to calibrate coefficients and evaluate prediction errors.
2. The 17-segment JOS-3 contract lacks separate face and breath inputs. The model records both in `LocalSensationStepResult.MissingSubRegions`.
3. Production eligibility stays disabled. Activation requires independent evidence for sensor-to-model mappings, a validated duration and sampling policy, and scenario-level evidence for the intended population and conditions. Modelled whole-segment skin temperature is a limited proxy for local tissue freezing, and pelvis core is a proxy for rectal temperature.

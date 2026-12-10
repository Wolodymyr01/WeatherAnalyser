# CA-04 — Clothing Physics (`physics-v1`, Epic #71)

- **Epic**: [#71](https://github.com/Wolodymyr01/WeatherAnalyser/issues/71) (`[Epic][CA-04][1.1] Clothing physics`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Child Tasks**: `#105`, `#106`, `#107`, `#108`, `#109`, `#110`, `#111`, `#112`
- **Namespace**: `WeatherAnalyser.Core.ClothingAdvisor.Physics` (`src/WeatherAnalyser.Core/ClothingAdvisor/Physics/`)
- **Version**: `physics-v1` (consuming `anatomy-v1`, `materials-v1`, `catalog-v1`, `sci-spec-v1`)
- **Verification**: [ClothingAdvisorPhysicsChecks.cs](../../tests/WeatherAnalyser.Checks/ClothingAdvisorPhysicsChecks.cs) & [reference-ensembles.json](../../tests/fixtures/clothing-advisor/physics-v1/reference-ensembles.json)

---

## 1. Module Overview

| Issue | File | Responsibility | Key Equations & Invariants |
| :--- | :--- | :--- | :--- |
| `#105` | `PhysicsContracts.cs`, `LocalThermalResistanceModel.cs` | Applicability gate, boundary air layer ($I_a$, $R_{e,a}$), single-garment local resistance | Pure SI units (`m²·K/W`, `m²·Pa/W`, `W/(m²·K)`). Linearized $h_r = 4\varepsilon\sigma T_m^3$, forced convection $h_c = \max(3.5, 8.3 v_{\text{rel}}^{0.6})$, $I_a = 1/(h_c+h_r)$, $R_{e,a} = 1/(L h_c)$. Explicit Tier `D` Lewis fallback (`IsEvaporativeFallback = true`) when fabric `r_et` is `null`. |
| `#106` | `SeriesParallelHeatPaths.cs` | Per-subzone series paths and area-weighted parallel conductance | Evaluates each feasible set of layers on its own area. A single partial layer has exact path fractions. Multiple partial layers use an independent-placement research nominal and conservative conductance bounds. Projection conserves nominal flux for a common temperature difference. |
| `#107` | `FitAndCompressionModel.cs` | Enclosed microclimate air gap & bounded loft compression | Parallel conductive-radiative air gap $I_{\text{gap}} = 1/(k_{\text{air}}/d + h_r)$ capped at convection onset (`12 mm`). Bounded compression retention $\eta \in [0.35, 1.0]$ for compressible inner layers under tighter outer layers. |
| `#108` | `WindAndVentilationModel.cs` | Dynamic wind/walking pumping & `ClothingState` ventilation | Log-permeability wind/walking attenuation ($C_{\text{dry}}$, $C_{\text{evap}} = C_{\text{dry}}^{1.15}$), open/partial closures, open vents, opening ventilation classes, and rolled sleeves. |
| `#109` | `MoistureAndEvaporationModel.cs` | Wetting, fiber-aware degradation, drying & $E_{\max}$ | Rain attenuation by outer `WaterResistanceClass`; fiber-specific wet retention (down `~0.22` floor vs cotton `0.45`, merino `0.68`, synthetic `0.76`); Magnus-Tetens $P_{\text{sat}}$, $E_{\max} = \max(0, (P_{\text{sk,s}} - P_a)/R_{e,T})$, drying flux $\dot{m} = E_{\max}/h_{fg}$. |
| `#110` | `FootwearThermalModel.cs` | Separate upper, sole & ground-contact foot model | Partitions `foot.{side}.instep`/`toes` (upper ventilation) from `foot.{side}.sole` (sock + sole thickness/material + ground-contact resistance & activity duty factor). Flags water ingress when standing water exceeds `WaterproofHeightM`. |
| `#111` | `GarmentInteractionEngine.cs` | Cross-garment coupling & `ClothingPhysicsEngine.Evaluate` | Outer shell wind/rain shielding, wrist/cuff seal, ankle/boot-shaft seal, hood-up dynamic head/ear/neck coverage, and neck gaiter/collar sealing. |
| `#112` | `ClothingAdvisorPhysicsChecks.cs`, `reference-ensembles.json` | Engineering and measured comparisons | Four engineering smoke cases and a separate published office-ensemble diagnostic. The measured comparison uses catalog analogues and remains outside the acceptance gate. |

---

## 2. Limitations & Provenance Disclosure

1. **Research-only Tier C/D status**: Because `catalog-v1` uses Tier `D` engineering material estimates (pending rights-cleared Tier `A`/`B` dataset imports), `physics-v1` outputs carry `WorstProvenanceTier = D` and monotonic `SensitivityInterval` (`[Min, Nominal, Max]`) ranges. These are engineering sensitivity intervals, **never** statistical confidence intervals.
2. **Ground-contact & rain-wetting uncertainty**: Cold-ground contact resistances (`Ice`, `PackedSnow`, `WetPavement`, etc.) and rain-wetting saturation curves have wide Tier `D` uncertainty per [ca-01-04-garment-data-sources.md](ca-01-04-garment-data-sources.md).
3. **Steady-state layer resistance**: `physics-v1` evaluates instantaneous local dry and evaporative resistances (plus moisture retention for a given saturation state) for handoff to the transient 17-segment physiological solver in `CA-05` (`#113`–`#120`). Thermal capacitance / moisture buffering ODEs belong to `CA-05` coupling (`#117`).
4. **Unsupported inputs**: Invalid environment, state, moisture, rain duration, catalog selection or definite physical incompatibility returns `Unsupported` with reasons and no thermal segments. Possible overlap is disclosed. More than six partial layers on a subzone exceeds the bounded research path enumeration.

## 3. Handoff to #72

- For one full base layer and one partial shell, evaluate base-only and base-plus-shell paths separately. Apply compression and shielding within each path. For multiple partial layers, input masks describe areas without placement. Their independence product provides a feasible research nominal. The bounds relax placement to each path's feasible area interval plus total area conservation. No geometry or physiological safety is certified by that nominal.
- Use the separate nominal air and ground conductances with their own temperature differences. Combined dry resistance is an equivalent resistance for a common sink temperature and is suitable for the existing reference diagnostics. Applying that resistance and ground heat flux together would double-count the contact path. When no ground condition is supplied, use the air path alone.
- The [published diagnostic](../../tests/fixtures/clothing-advisor/physics-v1/vesela-office-diagnostic.json) uses four Table 6 chest and back observations from Vesela, Psikuta and Frijns (2018), republished under CC BY 4.0 with the fixture's documented mapping. The catalog analogues gave a dry intrinsic resistance RMSE of **0.0443 m²·K/W** over the four points. They produce identical chest and back values at each fit, while the observations differ by region. SAM and JOS-3 zones and garment fit differ. #112 still needs protocol-matched garments, measurement uncertainty and agreed comparison tolerances. Compression, wetting and ground-contact coefficients remain uncalibrated.

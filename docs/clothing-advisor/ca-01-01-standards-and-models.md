# CA-01.01 — Standards and Physiological Models Comparison (Issue #82)

- **Issue**: [#82](https://github.com/Wolodymyr01/WeatherAnalyser/issues/82) (`[CA-01.01][1.1] Compare standards and physiological models`)
- **Parent Epic**: [#68](https://github.com/Wolodymyr01/WeatherAnalyser/issues/68) (`[CA-01][1.1] Scientific foundation`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Document Version**: `1.0.0` (`ca-01-01-v1`)
- **Design Reference**: [docs/clothing-advisor-design.md](../clothing-advisor-design.md) (v0.3)

---

## 1. Purpose & Evaluation Criteria

Clothing Advisor requires a **full segmented, transient physiological thermoregulation model** paired with standards-compliant clothing physics, metabolic rate estimation, and independent safety checks. Per `docs/clothing-advisor-design.md` and `.agents/skills/thermal-science/SKILL.md`, candidate standards and models are evaluated against:

1. **Spatial resolution & asymmetry**: Independent left/right limbs and body segments capable of mapping ~40–60 garment subzones without arbitrary clo transfer between body parts.
2. **Transient dynamics**: Multi-step exposure (indoor/outdoor transitions, wind/solar shifts, activity changes, clothing state transitions such as opening a coat or removing a layer).
3. **Anthropometry & physiology**: Optional adult anthropometry (height, weight, age, sex, body fat) with explicit versioned adult reference defaults.
4. **Physical fidelity**: Local dry thermal resistance ($I_{\text{cl},i}$), local evaporative resistance ($R_{\text{e},i}$), wind/pumping adjustments, shortwave solar radiation, and blood-flow heat transport.
5. **Independent verifiability & licensing**: Open, auditable reference implementation under permissive license suitable for offline desktop distribution or cross-checked pure-C# port.

---

## 2. International Thermal Standards Comparison

| Standard & Edition | Primary Scope | Key Outputs | Valid Applicability Envelope | Role in Clothing Advisor | Key Limitations |
| :--- | :--- | :--- | :--- | :--- | :--- |
| **ISO 9920:2007 (+ Cor 1:2008)** | Clothing ensemble & garment thermal insulation ($I_{\text{cl}}, I_{\text{T}}$), evaporative resistance ($R_{\text{e,T}}$), area factor ($f_{\text{cl}}$), air-layer resistance ($I_{\text{a}}$), wind & walking pumping corrections. | Corrected ensemble & local dry/evaporative resistances (SI: $\text{m}^2\cdot\text{K/W}$, $\text{m}^2\cdot\text{Pa/W}$). | Ensemble $I_{\text{cl}} \approx 0.0\text{–}3.0\ \text{clo}$; wind $v_{\text{a}} \le 3\text{–}18\ \text{m/s}$ (regime-dependent); walking $v_{\text{w}} \le 1.2\text{–}1.5\ \text{m/s}$; dry/lightly damp textiles. | **Selected** for clothing physics formulas (`CA-04`: `#105`–`#110`) and unit conventions. | Primarily ensemble-level correlations; limited local asymmetric stacking, rain-soaked textiles, and footwear ground conduction. |
| **ISO 8996:2021 (3rd ed.)** | Determination of metabolic rate ($M$) across screening, observation, analysis, and expertise levels. | Metabolic rate in $\text{W}$ and $\text{W/m}^2$ ($\text{MET} = 58.15\ \text{W/m}^2$), mechanical efficiency ($\eta$). | General adult occupational and everyday postures/activities ($0.8\text{–}8+\ \text{MET}$). | **Selected** for activity-to-MET catalog and energy-expenditure inputs (`#115`). | Screening/observation tables carry $\pm 15\text{–}20\%$ individual uncertainty; individual fitness/body mass affects actual $M$. |
| **ISO 11079:2007 (1st ed.)** | Cold stress assessment using Required Clothing Insulation (`IREQ_neutral`, `IREQ_min`), Duration Limited Exposure (`DLE`), and local cooling (wind chill $t_{\text{wc}}$, finger cooling). | Whole-body required insulation ($\text{m}^2\cdot\text{K/W}$), exposure duration limits, extremity cooling risk flags. | $T_{\text{a}} \le +10\ ^\circ\text{C}$, $v_{\text{a}} \in [0.4, 18]\ \text{m/s}$, $M \in [58, 290]\ \text{W/m}^2$. | **Selected (Secondary Safety & Cross-Check)** for cold-stress safety gate and whole-body sanity checks (`CA-06` `#126`, `CA-12`). | Whole-body uniform-clothing assumption; cannot resolve localized cold hands/feet under asymmetric layering by itself. |
| **ISO 7933:2023 (3rd ed.)** | Predicted Heat Strain (`PHS`) analytical model for hot environments. | Core/rectal temperature trajectory ($t_{\text{re}}$), sweat rate ($SW$), cumulative water loss ($D_{\text{lim}}$). | Hot industrial/outdoor stress: $T_{\text{a}} \in [15, 50]\ ^\circ\text{C}$, $p_{\text{a}} \le 4.5\ \text{kPa}$, $I_{\text{cl}} \in [0.1, 1.0]\ \text{clo}$, $v_{\text{a}} \le 3\ \text{m/s}$. | **Selected (Secondary Safety & Cross-Check)** for heat-strain dehydration and core-temperature safety limits (`#126`). | Not designed for cold/cool weather or heavy multi-layer winter ensembles ($I_{\text{cl}} > 1.0\ \text{clo}$). |
| **ISO 7730:2025 / ASHRAE 55-2023** | Indoor steady-state thermal comfort (`PMV`, `PPD`, local draught, vertical gradient, radiant asymmetry). | Whole-body `PMV` ($[-3, +3]$), `PPD` ($5\text{–}100\%$). | Indoor steady-state: $T_{\text{a}} \in [10, 30]\ ^\circ\text{C}$, $v_{\text{a}} \le 1.0\ \text{m/s}$, $M \in [0.8, 4.0]\ \text{MET}$, $I_{\text{cl}} \le 2.0\ \text{clo}$. | **Reference Baseline Only** (indoor neutral steady-state cross-check). **Not selected** as primary engine. | Strictly steady-state and whole-body; fails under outdoor solar radiation, high wind, transient transitions, and non-uniform clothing. |
| **UTCI (Fiala-based operational index)** | Universal Thermal Climate Index for outdoor biometeorology. | Equivalent temperature ($^\circ\text{C}$) + 10 thermal stress categories. | Outdoor walking ($4\ \text{km/h}$, $135\ \text{W/m}^2$); $T_{\text{a}} \in [-50, +50]\ ^\circ\text{C}$, $v_{10\text{m}} \in [0.5, 17]\ \text{m/s}$. | **Not selected** for outfit evaluation (fixed adaptive clothing model is baked in). Useful only as a contextual weather severity indicator if needed later. | Hard-codes an empirical adaptive clothing curve as a function of $T_{\text{a}}$; cannot evaluate user-chosen outfits or varying activity levels. |

---

## 3. Physiological Thermoregulation Models Comparison

| Model | Spatial Resolution | Tissue / Vascular Structure | Transient & Outdoor Support | Anthropometry | Reference Implementation & License | Selection Verdict |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **JOS-3** (Takahashi et al., 2021) | **17 segments** (Head, Neck, Chest, Back, Pelvis, L/R Shoulder, L/R Arm, L/R Hand, L/R Thigh, L/R Leg, L/R Foot) — explicit left/right asymmetry. | **83 thermal nodes** (core, muscle, fat, skin + central blood + AVA blood flow in hands/feet + BAT + aging). | Full transient stepping (`dt` configurable); local $T_{\text{a},i}$, $T_{\text{r},i}$, $v_{\text{a},i}$, $RH_i$, $I_{\text{cl},i}$, clothing evaporative resistance computed internally from clothing inputs, posture; see runtime boundary below. | Height, weight, age, sex, body fat %, BMR, cardiac index, BSA scaling. | Open-source Python (`jos3` & `pythermalcomfort`, **MIT License**). Actively maintained by CBE & original authors. | **SELECTED — Primary Full Segmented Model** |
| **Fiala-FE / FPC** (Fiala et al., 1999–2012) | 19–20 segments (cylindrical/spherical multi-layer). | Multi-layer passive system + regression-based active thermoregulation (vasomotion, shivering, sweating). | High accuracy across cold/hot transients; basis of UTCI. | Configurable in commercial FPC variants. | Commercial / proprietary reference (`FPC` by Ergonsim). No permissive open-source reference binary/package with official validation suite. | **Rejected as primary** due to proprietary reference licensing; retain published Fiala validation cases as secondary literature benchmarks. |
| **UCB / Huizenga-Zhang** (Huizenga et al., 2001) | 16 segments (unlimited theoretical). | Multi-node passive + Stolwijk-derived active control; tightly coupled with Zhang (2010) comfort model. | Full transient; supports asymmetric local environments. | Configurable body build. | Reference implementation (`ABC` / UCB) historically closed or restricted web-service; equations published but no standalone MIT-licensed reference package. | **Rejected for physiology** (JOS-3 supersedes open-source availability); **Zhang (2010) comfort layer** is evaluated separately in `#84`. |
| **Gagge 2-Node / Pierce SET** (Gagge et al., 1971, 1986) | **1 whole-body segment** (2 nodes: core + skin). | Lumped core and skin compartments. | Transient whole-body only. | Standard adult ($1.8\ \text{m}^2$ BSA). | Open (`pythermalcomfort`, MIT). | **Rejected as full model** (cannot represent local/asymmetric garments or extremity cooling). Candidate ingredient only for fast-estimator research (`CA-08`). |
| **Stolwijk 25-Node** (Stolwijk, 1971) | 6 lumped segments (Head, Trunk, Arms, Hands, Legs, Feet — symmetric). | 4 tissue layers per segment + central blood. | Transient, coarse spatial resolution. | Fixed standard adult. | Public-domain NASA report (`NASA CR-1855`). | **Rejected** — lacks L/R asymmetry, neck/chest/back/pelvis separation, and modern AVA/aging/solar formulations that JOS-3 provides. |

---

## 4. Selected Scientific Architecture Summary

1. **Primary Physiological Engine (`CA-05`)**: **JOS-3** (17 asymmetric body segments, 83 thermal nodes).
   - Directly supports independent Left/Right segment inputs (`LShoulder`/`RShoulder`, `LArm`/`RArm`, `LHand`/`RHand`, `LThigh`/`RThigh`, `LLeg`/`RLeg`, `LFoot`/`RFoot`), satisfying the asymmetric domain requirement while allowing symmetric default outfit generation.
   - Supports optional adult anthropometry (`height`, `weight`, `age`, `sex`, `body_fat`) with explicit versioned reference adult defaults (defined in `#87`).
   - Published validation RMSEs (Takahashi et al., 2021): rectal/core temperature $0.12\text{–}0.38\ ^\circ\text{C}$; mean skin temperature $0.58\text{–}0.83\ ^\circ\text{C}$ across steady and transient protocols.
2. **Clothing Physics Standard (`CA-04`)**: **ISO 9920:2007 (+ Cor 1:2008)** formulas adapted per segment/subzone (series thermal/evaporative resistance through garment layers + trapped air layers, parallel area-weighted heat paths across covered/uncovered subzones within a physiological segment, wind & walking pumping corrections).
3. **Activity / Metabolic Rate Standard (`#115`)**: **ISO 8996:2021** (SI watts and $\text{W/m}^2$ / $\text{MET}$, with documented $\pm 15\text{–}20\%$ uncertainty).
4. **Local Sensation, Comfort & Compensation (`#84` → `CA-06`)**: **Zhang et al. (2010)** UC Berkeley local/overall sensation & comfort formulation (evaluated and bounded in `CA-01.03` `#84`), strictly separated from physiological safety gates.
5. **Independent Safety Envelope Cross-Checks (`#126`)**: **ISO 11079:2007** (cold stress / extremity cooling) and **ISO 7933:2023** (heat strain / core temperature & sweat water-loss limits) alongside physiological node thresholds ($T_{\text{core}}$, $T_{\text{skin,extremity}}$).

---

The pinned Python oracle exposes local air and radiant temperature, humidity, air speed and insulation through the JOS-3 API. The spike exercises scalar exposure and local clo. Independent local evaporative resistance, wetting and a weather-to-shortwave load adapter are WeatherAnalyser extensions requiring their own verification under #106–#111 and #113. Treat published ISO methods as scoped checks or inputs, and record the edition, clauses and garment measurement conditions in each fixture.

## 5. JOS-3 17-Segment Preview Mapping to Asymmetric Subzones (`#88` Handoff)

The ~40–60 garment subzones defined in `CA-02.01` (`#88`) must form a **strict, area-conserving partition** of the 17 JOS-3 segments:

| JOS-3 Segment ID | Symmetry | Example Subzone Granularity (`#88`) |
| :--- | :--- | :--- |
| `Head` | Midline | Crown/scalp, face, ears (L/R) |
| `Neck` | Midline | Anterior neck, posterior neck |
| `Chest` | Midline | Upper chest, lower chest/abdomen |
| `Back` | Midline | Upper back, lower back |
| `Pelvis` | Midline | Anterior pelvis/hips, posterior buttocks |
| `LShoulder`, `RShoulder` | Asymmetric L/R | Upper arm / deltoid (L/R) |
| `LArm`, `RArm` | Asymmetric L/R | Forearm, wrist (L/R) |
| `LHand`, `RHand` | Asymmetric L/R | Palm, dorsum, fingers (L/R) |
| `LThigh`, `RThigh` | Asymmetric L/R | Upper thigh, lower thigh/knee (L/R) |
| `LLeg`, `RLeg` | Asymmetric L/R | Shin/calf, ankle (L/R) |
| `LFoot`, `RFoot` | Asymmetric L/R | Sole (ground contact), instep/dorsum, toes (L/R) |

Subzone thermal properties aggregate to each parent JOS-3 segment via **parallel heat-transfer conductance** (area-weighted parallel $U$-values / evaporative conductance across subzones of the same segment — **never** averaging resistances in series across uncovered and covered subzones, and **never** transferring clo between different segments).

---

## 6. Documented Assumptions & Limitations

1. **Healthy adult physiology**: JOS-3 and ISO 8996/11079/7933 represent healthy, non-acclimatized or moderately acclimatized adults. Children, frail elderly, pregnant individuals, and persons with circulatory/thermoregulatory disorders are outside validated scope.
2. **Wet clothing & precipitation**: Neither JOS-3 nor standard ISO 9920 natively solves coupled liquid-water transport in rain-soaked textiles; wetting effects require explicit physics extensions (`CA-04` `#108`) with elevated uncertainty (`Provenance C/D`).
3. **Footwear ground conduction**: JOS-3 models convective/radiative foot heat exchange; conductive contact with cold/hot pavement requires explicit boundary coupling (`CA-04` `#110`) or documented limitation.
4. **ERA5 reanalysis vs street microclimate**: WeatherAnalyser supplies gridded ERA5 reanalysis (0.25° / 0.1°), which does not resolve urban canyon shading, localized wind tunneling, or radiant surface temperature of asphalt/walls.
5. **No invented constants**: All numerical tolerances and reference benchmark values are deferred to empirical measurement in `#83` and `#84` and locked in `#87`.

---

## 7. References

- Takahashi, Y., Nomoto, A., Yoda, S., Hisayama, R., Ogata, M., Ozeki, Y., & Tanabe, S. (2021). *Thermoregulation model JOS-3 with new open source code*. Energy and Buildings, 231, 110575.
- Tartarini, F., & Schiavon, S. (2020). *pythermalcomfort: A Python package for thermal comfort research*. SoftwareX, 12, 100578.
- ISO 9920:2007 (+ Cor 1:2008). *Ergonomics of the thermal environment — Estimation of thermal insulation and water vapour resistance of a clothing ensemble*.
- ISO 8996:2021. *Ergonomics of the thermal environment — Determination of metabolic rate*.
- ISO 11079:2007. *Ergonomics of the thermal environment — Determination and interpretation of cold stress when using required clothing insulation (IREQ) and local cooling effects*.
- ISO 7933:2023. *Ergonomics of the thermal environment — Analytical determination and interpretation of heat stress using calculation of the predicted heat strain*.
- ISO 7730:2025 & ANSI/ASHRAE Standard 55-2023. *Thermal Environmental Conditions for Human Occupancy*.
- Fiala, D., Havenith, G., Bröde, P., Kampmann, B., & Jendritzky, G. (2012). *UTCI-Fiala multi-node model of human heat transfer and temperature regulation*. International Journal of Biometeorology, 56(3), 429–441.

Edition reference for the indoor PMV/PPD baseline: [ISO 7730:2025](https://www.iso.org/standard/85803.html). The source code for the oracle is pinned to [pythermalcomfort 3.0.0](https://pypi.org/project/pythermalcomfort/3.0.0/).

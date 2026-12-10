# CA-01.04 — Garment Data Sources Audit (Issue #85)

- **Issue**: [#85](https://github.com/Wolodymyr01/WeatherAnalyser/issues/85) (`[CA-01.04][1.1] Audit garment data sources`)
- **Parent Epic**: [#68](https://github.com/Wolodymyr01/WeatherAnalyser/issues/68) (`[CA-01][1.1] Scientific foundation`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Document Version**: `1.0.0` (`ca-01-04-v1`)
- **Machine-Readable Registry**: [tests/fixtures/clothing-advisor/garment-sources-v1.json](../../tests/fixtures/clothing-advisor/garment-sources-v1.json)

---

## 1. Purpose

Audit authoritative garment thermal, evaporative, and mechanical-interaction data sources to support the ~130 target garment archetypes (`CA-03` `#96`–`#104`) and local clothing physics (`CA-04` `#105`–`#112`). Every parameter must carry explicit **SI units**, **body-region granularity**, **source provenance**, and **honest missingness/uncertainty classification**.

---

## 2. Canonical SI Units & Conversion Rules

All internal calculations in `WeatherAnalyser.Core` MUST use **SI units**. Display conversions (such as `clo`) belong strictly to presentation/export boundaries.

| Physical Property | Symbol | Canonical SI Unit | Common Literature Unit & Exact Conversion |
| :--- | :--- | :--- | :--- |
| Intrinsic thermal resistance (local or ensemble) | $I_{\text{cl}}$, $I_{\text{cl},i}$ | $\text{m}^2\cdot\text{K/W}$ | $1\ \text{clo} \equiv 0.155\ \text{m}^2\cdot\text{K/W}$ |
| Total thermal resistance (incl. surface air layer) | $I_{\text{T}}$, $I_{\text{T},i}$ | $\text{m}^2\cdot\text{K/W}$ | $I_{\text{T}} = I_{\text{cl}} + I_{\text{a}} / f_{\text{cl}}$ |
| Evaporative resistance (intrinsic / total) | $R_{\text{e,cl}}$, $R_{\text{e,T}}$ | $\text{m}^2\cdot\text{Pa/W}$ | $1\ \text{m}^2\cdot\text{kPa/W} = 1000\ \text{m}^2\cdot\text{Pa/W}$ |
| Moisture permeability index | $i_{\text{m}}$ | dimensionless ($[0, 1]$) | $i_{\text{m}} = I_{\text{T}} / (L \cdot R_{\text{e,T}})$, Lewis ratio $L = 16.5\ \text{K/kPa} = 0.0165\ \text{K/Pa}$ |
| Clothing area factor | $f_{\text{cl}}$, $f_{\text{cl},i}$ | dimensionless ($\ge 1.0$) | Ratio of clothed to nude surface area |
| Air permeability (fabric) | $p_{\text{air}}$ | $\text{L}/(\text{m}^2\cdot\text{s})$ at $100\ \text{Pa}$ (or $\text{m/s}$) | $1\ \text{L}/(\text{m}^2\cdot\text{s}) = 10^{-3}\ \text{m/s}$ at $\Delta P = 100\ \text{Pa}$ |
| Fabric areal mass (GSM) | $\rho_{\text{A}}$ | $\text{kg/m}^2$ | $1\ \text{g/m}^2 = 10^{-3}\ \text{kg/m}^2$ |
| Garment mass | $m$ | $\text{kg}$ | $1\ \text{g} = 10^{-3}\ \text{kg}$ |
| Thickness / loft | $d$ | $\text{m}$ | $1\ \text{mm} = 10^{-3}\ \text{m}$ |
| Water vapour permeability / MVTR | $\text{RET}$ | $\text{m}^2\cdot\text{Pa/W}$ | ISO 11092 sweating guarded hotplate directly reports $\text{RET}$ in $\text{m}^2\cdot\text{Pa/W}$ |

---

## 3. Provenance & Uncertainty Taxonomy

Per `docs/clothing-advisor-design.md` and `.agents/skills/thermal-science/SKILL.md`:

| Tier | Label | Definition | Uncertainty Semantics |
| :---: | :--- | :--- | :--- |
| **A** | Measured | Direct thermal manikin (ISO 15831) or guarded hotplate (ISO 11092) measurement from peer-reviewed/standard source for that garment or fabric. | Reported repeatability, inter-laboratory variation or measurement uncertainty where available. |
| **B** | Analogue Source | Adapted from a closely matching measured garment (e.g., same construction/coverage, adjusted for fabric thickness or fiber blend). | Engineering range reflecting analogue transfer uncertainty; **not** a statistical confidence interval. |
| **C** | Calibrated Estimate | Derived from physics/regression model calibrated against manikin datasets (e.g., ISO 9920 thickness/coverage equations, air-gap series resistance). | Model residual + parameter sensitivity bounds; **not** a statistical confidence interval. |
| **D** | Engineering Estimate | First-principles or bounded expert estimate where no direct manikin dataset exists (e.g., wet-layer degradation, niche accessories, asymmetric state deltas). | Explicit wide sensitivity range (`[min, max]`) flagged in UI/provenance; **never** presented as statistical confidence. |

---

## 4. Audited source locators

The [machine-readable registry](../../tests/fixtures/clothing-advisor/garment-sources-v1.json) records original units, scope, coverage, missing parameters and rights status. The literature entries identify relevant measurements for future extraction. This audit ships no garment measurements or coefficient tables.

| Source ID | Usable scope | Key limitation |
| --- | --- | --- |
| `SRC-ISO9920` | Ensemble estimation and documented garment reference methods | Standard methods and restricted annex tables. [ISO 9920:2007](https://www.iso.org/standard/39257.html) |
| `SRC-MCCULLOUGH-1985` | Still-air measurements of garments and ensembles with clo values | Ensemble and garment values cannot stand in for local panel measurements. [ASHRAE paper](https://doczz.net/doc/4679718/mccullough-et-al-1985-a-comprehensive-data-base-for-estim) |
| `SRC-LU-2015-LOCAL` | Resultant local dry insulation under wind and movement | Local dry corrections apply to the tested garment and motion conditions. [Lu et al., Part II](https://pubmed.ncbi.nlm.nih.gov/25605409/) |
| `SRC-WANG-2011-ENSEMBLE` | Total evaporative resistance for five vocational ensembles under isothermal conditions | No segment or fit coefficients from this study. [Wang et al.](https://doi.org/10.1093/annhyg/mer034) |
| `SRC-KUKLANE-FOOTWEAR` | Footwear insulation on a thermal foot model under dry and sweating conditions | Wet heat loss combines several mechanisms. Sole–ground conduction requires separate evidence. [Kuklane](https://doi.org/10.2114/jpa.18.161) |
| `SRC-ISO11092-FABRICS` | Hotplate method for dry and evaporative textile specimen resistance | The procedure supplies units and test conditions. Fabric and garment values need separate sources. [ISO 11092:2026](https://www.iso.org/standard/85998.html) |
| `SRC-WETTING-LITERATURE` | Dry and wet manikin heat loss in tested two-layer clothing at controlled temperatures | No universal wetting factor or rain exposure curve. [Bröde et al.](https://pubmed.ncbi.nlm.nih.gov/18394328/) |

## 5. Coverage gaps for the catalog

| Target categories | Evidence to pursue | Parameters to keep missing pending measurement or an explicit estimate |
| --- | --- | --- |
| Base layers, tops and trousers | Dry garment and ensemble studies, then matched local manikin layouts | Local evaporative resistance and coverage for individual garments |
| Midlayers and outerwear | Resultant dry resistance for tested combinations | Compression, hood and closure changes, wind ventilation and heavy-rain wetting |
| Skirts and dresses | Still-air garment and ensemble measurements | Ventilation at openings during walking or wind |
| Footwear and socks | Dry and wet thermal foot model results | Material-specific ground contact, evaporative separation and wet degradation beyond tested conditions |
| Accessories | Dedicated local measurement campaigns | Palm, finger and dorsum splits, partial coverage and closure effects |

## 6. Handoff to #94, #96 and #105–#110

- Keep reported units, conversion, measurement scope, precise source locator and uncertainty type with the numeric value. Preserve material, garment, ensemble and region as distinct measurement scopes.
- Use tier A for a measurement of the stated quantity and scope. Use B for an analogue transfer, C for a calibrated estimate and D for a documented engineering estimate. Preserve missing values as null. A sensitivity range belongs to an actual estimate with a stated basis.
- Separate repeatability, statistical intervals and engineering sensitivity ranges. A source may provide no uncertainty estimate.
- Keep garment construction and coverage independent of textile measurements. Never distribute a whole-ensemble value across body segments to create synthetic Tier A measurements. The license audit describes reuse requirements.

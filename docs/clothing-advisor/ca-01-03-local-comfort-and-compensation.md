# CA-01.03 — Local Comfort and Bounded Compensation Research (Issue #84)

- **Issue**: [#84](https://github.com/Wolodymyr01/WeatherAnalyser/issues/84) (`[CA-01.03][1.1] Research local comfort and compensation`)
- **Parent Epic**: [#68](https://github.com/Wolodymyr01/WeatherAnalyser/issues/68) (`[CA-01][1.1] Scientific foundation`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Document Version**: `1.0.0` (`ca-01-03-v1`)
- **Downstream Gates**: `#87` (Scientific specification), `CA-06` (`#121` Local sensation, `#122` Local/global comfort, `#123` Bounded compensation, `#124` Duration/transient discomfort, `#125` Presets & custom intervals, `#126` Safety constraints)

---

## 1. Purpose & Core Scientific Principle

Per `docs/clothing-advisor-design.md` and `.agents/skills/thermal-science/SKILL.md`, Clothing Advisor MUST strictly distinguish four separate constructs and **never** conflate subjective preference with physiological safety, nor perform unphysical "clo transfer" between body parts:

| Construct | Definition | Canonical Scale / Unit | Role in Optimizer (`CA-06` / `CA-09`) |
| :--- | :--- | :--- | :--- |
| **1. Thermal Sensation** ($S_{\text{local},i}$, $S_{\text{overall}}$) | Objective-to-subjective perception of cold/warmth driven by skin/core temperatures and their rates of change. | 9-point Zhang scale: `[-4, +4]` (`-4` very cold, `0` neutral, `+4` very hot). | Target for user sensation presets & custom sensation intervals (`#125`). |
| **2. Thermal Comfort** ($C_{\text{local},i}$, $C_{\text{overall}}$) | Hedonic pleasantness/unpleasantness of a thermal state (depends on both local sensation and whole-body state — e.g., cool breeze on warm skin feels pleasant, cool breeze on cold skin feels uncomfortable). | Zhang comfort scale: `[-4, +4]` (`-4` very uncomfortable, `+4` very comfortable), mapped to normalized discomfort objective `[0, 1]` for ranking. | Primary comfort objective in optimization (`#122`, `#124`). |
| **3. Acceptability / Preference** | Whether the user accepts or prefers a sensation interval (e.g., "slightly cool" `[-1.0, 0.0]` for brisk walking vs "neutral" `[-0.5, +0.5]` for commuting). | User-selected target interval $[S_{\min}, S_{\max}] \subset [-4, +4]$ + local tolerance. | Soft objective / preference target (`#125`), never overrides safety. |
| **4. Physiological Safety / Risk** | Independent hard physiological hazard bounds (hypothermia, extremity cold pain/frostbite, hyperthermia, excessive sweat/heat strain). | Physical SI thresholds ($T_{\text{core}}\ [^\circ\text{C}]$, $T_{\text{skin},i}\ [^\circ\text{C}]$, sweat rate $\text{g/h}$, cumulative water loss). | **Hard feasibility gate (`#126`)** evaluated *before* comfort ranking. Cannot be traded off against comfort or dress code. |

---

## 2. Selected Local-to-Global Model: Zhang et al. (2009–2010) UC Berkeley Framework

### 2.1 Why Zhang et al. (2009–2010)
Whole-body indices (`PMV`, `SET`) collapse the body into a single scalar and cannot detect an outfit that keeps the torso warm (`+0.5`) while leaving hands/feet painfully cold (`-3.0`). The **UC Berkeley (Zhang et al., 2009–2010)** model is the leading peer-reviewed physiological perception framework designed to couple directly with multi-segment thermoregulation models (`JOS-3`):

1. **Local Sensation (`Part I`, Zhang et al., 2009 / 2010)** — feeds `#121`:
   - Each body segment $i$ computes $S_{\text{local},i} \in [-4, +4]$ as the sum of a **static** logistic term and a **dynamic** transient term:
     $$S_{\text{local},i} = S_{\text{static},i}(T_{\text{skin},i} - T_{\text{skin,set},i},\ \bar{T}_{\text{skin}} - \bar{T}_{\text{skin,set}}) + S_{\text{dynamic},i}\left(\frac{dT_{\text{skin},i}}{dt},\ \frac{dT_{\text{core}}}{dt}\right)$$
   - #121 uses the published equations and verifies the coefficients and source rights. Map JOS-3 temperatures to Zhang regions using the following input contract. Both sides of a bilateral pair keep their own skin inputs and share the indicated coefficient family.

| JOS-3 input | Zhang region or handling |
| --- | --- |
| Head | Head. Face needs its own temperature input to produce an independently resolved value. Breath is outside the current input contract. |
| Neck | Neck, using the segment mean as a proxy for the anterior measurement site. |
| Chest, Back, Pelvis | Chest, back and pelvis respectively. Segment temperatures approximate the source measurement sites. |
| L/R Shoulder | Upper arm |
| L/R Arm | Lower arm |
| L/R Hand | Hand |
| L/R Thigh | Thigh |
| L/R Leg | Lower leg |
| L/R Foot | Foot |

For whole-body aggregation in #122, missing face or breath inputs remain explicitly missing. Record the supported subset and verify the resulting local-to-global mapping against published examples before applying it as a product score. Avoid counting the same head observation twice in the complaint-driven aggregation. [Zhang Part I, Tables 1–2](https://escholarship.org/content/qt3sw061xh/qt3sw061xh.pdf)

2. **Local Comfort (`Part II`, Zhang et al., 2010)** — feeds `#122`:
   - Local comfort $C_{\text{local},i} \in [-4, +4]$ is a nonlinear function of $S_{\text{local},i}$ and whole-body sensation $S_{\text{overall}}$ (capturing **alliesthesia**: mild local cooling is pleasant when $S_{\text{overall}} > 0$ and unpleasant when $S_{\text{overall}} < 0$).

3. **Whole-Body (Overall) Sensation (`Part III`, Zhang et al., 2010)** — feeds `#122`:
   - **High-sensation dominance**: When local sensations diverge significantly (non-uniform clothing or cold wind on exposed face/hands), the most extreme local sensations carry disproportionate weight rather than a simple BSA-weighted mean.
   - **Opposite-sensation weighting**: When some segments are warm and others are cool, a weighted combination of the dominant warm and cold groups determines $S_{\text{overall}}$.

4. **Whole-Body (Overall) Comfort (`Part III`, Zhang et al., 2010)** — feeds `#122`:
   - **Complaint-driven rule (steady / no personal control)**: Overall comfort is governed primarily by the **two most uncomfortable local segments** ($C_{\min,1}$, $C_{\min,2}$), reflecting human neurophysiology where localized pain/chill overrides torso neutrality:
     - Under stable conditions without active personal control: $C_{\text{overall}}$ tracks the average of the two lowest local comfort values (or the single lowest when extreme).
     - Under transient relief / mild non-uniformity: the highest local comfort segment can partially moderate minor discomfort, within strict bounds.

---

## 3. Bounded Local/Global Compensation Rules (`#123` Handoff)

### 3.1 Physical Mechanism vs Forbidden Shortcuts
- **Forbidden**: Redistributing insulation (`clo`) from a warm torso onto bare hands or feet in clothing physics. Heat transfer remains strictly physical: torso insulation raises core/blood temperature and maintains peripheral vasodilation (especially AVA blood flow in JOS-3 hands and feet), which *physiologically* raises distal $T_{\text{skin},i}$.
- **Permitted (Bounded Compensation)**: In comfort evaluation and optimization (`#123`), the advisor may actively search outfits where mild warmth in the core/torso **physiologically supports** peripheral blood flow or where slight local coolness in one non-critical segment is tolerated within explicit bounds while keeping overall sensation in the user's target interval.

### 3.2 Compensation research and product policy

Zhang Part III supports complaint-driven aggregation and describes how transient relief can affect overall comfort. The exact numerical caps in the research fixture are WeatherAnalyser hypotheses. #123 must calibrate them against asymmetric, mixed-sensation and transient examples before enabling compensation.

- Evaluate physiological risk independently before compensation. A failed or unsupported safety evaluation cannot be offset by torso comfort. Preserve the affected side, body region and exposure duration in the result.
- Treat `-1.5` local comfort, `2.5` absolute local sensation and `+1.5` head warmth while limbs are cold as candidate checkpoints. Evaluate each case immediately below, at and above its checkpoint. The draft comparison is strict and equality leaves the higher severity inactive.
- Use the scientific specification for the single research policy. The core cold examples use `36.0 °C` as a warning checkpoint and `35.5 °C` as a stricter checkpoint. Minute trajectories expose which node crossed a checkpoint and for how long. Conversion to a physiological warning or rejection requires #126 validation of the signal, duration and evidence.

## 4. Duration & Transient Discomfort Integration (`#124` Handoff)

For multi-phase scenarios (e.g., indoor → cold walk → indoor recovery), instantaneous final-step comfort is insufficient. `CA-06.04` (`#124`) must track over the exposure trajectory $t \in [0, T]$:
1. **Peak discomfort**: $\min_t C_{\text{overall}}(t)$ and $\min_{t,i} C_{\text{local},i}(t)$ (catches acute cold shock or overheating).
2. **Time-integrated discomfort**: $\frac{1}{T}\int_0^T \max(0, -C_{\text{overall}}(t))\,dt$ (the average exposure intensity). Also store the unnormalized integral in discomfort-minutes so successive exposures of equal intensity retain their different durations.
3. **Worst-segment persistence**: Continuous duration where any segment violates $C_{\text{local},i} < -1.0$ or $T_{\text{skin},i} < 15\ ^\circ\text{C}$.

---

## 5. Documented Limitations

1. **Population variability**: Zhang et al. (2009–2010) coefficients were fitted on healthy young adult chamber subjects; individual cold/warm sensitivity varies by $\pm 0.5\text{–}1.0$ sensation units across people (`#189` personalization addresses this in `1.4`).
2. **Outdoor radiant/wind extrapolation**: Original UC Berkeley chamber experiments were primarily indoor/automotive; outdoor high-wind + solar transients carry higher perceptual uncertainty (`Provenance C`).
3. **No safety guarantee**: Hard thresholds ($T_{\text{core}}$, $T_{\text{skin,extremity}}$, ISO 11079/7933) are engineering screening bounds, not medical guarantees.

---

## 6. References

- Zhang, H., Arens, E., Huizenga, C., & Han, T. (2010). *Thermal sensation and comfort models for non-uniform and transient environments, Part I: Local sensation of individual body parts*. Building and Environment, 45(2), 380–388.
- Zhang, H., Arens, E., Huizenga, C., & Han, T. (2010). *Part II: Local comfort of individual body parts*. Building and Environment, 45(2), 389–398.
- Zhang, H., Arens, E., Huizenga, C., & Han, T. (2010). *Part III: Whole-body sensation and comfort*. Building and Environment, 45(2), 399–410.
- Arens, E., Zhang, H., & Huizenga, C. (2006). *Partial- and whole-body thermal sensation and comfort — Part I & II*. Journal of Thermal Biology, 31(1–2), 53–66.
- ISO 11079:2007 & ISO 7933:2023.

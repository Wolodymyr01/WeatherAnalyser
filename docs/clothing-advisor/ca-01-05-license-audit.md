# CA-01.05 — License, Redistribution & Runtime Audit (Issue #86)

- **Issue**: [#86](https://github.com/Wolodymyr01/WeatherAnalyser/issues/86) (`[CA-01.05][1.1] Audit licenses`)
- **Parent Epic**: [#68](https://github.com/Wolodymyr01/WeatherAnalyser/issues/68) (`[CA-01][1.1] Scientific foundation`) · **Program**: [#67](https://github.com/Wolodymyr01/WeatherAnalyser/issues/67)
- **Document Version**: `1.0.0` (`ca-01-05-v1`)
- **Downstream Gates**: `#87` (Scientific specification), `#114` (Runtime lifecycle), `#156` (3D asset provenance & licensing)

> [!NOTE]
> This is an engineering compliance audit based on published upstream license texts and redistribution policies. It is not formal legal counsel; re-verify pinned package licenses at each dependency upgrade and before commercial redistribution.

---

## 1. Compliance Policy for WeatherAnalyser (Offline-First Windows WPF / .NET 10)

1. **No mandatory paid runtime APIs** (design v0.3 & `AGENTS.md`).
2. **Offline-first desktop installer**: Any shipped runtime or library must allow local offline redistribution in the Windows x64 MSI installer without copyleft contamination of `WeatherAnalyser`.
3. **Strict copyleft isolation**: GPL/AGPL code MUST NOT be linked into `WeatherAnalyser.Core`, `WeatherAnalyser`, or `WeatherAnalyser.Cli`. Build-time / authoring tools under GPL (such as Blender) are permitted **only** as offline authoring tools whose exported data assets (`.glb`/`.gltf`/textures) are independent works.
4. **Copyrighted standards**: Equations and scientific methods are not copyrightable, but verbatim text and full reference tables from ISO/ASHRAE standards are copyrighted and MUST NOT be copied verbatim into repository source or fixtures.

---

## 2. Scientific Libraries & Runtime Candidates

| Component | Upstream / Publisher | License | Redistribution in Installer | Attribution / Notice Obligation | Status | Notes |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **`pythermalcomfort`** | Center for the Built Environment (CBE, UC Berkeley) | **MIT** | Allowed (if Python runtime bundled) or test-only oracle | Include MIT copyright notice & license text in `THIRD-PARTY-NOTICES` | **Allowed with Attribution** | Contains MIT-licensed `JOS3` implementation; ideal as reference oracle (`#83`) and port reference (`#113`). |
| **`jos3`** (standalone) | Yoshito Takahashi et al. | **MIT** | Allowed | Include MIT copyright notice & license text | **Allowed with Attribution** | Original open-source JOS-3 Python implementation (also integrated into `pythermalcomfort`). |
| **`NumPy` / `SciPy`** | NumPy / SciPy Developers | **BSD-3-Clause** | Allowed (test-only or bundled Python) | Include BSD-3 license notice | **Allowed with Attribution** | Already used as test-only reference oracle in `tests/requirements-stat-ref.txt`. |
| **Python Embeddable Runtime (CPython)** | Python Software Foundation | **PSF License v2** | Allowed (permissive, GPL-compatible) | Include PSF license + OpenSSL/zlib/bzip2/libffi notices shipped with CPython | **Allowed with Attribution** | Adds ~25–60 MB (with NumPy) to MSI installer + process lifecycle management (`#114`). Compare against pure-C# JOS-3 port in `#83`. |
| **Pure-C# JOS-3 Port (in `WeatherAnalyser.Core`)** | WeatherAnalyser (derived from MIT `jos3` / published Takahashi 2021 paper) | **MIT-compatible** | Native .NET 10, zero extra runtime footprint | Retain MIT attribution to Takahashi et al. / CBE if ported from MIT code | **Preferred if `#83` validates** | Eliminates Python installer bloat and IPC failure modes while keeping Python `pythermalcomfort` as an independent test-only reference oracle. |
| **Fiala-FE / FPC (`Ergonsim`)** | Ergonsim / Fiala | **Proprietary / Commercial** | **Prohibited** without commercial license | N/A | **Prohibited** | Do not depend on proprietary FPC binaries or code. |

---

## 3. Standards & Garment Data Sources

### Evidence for the pinned research environment

The spike uses the following distributions only in its Python research environment. The installed distributions were inspected for the named license and notice files. Review the exact archives selected for any future installer, including bundled DLLs and their accompanying notices.

| Distribution | Inspected notice and action |
| --- | --- |
| [pythermalcomfort 3.0.0](https://pypi.org/project/pythermalcomfort/3.0.0/) | Distribution `LICENSE` is MIT with Federico Tartarini's copyright. Preserve it for any copied or translated code and check the attribution for incorporated JOS-3 code. |
| [NumPy 2.1.3](https://pypi.org/project/numpy/2.1.3/) and [SciPy 1.18.1](https://pypi.org/project/scipy/1.18.1/) | Each distribution has a `LICENSE.txt` with BSD terms and bundled-library notices. Retain the full notices from each exact wheel if the worker ships. |
| [Numba 0.68.1](https://pypi.org/project/numba/0.68.1/) | Distribution `licenses/LICENSE` carries BSD terms and `licenses/LICENSES.third-party` identifies additional notices. |
| [llvmlite 0.50.0](https://pypi.org/project/llvmlite/0.50.0/) | Distribution `licenses/LICENSE` carries BSD terms and `licenses/LICENSE.thirdparty` includes the bundled LLVM terms. |
| [setuptools 84.2.1](https://pypi.org/project/setuptools/84.2.1/) and [CPython 3.12](https://docs.python.org/3.12/license.html) | The setuptools distribution carries its MIT license. If an embedded worker ships, retain the exact CPython distribution's license and bundled notices. |

For #113, record each upstream revision used in a C# translation and preserve the applicable source notices. For #114, inventory the actual Windows wheel artifacts and the embedded runtime before selecting what ships. Record the installed size and verify offline execution.

The chamber fixture contains five rounded observation pairs with the study and digitization locators. It carries no plots or source CSV. The Zhang papers and standards are cited as research evidence. Their coefficient tables, text, and diagrams require a rights decision before copying them into distributed artifacts. The garment registry uses citation-only records and requires a separate reuse decision before extracting a dataset for redistribution.

### Standards and source classes

| Source | Rights Holder | Legal / Licensing Constraint | Permitted Engineering Use | Prohibited Use |
| :--- | :--- | :--- | :--- | :--- |
| **ISO 9920:2007**, **ISO 8996:2021**, **ISO 11079:2007**, **ISO 7933:2023**, **ISO 7730:2025**, **ISO 11092:2026** | ISO (Copyrighted) | Standard text and annex tables carry copyright restrictions | Cite the edition and independently verify implemented methods | Reproducing annex tables or prose in code or fixtures without applicable rights. |
| **ANSI/ASHRAE 55-2023** | ASHRAE (Copyrighted) | Standard text & tables are copyrighted | Reference applicability bounds and cite standard | Verbatim copying of copyrighted standard tables. |
| **Peer-reviewed garment & manikin papers** (McCullough, Havenith, Wang, Kuklane) | Academic publishers / authors | Paper prose/figures are copyrighted; factual physical measurements & published formulas are usable with citation | Parameterize catalog from published physical measurements with explicit `SourceId` and citation | Copying copyrighted figures or unattributed reproduction of full proprietary databases. |

---

## 4. 3D Pipeline & Visual Asset Candidates (Handoff to `#156`)

| Component | License | Runtime vs Authoring | Redistribution & Compliance Notes | Status |
| :--- | :--- | :--- | :--- | :--- |
| **Blender** | **GPLv3** | **Authoring tool only** (never shipped with app) | Exported `.glb`/`.gltf` meshes and rendered PNGs created by original authors are **not** subject to GPLv3. Never bundle Blender binaries or GPL Python scripts into WeatherAnalyser. | **Allowed (Authoring Only)** |
| **glTF 2.0 / GLB format** | Khronos open specification (royalty-free) | Runtime asset format | Patent-free, open standard. | **Allowed** |
| **HelixToolkit.Wpf.SharpDX** (candidate native WPF 3D) | **MIT** | Optional runtime | Include MIT license notice. Evaluate DirectX / PBR fidelity in `CA-10` spike (`#154`). | **Allowed with Attribution** |
| **Microsoft Edge WebView2 + Three.js** (candidate local WebGL) | WebView2 SDK (Microsoft Redistributable) + Three.js (**MIT**) | Optional runtime | Evergreen WebView2 runtime is pre-installed on Windows 10/11 (fixed-version fallback is redistributable). Three.js requires MIT notice. Must run strictly offline (`local` assets, zero external CDN requests). | **Allowed with Attribution** |
| **Base Human Avatars & PBR Materials** | **CC0** (preferred) or **CC-BY 4.0** (requires attribution) | Runtime assets | Every asset in the 3D manifest (`#156`) MUST record `sourceUrl`, `author`, `license`, and `attributionText`. Reject `NC` (Non-Commercial), `ND` (No-Derivatives), and `SA` (Share-Alike) assets unless explicitly approved. | **Allowed (CC0 / CC-BY Only)** |

---

## 5. Summary Compliance Gate Rules

1. Every external package or dataset added in `CA-02`–`CA-14` MUST appear in a versioned `THIRD-PARTY-NOTICES` manifest checked during installer packaging.
2. **Prohibited without explicit owner waiver**: GPL/AGPL runtime dependencies, proprietary paid APIs, `CC-NC` / `CC-ND` / `CC-SA` assets, and verbatim ISO/ASHRAE table copies.
3. **Runtime packaging preference**: A pure-C# port of JOS-3 (retaining MIT attribution and verified against pinned Python `pythermalcomfort` in CI/tests, matching the repo's `docs/statistical-reference-suite.md` pattern) has the cleanest licensing and offline installer profile; final decision is paired with latency/accuracy results in `#83`.

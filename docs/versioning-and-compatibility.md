# Versioning and Compatibility Policy (Issues #44, #208, #212)

## Single Source of Truth

All WeatherAnalyser assemblies (`WeatherAnalyser.Core`, `WeatherAnalyser`, `WeatherAnalyser.Cli`, `WeatherAnalyser.Checks`) and the Windows MSI installer (`packaging/Package.wxs`) derive their version from [Directory.Build.props](../Directory.Build.props) and [ReleaseVersionResolver.cs](../src/WeatherAnalyser.Core/Versioning/ReleaseVersionResolver.cs):

- `ProductMajorVersion`: The sole owner-controlled major version in `Directory.Build.props` (integer `1..254`). Raising `ProductMajorVersion` resets the next automated release to `MAJOR.0.0`; lowering it below the latest published tag is rejected.
- `ProductPublicVersion`: Public SemVer `MAJOR.MINOR.PATCH` resolved automatically from published `v*` tags and `ProductMajorVersion` on every validated `master` merge (`MAJOR.(MINOR+1).0`, or `MAJOR.0.0` on initial release / major bump). Local offline builds default cleanly to `$(ProductMajorVersion).0.0`.
- `ProductPrereleaseLabel`: Optional prerelease identifier for non-final builds (`dev.<n>`, `rc.<n>`). **Must be empty for automated `master` releases.**
- `ProductCommitSha`: Optional SemVer build metadata injected by CI (e.g. `sha.65bef37`), producing `InformationalVersion` such as `1.1.0+sha.65bef37`.
- `MsiProductVersion`: Monotonic Windows Installer `ProductVersion` derived automatically in MSBuild as `(MAJOR + 1).MINOR.PATCH` (see below). Windows Installer constrains `Major <= 254` (so MSI major `<= 255`), `Minor <= 255`, and `Patch <= 65535`; if `Minor` reaches `255`, the owner bumps `ProductMajorVersion` to reset minor to `0`.

At runtime, `WeatherAnalyser.Core.ProductVersion` exposes `PublicVersion`, `InformationalVersion`, `CommitSha`, `AssemblyVersion`, and `MsiProductVersion` to the desktop UI (header badge + About & What's New), CLI (`--version`), structured logs (`AppVersion`), and exported manifests (`AnalysisManifest`, `RankingManifest`).

## Separation of Version Concerns

Application version bumps **never** trigger cache or file migrations. Each layer owns an independent version contract:

| Layer | Identifier | Stability & Bump Rules |
| :--- | :--- | :--- |
| **Public Product Version** | `ProductPublicVersion` (`1.0.0`) | SemVer: `MAJOR` for breaking user/CLI contracts, `MINOR` for backward-compatible features, `PATCH` for bug fixes. |
| **Assembly Identity** | `AssemblyVersion` (`1.0.0.0`) | Held constant across `1.x` minor/patch updates to preserve binary binding compatibility. |
| **MSI ProductVersion** | `MsiProductVersion` (`2.0.0`) | Strictly monotonic `(MAJOR + 1).MINOR.PATCH` for Windows Installer `MajorUpgrade`. |
| **Saved Analysis Schema** | `AnalysisStore` (`Version = 3`) | Independent integer; readers preserve backward compatibility for v1/v2/v3. |
| **Manifest Schema** | `AnalysisManifest.CurrentSchemaVersion` / `RankingManifest.CurrentSchemaVersion` | Independent integer; additive evolution or explicit unsupported-future rejection. |
| **Archive Cache Formats** | `era5-v2`, `era5-v1` (legacy read-only), `era5-land-v1` | Provider-isolated directory namespaces; no silent cross-provider mixing. |
| **Derived Analytical Cache** | `analytics-v1` + `AnalyticalCache.RankingAlgorithmVersion` | Recomputed automatically when algorithm version or source fingerprint changes. |
| **Statistical Algorithms** | `AlgorithmVersions` (`Climate`, `Trends`, `Probability`, `Optional`, `Comfort`, `Extremes`, `Ranking`) | Bumped per algorithm when estimands or numerical rules change. |

Comparison and comfort manifests fingerprint the canonical archive values and dataset identity. Comfort and travel also record the group, UTC year, and SHA-256 fingerprint of each compatible optional chunk used with the base archive. Cached rankings identify the archived inputs with the SHA-256 of their ordered file digests and range headers. Older saved analyses can omit these fields.

## Upgrading from Legacy Development MSI `1.5.0`

Pre-formal-release development installers used `Version="1.5.0"` with `UpgradeCode="4CDF0B01-91C0-4A9F-A16D-633B83F48794"` and `<MajorUpgrade DowngradeErrorMessage="..." />`. Because Windows Installer compares the first three numeric fields of `ProductVersion` strictly numerically, shipping MSI `1.0.0` would trigger downgrade protection and block upgrades for existing development installations.

To guarantee a safe, automatic in-place upgrade without silent downgrades, unsafe forced removals, or requiring a manual uninstall:

- Public SemVer `MAJOR.MINOR.PATCH` maps monotonically to MSI `ProductVersion = (MAJOR + 1).MINOR.PATCH`:
  - Public `1.0.0` → MSI `2.0.0` (`2.0.0 > 1.5.0` → clean `MajorUpgrade`)
  - Public `1.0.1` → MSI `2.0.1`
  - Public `1.1.0` → MSI `2.1.0`
  - Public `2.0.0` → MSI `3.0.0`
- User data under `%LOCALAPPDATA%\WeatherAnalyser` (caches, settings, logs) and user-saved `.weatheranalysis` files remain untouched across upgrades.
- Add/Remove Programs `ARPCOMMENTS` records `WeatherAnalyser <PublicVersion> (MSI <MsiProductVersion>)` so both identifiers are transparent.

## Release Tagging & CI Verification

- Release tags follow `v<ProductPublicVersion>` (e.g. `v1.0.0`, `v1.1.0`, `v2.0.0`) and are created automatically by `.github/workflows/release.yml` only after every quality gate passes on the exact merge commit SHA.
- CI (`.github/workflows/ci.yml`) injects `-p:ProductCommitSha=sha.<short-sha>`, enforces PR changelog fragments (`tools/release/Test-ChangelogFragment.ps1`), and verifies `weatheranalyser-cli --version` and `tools/release/Resolve-ReleaseVersion.ps1` consistency.
- No feature-to-version commitments are made: every validated `master` merge ships sequentially with its own minor increment, while scientific eligibility and quality gates remain independent of release numbers.

# Release Engineering, Automated Releases & Trust Policy (Issues #64, #208, #213)

## Automated Release Pipeline on `master`

The workflow [.github/workflows/release.yml](../.github/workflows/release.yml) publishes an automated release for every validated merge to `master`:

- **Durable ordered queue**: Because GitHub Actions `concurrency` alone can drop intermediate pending runs during burst merges, `tools/release/Get-PendingReleaseQueue.ps1` derives the pending release queue from `master`'s immutable first-parent git history and processes every unreleased commit strictly oldest-to-newest.
- **Exact-SHA quality gate**: Each queued commit is checked out detached at its exact SHA and must pass build, `WeatherAnalyser.Checks`, offline WPF UI smoke (`BindingErrorCount == 0`), NumPy/SciPy statistical reference verification, PyArrow Parquet verification, Clothing Advisor research oracle, dependency vulnerability audit, CLI `--version` check, MSI metadata check, and per-machine MSI lifecycle verification (`clean install`, `launch`, `uninstall`, `legacy 1.5.0 upgrade`, `downgrade rejection`).
- **Draft-first idempotent publication & zero loops**: `tools/release/Publish-GitHubRelease.ps1` creates or reconciles a draft GitHub Release for the exact SHA, uploads immutable assets (`WeatherAnalyser-<version>-win-x64.msi`, `WeatherAnalyser-Cli-<version>-win-x64.zip`, `SHA256SUMS.txt`, `release-manifest.json`, `release-notes.md`, `CHANGELOG.md`), verifies all attached assets, and publishes atomically. Release workflows never push commits back to `master`.
- **Failure & operator recovery**: Any failing check halts the queue without tagging or skipping ahead. Rerunning retries the failed commit; `workflow_dispatch` supports `skip_shas` and `reconcile_only` inputs for explicit operator recovery.

## Candidate / Prerelease Dry-Run Pipeline

The workflow [.github/workflows/release-candidate.yml](../.github/workflows/release-candidate.yml) runs with least-privilege `contents: read` permissions and produces immutable candidate artifacts **without** creating a public GitHub Release:

- `WeatherAnalyser-<version>-win-x64.msi` (self-contained `.NET 10` Windows x64 installer, zero SDK prerequisite)
- `WeatherAnalyser-Cli-<version>-win-x64.zip` (self-contained offline headless CLI)
- `SHA256SUMS.txt` (SHA-256 integrity checksums)
- `release-manifest.json` (exact `publicVersion`, `msiProductVersion`, `commitSha`, `builtUtc`, and asset list)
- `release-notes.md` and a separate commit-keyed evidence artifact with the UI report, screenshots, statistical fixture, and package audit.

Candidate CI verifies the installed package's metadata without installing it. Reproduce the metadata check with:

```powershell
.\packaging\Test-InstallerMetadata.ps1 -Path artifacts/installer/WeatherAnalyser-Setup-x64.msi -MsiVersion 2.0.0 -PublicVersion 1.0.0
```

## Installer Verification Matrix (Required Before Stable 1.0 Tagging #65)

1. **Clean Windows x64 install (no .NET SDK)**:
   - Install `WeatherAnalyser-1.0.0-win-x64.msi`, launch from Start Menu, verify About displays `1.0.0`, run offline check, uninstall cleanly.
2. **In-place upgrade from legacy development MSI `1.5.0`**:
   - Pre-populate `%LOCALAPPDATA%\WeatherAnalyser` cache, `preferences.json`, and a `.weatheranalysis` file on a machine with legacy `1.5.0` installed.
   - Run `WeatherAnalyser-1.0.0-win-x64.msi` (`MsiProductVersion = 2.0.0 > 1.5.0`): verify Windows Installer performs automatic `MajorUpgrade` with no downgrade error, preserving all user cache, settings, and saved analyses.
3. **Downgrade & rollback**:
   - Attempting to install an older MSI version after `2.0.0` triggers `DowngradeErrorMessage`.
   - Cancelling an in-progress install rolls back cleanly without leaving corrupt program files.

## Signing, Trust & Third-Party Attribution Policy

- **Code signing**: No signing secrets are created or committed in the repository. When an owner-controlled Authenticode certificate is configured in release environments, sign both `WeatherAnalyser.exe` and the `.msi` with RFC 3161 timestamping and verify via `signtool verify /pa`. Until signed, document SmartScreen expectations and publish `SHA256SUMS.txt` alongside every release.
- **Dependency & security hygiene**: Core and CLI have zero third-party NuGet runtime dependencies; WPF uses pinned `Serilog` packages (`10.0.0` / `3.0.0` / `2.1.0` / `7.0.0`). Run `dotnet list package --vulnerable` before each release candidate.
- **Data attribution**: Historical weather data is sourced from Open-Meteo (ERA5 / ERA5-Land, CC BY 4.0 / Copernicus).
- **Distribution rights**: The repository does not currently declare a WeatherAnalyser code licence. Record the owner's distribution terms for the release, retain the licence and notice files required by the bundled .NET runtime and libraries, and link Open-Meteo and Copernicus attribution in the published assets. The built-in schematic coastlines are WeatherAnalyser reference geometry.
- **Publication gate**: Stable tag `v1.0.0` and GitHub Release publication require explicit owner approval after final acceptance (#65).

## Stable acceptance record

Complete this record against a single candidate workflow run before using GitHub's release editor. Save the acceptance record alongside the checksummed artifacts.

| Evidence | Record before approval |
|---|---|
| Candidate | Full commit SHA, workflow run, product and MSI versions, asset hashes, and signing status |
| Delivery | Evidence links for issues #44–64 and accepted spatial and CMIP6 decisions |
| Verification | Build, offline checks, NumPy/SciPy, PyArrow, dependency audit, and any bounded live archive checks required for the candidate |
| Desktop | Reviewed screenshots for both themes, supported DPI/window sizes and locales, and offline, stale, partial, cancellation and keyboard journeys |
| Install | Supported clean Windows install without the SDK, Start menu launch, uninstall, legacy upgrade, downgrade rejection, rollback, and preserved cache and saved analyses |
| Performance | Recorded hardware, representative workload, baseline commit, candidate times and resource use, and triage of regressions |
| Approval | Owner decision, date, and scope of any remaining minor limitations |

After approval, use the accepted commit as the target of `v1.0.0`. Upload the exact approved assets and checksums, publish as a stable release, and verify a fresh download against its checksum and supported installation path.

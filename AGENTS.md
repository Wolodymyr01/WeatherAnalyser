# WeatherAnalyser — agent instructions

## Repository workflow
- Canonical repository: https://github.com/Wolodymyr01/WeatherAnalyser. Use the authenticated/private GitHub connector for repository files, branches, issues, PRs and CI, not public search or anonymous requests. Never request or expose tokens. If access fails, report it.
- Read the requested issue, parent epic, dependencies, README, relevant source and tests before editing. Check the actual target branch and latest commit; default branch is master unless repository metadata says otherwise. Do not assume a PR branch equals master.
- For implementation, work locally when a checkout is available, inspect git status, preserve user changes, and keep changes scoped. The owner manages branching, pushing and merging by default. Do not commit remotely, create branches or merge without authorization; explicit requests to add repository documentation authorize those specific writes. If only connector access exists, disclose limitations rather than pretending to run local commands.
- Review PRs against issue acceptance criteria, inspect actual diff and tests, report severity, file/line evidence and remaining risks. Do not silently expand scope.
- After implementation, report changed files, verification results, assumptions, limitations and follow-up work; leave a concise issue comment when authorized to complete an issue. Do not close issues or claim tests passed without evidence.
- UI work MUST follow [weather-ui skill](.agents/skills/weather-ui/SKILL.md). Read it before designing, implementing or reviewing UI.

## Architecture
- Preserve Windows WPF / .NET 10 desktop and offline-first operation. Evolve incrementally; no wholesale rewrite, unnecessary cloud services or infrastructure.
- Core contains domain models, statistical algorithms and application-independent contracts. Keep WPF, UI state and rendering outside Core. Separate application orchestration (loading, cancellation, analysis, ranking) from domain calculations and infrastructure (HTTP, cache, persistence). Existing partial MainWindow is legacy structure, not a pattern to expand indefinitely; migrate incrementally toward MVVM and testable services as scoped in #11 and #48.
- Module boundaries (#48):
  - `src/WeatherAnalyser.Core`: pure domain models, statistical algorithms, archive providers, storage, and export pipelines (zero WPF references).
  - `src/WeatherAnalyser/Application`: shared immutable session state (`AnalysisSessionStore`, `AnalysisSessionSnapshot`), `LatestRequest` cancellation guards, and `WeatherWorkflows` orchestration.
  - `src/WeatherAnalyser/ViewModels`: cohesive, unit-testable `ViewModelBase` / `AsyncRelayCommand` / `RelayCommand` modules (`RankingsViewModel`, `TravelViewModel`, `ComfortViewModel`, and future feature ViewModels) owning async state, stale-response rejection, and immutable snapshot capture.
  - `src/WeatherAnalyser/Presentation`: legacy `MainWindow` partials and WPF visual rendering/formatting; new features should place state and orchestration in `ViewModels`/`Application` rather than adding mutable fields to `MainWindow`.
- Dependencies point toward domain/application contracts; inject archive, storage and clock abstractions where needed. Prefer simple cohesive types and explicit contracts over speculative abstractions.
- Keep UTC source timestamps and dataset identity (provider, model, grid, resolution, variable set, schema); local calendar conversion belongs in explicit analysis logic. Preserve resumable downloads, atomic cache writes, offline access and backward compatibility or documented migrations.
- Support cancellation through I/O and long calculations, prevent stale results replacing newer selections, avoid blocking UI thread. Bound memory, concurrency and API quota usage. Profile before optimizing; avoid repeated full history scans where measured expensive. Do not add dependencies without justification.
- Use typed numeric values internally; formatting and color mapping belong to presentation. No statistical logic in converters or chart rendering.

## Statistical and meteorological principles
- ERA5 is gridded reanalysis, not a station measurement or a forecast. Preserve provenance, grid coordinates, units, archive lag and analysis settings; do not silently mix datasets or grid changes.
- Define every metric: population, unit, aggregation, denominator, time window, calendar attribution, valid observation criteria and missingness policy. Distinguish hourly, daily, monthly and yearly samples; do not average aggregates with unequal weights unless that estimand is intended.
- Distinguish timestamp coverage from per-variable validity. Missing/nonfinite values are not zero; distinguish zero precipitation from unknown. Report valid/expected counts and insufficient samples. Never silently impute or discard observations without a documented rule.
- Use historical local timezone/DST rules; test overnight windows, leap days, fractional offsets and month/year boundaries. Respect interval semantics for accumulated precipitation versus instantaneous temperature.
- Compare cities on common periods and equivalent definitions; paired differences use aligned dates and disclose pair counts. Do not confuse daily mean with mean of daily extrema or climatological percentiles with confidence intervals.
- Prefer empirical baselines; justify parametric assumptions, inspect distributions and dependence. Existing Gaussian probability model is an approximation, not ground truth. Joint events must account for temporal and cross-variable dependence; do not multiply marginal probabilities without evidence. Use complete eligible windows for any/all events and report denominator.
- Quantify uncertainty where meaningful; use year/block resampling or dependence-aware methods for correlated time series. Document minimum sample requirements, quantile conventions, sample versus population variance and numerical edge cases. Avoid false precision and unsupported extrapolation.
- For predictive model comparisons use chronological holdouts, no leakage, calibration and proper scores (Brier/log loss); compare against simple baselines. Distinguish trend from causation and historical frequency from future probability under nonstationarity. Report limitations and sensitivity to period/model choices.
- Test deterministic synthetic fixtures with known results, missing values, constant series, extremes, boundary dates and dependent events. Keep random seeds reproducible; live API checks are supplemental.

## Verification
Run applicable README commands:
- `dotnet build WeatherAnalyser.slnx`
- `dotnet run --project tests/WeatherAnalyser.Checks`
- `dotnet run --project tests/WeatherAnalyser.Checks -- --ui artifacts/ui-checks` for UI changes; inspect screenshots in both themes.
- `--live` only when archive contract verification is needed and quota impact is acceptable.
- Installer verification when packaging changes.
Windows/WPF checks require a suitable Windows environment. Explicitly report checks not run and why. Never invent results.

## Releases, versioning and changelog (#208)
- Every validated merge to `master` produces an automatic minor release (`MAJOR.(MINOR+1).0`) via `.github/workflows/release.yml` using a durable first-parent git queue and draft-first idempotent GitHub Release publication.
- `ProductMajorVersion` in `Directory.Build.props` is strictly owner-controlled; raising it resets minor to `0` (`MAJOR.0.0`), decreases are rejected, and `MsiProductVersion = (MAJOR+1).MINOR.PATCH` is derived automatically (subject to Windows Installer `Major <= 254`, `Minor <= 255`).
- Never make feature-to-version commitments (no "ships in 1.1" or fixed target release labels). Scientific eligibility gates, statistical verification, and UI quality gates remain completely independent of release numbering.
- Every PR modifying shipping code, UI, CLI, or packaging MUST add or update a fragment under `changelog/fragments/*.md` using only `## Added`, `## Changed`, `## Fixed`, and `## Technical` headings (validated in `ci.yml`). Only PRs touching the documented metadata-only allowlist (`docs/**`, `.github/ISSUE_TEMPLATE/**`, `AGENTS.md`, `.agents/**`, `README.md`, `CHANGELOG.md`, `changelog/README.md`) or carrying the owner-applied `changelog:skip` label are exempt. CI never pushes automated commits back to `master`.

## Clothing Advisor
- Follow [approved design v0.3](docs/clothing-advisor-design.md), program #67 and task dependencies. No fixed feature-to-version commitments; keep scientific eligibility and quality gates independent of release numbering.
- Read applicable skills before design, implementation or review: [thermal-science](.agents/skills/thermal-science/SKILL.md), [clothing-catalog](.agents/skills/clothing-catalog/SKILL.md), [clothing-visual-assets](.agents/skills/clothing-visual-assets/SKILL.md), [thermal-optimization](.agents/skills/thermal-optimization/SKILL.md). UI also requires weather-ui.
- Keep scientific, catalog, optimization and 3D rendering boundaries independent; no unverified physical coefficients, silent availability relaxation or mandatory paid runtime APIs. Version all inputs and report uncertainty and limitations.

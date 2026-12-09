# Offline WPF UI Smoke & Visual Acceptance Guide (Issue #49)

## Automated Smoke Suite

Run the deterministic offline WPF UI smoke suite on Windows x64 (zero network calls, synthetic fixtures):

```powershell
dotnet run --project tests/WeatherAnalyser.Checks -- --ui artifacts/ui-checks
```

The harness automatically:
- Launches `MainWindow` with synthetic offline fixtures across Light and Dark themes, normal and constrained (`1000 px`) widths, and multiple locales.
- Exercises Temperature charts/zoom/reset, Thresholds, Probabilities/Empirical/Backtest, Statistics/Trends/Correlation, Help & Languages, Cache coverage matrix, Rankings & Offline Map, Extremes & Return Levels, Travel Planner (ranked + chronological), the climate research views, and process-restart persistence. It also checks ranking export after invalid filter input and travel export without an active comparison.
- Attaches a `PresentationTraceSources.DataBindingSource` error listener and **fails the build** if any WPF data-binding error occurs.
- Writes `artifacts/ui-checks/ui-smoke-report.json` with `AppVersion`, `InformationalVersion`, `CommitSha`, `ElapsedSeconds`, `BindingErrorCount`, and screenshot inventory.

## CI Gate & Artifact Retention

`.github/workflows/ci.yml` runs the `--ui` smoke suite on `windows-latest`, asserts `Passed == true` and `BindingErrorCount == 0`, and retains `artifacts/ui-checks` (PNG screenshots + `ui-smoke-report.json`) for 14 days keyed by commit SHA.

- Consult `ElapsedSeconds` in the smoke report for the measured runtime on the verification host.
- **No brittle pixel-diff gates**: Structural/behavioral invariants and binding errors fail CI deterministically; visual aesthetics are verified with the checklist below.

## Human Visual Review Checklist (PRs & Release Candidates)

Before accepting a UI PR or release candidate (#65), inspect the uploaded Light and Dark screenshots against `weather-ui` standards:

1. **Both themes & contrast**: Text, axis labels, legends, headers, and selected rows remain legible in both Light and Dark themes.
2. **Numeric color semantics**: Absolute temperatures use the fixed Celsius palette (`-20 °C` violet to `42 °C` dark red); signed differences use a zero-centered diverging scale; missing/unranked cells remain neutral (never colored as zero).
3. **Chronological order & alignment**: Calendar tables progress chronologically (`Jan`–`Dec` / segments `1`–`36`), numbers align right with consistent precision, and units appear in headers rather than repeated in every cell.
4. **Layout & clipping**: No clipped headers, overlapping controls, or cut-off status bars at both desktop (`1290 px`) and constrained (`1000 px`) widths or with long localized labels.
5. **States & provenance**: Empty, partial, stale, offline, and cohort denominator disclosures are clear without raw technical dumps.

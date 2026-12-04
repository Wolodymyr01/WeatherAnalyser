---
name: weather-ui
description: Design, implement and review production-quality WeatherAnalyser WPF interfaces, chronological tables, numeric heatmaps, charts and analytical workflows. Use for any UI or UX change.
---

# WeatherAnalyser UI/UX

## Non-negotiable delivery standard
Deliver a complete, usable production interface from the first implementation, not a PoC or a debug panel. A prototype is acceptable only if explicitly requested. Start from the user's decision or analytical question, not the shape of the backend response. Integrate with existing navigation, settings, themes, analysis state and offline workflow. No placeholder controls, dead buttons, fake data in production, unfinished layouts or raw technical dumps. Do not mark UI complete solely because it compiles.

## Inspect before changing
Read AGENTS.md, MainWindow.xaml, relevant dashboard partials, NumericCells.cs, ChartView.cs, TemperatureCharts.cs, TemperatureDifferences.cs and existing UI checks as applicable. Reuse existing resources, chart interactions, city colors and controls. Preserve established behavior unless the issue explicitly changes it.

## Numeric tables and color semantics
- Numeric cell shading is an analytical encoding, not decoration. Reuse NumericCells.AttachTemperature, AttachDifference and Attach as appropriate; extend shared helpers rather than inventing per-view palettes.
- Absolute temperatures MUST use the same fixed Celsius-to-color mapping across cities, periods, tables, sorting, filtering and min/mean/max statistics. Current interpolated anchors: -20 violet #8B44C8; -10 dark blue #1E40AF; 0 blue #2563EB; 8 light blue #38BDF8; 15 green #22C55E; 22 yellow #EAB308; 28 orange #F97316; 34 red #DC2626; 42 dark red #881337. Clamp outside endpoints. Convert other display units to Celsius before mapping. Theme blending may change contrast, not semantic hue. Do not replace with per-column min/max normalization.
- Signed differences use a diverging cool/neutral/warm scale centered on zero; use a shared symmetric magnitude limit across comparable cells and disclose the scale. Zero is neutral. Relative min/max shading is appropriate only for explicitly relative metrics; do not imply absolute comparability between independently normalized groups.
- For bounded metrics such as probabilities use a consistent meaningful domain (e.g. 0–100%) when comparing views. For other absolute metrics define stable domain anchors when meaningful. Distinguish desirability from magnitude: warm is not automatically good.
- Keep numbers legible in both themes and selected/focused states. Never rely solely on color; show numeric value, sign, units and missing state. Provide a compact legend when interpretation is not obvious. Missing values are neutral and labeled, not colored as zero.
- Align numbers right, use consistent precision and units in headers, sort by underlying numeric values, keep missing values last. Prefer typed numeric binding over parsing formatted strings in new work. Avoid repeating units or explanatory text in every cell.

## Chronological and multidimensional tables
- Preserve chronological scanning as the primary task: time is the stable ordered axis, with predictable month/day/segment labels. Do not interleave unrelated dimensions into a long repeated date sequence or default-sort by value.
- For a small number of comparable cities, use adjacent columns or compact grouped headers; for many measures use a metric selector, tabs, or separate aligned tables. Keep the date visible when scrolling. For a wide annual table, use coherent half-year panels when useful, as in existing difference views.
- Example: 12 month rows with one column per city for a selected metric, rather than 12 x cities x metrics rows or dozens of columns. For 36 ten-day periods, keep the same sequence and use compact month grouping. Do not force this orientation when an existing transposed layout better serves the comparison.
- Show the most useful statistic first; expose secondary quantiles, counts and diagnostics in tooltips, expandable details or a dedicated view. Keep material missingness and uncertainty visible. Avoid duplicated totals, repeated labels and redundant chart/table pairs unless they support distinct tasks.
- Preserve meaningful sorting for nonchronological rankings; offer explicit return to chronological order when sorting a time table is supported. Use virtualization for large grids and avoid layout thrashing.

## Charts
- Use line charts for chronological patterns, bars for discrete comparisons, histograms/QQ for distribution diagnostics. Do not use decorative 3D or misleading axes. Keep comparable panels on shared axes where appropriate (existing min/mean/max charts do this).
- Maintain consistent city colors across charts and tables where city identity is encoded; do not confuse city identity colors with numeric heat colors. Use legends, labels, accessible contrast and line styles when needed.
- Preserve drag-to-zoom, reset and month selection where applicable. Adapt tick density to visible range; do not crowd labels. Show units and period, distinguish uncertainty bands from distribution percentiles, and break lines at missing observations. Tooltips should reveal exact values, sample counts and relevant context without cluttering the plot.

## Production UX
- Establish clear hierarchy: primary task/action, results, supporting context, optional diagnostics. Use concise user-facing labels and consistent spacing, typography, alignment and control sizes. Avoid nested cards, gratuitous borders, oversized headings and duplicated information.
- Prefer progressive disclosure: provider internals, cache paths, raw exceptions, quota details and statistical implementation parameters belong in relevant advanced/details views, not the primary dashboard. Keep consequential data coverage, source limitations, quota warnings and uncertainty visible at the point of decision.
- Provide sensible defaults, preserve selections when switching views, and make changes reversible. Clearly distinguish apply/recalculate actions from immediate filters. Use validation near the input, explain recovery, avoid modal dialogs for routine feedback.
- Implement loading, progress, cancellation, empty, partial, offline, error and success states. Keep prior valid results when safe, label stale results, prevent concurrent requests from overwriting newer results. Disable only actions that cannot safely execute.
- Support keyboard navigation, visible focus, meaningful accessible names, logical tab order, readable contrast and non-color cues. Aim for WCAG AA contrast where applicable. Respect light/dark themes and Windows DPI scaling; avoid hard-coded sizes/colors outside shared semantic resources. Handle resizing, long city names, localized numbers and text, and scrolling without clipping.
- Keep expensive computation and network I/O off the UI thread; use cancellation, bounded work and virtualization. UI state belongs in presentation/application orchestration, not statistical Core.

## Acceptance and review
1. Define the user task and primary view; remove every redundant or irrelevant element.
2. Implement all controls, data bindings, states, persistence and interactions required by the issue; reuse shared components.
3. Build and run offline checks. Run `dotnet run --project tests/WeatherAnalyser.Checks -- --ui artifacts/ui-checks` on Windows and inspect actual screenshots, not just XAML.
4. Verify light/dark, normal and constrained window sizes, DPI, long names, one and four cities, empty/partial data, loading/cancel/error, keyboard/focus, sorting and chronological order. Add deterministic fixtures for new views and color mapping (same absolute value across datasets/themes, signed zero, missing).
5. Inspect visual hierarchy, clipping, chart axes, numeric readability and duplicated content; fix defects before declaring done. Record screenshots/check results and any unverified states. If Windows rendering is unavailable, explicitly report that visual acceptance remains pending.

# WeatherAnalyser 1.0

WeatherAnalyser compares historical city climates in an offline-first Windows x64 desktop application. The Windows installer bundles the .NET runtime. The headless CLI can inspect a local cache and export analytical results for research.

- Switch between separate ERA5 and ERA5-Land caches and compare periods where both datasets have observations.
- Explore monthly climate, seasonal variability, climate analogues, and weighted city rankings. Optional metrics depend on the cached variables and the selected provider.
- Compare historical travel windows over shared years. The results disclose coverage and uncertainty.
- Export the displayed table, a broader workbook, or a ZIP research package with provenance and the source data available to that analysis.

WeatherAnalyser uses gridded historical reanalysis. Local time windows, provider coverage, and missing observations affect the available samples. Regional raster ingestion and future climate projections are outside this release.

The public version is 1.0.0 and the Windows Installer version is 2.0.0. Refer to the [version and compatibility policy](versioning-and-compatibility.md) before upgrading an installation made with development MSI 1.5.0. See the [README](../README.md) for supported workflows and data attribution.

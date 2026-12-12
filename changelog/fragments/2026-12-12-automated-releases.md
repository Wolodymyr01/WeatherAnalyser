## Added
- Automated release pipeline on `master` with centralized version resolution, durable commit-ordered release queue, and immutable checksummed release assets (#208, #212, #213).
- Structured PR changelog fragments (`Added`, `Changed`, `Fixed`, `Technical`) aggregated into release notes and packaged offline release history (#214).
- Unobtrusive header version badge, enhanced About card with commit SHA, schema versions, copyable diagnostics, GitHub links, and searchable offline What's New release history (#215).

## Technical
- Owner-controlled `ProductMajorVersion` in `Directory.Build.props` with automatic minor increments on each validated `master` merge and automatic monotonic MSI version derivation (#212).
- Deterministic automation test suite covering version resolution, burst merge queues, partial release reconciliation, changelog ordering, and installer upgrades (#216).

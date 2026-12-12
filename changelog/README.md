# Changelog Fragments

Every pull request targeting `master` that changes shipping code, UI, CLI, packaging, or user-facing behavior must add a changelog fragment under `changelog/fragments/`.

## File naming
Use a short, unique, conflict-free filename:
```text
changelog/fragments/YYYY-MM-DD-short-description.md
```

## Format
Only the four standard category headings are allowed: `Added`, `Changed`, `Fixed`, and `Technical`. Include only the headings that apply, with at least one concise bullet item (`- ...`).

```markdown
## Added
- Describe new user-facing capability (#123)

## Changed
- Describe behavior or workflow change (#123)

## Fixed
- Describe bug fix (#123)

## Technical
- Describe internal architecture, test, or CI improvement (#123)
```

## How releases aggregate fragments
- Fragments are **never** deleted or committed back by CI (no release loops).
- When `master` merges are released, `tools/release/Build-Changelog.ps1` collects every fragment added or updated in the exact commit range `(previousRelease..targetSha]`, deduplicates entries, and generates:
  - `release-notes.md` (published to the GitHub Release and attached as an asset)
  - `CHANGELOG.md` (complete release history artifact)
  - `release-history.json` (packaged offline inside the Windows app and MSI)

## Metadata-only exception
A pull request may omit a changelog fragment **only** when either:
1. Every changed file belongs to the non-shipping metadata allowlist (`docs/**`, `.github/ISSUE_TEMPLATE/**`, `AGENTS.md`, `.agents/**`, `README.md`, `CHANGELOG.md`, `changelog/README.md`), **or**
2. The repository owner applies the explicit `changelog:skip` pull request label.

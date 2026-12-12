param(
    [string]$RepoRoot = '.',
    [string]$BaseRef = '',
    [string]$HeadRef = 'HEAD',
    [string[]]$PrLabels = @(),
    [switch]$RequireFragment
)

$ErrorActionPreference = 'Stop'

$allowedCategories = @('Added', 'Changed', 'Fixed', 'Technical')
$metadataAllowlistPatterns = @(
    '^docs/',
    '^\.github/ISSUE_TEMPLATE/',
    '^AGENTS\.md$',
    '^\.agents/',
    '^README\.md$',
    '^CHANGELOG\.md$',
    '^changelog/README\.md$'
)

function Test-FragmentContent {
    param(
        [Parameter(Mandatory)][string]$Content,
        [Parameter(Mandatory)][string]$SourceName
    )

    $current = $null
    $seen = @{
        Added     = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        Changed   = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        Fixed     = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        Technical = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    }
    $count = 0
    $lines = ($Content -replace "`r`n", "`n") -split "`n"

    for ($i = 0; $i -lt $lines.Length; $i++) {
        $trimmed = $lines[$i].Trim()
        if ([string]::IsNullOrEmpty($trimmed)) { continue }

        if ($trimmed.StartsWith('## ')) {
            $heading = $trimmed.Substring(3).Trim()
            if ($heading -notin $allowedCategories) {
                throw "${SourceName}:$($i + 1): Unsupported changelog category '## $heading'. Allowed: $($allowedCategories -join ', ')."
            }
            $current = $heading
            continue
        }

        if ($trimmed.StartsWith('#')) {
            throw "${SourceName}:$($i + 1): Only level-2 category headings ('## Added', '## Changed', '## Fixed', '## Technical') are allowed."
        }

        if ($trimmed.StartsWith('- ')) {
            if ($null -eq $current) {
                throw "${SourceName}:$($i + 1): Bullet item appears before any category heading."
            }
            $item = $trimmed.Substring(2).Trim()
            if ([string]::IsNullOrEmpty($item)) {
                throw "${SourceName}:$($i + 1): Empty bullet item."
            }
            if (-not $seen[$current].Add($item)) {
                throw "${SourceName}:$($i + 1): Duplicate entry under '$current': '$item'."
            }
            $count++
            continue
        }

        throw "${SourceName}:$($i + 1): Unexpected line '$trimmed'. Use '## <Category>' headings and '- <entry>' bullets."
    }

    if ($count -eq 0) {
        throw "${SourceName}: Fragment must contain at least one bullet entry."
    }
}

$resolvedRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
Push-Location $resolvedRoot
try {
    # Validate all existing fragments in the repository
    $fragmentsDir = Join-Path $resolvedRoot 'changelog\fragments'
    $allFragments = if (Test-Path -LiteralPath $fragmentsDir) {
        @(Get-ChildItem -LiteralPath $fragmentsDir -Filter '*.md' -File | Sort-Object Name)
    } else {
        @()
    }

    foreach ($file in $allFragments) {
        $rel = "changelog/fragments/$($file.Name)"
        $text = Get-Content -LiteralPath $file.FullName -Raw -Encoding UTF8
        Test-FragmentContent -Content $text -SourceName $rel
    }

    if ($RequireFragment) {
        if ([string]::IsNullOrWhiteSpace($BaseRef)) {
            throw 'BaseRef is required when -RequireFragment is specified.'
        }

        $changedFiles = @(git diff --name-only "$BaseRef...$HeadRef" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($LASTEXITCODE -ne 0) {
            throw "Failed to compute diff between '$BaseRef' and '$HeadRef'."
        }

        $touchedFragments = @(git diff --diff-filter=AM --name-only "$BaseRef...$HeadRef" -- 'changelog/fragments/*.md' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if ($touchedFragments.Count -gt 0) {
            Write-Output "Validated $($touchedFragments.Count) PR changelog fragment(s): $($touchedFragments -join ', ')."
            return
        }

        $hasSkipLabel = @($PrLabels | Where-Object { $_ -ieq 'changelog:skip' }).Count -gt 0
        if ($hasSkipLabel) {
            Write-Output 'Changelog fragment requirement waived by explicit owner label changelog:skip.'
            return
        }

        $nonMetadata = @()
        foreach ($path in $changedFiles) {
            $norm = $path.Replace('\', '/')
            $isMetadata = $false
            foreach ($pattern in $metadataAllowlistPatterns) {
                if ($norm -match $pattern) {
                    $isMetadata = $true
                    break
                }
            }
            if (-not $isMetadata) {
                $nonMetadata += $norm
            }
        }

        if ($nonMetadata.Count -eq 0) {
            Write-Output 'Changelog fragment requirement waived by metadata-only allowlist.'
            return
        }

        throw "PR modifies shipping files ($($nonMetadata -join ', ')) without adding or updating a fragment under changelog/fragments/*.md (or applying the owner-only 'changelog:skip' label)."
    }

    Write-Output "Validated $($allFragments.Count) changelog fragment(s)."
}
finally {
    Pop-Location
}

param(
    [string]$RepoRoot = '.',
    [string]$BranchRef = 'HEAD',
    [string[]]$SkipShas = @(),
    [string[]]$IncompleteTags = @()
)

$ErrorActionPreference = 'Stop'

$resolvedRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
$skipSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($raw in $SkipShas) {
    foreach ($part in ($raw -split '[,\s]+')) {
        $trimmed = $part.Trim()
        if (-not [string]::IsNullOrEmpty($trimmed)) {
            [void]$skipSet.Add($trimmed.ToLowerInvariant())
        }
    }
}

$incompleteSet = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
foreach ($t in $IncompleteTags) {
    $trimmed = $t.Trim()
    if (-not [string]::IsNullOrEmpty($trimmed)) {
        [void]$incompleteSet.Add($trimmed)
    }
}

Push-Location $resolvedRoot
try {
    $headSha = (git rev-parse "$BranchRef^{commit}").Trim().ToLowerInvariant()
    if ($LASTEXITCODE -ne 0 -or $headSha -notmatch '^[0-9a-f]{40}$') {
        throw "Could not resolve branch reference '$BranchRef'."
    }

    $firstParents = @(git rev-list --first-parent $headSha | ForEach-Object { $_.Trim().ToLowerInvariant() } | Where-Object { $_ -match '^[0-9a-f]{40}$' })
    if ($LASTEXITCODE -ne 0 -or $firstParents.Count -eq 0) {
        throw "Failed to enumerate first-parent history for '$BranchRef'."
    }

    $firstParentIndex = @{}
    for ($i = 0; $i -lt $firstParents.Count; $i++) {
        $firstParentIndex[$firstParents[$i]] = $i
    }

    $rawTags = @(git for-each-ref --format='%(refname:short)|%(*objectname)|%(objectname)' 'refs/tags/v*')
    if ($LASTEXITCODE -ne 0) {
        throw 'Failed to enumerate git release tags.'
    }

    $onChainTags = New-Object System.Collections.Generic.List[object]
    foreach ($line in $rawTags) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $parts = $line.Split('|')
        if ($parts.Length -lt 3) { continue }
        $tagName = $parts[0].Trim()
        $commitSha = if (-not [string]::IsNullOrWhiteSpace($parts[1].Trim())) { $parts[1].Trim().ToLowerInvariant() } else { $parts[2].Trim().ToLowerInvariant() }
        if ($tagName -match '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' -and $firstParentIndex.ContainsKey($commitSha)) {
            $maj = [int]$Matches[1]
            $min = [int]$Matches[2]
            $pat = [int]$Matches[3]
            if ($maj -ge 1) {
                $onChainTags.Add([PSCustomObject]@{
                    TagName   = $tagName
                    Major     = $maj
                    Minor     = $min
                    Patch     = $pat
                    CommitSha = $commitSha
                    Depth     = $firstParentIndex[$commitSha]
                })
            }
        }
    }

    $queue = New-Object System.Collections.Generic.List[object]
    $anchorTag = $null
    $anchorSha = $null
    $bootstrap = $false

    if ($onChainTags.Count -eq 0) {
        # Bootstrap: first automated release starts at HEAD without retroactively releasing pre-automation history
        $bootstrap = $true
        $short = $headSha.Substring(0, 7)
        if (-not $skipSet.Contains($headSha) -and -not $skipSet.Contains($short)) {
            $queue.Add([PSCustomObject]@{
                sha      = $headSha
                shortSha = $short
                reason   = 'bootstrap'
            })
        }
    }
    else {
        # Most recent tagged commit on the first-parent chain (lowest Depth = closest to HEAD)
        $anchor = $onChainTags | Sort-Object Depth, @{ Expression = 'Major'; Descending = $true }, @{ Expression = 'Minor'; Descending = $true }, @{ Expression = 'Patch'; Descending = $true } | Select-Object -First 1
        $anchorTag = $anchor.TagName
        $anchorSha = $anchor.CommitSha

        if ($incompleteSet.Contains($anchorTag)) {
            $short = $anchorSha.Substring(0, 7)
            if (-not $skipSet.Contains($anchorSha) -and -not $skipSet.Contains($short)) {
                $queue.Add([PSCustomObject]@{
                    sha      = $anchorSha
                    shortSha = $short
                    reason   = 'reconcile'
                })
            }
        }

        # Collect every first-parent commit strictly after anchor, oldest to newest
        for ($idx = $anchor.Depth - 1; $idx -ge 0; $idx--) {
            $commit = $firstParents[$idx]
            $short = $commit.Substring(0, 7)
            if ($skipSet.Contains($commit) -or $skipSet.Contains($short)) {
                continue
            }
            $queue.Add([PSCustomObject]@{
                sha      = $commit
                shortSha = $short
                reason   = 'merge'
            })
        }
    }

    [PSCustomObject]@{
        branchRef = $BranchRef
        headSha   = $headSha
        anchorTag = $anchorTag
        anchorSha = $anchorSha
        bootstrap = $bootstrap
        queue     = $queue.ToArray()
    } | ConvertTo-Json -Depth 5
}
finally {
    Pop-Location
}

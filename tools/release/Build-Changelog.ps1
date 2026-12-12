param(
    [string]$RepoRoot = '.',
    [Parameter(Mandatory)][string]$PublicVersion,
    [string]$TargetSha = '',
    [Parameter(Mandatory)][string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'

$orderedCategories = @('Added', 'Changed', 'Fixed', 'Technical')

function Parse-FragmentMarkdown {
    param(
        [Parameter(Mandatory)][string]$Content,
        [Parameter(Mandatory)][string]$SourceName
    )

    $buckets = @{
        Added     = New-Object System.Collections.Generic.List[string]
        Changed   = New-Object System.Collections.Generic.List[string]
        Fixed     = New-Object System.Collections.Generic.List[string]
        Technical = New-Object System.Collections.Generic.List[string]
    }
    $seen = @{
        Added     = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        Changed   = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        Fixed     = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        Technical = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    }

    $current = $null
    $lines = ($Content -replace "`r`n", "`n") -split "`n"
    for ($i = 0; $i -lt $lines.Length; $i++) {
        $trimmed = $lines[$i].Trim()
        if ([string]::IsNullOrEmpty($trimmed)) { continue }
        if ($trimmed.StartsWith('## ')) {
            $heading = $trimmed.Substring(3).Trim()
            if ($heading -notin $orderedCategories) {
                throw "${SourceName}:$($i + 1): Unsupported changelog category '## $heading'."
            }
            $current = $heading
            continue
        }
        if ($trimmed.StartsWith('- ')) {
            if ($null -eq $current) {
                throw "${SourceName}:$($i + 1): Bullet item before category heading."
            }
            $item = $trimmed.Substring(2).Trim()
            if ([string]::IsNullOrEmpty($item)) {
                throw "${SourceName}:$($i + 1): Empty bullet item."
            }
            if ($seen[$current].Add($item)) {
                $buckets[$current].Add($item)
            }
            continue
        }
        throw "${SourceName}:$($i + 1): Unexpected line '$trimmed'."
    }
    return $buckets
}

function Merge-CategoryBuckets {
    param([object[]]$FragmentRecords)

    $merged = @{
        Added     = New-Object System.Collections.Generic.List[string]
        Changed   = New-Object System.Collections.Generic.List[string]
        Fixed     = New-Object System.Collections.Generic.List[string]
        Technical = New-Object System.Collections.Generic.List[string]
    }
    $seen = @{
        Added     = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        Changed   = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        Fixed     = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
        Technical = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::OrdinalIgnoreCase)
    }

    foreach ($rec in ($FragmentRecords | Sort-Object Name)) {
        $parsed = Parse-FragmentMarkdown -Content $rec.Content -SourceName $rec.Name
        foreach ($cat in $orderedCategories) {
            foreach ($entry in $parsed[$cat]) {
                if ($seen[$cat].Add($entry)) {
                    $merged[$cat].Add($entry)
                }
            }
        }
    }

    return [PSCustomObject]@{
        added     = $merged.Added.ToArray()
        changed   = $merged.Changed.ToArray()
        fixed     = $merged.Fixed.ToArray()
        technical = $merged.Technical.ToArray()
    }
}

function Render-ReleaseSection {
    param([object]$Release)

    $sb = New-Object System.Text.StringBuilder
    $datePart = if ($Release.releasedUtc) {
        " ($([DateTimeOffset]::Parse($Release.releasedUtc).UtcDateTime.ToString('yyyy-MM-dd')))"
    } else { '' }
    [void]$sb.AppendLine("## $($Release.tagName)$datePart")
    if ($Release.commitSha) {
        $short = if ($Release.commitSha.Length -gt 7) { $Release.commitSha.Substring(0, 7) } else { $Release.commitSha }
        [void]$sb.AppendLine()
        [void]$sb.AppendLine("Commit: ``$short``")
    }

    $hasAny = $false
    foreach ($cat in $orderedCategories) {
        $key = $cat.ToLowerInvariant()
        $items = @($Release.categories.$key)
        if ($items.Count -eq 0) { continue }
        $hasAny = $true
        [void]$sb.AppendLine()
        [void]$sb.AppendLine("### $cat")
        foreach ($item in $items) {
            [void]$sb.AppendLine("- $item")
        }
    }

    if (-not $hasAny) {
        [void]$sb.AppendLine()
        [void]$sb.AppendLine('_No user-facing changelog entries recorded for this release._')
    }

    return $sb.ToString().TrimEnd()
}

$resolvedRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
$outDir = (New-Item -ItemType Directory -Force -Path $OutputDirectory).FullName

Push-Location $resolvedRoot
try {
    $sha = if ([string]::IsNullOrWhiteSpace($TargetSha)) {
        (git rev-parse HEAD).Trim()
    } else {
        (git rev-parse "$TargetSha^{commit}").Trim()
    }
    if ($LASTEXITCODE -ne 0 -or $sha -notmatch '^[0-9a-fA-F]{40}$') {
        throw "Could not resolve target SHA '$TargetSha'."
    }
    $sha = $sha.ToLowerInvariant()

    # Collect valid v* tags that are ancestors of $sha
    $rawTags = @(git for-each-ref --format='%(refname:short)|%(*objectname)|%(objectname)' 'refs/tags/v*')
    if ($LASTEXITCODE -ne 0) { throw 'Failed to list git tags.' }

    $ancestorTags = New-Object System.Collections.Generic.List[object]
    foreach ($line in $rawTags) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $parts = $line.Split('|')
        if ($parts.Length -lt 3) { continue }
        $tagName = $parts[0].Trim()
        $commitSha = if (-not [string]::IsNullOrWhiteSpace($parts[1].Trim())) { $parts[1].Trim() } else { $parts[2].Trim() }
        if ($commitSha -notmatch '^[0-9a-fA-F]{40}$') { continue }
        if ($tagName -match '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
            $maj = [int]$Matches[1]
            $min = [int]$Matches[2]
            $pat = [int]$Matches[3]
            if ($maj -lt 1) { continue }
            $prevPref = $ErrorActionPreference
            $ErrorActionPreference = 'Continue'
            $null = git merge-base --is-ancestor $commitSha $sha 2>$null
            $isAnc = ($LASTEXITCODE -eq 0)
            $ErrorActionPreference = $prevPref
            if ($isAnc) {
                $ancestorTags.Add([PSCustomObject]@{
                    Version   = "$maj.$min.$pat"
                    TagName   = $tagName
                    Major     = $maj
                    Minor     = $min
                    Patch     = $pat
                    CommitSha = $commitSha.ToLowerInvariant()
                })
            }
        }
    }

    $orderedReleases = New-Object System.Collections.Generic.List[object]
    foreach ($t in ($ancestorTags | Sort-Object Major, Minor, Patch)) {
        $orderedReleases.Add($t)
    }

    $currentTagName = "v$PublicVersion"
    $existingForSha = $orderedReleases | Where-Object { $_.CommitSha -eq $sha } | Select-Object -First 1
    if ($null -eq $existingForSha) {
        $verParts = $PublicVersion.Split('.')
        $orderedReleases.Add([PSCustomObject]@{
            Version   = $PublicVersion
            TagName   = $currentTagName
            Major     = [int]$verParts[0]
            Minor     = [int]$verParts[1]
            Patch     = [int]$verParts[2]
            CommitSha = $sha
        })
    }

    $releaseEntries = New-Object System.Collections.Generic.List[object]
    $prevSha = $null
    for ($idx = 0; $idx -lt $orderedReleases.Count; $idx++) {
        $rel = $orderedReleases[$idx]
        $commitIso = (git show -s --format='%cI' $rel.CommitSha).Trim()
        $releasedUtc = [DateTimeOffset]::Parse($commitIso).ToUniversalTime().ToString('O')

        $fragmentRecords = New-Object System.Collections.Generic.List[object]

        if ($null -eq $prevSha) {
            # Initial release: include baseline changelog/releases/<version>.md if present + all fragments at this commit
            $baselinePath = "changelog/releases/$($rel.Version).md"
            $baselineExists = @(git ls-tree --name-only $rel.CommitSha -- $baselinePath)
            if ($LASTEXITCODE -eq 0 -and $baselineExists.Count -gt 0) {
                $baselineContent = (git show "$($rel.CommitSha):$baselinePath") -join "`n"
                $fragmentRecords.Add([PSCustomObject]@{ Name = "000-$baselinePath"; Content = $baselineContent })
            }
            $treeFiles = @(git ls-tree -r --name-only $rel.CommitSha -- 'changelog/fragments' | Where-Object { $_ -like '*.md' })
            foreach ($f in $treeFiles) {
                $content = (git show "$($rel.CommitSha):$f") -join "`n"
                $fragmentRecords.Add([PSCustomObject]@{ Name = $f; Content = $content })
            }
        }
        else {
            $rangeFiles = @(git diff --diff-filter=AM --name-only "$prevSha..$($rel.CommitSha)" -- 'changelog/fragments/*.md' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
            foreach ($f in $rangeFiles) {
                $content = (git show "$($rel.CommitSha):$f") -join "`n"
                $fragmentRecords.Add([PSCustomObject]@{ Name = $f; Content = $content })
            }
        }

        $categories = Merge-CategoryBuckets -FragmentRecords ($fragmentRecords.ToArray())
        $releaseEntries.Add([PSCustomObject]@{
            version     = $rel.Version
            tagName     = $rel.TagName
            commitSha   = $rel.CommitSha
            releasedUtc = $releasedUtc
            categories  = $categories
        })
        $prevSha = $rel.CommitSha
    }

    # Newest first for release history and CHANGELOG.md
    $descending = $releaseEntries.ToArray()
    [array]::Reverse($descending)

    $currentRelease = $descending | Where-Object { $_.commitSha -eq $sha } | Select-Object -First 1
    if ($null -eq $currentRelease) {
        $currentRelease = $descending[0]
    }

    # 1. release-notes.md (current release)
    $releaseNotesText = (Render-ReleaseSection -Release $currentRelease) + "`n"
    Set-Content -LiteralPath (Join-Path $outDir 'release-notes.md') -Value $releaseNotesText -Encoding UTF8 -NoNewline

    # 2. CHANGELOG.md (full history, newest first)
    $changelogSb = New-Object System.Text.StringBuilder
    [void]$changelogSb.AppendLine('# WeatherAnalyser Changelog')
    [void]$changelogSb.AppendLine()
    [void]$changelogSb.AppendLine('Generated deterministically from git release tags and `changelog/fragments/`.')
    foreach ($rel in $descending) {
        [void]$changelogSb.AppendLine()
        [void]$changelogSb.AppendLine((Render-ReleaseSection -Release $rel))
    }
    Set-Content -LiteralPath (Join-Path $outDir 'CHANGELOG.md') -Value $changelogSb.ToString() -Encoding UTF8 -NoNewline

    # 3. release-history.json (structured offline history for desktop app)
    $historyDoc = [PSCustomObject]@{
        schemaVersion       = 1
        generatedForVersion = $currentRelease.version
        commitSha           = $sha
        releases            = $descending
    }
    $historyJson = $historyDoc | ConvertTo-Json -Depth 6
    Set-Content -LiteralPath (Join-Path $outDir 'release-history.json') -Value $historyJson -Encoding UTF8

    Write-Output "Generated release notes, CHANGELOG.md, and release-history.json for $($currentRelease.tagName) ($($descending.Count) release(s))."
}
finally {
    Pop-Location
}

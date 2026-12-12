param(
    [string]$RepoRoot = '.',
    [string]$TargetSha = '',
    [string]$PropsPath = ''
)

$ErrorActionPreference = 'Stop'

$resolvedRoot = (Resolve-Path -LiteralPath $RepoRoot).Path
$resolvedProps = if ([string]::IsNullOrWhiteSpace($PropsPath)) {
    Join-Path $resolvedRoot 'Directory.Build.props'
} else {
    (Resolve-Path -LiteralPath $PropsPath).Path
}

if (-not (Test-Path -LiteralPath $resolvedProps)) {
    throw "Directory.Build.props not found at '$resolvedProps'."
}

[xml]$propsXml = Get-Content -LiteralPath $resolvedProps -Raw
$majorNode = $propsXml.SelectSingleNode('/Project/PropertyGroup/ProductMajorVersion')
if ($null -eq $majorNode -or [string]::IsNullOrWhiteSpace($majorNode.InnerText)) {
    throw "Missing <ProductMajorVersion> in '$resolvedProps'."
}

[int]$configuredMajor = 0
if (-not [int]::TryParse($majorNode.InnerText.Trim(), [ref]$configuredMajor)) {
    throw "Invalid <ProductMajorVersion> value '$($majorNode.InnerText)' in '$resolvedProps'."
}
if ($configuredMajor -lt 1 -or $configuredMajor -gt 254) {
    throw "ProductMajorVersion ($configuredMajor) must be between 1 and 254."
}

Push-Location $resolvedRoot
try {
    $sha = if ([string]::IsNullOrWhiteSpace($TargetSha)) {
        (git rev-parse HEAD).Trim()
    } else {
        (git rev-parse "$TargetSha^{commit}").Trim()
    }
    if ($LASTEXITCODE -ne 0 -or $sha -notmatch '^[0-9a-fA-F]{40}$') {
        throw "Could not resolve target commit SHA '$TargetSha'."
    }
    $sha = $sha.ToLowerInvariant()
    $shortSha = $sha.Substring(0, 7)

    $rawTags = @(git for-each-ref --format='%(refname:short)|%(*objectname)|%(objectname)' 'refs/tags/v*')
    if ($LASTEXITCODE -ne 0) {
        throw 'Failed to enumerate git release tags.'
    }

    $validTags = New-Object System.Collections.Generic.List[object]
    foreach ($line in $rawTags) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $parts = $line.Split('|')
        if ($parts.Length -lt 3) { continue }
        $tagName = $parts[0].Trim()
        $peeled = $parts[1].Trim()
        $objSha = $parts[2].Trim()
        $commitSha = if (-not [string]::IsNullOrWhiteSpace($peeled)) { $peeled } else { $objSha }
        if ($tagName -match '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') {
            $maj = [int]$Matches[1]
            $min = [int]$Matches[2]
            $pat = [int]$Matches[3]
            if ($maj -ge 1 -and $commitSha -match '^[0-9a-fA-F]{40}$') {
                $validTags.Add([PSCustomObject]@{
                    TagName = $tagName
                    Major = $maj
                    Minor = $min
                    Patch = $pat
                    CommitSha = $commitSha.ToLowerInvariant()
                })
            }
        }
    }

    $sortedTags = @($validTags | Sort-Object @{ Expression = 'Major'; Descending = $true }, @{ Expression = 'Minor'; Descending = $true }, @{ Expression = 'Patch'; Descending = $true }, @{ Expression = 'TagName'; Descending = $false })

    $matchingTarget = @($sortedTags | Where-Object { $_.CommitSha -eq $sha })
    if ($matchingTarget.Count -gt 1) {
        $names = ($matchingTarget | ForEach-Object { $_.TagName }) -join ', '
        throw "Ambiguous release state: multiple release tags ($names) point to commit '$sha'."
    }

    [int]$resolvedMajor = $configuredMajor
    [int]$resolvedMinor = 0
    [int]$resolvedPatch = 0
    $previousTag = $null
    $previousSha = $null
    $kind = 'InitialRelease'

    if ($matchingTarget.Count -eq 1) {
        $existing = $matchingTarget[0]
        $resolvedMajor = $existing.Major
        $resolvedMinor = $existing.Minor
        $resolvedPatch = $existing.Patch
        $kind = 'ExistingTag'
        $prior = $sortedTags | Where-Object {
            ($_.Major -lt $existing.Major) -or
            ($_.Major -eq $existing.Major -and $_.Minor -lt $existing.Minor) -or
            ($_.Major -eq $existing.Major -and $_.Minor -eq $existing.Minor -and $_.Patch -lt $existing.Patch)
        } | Select-Object -First 1
        if ($null -ne $prior) {
            $previousTag = $prior.TagName
            $previousSha = $prior.CommitSha
        }
    }
    elseif ($sortedTags.Count -gt 0) {
        $latest = $sortedTags[0]
        if ($configuredMajor -lt $latest.Major) {
            throw "Configured ProductMajorVersion ($configuredMajor) cannot be lower than latest published release $($latest.TagName) (major $($latest.Major))."
        }
        $previousTag = $latest.TagName
        $previousSha = $latest.CommitSha
        if ($configuredMajor -gt $latest.Major) {
            $resolvedMajor = $configuredMajor
            $resolvedMinor = 0
            $resolvedPatch = 0
            $kind = 'MajorReset'
        }
        else {
            $resolvedMajor = $configuredMajor
            $resolvedMinor = $latest.Minor + 1
            $resolvedPatch = 0
            $kind = 'MinorIncrement'
        }
    }

    if ($resolvedMajor -lt 1 -or $resolvedMajor -gt 254) {
        throw "Resolved major version ($resolvedMajor) is outside supported bounds [1, 254]."
    }
    if ($resolvedMinor -lt 0 -or $resolvedMinor -gt 255) {
        throw "Resolved minor version ($resolvedMinor) exceeds Windows Installer limit of 255. Bump ProductMajorVersion to reset minor to 0."
    }
    if ($resolvedPatch -lt 0 -or $resolvedPatch -gt 65535) {
        throw "Resolved patch version ($resolvedPatch) is outside supported bounds [0, 65535]."
    }

    $publicVersion = "$resolvedMajor.$resolvedMinor.$resolvedPatch"
    $msiVersion = "$($resolvedMajor + 1).$resolvedMinor.$resolvedPatch"
    if ([version]$msiVersion -le [version]'1.5.0') {
        throw "Computed MSI version '$msiVersion' must be strictly greater than legacy development MSI 1.5.0."
    }

    [PSCustomObject]@{
        publicVersion     = $publicVersion
        tagName           = "v$publicVersion"
        major             = $resolvedMajor
        minor             = $resolvedMinor
        patch             = $resolvedPatch
        msiProductVersion = $msiVersion
        assemblyVersion   = "$resolvedMajor.0.0.0"
        commitSha         = $sha
        shortSha          = $shortSha
        previousTag       = $previousTag
        previousCommitSha = $previousSha
        resolutionKind    = $kind
    } | ConvertTo-Json -Depth 4
}
finally {
    Pop-Location
}

param(
    [Parameter(Mandatory)][string]$TagName,
    [Parameter(Mandatory)][string]$TargetSha,
    [Parameter(Mandatory)][string]$ReleaseNotesPath,
    [Parameter(Mandatory)][string[]]$AssetPaths,
    [string]$ReleaseTitle = '',
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

$normalizedSha = $TargetSha.Trim().ToLowerInvariant()
if ($normalizedSha -notmatch '^[0-9a-f]{40}$') {
    throw "TargetSha must be a full 40-character commit SHA, got '$TargetSha'."
}
if ([string]::IsNullOrWhiteSpace($ReleaseTitle)) {
    $ReleaseTitle = "WeatherAnalyser $TagName"
}
if (-not (Test-Path -LiteralPath $ReleaseNotesPath)) {
    throw "Release notes file not found at '$ReleaseNotesPath'."
}

$resolvedAssets = @()
foreach ($asset in $AssetPaths) {
    if (-not (Test-Path -LiteralPath $asset)) {
        throw "Required release asset not found: '$asset'."
    }
    $resolvedAssets += (Resolve-Path -LiteralPath $asset).Path
}
$expectedAssetNames = @($resolvedAssets | ForEach-Object { Split-Path -Leaf $_ } | Sort-Object)

if ($DryRun) {
    Write-Output "DRY RUN: Would publish $TagName at $normalizedSha with assets: $($expectedAssetNames -join ', ')"
    return
}

# 1. Guard against tag pointing to a different commit SHA (never force-move release tags)
$remoteTagLine = (git ls-remote --tags origin "refs/tags/$TagName" "refs/tags/$TagName^{}")
if ($LASTEXITCODE -ne 0) { throw "Failed to query remote tag '$TagName'." }
if ($remoteTagLine) {
    $lines = @($remoteTagLine -split "`n" | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    $peeledLine = $lines | Where-Object { $_ -like "*refs/tags/$TagName^{}" } | Select-Object -First 1
    $tagLine = if ($peeledLine) { $peeledLine } else { $lines[0] }
    $remoteSha = ($tagLine -split "`t")[0].Trim().ToLowerInvariant()
    if ($remoteSha -ne $normalizedSha) {
        throw "Refusing to modify tag '$TagName': remote tag points to '$remoteSha', expected '$normalizedSha'."
    }
}

# 2. Check existing GitHub release state
$existingRelease = $null
$ghViewOut = & gh release view $TagName --json tagName,isDraft,targetCommitish,assets 2>$null
if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($ghViewOut)) {
    $existingRelease = $ghViewOut | ConvertFrom-Json
}

if ($null -ne $existingRelease -and -not $existingRelease.isDraft) {
    $actualNames = @($existingRelease.assets | ForEach-Object { $_.name } | Sort-Object)
    $missing = @($expectedAssetNames | Where-Object { $_ -notin $actualNames })
    if ($missing.Count -eq 0) {
        Write-Output "Release $TagName is already published and complete for $normalizedSha; skipping idempotently."
        return
    }
    Write-Output "Reconciling published release $TagName: uploading missing assets ($($missing -join ', '))..."
    $toUpload = @($resolvedAssets | Where-Object { (Split-Path -Leaf $_) -in $missing })
    & gh release upload $TagName @toUpload --clobber
    if ($LASTEXITCODE -ne 0) { throw "Failed to upload missing assets for $TagName." }
    & gh release edit $TagName --notes-file $ReleaseNotesPath
    if ($LASTEXITCODE -ne 0) { throw "Failed to update release notes for $TagName." }
}
else {
    # Create or update draft release first so users never observe partial assets
    if ($null -eq $existingRelease) {
        & gh release create $TagName --draft --target $normalizedSha --title $ReleaseTitle --notes-file $ReleaseNotesPath @resolvedAssets
        if ($LASTEXITCODE -ne 0) { throw "Failed to create draft release $TagName." }
    }
    else {
        Write-Output "Reconciling existing draft release $TagName..."
        & gh release upload $TagName @resolvedAssets --clobber
        if ($LASTEXITCODE -ne 0) { throw "Failed to upload assets to draft release $TagName." }
        & gh release edit $TagName --target $normalizedSha --title $ReleaseTitle --notes-file $ReleaseNotesPath
        if ($LASTEXITCODE -ne 0) { throw "Failed to update draft release metadata for $TagName." }
    }

    # Verify every expected asset is attached before publishing
    $verifyOut = & gh release view $TagName --json assets
    if ($LASTEXITCODE -ne 0) { throw "Failed to inspect draft release $TagName before publishing." }
    $verifyObj = $verifyOut | ConvertFrom-Json
    $uploadedNames = @($verifyObj.assets | ForEach-Object { $_.name } | Sort-Object)
    $stillMissing = @($expectedAssetNames | Where-Object { $_ -notin $uploadedNames })
    if ($stillMissing.Count -gt 0) {
        throw "Draft release $TagName is missing expected assets: $($stillMissing -join ', ')."
    }

    & gh release edit $TagName --draft=false
    if ($LASTEXITCODE -ne 0) { throw "Failed to publish release $TagName." }
}

Write-Output "Published release $TagName for commit $normalizedSha."

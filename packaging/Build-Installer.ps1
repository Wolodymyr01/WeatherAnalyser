param(
    [string]$CommitSha = '',
    [string]$PrereleaseLabel = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$payload = Join-Path $root 'artifacts\publish\win-x64'
$installer = Join-Path $root 'artifacts\installer'

$versionArgs = @()
if (-not [string]::IsNullOrWhiteSpace($CommitSha)) { $versionArgs += "-p:ProductCommitSha=$CommitSha" }
if (-not [string]::IsNullOrWhiteSpace($PrereleaseLabel)) { $versionArgs += "-p:ProductPrereleaseLabel=$PrereleaseLabel" }

Push-Location $root
try {
    dotnet publish src/WeatherAnalyser/WeatherAnalyser.csproj -c Release -r win-x64 --self-contained true -o $payload @versionArgs
    if ($LASTEXITCODE -ne 0) { throw 'Application publish failed.' }

    dotnet build packaging/WeatherAnalyser.Setup.wixproj -c Release -o $installer "-p:PayloadDir=$payload" @versionArgs
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
}
finally {
    Pop-Location
}

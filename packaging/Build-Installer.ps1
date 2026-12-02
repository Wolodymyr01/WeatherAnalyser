$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$payload = Join-Path $root 'artifacts\publish\win-x64'
$installer = Join-Path $root 'artifacts\installer'

Push-Location $root
try {
    dotnet publish src/WeatherAnalyser/WeatherAnalyser.csproj -c Release -r win-x64 --self-contained true -o $payload
    if ($LASTEXITCODE -ne 0) { throw 'Application publish failed.' }

    dotnet build packaging/WeatherAnalyser.Setup.wixproj -c Release -o $installer "-p:PayloadDir=$payload"
    if ($LASTEXITCODE -ne 0) { throw 'Installer build failed.' }
}
finally {
    Pop-Location
}

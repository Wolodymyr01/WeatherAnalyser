param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][string]$LegacyPath,
    [Parameter(Mandatory)][string]$LogDirectory,
    [Parameter(Mandatory)][string]$DesktopVersion,
    [string]$PreviousReleasePath = ''
)

$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Run this per-machine installation check on a disposable GitHub-hosted Windows runner.'
}

$candidate = (Resolve-Path -LiteralPath $Path).Path
$legacy = (Resolve-Path -LiteralPath $LegacyPath).Path
$logs = (New-Item -ItemType Directory -Force -Path $LogDirectory).FullName
$desktop = Join-Path $env:ProgramFiles 'WeatherAnalyser\WeatherAnalyser.exe'
$desktopAssembly = Join-Path $env:ProgramFiles 'WeatherAnalyser\WeatherAnalyser.dll'
if (Test-Path -LiteralPath $desktop) { throw 'WeatherAnalyser was already installed on this runner.' }

function Invoke-Installer([string]$Operation, [string]$Package, [string]$Name, [int[]]$Allowed = @(0, 3010)) {
    $log = Join-Path $logs "$Name.log"
    $arguments = "$Operation `"$Package`" /qn /norestart /L*v `"$log`""
    $result = Start-Process -FilePath msiexec.exe -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($result.ExitCode -notin $Allowed) {
        throw "Windows Installer returned $($result.ExitCode) for $Name. Inspect $log."
    }
}

function Assert-CandidateInstalled {
    if ((Get-Item -LiteralPath $desktopAssembly).VersionInfo.ProductVersion -ne $DesktopVersion) {
        throw 'Installed assembly metadata differs from the candidate build.'
    }
}

Invoke-Installer '/i' $candidate 'clean-install'
Assert-CandidateInstalled
$launched = Start-Process -FilePath $desktop -WindowStyle Hidden -PassThru
try {
    if (-not $launched.WaitForInputIdle(15000) -or $launched.HasExited) { throw 'Installed desktop failed to start.' }
}
finally {
    if (-not $launched.HasExited) { Stop-Process -Id $launched.Id }
}
Invoke-Installer '/x' $candidate 'clean-uninstall'
if (Test-Path -LiteralPath $desktop) { throw 'Uninstall left the installed executable.' }

Invoke-Installer '/i' $legacy 'legacy-install'
$data = New-Item -ItemType Directory -Force -Path (Join-Path $env:LOCALAPPDATA 'WeatherAnalyser')
$sentinel = Join-Path $data.FullName 'installer-preservation-fixture.txt'
$proof = [guid]::NewGuid().ToString()
Set-Content -LiteralPath $sentinel -Value $proof
Invoke-Installer '/i' $candidate 'legacy-upgrade'
Assert-CandidateInstalled
Invoke-Installer '/i' $legacy 'blocked-downgrade' @(1603, 1638)
Assert-CandidateInstalled
if ((Get-Content -LiteralPath $sentinel) -ne $proof) { throw 'Upgrade or attempted downgrade changed local app data.' }
Invoke-Installer '/x' $candidate 'upgraded-uninstall'
if ((Test-Path -LiteralPath $desktop) -or (Get-Content -LiteralPath $sentinel) -ne $proof) {
    throw 'Uninstall failed to remove the application or preserve its local data.'
}

if (-not [string]::IsNullOrWhiteSpace($PreviousReleasePath)) {
    $previous = (Resolve-Path -LiteralPath $PreviousReleasePath).Path
    Invoke-Installer '/i' $previous 'previous-release-install'
    Invoke-Installer '/i' $candidate 'previous-release-upgrade'
    Assert-CandidateInstalled
    Invoke-Installer '/i' $previous 'previous-release-blocked-downgrade' @(1603, 1638)
    Assert-CandidateInstalled
    if ((Get-Content -LiteralPath $sentinel) -ne $proof) { throw 'Consecutive release upgrade changed local app data.' }
    Invoke-Installer '/x' $candidate 'previous-release-uninstall'
    if ((Test-Path -LiteralPath $desktop) -or (Get-Content -LiteralPath $sentinel) -ne $proof) {
        throw 'Consecutive release uninstall failed or altered local app data.'
    }
}

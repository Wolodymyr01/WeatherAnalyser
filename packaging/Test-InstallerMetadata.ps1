param(
    [Parameter(Mandatory)][string]$Path,
    [Parameter(Mandatory)][string]$MsiVersion,
    [Parameter(Mandatory)][string]$PublicVersion
)

$ErrorActionPreference = 'Stop'
$file = (Resolve-Path -LiteralPath $Path).Path
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($file, 0))

function Read-MsiProperty([string]$Name) {
    $query = 'SELECT `Value` FROM `Property` WHERE `Property` = ' + "'$Name'"
    $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($query))
    try {
        $null = $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
        $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
        if ($null -eq $record) { throw "Missing MSI property '$Name'." }
        try {
            $record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
        }
        finally {
            $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($record)
        }
    }
    finally {
        $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
    }
}

try {
    $actualVersion = Read-MsiProperty 'ProductVersion'
    $upgradeCode = Read-MsiProperty 'UpgradeCode'
    $comments = Read-MsiProperty 'ARPCOMMENTS'
    if ($actualVersion -ne $MsiVersion -or [version]$actualVersion -le [version]'1.5.0') {
        throw "Unexpected MSI ProductVersion '$actualVersion' (expected '$MsiVersion', newer than 1.5.0)."
    }
    if ([guid]$upgradeCode -ne [guid]'4CDF0B01-91C0-4A9F-A16D-633B83F48794') {
        throw "Unexpected upgrade code '$upgradeCode'."
    }
    if ($comments -ne "WeatherAnalyser $PublicVersion (MSI $MsiVersion)") {
        throw "Unexpected MSI public version metadata '$comments'."
    }
    Write-Output "Verified WeatherAnalyser $PublicVersion, MSI $actualVersion and legacy upgrade identity."
}
finally {
    $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($database)
    $null = [Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
}

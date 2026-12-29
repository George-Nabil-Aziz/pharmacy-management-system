<#
.SYNOPSIS
  Makes the application use config\appsettings.Production.json after somebody changed it. A restart alone does not.

.DESCRIPTION
  Every version has its own copy of the settings in its folder, and reads only that. This script checks the changed file, copies it
  to the version that runs, and starts the application again; nobody can work for a moment. It lists the names of the settings that
  changed, never their values.
  When the file has a mistake, nothing is changed. When the application does not start with it, the settings from before come back,
  and the refused ones are kept as config\appsettings.Production.refused-<time>.json.
  The settings from before are kept as config\appsettings.Production.before-<time>.json. They hold passwords and keys, too.

.EXAMPLE
  notepad C:\Pharmacy\config\appsettings.Production.json
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\apply-settings.ps1
#>
param([string]$Root = 'C:\Pharmacy')
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-FullPath $Root
$lock = $null
try {
    $server = Get-Server $Root
    $lock = Get-Lock (Join-Path $Root 'config\.lock') 0 'Another update or restore is running.'
    $changed = @(Get-ChangedSettings $server)
    if ($changed.Count -eq 0 -and (Test-Api $server)) { Write-Host 'Nothing to do: the application uses these settings already.'; exit 0 }
    foreach ($key in $Keys) {
        $value = $server.Settings.($key.Section).($key.Property)
        if ($value -and -not (Test-Key $value)) { throw "$($key.Name) is not a key: it must be 32 bytes in base64, 44 characters. Was it copied completely?" }
        if ($key.Name -in $changed) { Write-Host "$($key.Name) changes. $($key.What) that were encrypted with another key cannot be read with this one." -ForegroundColor Yellow }
    }
    $before = Use-Settings $server
    Write-ServerLog $Root "The application uses the changed settings: $($changed -join ', '). Settings from before: $before"
}
catch { Write-ServerLog $Root "THE SETTINGS WERE NOT APPLIED: $($_.Exception.Message)" -Failure; exit 1 }
finally { if ($lock) { $lock.Dispose() } }
exit 0

<#
.SYNOPSIS
  Gives a server that was installed before 2026-12-28 the key for two-step sign-in, and starts the application again with it.

.DESCRIPTION
  Does nothing when there is a key already: with another key the authenticators of all users would stop working.
  update.ps1 adds the key too, but only from the second update on, because an update still runs with the scripts of the version before.
  The key is Auth:MfaKey in config\appsettings.Production.json. Keep a copy of it in a safe place; it is not part of a backup.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\add-mfa-key.ps1
#>
param([string]$Root = 'C:\Pharmacy')
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-FullPath $Root
$lock = $null
try {
    $server = Get-Server $Root
    $lock = Get-Lock (Join-Path $Root 'config\.lock') 0 'Another update or restore is running.'
    if (-not (Add-MfaKey $Root)) { Write-Host 'Nothing was changed: there is a key already.'; exit 0 }
    $version = Get-CurrentVersion $Root
    Copy-Item -LiteralPath (Join-Path $Root 'config\appsettings.Production.json') (Join-Path $Root "releases\$version") -Force
    Stop-Api $server
    Start-Api $server $version
    Write-ServerLog $Root 'A key for two-step sign-in was added. Keep a copy of Auth:MfaKey in a safe place.'
}
catch { Write-ServerLog $Root "THE KEY FOR TWO-STEP SIGN-IN WAS NOT ADDED: $($_.Exception.Message)" -Failure; exit 1 }
finally { if ($lock) { $lock.Dispose() } }
exit 0

<#
.SYNOPSIS
  Gives a server that was installed before 2026-12-28 the keys that are missing in its settings, and starts the application with them.

.DESCRIPTION
  Auth:MfaKey is for two-step sign-in, Encryption:NationalIdKey for the national IDs of patients. Both are in
  config\appsettings.Production.json. Keep a copy of them in a safe place; they are not part of a backup.
  An existing key is never replaced: with another one, what was encrypted before cannot be read any more.
  When a key is missing although the database has data that was encrypted with one, the script changes nothing: the old key
  is lost and must be found first ("The server itself is lost" in docs/operations/RUNBOOK.md).
  update.ps1 adds missing keys too, but only from the second update on, because an update still runs with the scripts of the version before.

.PARAMETER OldKeyIsLost
  Makes a new key also in that case. Only when the old key is lost for good: the encrypted data stays unreadable.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\add-keys.ps1
#>
param([string]$Root = 'C:\Pharmacy', [switch]$OldKeyIsLost)
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-FullPath $Root
$lock = $null
$code = 0
try {
    $server = Get-Server $Root
    $lock = Get-Lock (Join-Path $Root 'config\.lock') 0 'Another update or restore is running.'
    $result = Add-MissingKeys $server -OldKeyIsLost:$OldKeyIsLost
    foreach ($key in $result.Lost) {
        $code = 1
        Write-ServerLog $Root "THE KEY $($key.Name) WAS NOT ADDED: the database has $($key.What) that were encrypted with a key that is not in the settings. Find the old key, see `"The server itself is lost`" in the runbook." -Failure
    }
    if ($result.Added.Count -gt 0) {
        Use-Settings $server | Out-Null
        Write-ServerLog $Root "Added: $($result.Added -join ', '). Keep a copy of the value in a safe place."
    }
    elseif ($code -eq 0) { Write-Host 'Nothing was changed: the keys are there already.' }
}
catch { Write-ServerLog $Root "THE KEYS WERE NOT ADDED: $($_.Exception.Message)" -Failure; $code = 1 }
finally { if ($lock) { $lock.Dispose() } }
exit $code

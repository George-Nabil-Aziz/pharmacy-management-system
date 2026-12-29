<#
.SYNOPSIS
  Installs a new version: unpack, stop, backup, migrate, start, check. When a step fails, the version before runs again.

.DESCRIPTION
  What "the version before" means: only the program goes back, never the database. A release may only change the database so
  that the version before still works with it (DEPLOYMENT-ARCHITECTURE 7). A migration that fails leaves nothing of itself, but
  the migrations of the same release that ran before it stay. If the version before does not work with them, restore the backup
  that this script made while nobody could change anything ("Restore" in docs/operations/RUNBOOK.md).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\update.ps1 -Package D:\pharmacy-1.0.1.zip

.EXAMPLE
  Back to an installed version, for example when the new one has a fault:
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\update.ps1 -BackTo 1.0.0
#>
param([string]$Root = 'C:\Pharmacy', [Parameter(Mandatory, ParameterSetName = 'New')][string]$Package, [Parameter(Mandatory, ParameterSetName = 'Back')][string]$BackTo)
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-FullPath $Root

$lock = $null
$new = $null
$stopped = $false
$migrated = $false
try {
    $server = Get-Server $Root
    $lock = Get-Lock (Join-Path $Root 'config\.lock') 0 'Another update or restore is running.'
    $old = Get-CurrentVersion $Root
    if ($BackTo) {
        if ($BackTo -notmatch '^[0-9A-Za-z][0-9A-Za-z.\-]{0,30}$' -or -not (Test-Path -LiteralPath (Join-Path $Root "releases\$BackTo\Pharmacy.Host.exe"))) { throw "Version $BackTo is not installed. Installed: $((Get-ChildItem -LiteralPath (Join-Path $Root 'releases') -Directory).Name -join ', ')" }
        Copy-Item -LiteralPath (Join-Path $Root 'config\appsettings.Production.json') (Join-Path $Root "releases\$BackTo") -Force
        $stopped = $true
        Stop-Api $server
        Start-Api $server $BackTo
        Copy-WebFiles $Root $BackTo
        Write-ServerLog $Root "Version $BackTo runs (before: $old). The database was not changed."
        exit 0
    }

    $missing = Add-MissingKeys $server
    if ($missing.Added.Count -gt 0) { Write-ServerLog $Root "Added to the settings: $($missing.Added -join ', '). Keep a copy of the value in a safe place." }
    foreach ($key in $missing.Lost) { Write-ServerLog $Root "$($key.Name) is missing, but the database has $($key.What) that were encrypted with it. They cannot be read until the old key is back; see `"The server itself is lost`" in the runbook. The update goes on." -Failure }
    $new = Add-Release $Root (Get-FullPath $Package)
    $stopped = $true
    Stop-Api $server
    & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'backup.ps1') -Root $Root -WaitMinutes 30 | Out-Host
    if ($LASTEXITCODE -notin 0, 2) { throw 'No update without a backup.' } # 2: complete, but an uploaded file was lost before
    $migrated = $true
    Invoke-Migrations $Root $new
    Start-Api $server $new
    Copy-WebFiles $Root $new
    Write-ServerLog $Root "Version $new runs (before: $old)"
}
catch {
    Write-ServerLog $Root "UPDATE FAILED: $($_.Exception.Message)" -Failure
    if ($stopped) {
        try {
            Stop-Api $server
            Start-Api $server $old
            Copy-WebFiles $Root $old
            Write-ServerLog $Root "Version $old runs again.$(if ($migrated) { ' The database may already have some migrations of the new version. Check a sale and a search now; if something fails, restore the newest backup.' })"
        }
        catch { Write-ServerLog $Root "NO VERSION RUNS. $($_.Exception.Message) See `"Update failed`" in the runbook." -Failure }
    }
    if ($new) { Remove-Item -LiteralPath (Join-Path $Root "releases\$new") -Recurse -Force -ErrorAction SilentlyContinue } # the corrected package may have the same version
    exit 1
}
finally { if ($lock) { $lock.Dispose() } }

# The scripts of the new version; only the last three versions stay. After everything else, because this file may change too.
try {
    Get-ChildItem -LiteralPath (Join-Path $Root 'releases') -Directory | Where-Object { $_.Name -notin $new, $old } | Sort-Object CreationTime -Descending | Select-Object -Skip 1 | Remove-Item -Recurse -Force
    Copy-Item (Join-Path $Root "releases\$new\scripts\*") (Join-Path $Root 'scripts') -Force
}
catch { Write-ServerLog $Root "Version $new runs, but the scripts or old versions could not be tidied up: $($_.Exception.Message)" -Failure }
exit 0

<#
.SYNOPSIS
  Installs a new version: backup, stop, migrate, start, check. When a step fails, the version before runs again.

.DESCRIPTION
  The database is never turned back: the version before works with the newer tables (DEPLOYMENT-ARCHITECTURE 7).
  A failed migration changes nothing, because every script is one transaction.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\update.ps1 -Package D:\pharmacy-1.0.1.zip

.EXAMPLE
  Back to an installed version, for example when the new one has a fault:
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\update.ps1 -BackTo 1.0.0
#>
param([string]$Root = 'C:\Pharmacy', [Parameter(Mandatory, ParameterSetName = 'New')][string]$Package, [Parameter(Mandatory, ParameterSetName = 'Back')][string]$BackTo)
. (Join-Path $PSScriptRoot 'common.ps1')

$server = Get-Server $Root
$currentFile = Join-Path $Root 'config\current.txt'
$old = (Get-Content $currentFile -Raw).Trim()
$new = $null
$stopped = $false
try {
    if ($BackTo) {
        $new = $BackTo
        if (-not (Test-Path (Join-Path $Root "releases\$new\Pharmacy.Host.exe"))) { throw "Version $new is not installed." }
        Copy-Item (Join-Path $Root 'config\appsettings.Production.json') (Join-Path $Root "releases\$new") -Force
    }
    else {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'backup.ps1') -Root $Root
        if ($LASTEXITCODE -ne 0) { throw 'No update without a backup.' }
        $new = Add-Release $Root $Package
    }

    Stop-Api $server
    $stopped = $true
    if (-not $BackTo) { Invoke-Migrations $Root $new }
    Start-Api $server $new
    Copy-WebFiles $Root $new
    Write-Utf8 $currentFile $new
    $stopped = $false
    Write-ServerLog $Root "Version $new runs (before: $old)"
}
catch {
    Write-ServerLog $Root "UPDATE FAILED: $($_.Exception.Message)" -Failure
    if ($stopped) {
        Stop-Api $server
        Start-Api $server $old
        Write-ServerLog $Root "Version $old runs again"
    }
    if ($new -and -not $BackTo -and $new -ne $old) { Remove-Item (Join-Path $Root "releases\$new") -Recurse -Force -ErrorAction SilentlyContinue } # the corrected package may have the same version
    exit 1
}

# The scripts of the new version, and only the last three versions stay. After everything else, because this file may change too.
if (-not $BackTo) {
    Get-ChildItem (Join-Path $Root 'releases') -Directory | Where-Object { $_.Name -ne $new -and $_.Name -ne $old } | Sort-Object CreationTime -Descending | Select-Object -Skip 1 | Remove-Item -Recurse -Force
    Copy-Item (Join-Path $Root "releases\$new\scripts\*") (Join-Path $Root 'scripts') -Force
}

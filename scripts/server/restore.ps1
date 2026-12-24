<#
.SYNOPSIS
  Restores a backup into a NEW database and a NEW files folder, and compares every table with the backup.

.DESCRIPTION
  It never writes into an existing database or folder: it stops when the database exists or the folder is not empty.
  The running pharmacy is not touched. To go live with the result, see "Restore" in docs/operations/RUNBOOK.md.

  Ends with code 1 when anything differs. The database is then still there for examination.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\restore.ps1 -Backup E:\Backup\pharmacy-20261224-231500 -Database pharmacy_restored -FilesPath C:\Pharmacy\files_restored
#>
param(
    [string]$Root = 'C:\Pharmacy',
    [Parameter(Mandatory)][string]$Backup,
    [Parameter(Mandatory)][ValidatePattern('^[a-z][a-z0-9_]{0,62}$')][string]$Database,
    [Parameter(Mandatory)][string]$FilesPath
)
. (Join-Path $PSScriptRoot 'common.ps1')

try {
    $started = Get-Date
    $server = Get-Server $Root
    $manifestFile = Join-Path $Backup 'backup.json'
    if ($Backup -like '*.partial*' -or -not (Test-Path $manifestFile)) { throw "$Backup is not a complete backup." }
    $manifest = Get-Content $manifestFile -Raw -Encoding UTF8 | ConvertFrom-Json
    $dump = Join-Path $Backup 'database.dump'
    if ((Get-FileHash $dump -Algorithm SHA256).Hash -ne $manifest.sha256) { throw "$dump is damaged: its checksum is not the one of the backup. Use another backup." }
    if ((Test-Path $FilesPath) -and @(Get-ChildItem $FilesPath -Force).Count -gt 0) { throw "$FilesPath is not empty. Give a new folder." }

    # 1. Database
    Set-PgEnvironment $server.Settings.ConnectionStrings.Default
    if (Invoke-Sql $server.pgBin "SELECT 1 FROM pg_database WHERE datname = '$Database';" 'postgres') { throw "The database $Database exists already. This script only restores into a new one; give another name." }
    Invoke-Sql $server.pgBin "CREATE DATABASE $Database ENCODING 'UTF8' TEMPLATE template0;" 'postgres' | Out-Null
    Write-Host "Restoring the database into $Database ..."
    Invoke-Program (Join-Path $server.pgBin 'pg_restore.exe') @('--exit-on-error', '--no-owner', '--no-privileges', '--jobs=2', "--dbname=$Database", $dump) | Out-Null
    Invoke-Sql $server.pgBin 'ANALYZE;' $Database | Out-Null

    # 2. Files
    Write-Host "Copying the uploaded files into $FilesPath ..."
    New-Item -ItemType Directory $FilesPath -Force | Out-Null
    $store = Join-Path (Split-Path $Backup) 'files'
    $files = 0
    foreach ($line in [IO.File]::ReadAllLines((Join-Path $Backup 'files.csv'))) {
        $name, $length = $line.Split(',')
        $folder = Join-Path $FilesPath $name.Substring(0, 2)
        New-Item -ItemType Directory $folder -Force | Out-Null
        Copy-Item (Join-Path $store "$($name.Substring(0, 2))\$name") $folder
        if ((Get-Item (Join-Path $folder $name)).Length -ne [long]$length) { throw "The file $name in the backup is damaged." }
        $files++
    }

    # 3. Comparison with the figures that were counted during the backup
    $restored = @(Invoke-Sql $server.pgBin $FiguresSql $Database | Where-Object { $_ })
    $differences = @(Compare-Object @($manifest.figures) $restored)
    $restored | Where-Object { $_ -notlike 'rows *' } | ForEach-Object { Write-Host "  $($_ -replace '\|', ': ')" }
    if ($differences.Count -gt 0) {
        $differences | ForEach-Object { Write-Host "  $(if ($_.SideIndicator -eq '<=') { 'backup  ' } else { 'restored' }) $($_.InputObject)" -ForegroundColor Red }
        throw "$($differences.Count) figure(s) of the restored database are not those of the backup."
    }
    if ($restored[-1] -notlike '*|0') { throw "The restored database is equal to the backup, but $($restored[-1]). Run the stock reconciliation." }

    $tables = @($restored | Where-Object { $_ -like 'rows *' }).Count
    $age = $started.ToUniversalTime() - [datetime]::Parse($manifest.createdAt).ToUniversalTime()
    Write-ServerLog $Root ("Restore of $(Split-Path $Backup -Leaf) into $Database and ${FilesPath}: $tables tables and all totals equal, $files files, {0:n0} seconds. Age of the backup: {1:n0} minutes" -f ((Get-Date) - $started).TotalSeconds, $age.TotalMinutes)
}
catch {
    Write-ServerLog $Root "RESTORE FAILED: $($_.Exception.Message)" -Failure
    exit 1
}
finally { $env:PGPASSWORD = $null }

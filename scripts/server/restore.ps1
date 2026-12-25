<#
.SYNOPSIS
  Restores a backup into a NEW database and a NEW files folder, and compares every table with the backup.

.DESCRIPTION
  It never writes into an existing database or folder: it stops when the database exists or the folder is not empty. The whole
  backup is checked before the database is created. Without -GoLive the running pharmacy is not touched.

  Ends with code 1 when anything differs. The new database is then still there for examination, and nothing uses it.

.PARAMETER GoLive
  After a restore without any difference, the pharmacy runs with the restored data: the application stops, its settings point to
  the new database and folder, and it starts. The old database and folder stay as they are, but what was entered after the
  backup is only there. The old settings are kept as config\appsettings.Production.before-<time>.json.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\restore.ps1 -Backup E:\PharmacyBackup\pharmacy-20261224-231500 -Database pharmacy_20261224 -FilesPath C:\Pharmacy\files_20261224
#>
param(
    [string]$Root = 'C:\Pharmacy',
    [Parameter(Mandatory)][string]$Backup,
    [Parameter(Mandatory)][ValidatePattern('^[a-z][a-z0-9_]{0,62}$')][string]$Database,
    [Parameter(Mandatory)][string]$FilesPath,
    [switch]$GoLive
)
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-FullPath $Root; $Backup = Get-FullPath $Backup; $FilesPath = Get-FullPath $FilesPath

$locks = @()
try {
    $started = Get-Date
    $server = Get-Server $Root
    Assert-PgTools $server.pgBin

    # 1. Is the backup complete and undamaged? Before anything is created.
    $manifestFile = Join-Path $Backup 'backup.json'
    if ($Backup -like '*.partial' -or -not (Test-Path -LiteralPath $manifestFile)) { throw "$Backup is not a complete backup." }
    try { $locks += [IO.File]::Open((Join-Path (Split-Path $Backup) '.lock'), 'OpenOrCreate', 'ReadWrite', 'None') } # so that no backup tidies this one up
    catch [IO.IOException] { throw 'A backup is being made. Try again in a few minutes.' }
    catch [UnauthorizedAccessException] { Write-Host 'The backup place cannot be written to; going on.' }
    $manifest = Read-Json $manifestFile
    $dump = Join-Path $Backup 'database.dump'
    $csv = Join-Path $Backup 'files.csv'
    foreach ($part in @{ Path = $dump; Hash = $manifest.sha256 }, @{ Path = $csv; Hash = $manifest.filesSha256 }) {
        if (-not (Test-Path -LiteralPath $part.Path)) { throw "$($part.Path) is missing: the backup is not complete. Use another backup." }
        if ((Get-FileHash -LiteralPath $part.Path -Algorithm SHA256).Hash -ne $part.Hash) { throw "$($part.Path) is damaged: its checksum is not the one of the backup. Use another backup." }
    }
    $store = Join-Path (Split-Path $Backup) 'files'
    $files = @([IO.File]::ReadAllLines($csv) | Where-Object { $_ })
    foreach ($line in $files) {
        $file, $size, $hash = $line.Split(',')
        $copy = Join-Path $store "$($file.Substring(0, 2))\$file"
        if (-not (Test-Path -LiteralPath $copy)) { throw "The uploaded file $file is missing in $store. That folder belongs to the backup." }
        if ((Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -ne $hash) { throw "The uploaded file $file in $store is damaged." }
    }

    # 2. Is the target new?
    if ((Test-Path -LiteralPath $FilesPath -PathType Leaf) -or @(Get-ChildItem -LiteralPath $FilesPath -Force -ErrorAction SilentlyContinue).Count -gt 0) { throw "$FilesPath is not empty. Give a new folder." }
    if ($FilesPath -eq (Get-FullPath $server.FilesPath)) { throw "$FilesPath is the folder of the running pharmacy. Give a new folder." }
    Set-PgEnvironment $server.Settings.ConnectionStrings.Default
    if (Invoke-Sql $server.pgBin "SELECT 1 FROM pg_database WHERE datname = '$Database';" 'postgres') { throw "The database $Database exists already. This script only restores into a new one; give another name." }

    # 3. Database, then files
    Invoke-Sql $server.pgBin "CREATE DATABASE $Database ENCODING 'UTF8' TEMPLATE template0;" 'postgres' | Out-Null
    Invoke-Sql $server.pgBin "REVOKE CONNECT ON DATABASE $Database FROM PUBLIC;" 'postgres' | Out-Null
    Invoke-Sql $server.pgBin "ALTER DATABASE $Database SET max_parallel_workers_per_gather = 0;" 'postgres' | Out-Null # as install.ps1 does; a backup does not contain it
    Write-Host "Restoring the database into $Database ..."
    Invoke-Program (Join-Path $server.pgBin 'pg_restore.exe') @('--no-password', '--exit-on-error', '--no-owner', '--no-privileges', '--jobs=2', "--dbname=$Database", $dump) | Out-Null
    Invoke-Sql $server.pgBin 'ANALYZE;' $Database | Out-Null
    Write-Host "Copying $($files.Count) uploaded file(s) into $FilesPath ..."
    New-Item -ItemType Directory $FilesPath -Force | Out-Null
    foreach ($line in $files) {
        $file, $size, $hash = $line.Split(',')
        $folder = Join-Path $FilesPath $file.Substring(0, 2)
        New-Item -ItemType Directory $folder -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $store "$($file.Substring(0, 2))\$file") $folder
        if ((Get-FileHash -LiteralPath (Join-Path $folder $file) -Algorithm SHA256).Hash -ne $hash) { throw "The uploaded file $file was not copied correctly." }
    }

    # 4. Comparison with the figures that were counted during the backup
    $restored = @(Invoke-Sql $server.pgBin $FiguresSql $Database | Where-Object { $_ })
    $differences = @(Compare-Object @($manifest.figures) $restored -CaseSensitive)
    $restored | Where-Object { $_ -notlike 'rows *' } | ForEach-Object { Write-Host "  $($_ -replace '\|', ': ')" }
    if ($differences.Count -gt 0) {
        $differences | ForEach-Object { Write-Host "  $(if ($_.SideIndicator -eq '<=') { 'backup  ' } else { 'restored' }) $($_.InputObject)" -ForegroundColor Red }
        throw "$($differences.Count) figure(s) of the restored database are not those of the backup."
    }
    $tables = @($restored | Where-Object { $_ -like 'rows *' }).Count
    $age = $started.ToUniversalTime() - [datetime]::Parse($manifest.createdAt, [Globalization.CultureInfo]::InvariantCulture, 'RoundtripKind').ToUniversalTime()
    Write-ServerLog $Root ("Restore of $(Split-Path $Backup -Leaf) into $Database and ${FilesPath}: $tables tables and all totals equal, $($files.Count) files, {0:n0} seconds. Age of the backup: {1:n0} minutes" -f ((Get-Date) - $started).TotalSeconds, $age.TotalMinutes)
    if (@($manifest.lostFiles | Where-Object { $_ }).Count -gt 0) { Write-ServerLog $Root "$(@($manifest.lostFiles).Count) uploaded file(s) were already lost when the backup was made. First: $($manifest.lostFiles[0])" -Failure }
    if ($restored[-1] -notlike '*|0') { Write-ServerLog $Root "The restored database is equal to the backup, but $($restored[-1]). The stock was already wrong when the backup was made." -Failure }

    # 5. Use the restored data
    if ($GoLive) {
        $locks += Get-Lock (Join-Path $Root 'config\.lock') 0 'Another update or restore is running.'
        $settingsFile = Join-Path $Root 'config\appsettings.Production.json'
        $version = Get-CurrentVersion $Root
        $released = Join-Path $Root "releases\$version\appsettings.Production.json"
        $before = Join-Path $Root ('config\appsettings.Production.before-{0:yyyyMMdd-HHmmss}.json' -f (Get-Date))
        $connection = New-Object Data.Common.DbConnectionStringBuilder
        $connection.set_ConnectionString($server.Settings.ConnectionStrings.Default)
        $connection['Database'] = $Database
        $server.Settings.ConnectionStrings.Default = $connection.get_ConnectionString()
        $server.Settings.Files.RootPath = $FilesPath
        Copy-Item -LiteralPath $settingsFile $before
        try {
            Stop-Api $server
            if (-not $server.noServices) { Set-Access $FilesPath "NT SERVICE\$ApiService" 'M' }
            Write-Utf8 $settingsFile ($server.Settings | ConvertTo-Json -Depth 10)
            Copy-Item -LiteralPath $settingsFile $released -Force
            Invoke-Migrations $Root $version # the backup may be of an older version
            Start-Api $server $version
        }
        catch {
            $reason = $_.Exception.Message
            Copy-Item -LiteralPath $before $settingsFile -Force
            Copy-Item -LiteralPath $before $released -Force
            Stop-Api $server
            Start-Api $server $version
            throw "The application did not start with the restored data; it runs with the data from before. $reason"
        }
        Write-ServerLog $Root "Version $version runs with $Database and $FilesPath. What was entered after $($manifest.createdAt) is only in the old database. Old settings: $before"
    }
}
catch {
    Write-ServerLog $Root "RESTORE FAILED: $($_.Exception.Message)" -Failure
    exit 1
}
finally {
    $locks | ForEach-Object { $_.Dispose() }
    Clear-PgEnvironment
}

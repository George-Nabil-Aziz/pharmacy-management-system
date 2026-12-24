<#
.SYNOPSIS
  Backs up the database and the uploaded files together. The scheduled task "Pharmacy backup" runs it.

.DESCRIPTION
  <backupPath>\pharmacy-<time>\database.dump   pg_dump, custom format
  <backupPath>\pharmacy-<time>\files.csv       the uploaded files that belong to this backup
  <backupPath>\pharmacy-<time>\backup.json     rows of every table, totals and the checksum; restore.ps1 compares them
  <backupPath>\files                           the uploaded files themselves. A file never changes, so each is copied once

  A backup is complete when its folder has no ".partial" at the end. On a failure the script writes the reason to
  logs\server.log and to the Windows event log (source "Pharmacy") and ends with code 1.

  Retention: every backup of the last keepAllHours, then the last one of each day for keepDays (config\server.json).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\backup.ps1
#>
param([string]$Root = 'C:\Pharmacy')
. (Join-Path $PSScriptRoot 'common.ps1')

$lock = $null
$snapshot = $null
$partial = $null
try {
    $server = Get-Server $Root
    $target = $server.backupPath
    $started = Get-Date
    if (-not (Test-Path $target)) { throw "The backup place $target cannot be reached. Is the disk connected?" }
    try { $lock = [IO.File]::Open((Join-Path $target '.lock'), 'OpenOrCreate', 'ReadWrite', 'None') } catch { throw 'Another backup is still running.' }

    Set-PgEnvironment $server.Settings.ConnectionStrings.Default
    $name = 'pharmacy-{0:yyyyMMdd-HHmmss}' -f $started
    Get-ChildItem $target -Directory -Filter '*.partial' | Remove-Item -Recurse -Force # of an interrupted run
    $partial = Join-Path $target "$name.partial"
    New-Item -ItemType Directory $partial | Out-Null

    # 1. Database. psql keeps a snapshot open, so the counted rows are exactly the rows in the dump while people go on selling.
    $info = New-Object Diagnostics.ProcessStartInfo (Join-Path $server.pgBin 'psql.exe'), '-X -A -t -q -v ON_ERROR_STOP=1'
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $snapshot = [Diagnostics.Process]::Start($info)
    $snapshot.StandardInput.WriteLine('BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY; SELECT pg_export_snapshot();')
    $id = $snapshot.StandardOutput.ReadLine()
    if (-not $id) { throw "The database $env:PGDATABASE cannot be reached at ${env:PGHOST}:$env:PGPORT." }
    $dump = Join-Path $partial 'database.dump'
    Invoke-Program (Join-Path $server.pgBin 'pg_dump.exe') @('--format=custom', "--snapshot=$id", "--file=$dump") | Out-Null
    $snapshot.StandardInput.WriteLine($FiguresSql)
    $snapshot.StandardInput.WriteLine('\echo ids')
    $snapshot.StandardInput.WriteLine("SELECT replace(file_id::text, '-', '') FROM prescriptions.prescription_attachments WHERE file_deleted_at IS NULL;")
    $snapshot.StandardInput.Close()
    $lines = @($snapshot.StandardOutput.ReadToEnd() -split "`r?`n" | Where-Object { $_ })
    $snapshot.WaitForExit()
    if ($snapshot.ExitCode -ne 0) { throw 'The rows of the database could not be counted.' }
    $split = [array]::IndexOf($lines, 'ids')
    $figures = @($lines[0..($split - 1)])
    $known = @($lines | Select-Object -Skip ($split + 1))
    Invoke-Program (Join-Path $server.pgBin 'pg_restore.exe') @('--list', $dump) | Out-Null # the dump can be read

    # 2. Files, after the database: every file the dump knows is there by now.
    $store = Join-Path $target 'files'
    New-Item -ItemType Directory $store -Force | Out-Null
    $present = @{}
    $list = New-Object Collections.Generic.List[string]
    foreach ($file in @(Get-ChildItem $server.FilesPath -Recurse -File)) {
        $copy = Join-Path $store "$($file.Name.Substring(0, 2))\$($file.Name)"
        if (-not (Test-Path $copy) -or (Get-Item $copy).Length -ne $file.Length) {
            New-Item -ItemType Directory (Split-Path $copy) -Force | Out-Null
            Copy-Item $file.FullName "$copy.new"
            Move-Item "$copy.new" $copy -Force
        }
        $present[$file.Name] = $true
        $list.Add("$($file.Name),$($file.Length)")
    }
    Write-Utf8 (Join-Path $partial 'files.csv') ($list -join "`n")
    $missing = @($known | Where-Object { -not $present[$_] })

    # 3. Complete: only now it gets its final name.
    $manifest = [ordered]@{
        createdAt = $started.ToUniversalTime().ToString('o'); database = $env:PGDATABASE; version = "$(Get-Content (Join-Path $Root 'config\current.txt'))".Trim()
        sha256 = (Get-FileHash $dump -Algorithm SHA256).Hash; files = $list.Count; missingFiles = $missing; figures = $figures
    }
    Write-Utf8 (Join-Path $partial 'backup.json') ($manifest | ConvertTo-Json)
    Rename-Item $partial $name
    $partial = $null

    # 4. Retention. The newest backup always stays; names are times, so they sort.
    $day = ''
    $kept = @()
    foreach ($folder in @(Get-ChildItem $target -Directory -Filter 'pharmacy-????????-??????' | Sort-Object Name -Descending)) {
        $time = [datetime]::ParseExact($folder.Name.Substring(9), 'yyyyMMdd-HHmmss', $null)
        $isLastOfDay = $folder.Name.Substring(9, 8) -ne $day
        $day = $folder.Name.Substring(9, 8)
        if ($time -ge $started.AddHours(-$server.keepAllHours) -or ($isLastOfDay -and $time -ge $started.AddDays(-$server.keepDays))) { $kept += $folder }
        else { Remove-Item $folder.FullName -Recurse -Force }
    }
    $needed = @{}
    foreach ($folder in $kept) { foreach ($line in [IO.File]::ReadAllLines((Join-Path $folder.FullName 'files.csv'))) { $needed[$line.Split(',')[0]] = $true } }
    Get-ChildItem $store -Recurse -File | Where-Object { -not $needed[$_.Name] } | Remove-Item -Force

    if ($missing.Count -gt 0) { throw "Backup $name is complete, but $($missing.Count) uploaded file(s) that the database knows are not in $($server.FilesPath). First: $($missing[0])" }
    $size = [math]::Round((Get-Item (Join-Path $target "$name\database.dump")).Length / 1MB, 1)
    Write-ServerLog $Root ("Backup $name complete: database $size MB, $($list.Count) files, {0:n0} seconds" -f ((Get-Date) - $started).TotalSeconds)
}
catch {
    Write-ServerLog $Root "BACKUP FAILED: $($_.Exception.Message)" -Failure
    if ($snapshot -and -not $snapshot.HasExited) { $snapshot.Kill() }
    if ($partial -and (Test-Path $partial)) { Remove-Item $partial -Recurse -Force }
    exit 1
}
finally {
    if ($lock) { $lock.Dispose() }
    $env:PGPASSWORD = $null
}

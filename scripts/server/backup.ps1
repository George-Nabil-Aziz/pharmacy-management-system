<#
.SYNOPSIS
  Backs up the database and the uploaded files together. The scheduled task "Pharmacy backup" runs it.

.DESCRIPTION
  <backupPath>\pharmacy-<time>\database.dump   pg_dump, custom format
  <backupPath>\pharmacy-<time>\files.csv       the uploaded files that belong to this backup: name, size, SHA-256
  <backupPath>\pharmacy-<time>\backup.json     rows of every table, totals and checksums; restore.ps1 compares them
  <backupPath>\files                           the uploaded files themselves. A file never changes, so each is copied once.
                                               Every run compares a 61st part of the copies with their SHA-256, so with a
                                               backup every 10 minutes each copy is checked after about 10 hours of work.
                                               A damaged copy is made again.
                                               Copy this folder too when you copy a backup to another place.

  A backup is complete when its folder has no ".partial" at the end. On a failure the script writes the reason to
  logs\server.log and to the Windows event log (source "Pharmacy"). Every result also goes into the table platform.backup_runs,
  which the owner sees on the page "State of the system". When only that fails, the backup still counts.
  Exit codes: 0 complete; 1 no backup was made; 2 complete, but the server itself has lost or damaged an uploaded file.

  Retention, only after a complete backup: every backup of the last keepAllHours, the last one of each day for keepDays, and
  always the newest 10, whatever the clock says (config\server.json).

  The backups contain health data and are not encrypted by this script: use an encrypted disk (BitLocker).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\backup.ps1
#>
param([string]$Root = 'C:\Pharmacy', [int]$WaitMinutes = 5)
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-FullPath $Root

# The owner sees this. Rows older than 90 days are removed. The version before has no such table, and a database that is down takes no rows.
function Save-Run([string]$Status, [string]$Label, [string]$Size, [string]$Problem) {
    function Quote([string]$Text) { if ($Text) { return "'" + $Text.Replace("'", "''").Replace([string][char]0, '') + "'" } else { return 'NULL' } }
    try {
        Set-PgEnvironment $server.Settings.ConnectionStrings.Default
        Invoke-Sql $server.pgBin @"
INSERT INTO platform.backup_runs (started_at, status, label, size_bytes, every_minutes, problem)
VALUES ('$($started.ToUniversalTime().ToString('o'))', '$Status', $(Quote $Label), $(if ($Size) { $Size } else { 'NULL' }), $([int]$server.backupEveryMinutes), $(Quote ($Problem -replace '\s+', ' ')));
DELETE FROM platform.backup_runs WHERE started_at < now() - interval '90 days';
"@ | Out-Null
    }
    catch { Write-ServerLog $Root "The result of the backup could not be stored in the database, so the application does not show it: $($_.Exception.Message)" }
}

$server = $null
$started = Get-Date
$lock = $null
$snapshot = $null
$partial = $null
$name = $null
try {
    $server = Get-Server $Root
    $target = $server.backupPath
    if (-not (Test-Path -LiteralPath $target)) { throw "The backup place $target cannot be reached. Is the disk connected?" }
    Assert-PgTools $server.pgBin
    $lock = Get-Lock (Join-Path $target '.lock') $WaitMinutes 'Another backup or restore is still running.'
    $started = Get-Date

    Set-PgEnvironment $server.Settings.ConnectionStrings.Default
    $folderName = 'pharmacy-{0:yyyyMMdd-HHmmss}' -f $started
    Get-ChildItem -LiteralPath $target -Directory -Filter 'pharmacy-*.partial' | Remove-Item -Recurse -Force # of an interrupted run
    $partial = Join-Path $target "$folderName.partial"
    New-Item -ItemType Directory $partial | Out-Null

    # 1. Database. psql keeps a snapshot open, so the counted rows are exactly the rows in the dump while people go on selling.
    $info = New-Object Diagnostics.ProcessStartInfo (Join-Path $server.pgBin 'psql.exe'), '-X -w -A -t -q -v ON_ERROR_STOP=1'
    $info.UseShellExecute = $false
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $snapshot = [Diagnostics.Process]::Start($info)
    $messages = $snapshot.StandardError.ReadToEndAsync()
    $snapshot.StandardInput.WriteLine('SET idle_in_transaction_session_timeout = 0;')
    $snapshot.StandardInput.WriteLine('BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;')
    $snapshot.StandardInput.WriteLine('SELECT pg_export_snapshot();')
    $answer = $snapshot.StandardOutput.ReadLineAsync()
    if (-not $answer.Wait(60000)) { throw 'The database did not answer within a minute.' }
    if (-not $answer.Result) { throw "The database $env:PGDATABASE cannot be read at ${env:PGHOST}:${env:PGPORT}: $($messages.Result.Trim())" }
    $dump = Join-Path $partial 'database.dump'
    Invoke-Program (Join-Path $server.pgBin 'pg_dump.exe') @('--no-password', '--format=custom', '--lock-wait-timeout=60s', "--snapshot=$($answer.Result)", "--file=$dump") | Out-Null
    $snapshot.StandardInput.WriteLine($FiguresSql)
    $snapshot.StandardInput.WriteLine('\echo files')
    # Every table that names an uploaded file. A forgotten one makes BackupCoverageTests fail. Not platform.file_exports: those files are made again on request.
    $row = "replace(file_id::text, '-', '') || ',' || size_bytes || ',' || sha256"
    $snapshot.StandardInput.WriteLine("SELECT $row FROM prescriptions.prescription_attachments WHERE file_deleted_at IS NULL UNION SELECT $row FROM finance.expense_attachments ORDER BY 1;")
    $snapshot.StandardInput.Close()
    $lines = @($snapshot.StandardOutput.ReadToEnd() -split "`r?`n" | Where-Object { $_ })
    $snapshot.WaitForExit()
    if ($snapshot.ExitCode -ne 0) { throw "The rows of the database could not be counted: $($messages.Result.Trim())" }
    $split = [array]::IndexOf($lines, 'files')
    if ($split -lt 1) { throw 'The rows of the database could not be counted.' }
    $figures = @($lines[0..($split - 1)])
    $known = @($lines | Select-Object -Skip ($split + 1))
    Invoke-Program (Join-Path $server.pgBin 'pg_restore.exe') @('--list', $dump) | Out-Null # the dump can be read

    # 2. Files that the dump knows. The application stores a file before the row, so all of them are there by now.
    $store = Join-Path $target 'files'
    $lost = @()
    $damaged = @()
    $list = @()
    $turn = [math]::Floor($started.ToUniversalTime().Ticks / [TimeSpan]::TicksPerMinute / 10) % 61 # a prime, so every part gets its turn also with another interval
    foreach ($line in $known) {
        $file, $size, $hash = $line.Split(',')
        $copy = Join-Path $store "$($file.Substring(0, 2))\$file"
        $source = Join-Path $server.FilesPath "$($file.Substring(0, 2))\$file"
        $isLost = -not (Test-Path -LiteralPath $source)
        if ($isLost) { $lost += $file }
        $isGood = (Test-Path -LiteralPath $copy) -and (Get-Item -LiteralPath $copy).Length -eq [long]$size
        if ($isGood -and [Convert]::ToInt32($hash.Substring(0, 4), 16) % 61 -eq $turn) {
            try { $isGood = (Get-FileHash -LiteralPath $copy -Algorithm SHA256).Hash -eq $hash } catch { $isGood = $false } # a disk that cannot read it
            if (-not $isGood) { $damaged += $file }
        }
        if (-not $isGood) {
            if ($isLost) { continue }
            New-Item -ItemType Directory (Split-Path $copy) -Force | Out-Null
            Copy-Item -LiteralPath $source "$copy.new" -Force
            if ((Get-FileHash -LiteralPath "$copy.new" -Algorithm SHA256).Hash -ne $hash) { Remove-Item -LiteralPath "$copy.new"; $lost += $file; continue }
            Move-Item -LiteralPath "$copy.new" $copy -Force
        }
        $list += $line
    }
    $csv = Join-Path $partial 'files.csv'
    Write-Utf8 $csv ($list -join "`n")

    # 3. Complete: only now it gets its final name.
    $manifest = [ordered]@{
        createdAt = $started.ToUniversalTime().ToString('o'); database = $env:PGDATABASE; version = Get-CurrentVersion $Root
        sha256 = (Get-FileHash -LiteralPath $dump -Algorithm SHA256).Hash; filesSha256 = (Get-FileHash -LiteralPath $csv -Algorithm SHA256).Hash
        files = $list.Count; lostFiles = $lost; figures = $figures
    }
    Write-Utf8 (Join-Path $partial 'backup.json') ($manifest | ConvertTo-Json)
    Rename-Item -LiteralPath $partial $folderName
    $name = $folderName
    $partial = $null

    # 4. Retention. Names are times, so they sort. The newest 10 stay in any case: after a wrong clock everything may look old.
    $day = ''
    $number = 0
    $kept = @()
    foreach ($folder in @(Get-ChildItem -LiteralPath $target -Directory | Where-Object { $_.Name -match '^pharmacy-\d{8}-\d{6}$' } | Sort-Object Name -Descending)) {
        $time = [datetime]::ParseExact($folder.Name.Substring(9), 'yyyyMMdd-HHmmss', [Globalization.CultureInfo]::InvariantCulture)
        $isLastOfDay = $folder.Name.Substring(9, 8) -ne $day
        $day = $folder.Name.Substring(9, 8)
        $number++
        if ($folder.Name -eq $name -or $number -le 10 -or $time -ge $started.AddHours(-$server.keepAllHours) -or ($isLastOfDay -and $time -ge $started.AddDays(-$server.keepDays))) { $kept += $folder }
        else { Remove-Item -LiteralPath $folder.FullName -Recurse -Force }
    }
    if (Test-Path -LiteralPath $store) {
        $needed = @{}
        foreach ($folder in $kept) { foreach ($line in [IO.File]::ReadAllLines((Join-Path $folder.FullName 'files.csv'))) { $needed[$line.Split(',')[0]] = $true } } # a list that cannot be read stops here, and nothing is deleted
        Get-ChildItem -LiteralPath $store -Recurse -File | Where-Object { -not $needed[$_.Name] } | Remove-Item -Force
    }

    $size = [math]::Round((Get-Item -LiteralPath (Join-Path $target "$name\database.dump")).Length / 1MB, 1)
    Write-ServerLog $Root ("Backup $name complete: database $size MB, $($list.Count) files, {0:n0} seconds" -f ((Get-Date) - $started).TotalSeconds)
    $problems = @()
    if ($damaged.Count -gt 0) { $problems += "$($damaged.Count) file(s) on the backup disk were damaged and copied again." }
    if ($lost.Count -gt 0) { $problems += "$($lost.Count) uploaded file(s) are missing or damaged on the server." }
    Save-Run 'Succeeded' $name (Get-Item -LiteralPath (Join-Path $target "$name\database.dump")).Length ($problems -join ' ')
    if ($damaged.Count -gt 0) { Write-ServerLog $Root "$($damaged.Count) file(s) on the backup disk were damaged. First: $($damaged[0]). Each was copied again if the server still has it. See `"Damaged copy`" in the runbook." -Failure }
    if ($lost.Count -gt 0) {
        Write-ServerLog $Root "Backup $name is complete, but $($lost.Count) uploaded file(s) are missing or damaged in $($server.FilesPath). First: $($lost[0]). See `"Lost file`" in the runbook." -Failure
        exit 2
    }
}
catch {
    $reason = $_.Exception.Message
    if ($name) { Write-ServerLog $Root "Backup $name is complete, but old backups could not be tidied up: $reason" -Failure }
    else { Write-ServerLog $Root "BACKUP FAILED: $reason" -Failure }
    if ($snapshot -and -not $snapshot.HasExited) { $snapshot.Kill() }
    if ($server) {
        if ($name) { Save-Run 'Succeeded' $name (Get-Item -LiteralPath (Join-Path $target "$name\database.dump")).Length "Old backups could not be tidied up: $reason" }
        else { Save-Run 'Failed' '' '' $reason }
    }
    if ($partial -and (Test-Path -LiteralPath $partial)) { Remove-Item -LiteralPath $partial -Recurse -Force -ErrorAction SilentlyContinue }
    exit $(if ($name) { 2 } else { 1 })
}
finally {
    if ($lock) { $lock.Dispose() }
    Clear-PgEnvironment
}

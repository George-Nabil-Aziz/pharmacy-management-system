<#
.SYNOPSIS
  Rehearses the whole life of a server with a real release: install, sell, back up while selling, restore, compare every row,
  refuse what must be refused, update, fail, go back, and go live with restored data. Writes the evidence as a Markdown page.

.DESCRIPTION
  It changes nothing on the computer (install.ps1 -NoServices) and removes its databases (ops_rehearsal*), its login and its
  folder at the end. Needs two releases made by publish.ps1 and the PostgreSQL of tools/db-local, or another one.
  Without -PgBin, psql, pg_dump and pg_restore are stand-ins, and the page says that the real tools are not proved.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\server\tests\rehearse.ps1 -Package D:\r\pharmacy-1.0.0.zip -NextPackage D:\r\pharmacy-1.0.1.zip -Work D:\r -PgBin 'C:\Program Files\PostgreSQL\17\bin' -Evidence docs\operations\RESTORE-PROOF.md
#>
param(
    [Parameter(Mandatory)][string]$Package, [Parameter(Mandatory)][string]$NextPackage, [Parameter(Mandatory)][string]$Work, [Parameter(Mandatory)][string]$Evidence,
    [string]$PgBin, [int]$DatabasePort = 5434, [string]$DatabaseAdministrator = 'pms_owner', [string]$DatabasePassword = 'pms_dev_password', [int]$ApiPort = 5480
)
. (Join-Path $PSScriptRoot '..\common.ps1')
$Package = Get-FullPath $Package; $NextPackage = Get-FullPath $NextPackage; $Evidence = Get-FullPath $Evidence
$name = 'ops_rehearsal'
$work = Join-Path (Get-FullPath $Work) 'rehearsal server'
$root = "$work\Pharmacy"; $backups = "$work\Backup"
$realTools = [bool]$PgBin
$url = "postgres://${DatabaseAdministrator}:$DatabasePassword@127.0.0.1:$DatabasePort"
$page = New-Object Text.StringBuilder
$failed = 0

function Add-Line([string]$Text) { $page.AppendLine($Text) | Out-Null; Write-Host $Text }
function Hide([string]$Text) { return $Text.Replace($work, '<server>').Replace($work.Replace('\', '\\'), '<server>').Replace((Split-Path $Package), '<releases>') }

# Runs a script of the server and writes the command, its last lines and its exit code to the page.
function Rehearse([string]$What, [int]$Expected, [string]$Script, [string[]]$Arguments, [int]$Lines = 4) {
    $ErrorActionPreference = 'Continue'
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $output = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File $Script @Arguments 2>&1 | ForEach-Object { "$_" } | Where-Object { $_ })
    $code = $LASTEXITCODE
    if ($code -ne $Expected) { $script:failed++; $Lines = 50 }
    Add-Line "| $What | $code$(if ($code -ne $Expected) { " (EXPECTED $Expected)" }) | $([math]::Round($watch.Elapsed.TotalSeconds)) s | $((Hide (($output | Select-Object -Last $Lines) -join '<br>')).Replace('|', '\|')) |"
}
function Fact([string]$What, [bool]$Holds, [string]$Detail) { if (-not $Holds) { $script:failed++ }; Add-Line "| $What | $(if ($Holds) { 'yes' } else { 'NO' }) | | $Detail |" }
function Start-Table([string]$Title) { Add-Line "`r`n## $Title`r`n"; Add-Line '| Step | Exit code | Time | Last lines of the output |'; Add-Line '|---|---|---|---|' }
function Invoke-Admin([string]$Sql, [string]$Database = 'postgres') {
    $env:PGHOST = '127.0.0.1'; $env:PGPORT = "$DatabasePort"; $env:PGUSER = $DatabaseAdministrator; $env:PGPASSWORD = $DatabasePassword
    Set-PgDefaults
    try { return Invoke-Sql $PgBin $Sql $Database } finally { Clear-PgEnvironment }
}
function Get-NewestBackup { return @(Get-ChildItem -LiteralPath $backups -Directory | Where-Object { $_.Name -match '^pharmacy-\d{8}-\d{6}$' } | Sort-Object Name)[-1].FullName }
function Restore([string]$What, [int]$Expected, [string]$Backup, [string]$Database, [string]$Files, [switch]$GoLive, [int]$Lines = 1) {
    $arguments = @('-Root', $root, '-Backup', $Backup, '-Database', $Database, '-FilesPath', $Files)
    if ($GoLive) { $arguments += '-GoLive' }
    Rehearse $What $Expected "$root\scripts\restore.ps1" $arguments $Lines
}

try {
    if (Test-Path -LiteralPath $work) { throw "$work exists." }
    New-Item -ItemType Directory $work | Out-Null
    if (-not $PgBin) { $PgBin = "$work\tools"; & (Join-Path $PSScriptRoot 'test-tools.ps1') -Into $PgBin }
    $env:STANDIN_ADMIN = "$url/postgres"
    $env:STANDIN_HOST = "$root\releases\1.0.0\Pharmacy.Host.exe"
    Copy-Item (Join-Path $PSScriptRoot '..\..\..\tools\provision.sample.json') "$work\definition.json"
    $computer = Get-CimInstance Win32_ComputerSystem; $processor = @(Get-CimInstance Win32_Processor)[0]
    $versions = Invoke-Admin 'SHOW server_version;'
    Add-Line "- Date: $(Get-Date -Format 'yyyy-MM-dd HH:mm')"
    Add-Line "- Computer: development computer, $((Get-CimInstance Win32_OperatingSystem).Caption), $($processor.Name.Trim()), $($computer.NumberOfLogicalProcessors) logical processors, $([math]::Round($computer.TotalPhysicalMemory / 1GB)) GB. Other programs were running."
    Add-Line "- PostgreSQL server: $versions"
    Add-Line "- psql, pg_dump, pg_restore: $(if ($realTools) { (Invoke-Program "$PgBin\pg_dump.exe" @('--version')) } else { '**stand-ins, not the real programs**' })"

    Start-Table 'Install and fill'
    $env:PGPASSWORD = $DatabasePassword
    try { Rehearse 'install.ps1 -NoServices with the real release' 0 (Join-Path $PSScriptRoot '..\install.ps1') @('-Package', $Package, '-Definition', "$work\definition.json", '-Address', 'pharmacy.test', '-BackupPath', $backups, '-PgBin', $PgBin, '-Root', $root, '-DatabasePort', $DatabasePort, '-DatabaseAdministrator', $DatabaseAdministrator, '-Database', $name, '-ApiPort', $ApiPort, '-NoServices') }
    finally { $env:PGPASSWORD = $null }
    if ($failed) { throw 'The installation failed.' }

    # Data comes in through the API while the first backup is made.
    $filling = Start-Process node -ArgumentList "`"$(Join-Path $PSScriptRoot 'sample-data.mjs')`" http://127.0.0.1:$ApiPort `"$work\definition.json`" 60 150 5" -WindowStyle Hidden -PassThru -RedirectStandardOutput "$work\filling.txt" -RedirectStandardError "$work\filling-errors.txt"
    $filling.Handle | Out-Null # otherwise ExitCode is empty
    while ([int]"$(Invoke-Admin 'SELECT count(*) FROM sales.sales;' $name)" -lt 20 -and -not $filling.HasExited) { Start-Sleep -Milliseconds 300 }
    Rehearse 'backup.ps1 while sales are being made' 0 "$root\scripts\backup.ps1" @('-Root', $root)
    $busy = Get-NewestBackup
    $stillSelling = -not $filling.HasExited
    $filling.WaitForExit()
    Fact 'Sales went on during the backup' $stillSelling ''
    if ($filling.ExitCode -ne 0) { throw "The data could not be entered: $(Get-Content "$work\filling-errors.txt" -Raw)" }
    Fact 'Data entered through the API' $true "$(Get-Content "$work\filling.txt" -Raw)".Trim()

    Start-Table 'Restore'
    Restore 'restore.ps1 of the backup made while selling' 0 $busy "${name}_busy" "$work\files busy" -Lines 12
    Stop-Api (Get-Server $root) # so that nothing changes between the backup and the comparison
    Rehearse 'backup.ps1 with the application stopped' 0 "$root\scripts\backup.ps1" @('-Root', $root)
    $quiet = Get-NewestBackup
    Restore 'restore.ps1 into a new database and folder' 0 $quiet "${name}_quiet" "$work\files quiet" -Lines 12
    $comparison = & node (Join-Path $PSScriptRoot 'compare-databases.mjs') $url $name "${name}_quiet" (Split-Path $quiet -Leaf)
    Fact 'Every row of every table is equal (table below), but the row about this backup itself' ($LASTEXITCODE -eq 0) ''
    $digest = { param($folder) @(Get-ChildItem -LiteralPath $folder -Recurse -File | Sort-Object Name | ForEach-Object { "$($_.Name) $((Get-FileHash -LiteralPath $_.FullName).Hash)" }) }
    $original = & $digest "$root\files"; $copied = & $digest "$work\files quiet"
    Fact 'Every uploaded file is equal (SHA-256)' ($original.Count -gt 0 -and ($original -join "`n") -eq ($copied -join "`n")) "$($original.Count) files"

    Start-Table 'What must be refused'
    Restore 'Restore into an existing database' 1 $quiet $name "$work\files x"
    Restore 'Restore into a folder with files' 1 $quiet "${name}_x" "$root\files"
    $bad = "$work\bad"; New-Item -ItemType Directory $bad | Out-Null
    Copy-Item -LiteralPath $quiet, "$backups\files" $bad -Recurse
    $copy = Join-Path $bad (Split-Path $quiet -Leaf)
    $bytes = [IO.File]::ReadAllBytes("$copy\database.dump"); $bytes[$bytes.Length / 2] = $bytes[$bytes.Length / 2] -bxor 1; [IO.File]::WriteAllBytes("$copy\database.dump", $bytes)
    Restore 'One changed bit in the dump' 1 $copy "${name}_x" "$work\files x"
    Copy-Item -LiteralPath "$quiet\database.dump" $copy -Force
    @(Get-ChildItem "$bad\files" -Recurse -File)[0] | Remove-Item
    Restore 'One uploaded file is missing in the backup' 1 $copy "${name}_x" "$work\files x"
    Rename-Item -LiteralPath $backups 'Backup away'
    Rehearse 'Backup place cannot be reached' 1 "$root\scripts\backup.ps1" @('-Root', $root) 1
    Rename-Item -LiteralPath "$work\Backup away" $backups
    Fact 'Nothing was created by the refused restores' (-not (Invoke-Admin "SELECT 1 FROM pg_database WHERE datname = '${name}_x';") -and -not (Test-Path -LiteralPath "$work\files x")) ''

    Start-Table 'Update, failure and way back'
    Start-Api (Get-Server $root) '1.0.0'
    Rehearse 'update.ps1 to the next release' 0 "$root\scripts\update.ps1" @('-Root', $root, '-Package', $NextPackage) 2
    Rehearse 'update.ps1 -BackTo the version before' 0 "$root\scripts\update.ps1" @('-Root', $root, '-BackTo', '1.0.0') 1
    # A real failed migration: the newest script looks new, but its tables exist.
    $migration = "$(Invoke-Admin 'SELECT name FROM public.schema_migrations ORDER BY applied_at DESC, name DESC LIMIT 1;' $name)"
    Invoke-Admin "DELETE FROM public.schema_migrations WHERE name = '$migration';" $name | Out-Null
    Remove-Item -LiteralPath "$root\releases\1.0.1" -Recurse -Force
    Rehearse "update.ps1 with a migration that fails ($migration)" 1 "$root\scripts\update.ps1" @('-Root', $root, '-Package', $NextPackage) 3
    Fact 'The version before runs and answers' ((Test-Api (Get-Server $root)) -and (Get-CurrentVersion $root) -eq '1.0.0') "version $(Get-CurrentVersion $root)"
    Invoke-Admin "INSERT INTO public.schema_migrations (name) VALUES ('$migration');" $name | Out-Null

    Start-Table 'Go live with restored data'
    Restore 'restore.ps1 -GoLive' 0 $quiet "${name}_live" "$root\files live" -GoLive
    $owner = (Read-Json "$work\definition.json").owner
    $address = "http://127.0.0.1:$ApiPort/api/v1"
    $login = Invoke-RestMethod "$address/auth/login" -Method Post -ContentType 'application/json' -Headers @{ 'X-Requested-With' = 'XMLHttpRequest' } -Body (@{ email = $owner.email; password = "$($owner.temporaryPassword)-x" } | ConvertTo-Json)
    $headers = @{ Authorization = "Bearer $($login.accessToken)"; 'X-Requested-With' = 'XMLHttpRequest' }
    $branch = (Invoke-RestMethod "$address/auth/me" -Headers $headers).branches[0].id
    $prescription = "$(Invoke-Admin 'SELECT prescription_id || chr(124) || id || chr(124) || sha256 FROM prescriptions.prescription_attachments LIMIT 1;' "${name}_live")".Split('|')
    Invoke-WebRequest "$address/branches/$branch/prescriptions/$($prescription[0])/attachments/$($prescription[1])/content" -Headers $headers -UseBasicParsing -OutFile "$work\opened.jpg"
    Fact 'The owner signs in and opens the picture of a prescription' ((Get-FileHash -LiteralPath "$work\opened.jpg").Hash -eq $prescription[2]) 'its SHA-256 is the one of the upload'
    $user = $owner.email
    Rehearse 'reset-owner-password.ps1 for somebody who is no owner' 1 "$root\scripts\reset-owner-password.ps1" @('-Root', $root, '-Email', 'nobody@pharmacy.local') 1
    $reset = @(& powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$root\scripts\reset-owner-password.ps1" -Root $root -Email $user)
    $temporary = (@($reset | Where-Object { $_ -like 'Temporary password: *' })[0] -split ': ')[1]
    $login = Invoke-RestMethod "$address/auth/login" -Method Post -ContentType 'application/json' -Headers @{ 'X-Requested-With' = 'XMLHttpRequest' } -Body (@{ email = $user; password = $temporary } | ConvertTo-Json)
    Fact 'reset-owner-password.ps1 gives the owner a password that works and must be changed' ($login.restriction -eq 'PasswordChangeRequired') ''
    Rehearse 'status.ps1 (the disk of this computer is nearly full, so it reports that)' $(if ((New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($root))).AvailableFreeSpace / (New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($root))).TotalSize -lt 0.2) { 1 } else { 0 }) "$root\scripts\status.ps1" @('-Root', $root) 1

    Add-Line "`r`n## Every table, original and restored`r`n"
    $comparison | ForEach-Object { Add-Line $_ }
}
catch { $failed++; Add-Line "`r`nSTOPPED: $(Hide $_.Exception.Message)" }
finally {
    if ($filling -and -not $filling.HasExited) { $filling.Kill() }
    if (Test-Path -LiteralPath "$root\config\server.json") { Stop-Api (Get-Server $root) }
    foreach ($database in $name, "${name}_busy", "${name}_quiet", "${name}_live", "${name}_x") { Invoke-Admin "DROP DATABASE IF EXISTS $database WITH (FORCE);" | Out-Null }
    Invoke-Admin "DROP ROLE IF EXISTS $name;" | Out-Null
    $env:STANDIN_ADMIN = $null; $env:STANDIN_HOST = $null
    Remove-Item -LiteralPath $work -Recurse -Force
}

$status = if ($failed) { "**FAILED: $failed step(s).**" }
elseif ($realTools) { '**Proved with the real PostgreSQL tools on a development computer.** It must be repeated on the server of the pharmacy (GO-LIVE-CHECKLIST.md).' }
else { "**NOT YET A PROOF OF THE RESTORE.** The real ``psql``, ``pg_dump`` and ``pg_restore`` were not available on this computer, so stand-ins took their place (``scripts/server/tests/stand-in.mjs``). What this run proves is the logic of the scripts with the real application, a real PostgreSQL server and real rows. What it does not prove is that a dump made by ``pg_dump`` can be restored by ``pg_restore``. Run it again with ``-PgBin``; the command is in ``scripts/server/tests/rehearse.ps1``." }
$intro = "# Proof of backup and restore`r`n`r`n$status`r`n`r`nThis page is written by ``scripts/server/tests/rehearse.ps1`` from the output of the run; do not edit it. How to restore: [RUNBOOK.md](RUNBOOK.md).`r`n`r`n"
Write-Utf8 $Evidence ($intro + $page.ToString())
Write-Host "$failed failed. Evidence: $Evidence"
exit $(if ($failed) { 1 } else { 0 })

<#
.SYNOPSIS
  Checks the server and lists every problem. The scheduled task "Pharmacy check" runs it every hour.

.DESCRIPTION
  Problems go to logs\server.log and to the Windows event log (source "Pharmacy"), and the script ends with code 1.
  What to do about each of them is in docs/operations/RUNBOOK.md. It sends nothing to anybody: a person must look.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\status.ps1
#>
param([string]$Root = 'C:\Pharmacy')
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-FullPath $Root

$problems = New-Object Collections.Generic.List[string]
try {
    $server = Get-Server $Root
    Write-Host "Version $(Get-CurrentVersion $Root)"
    if (-not $server.noServices) {
        foreach ($service in $ApiService, $WebService) { if ("$((Get-Service $service -ErrorAction SilentlyContinue).Status)" -ne 'Running') { $problems.Add("The service $service does not run.") } }
        foreach ($task in 'Pharmacy backup', 'Pharmacy check') { if ("$((Get-ScheduledTask $task -ErrorAction SilentlyContinue).State)" -notin 'Ready', 'Running') { $problems.Add("The scheduled task $task is missing or switched off.") } }
    }
    $waiting = @(Get-ChangedSettings $server)
    if ($waiting.Count -gt 0) { $problems.Add("Settings were changed, but the application does not use them yet: $($waiting -join ', '). Run apply-settings.ps1.") }
    if (-not (Test-Api $server)) { $problems.Add("The application does not answer at $($server.Address)/health/live.") }

    # Backup: the newest complete one, whatever the task says
    if (-not (Test-Path -LiteralPath $server.backupPath)) { $problems.Add("The backup place $($server.backupPath) cannot be reached.") }
    else {
        $last = @(Get-ChildItem -LiteralPath $server.backupPath -Directory | Where-Object { $_.Name -match '^pharmacy-\d{8}-\d{6}$' } | Sort-Object Name)[-1]
        if (-not $last) { $problems.Add("There is no backup in $($server.backupPath).") }
        else {
            $age = (Get-Date) - [datetime]::ParseExact($last.Name.Substring(9), 'yyyyMMdd-HHmmss', [Globalization.CultureInfo]::InvariantCulture)
            Write-Host ('Newest backup {0}, {1:n0} minutes old' -f $last.Name, $age.TotalMinutes)
            if ($age.TotalMinutes -gt 2 * $server.backupEveryMinutes + 5) { $problems.Add(('The newest backup is {0:n0} minutes old. One is made every {1} minutes.' -f $age.TotalMinutes, $server.backupEveryMinutes)) }
        }
    }

    $disks = $Root, $server.backupPath | Where-Object { -not $_.StartsWith('\\') -and (Test-Path -LiteralPath $_) } | ForEach-Object { [IO.Path]::GetPathRoot($_) } | Select-Object -Unique # not known for a network folder
    foreach ($name in $disks) {
        $disk = New-Object IO.DriveInfo $name
        $free = 100 * $disk.AvailableFreeSpace / $disk.TotalSize
        if ($free -lt $server.minimumFreePercent) { $problems.Add(('The disk {0} has only {1:n0}% free space.' -f $disk.Name, $free)) }
    }

    $scanner = $server.Settings.MalwareScanner
    if ($scanner -and $scanner.Host) {
        $client = New-Object Net.Sockets.TcpClient
        try { if (-not $client.ConnectAsync($scanner.Host, $(if ($scanner.Port) { $scanner.Port } else { 3310 })).Wait(5000)) { throw 'no answer' } } catch { $problems.Add('The malware scanner does not answer. New pictures of prescriptions cannot be opened.') } finally { $client.Dispose() }
    }

    try {
        Assert-PgTools $server.pgBin
        Set-PgEnvironment $server.Settings.ConnectionStrings.Default
        # Jobs that failed or no longer start, stock that differs from its ledger, and e-mails that do not leave
        $mail = if ($server.Settings.Email -and $server.Settings.Email.SmtpHost) { 'true' } else { 'false' }
        Invoke-Sql $server.pgBin @"
SELECT 'The background job ' || name || ' failed: ' || left(replace(COALESCE(last_error, ''), E'\n', ' '), 200) FROM platform.job_runs WHERE last_status = 'Failed';
SELECT 'No background job ran for 15 minutes.' FROM platform.job_runs HAVING max(last_started_at) < now() - interval '15 minutes';
SELECT 'The stock check found ' || count(*) || ' difference(s) between balances and ledger.' FROM inventory.reconciliation_findings WHERE resolved_at IS NULL HAVING count(*) > 0;
SELECT 'The audit log failed its last check: ' || failure_reason || COALESCE(', first at entry ' || first_failing_sequence, '') || '.' FROM (SELECT DISTINCT ON (organization_id) * FROM platform.audit_chain_verifications WHERE result <> 'Running' ORDER BY organization_id, started_at DESC) v WHERE result = 'Failed';
SELECT count(*) || ' e-mail(s) have waited for more than an hour.' FROM platform.emails WHERE status = 'Queued' AND created_at < now() - interval '1 hour' AND $mail HAVING count(*) > 0;
"@ | Where-Object { $_ } | ForEach-Object { $problems.Add($_) }
    }
    catch { $problems.Add("The database cannot be checked: $($_.Exception.Message)") }

    # Errors in the log of the last hour. The log is one JSON object per line; lines without "@l" are ordinary information.
    $since = (Get-Date).ToUniversalTime().AddHours(-1).ToString('yyyy-MM-ddTHH:mm:ss', [Globalization.CultureInfo]::InvariantCulture)
    $errors = @(Get-ChildItem -Path (Join-Path $Root 'logs') -Filter 'api-*.log' | Where-Object { $_.LastWriteTime -gt (Get-Date).AddHours(-1) } | ForEach-Object {
        Select-String -LiteralPath $_.FullName -Pattern '"@l":"(Error|Fatal)"' | Where-Object { $_.Line -match '^\{"@t":"([^"]{19})' -and $Matches[1] -gt $since }
    })
    if ($errors.Count -gt 0) { $problems.Add("$($errors.Count) error(s) in the log of the application in the last hour. Newest in $($errors[-1].Path), line $($errors[-1].LineNumber).") }
    if (@($errors | Where-Object { $_.Line -like '*The audit log cannot be written*' }).Count -gt 0) { $problems.Add('The audit log cannot be written, so changes are refused.') }
}
catch { $problems.Add($_.Exception.Message) }
finally { Clear-PgEnvironment }

if ($problems.Count -eq 0) { Write-Host 'Everything is in order.' -ForegroundColor Green; exit 0 }
Write-ServerLog $Root ($problems -join ' | ') -Failure
exit 1

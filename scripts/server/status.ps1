<#
.SYNOPSIS
  Checks the server and lists every problem. The scheduled task "Pharmacy check" runs it every hour.

.DESCRIPTION
  Problems go to logs\server.log and to the Windows event log (source "Pharmacy"), and the script ends with code 1.
  What to do about each of them is in docs/operations/RUNBOOK.md.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\status.ps1
#>
param([string]$Root = 'C:\Pharmacy')
. (Join-Path $PSScriptRoot 'common.ps1')

$problems = New-Object Collections.Generic.List[string]
try {
    $server = Get-Server $Root
    if (-not $server.noServices) {
        foreach ($service in $ApiService, $WebService) { if ((Get-Service $service -ErrorAction SilentlyContinue).Status -ne 'Running') { $problems.Add("The service $service does not run.") } }
    }
    if (-not (Test-Api)) { $problems.Add("The application does not answer at $ApiAddress/health/live.") }

    # Backup: the newest complete one, whatever the task says
    $last = @(Get-ChildItem $server.backupPath -Directory -Filter 'pharmacy-????????-??????' -ErrorAction SilentlyContinue | Sort-Object Name)[-1]
    if (-not $last) { $problems.Add("There is no backup in $($server.backupPath).") }
    else {
        $age = (Get-Date) - [datetime]::ParseExact($last.Name.Substring(9), 'yyyyMMdd-HHmmss', $null)
        if ($age.TotalMinutes -gt 2 * $server.backupEveryMinutes + 5) { $problems.Add(('The newest backup is {0:n0} minutes old. One is made every {1} minutes.' -f $age.TotalMinutes, $server.backupEveryMinutes)) }
    }

    foreach ($path in $Root, $server.backupPath) {
        if (-not (Test-Path $path)) { continue }
        $disk = New-Object IO.DriveInfo ([IO.Path]::GetPathRoot($path))
        $free = 100 * $disk.AvailableFreeSpace / $disk.TotalSize
        if ($free -lt 20) { $problems.Add(('The disk {0} has only {1:n0}% free space.' -f $disk.Name, $free)) }
    }

    $scanner = $server.Settings.MalwareScanner
    if ($scanner -and $scanner.Host) {
        $client = New-Object Net.Sockets.TcpClient
        try { $client.Connect($scanner.Host, $(if ($scanner.Port) { $scanner.Port } else { 3310 })) } catch { $problems.Add('The malware scanner does not answer. New pictures of prescriptions cannot be opened.') } finally { $client.Dispose() }
    }

    try {
        Set-PgEnvironment $server.Settings.ConnectionStrings.Default
        # Jobs that failed or no longer start, stock that differs from its ledger, and e-mails that do not leave
        $mail = if ($server.Settings.Email -and $server.Settings.Email.SmtpHost) { 'true' } else { 'false' }
        Invoke-Sql $server.pgBin @"
SELECT 'The background job ' || name || ' failed: ' || left(replace(COALESCE(last_error, ''), E'\n', ' '), 200) FROM platform.job_runs WHERE last_status = 'Failed';
SELECT 'No background job ran for 15 minutes.' FROM platform.job_runs HAVING max(last_started_at) < now() - interval '15 minutes';
SELECT 'The stock check found ' || count(*) || ' difference(s) between balances and ledger.' FROM inventory.reconciliation_findings WHERE resolved_at IS NULL HAVING count(*) > 0;
SELECT count(*) || ' e-mail(s) have waited for more than an hour.' FROM platform.emails WHERE status = 'Queued' AND created_at < now() - interval '1 hour' AND $mail HAVING count(*) > 0;
"@ | Where-Object { $_ } | ForEach-Object { $problems.Add($_) }
    }
    catch { $problems.Add("The database does not answer: $($_.Exception.Message)") }

    # Errors in the log of the last hour. The log is one JSON object per line; lines without "@l" are ordinary information.
    $since = (Get-Date).ToUniversalTime().AddHours(-1).ToString('yyyy-MM-ddTHH:mm:ss')
    $errors = @(Get-ChildItem (Join-Path $Root 'logs') -Filter 'api-*.log' | Where-Object { $_.LastWriteTime -gt (Get-Date).AddHours(-1) } | ForEach-Object {
        Select-String -Path $_.FullName -Pattern '"@l":"(Error|Fatal)"' | Where-Object { $_.Line -match '^\{"@t":"([^"]{19})' -and $Matches[1] -gt $since }
    })
    if ($errors.Count -gt 0) { $problems.Add("$($errors.Count) error(s) in the log of the application in the last hour. Newest in $($errors[-1].Path), line $($errors[-1].LineNumber).") }
}
catch { $problems.Add($_.Exception.Message) }
finally { $env:PGPASSWORD = $null }

if ($problems.Count -eq 0) { Write-Host 'Everything is in order.' -ForegroundColor Green; exit 0 }
Write-ServerLog $Root ($problems -join ' | ') -Failure
exit 1

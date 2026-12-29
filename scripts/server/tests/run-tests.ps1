<#
.SYNOPSIS
  Regression test of the scripts in scripts/server, in about a minute, without changing the computer: no services, firewall,
  tasks or access rights. It needs a running PostgreSQL (tools/db-local) and `dotnet build`.

.DESCRIPTION
  By default psql, pg_dump and pg_restore are stand-ins (stand-in.mjs), because tools/db-local does not have them. They prove
  the logic of the scripts, not the real tools. With -PgBin the real ones are used.
  The application is a small stand-in too, except where the tables are created. A rehearsal with the real one:
  docs/operations/RESTORE-PROOF.md.
  Databases and logins are called ops_test_<number>. They and the working folder are removed at the end.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\server\tests\run-tests.ps1
.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\server\tests\run-tests.ps1 -PgBin 'C:\Program Files\PostgreSQL\17\bin'
#>
param(
    [int]$DatabasePort = 5434,
    [string]$DatabaseAdministrator = 'pms_owner',
    [string]$DatabasePassword = 'pms_dev_password', # of tools/db-local
    [string]$PgBin,
    [string]$Work = $env:TEMP
)
. (Join-Path $PSScriptRoot '..\common.ps1')
$scripts = Get-FullPath (Join-Path $PSScriptRoot '..')
$id = "ops_test_$(Get-Random -Minimum 100000 -Maximum 999999)"
$work = Join-Path (Get-FullPath $Work) "$id with spaces" # spaces in every path, on purpose
$root = Join-Path $work 'Pharmacy'
$backups = Join-Path $work 'Backup place'
$failed = 0
function Get-FreePort { $l = New-Object Net.Sockets.TcpListener ([Net.IPAddress]::Loopback), 0; $l.Start(); $l.LocalEndpoint.Port; $l.Stop() }
$ApiPort = Get-FreePort
$realTools = [bool]$PgBin
$realHost = Get-FullPath (Join-Path $scripts '..\..\src\Host\Pharmacy.Host\bin\Debug\net10.0\Pharmacy.Host.exe')
$watch = [Diagnostics.Stopwatch]::StartNew()

# Runs a script as a new process, as the scheduler does.
function Run([string]$Script, [string[]]$Arguments) {
    $ErrorActionPreference = 'Continue'
    $output = & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $scripts $Script) @Arguments 2>&1 | ForEach-Object { "$_" }
    $script:everything += $output
    return [pscustomobject]@{ Code = $LASTEXITCODE; Text = $output -join "`n" }
}
$everything = @()

function Check([string]$Name, [scriptblock]$Test) {
    try { & $Test; Write-Host ('{0,5:n0}s ok      {1}' -f $watch.Elapsed.TotalSeconds, $Name) }
    catch { $script:failed++; Write-Host ('{0,5:n0}s FAILED  {1}: {2}' -f $watch.Elapsed.TotalSeconds, $Name, $_.Exception.Message) -ForegroundColor Red }
}
function Assert([bool]$Condition, [string]$What) { if (-not $Condition) { throw $What } }
function AssertRun($Result, [int]$Code, [string]$Text) { if ($Result.Code -ne $Code -or $Result.Text -notlike "*$Text*") { throw "expected code $Code and '$Text', got code $($Result.Code): $($Result.Text)" } }

function Invoke-Admin([string]$Sql, [string]$Database = 'postgres') {
    $env:PGHOST = '127.0.0.1'; $env:PGPORT = "$DatabasePort"; $env:PGUSER = $DatabaseAdministrator; $env:PGPASSWORD = $DatabasePassword
    Set-PgDefaults
    try { return Invoke-Sql $PgBin $Sql $Database } finally { Clear-PgEnvironment }
}
function Get-LastRun { return "$(@(Invoke-Admin 'SELECT status, label, size_bytes, every_minutes, problem FROM platform.backup_runs ORDER BY started_at DESC LIMIT 1;' $id)[0])" }
function Get-Backups { return @(Get-ChildItem -LiteralPath $backups -Directory | Where-Object { $_.Name -match '^pharmacy-\d{8}-\d{6}$' } | Sort-Object Name) }
function New-Package([string]$Version, [string]$Marker) {
    $folder = Join-Path $work "build-$Version"
    New-Item -ItemType Directory "$folder\web", "$folder\scripts" | Out-Null
    Copy-Item "$work\host\Pharmacy.Host.exe" $folder
    Copy-Item "$scripts\*.ps1", "$scripts\Caddyfile" "$folder\scripts"
    Write-Utf8 "$folder\version.txt" $Version
    Write-Utf8 "$folder\web\index.html" $Version
    if ($Marker) { Write-Utf8 "$folder\$Marker" '' }
    $package = Join-Path $work "pharmacy-$Version.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($folder, $package)
    Write-Utf8 "$package.sha256" (Get-FileHash -LiteralPath $package).Hash
    return $package
}
function InstallArguments([string]$Package, [string]$Root = $root, [string]$Backup = $backups, [string]$Database = $id) {
    return @('-Package', $Package, '-Definition', "$work\definition.json", '-Address', 'pharmacy.test', '-BackupPath', $Backup, '-PgBin', $PgBin, '-Root', $Root, '-DatabasePort', $DatabasePort, '-DatabaseAdministrator', $DatabaseAdministrator, '-Database', $Database, '-ApiPort', $ApiPort)
}
function Install([string[]]$Arguments, [string]$Password = $DatabasePassword) {
    $env:PGPASSWORD = $Password
    try { return Run 'install.ps1' $Arguments } finally { $env:PGPASSWORD = $null }
}
function Set-Config([string]$File, [scriptblock]$Change) { $path = "$root\config\$File"; $json = Read-Json $path; & $Change $json; Write-Utf8 $path ($json | ConvertTo-Json -Depth 10) }
function Invoke-Replica([string]$Sql) { Invoke-Admin "SET session_replication_role = replica; $Sql" $id | Out-Null } # rows without the rows they belong to
function WebVersion { return Get-Content -LiteralPath "$root\web\index.html" -Raw }

try {
    New-Item -ItemType Directory $work | Out-Null
    if (-not $PgBin) { $PgBin = Join-Path $work 'tools'; & (Join-Path $PSScriptRoot 'test-tools.ps1') -Into $PgBin }
    & (Join-Path $PSScriptRoot 'test-tools.ps1') -Into "$work\host" -FakeHost
    $env:STANDIN_ADMIN = "postgres://${DatabaseAdministrator}:$DatabasePassword@127.0.0.1:$DatabasePort/postgres"
    $env:STANDIN_HOST = $realHost
    $ownerPassword = 'Change-Me-2026'
    Copy-Item (Join-Path $scripts '..\..\tools\provision.sample.json') "$work\definition.json"
    $first = New-Package '1.0.0'

    Check 'every script can be parsed by Windows PowerShell 5.1 and is ASCII' {
        foreach ($file in Get-ChildItem $scripts -Recurse -Filter '*.ps1') {
            $errors = $null
            [Management.Automation.Language.Parser]::ParseFile($file.FullName, [ref]$null, [ref]$errors) | Out-Null
            Assert ($errors.Count -eq 0) "$($file.Name): $errors"
            Assert ([IO.File]::ReadAllText($file.FullName) -notmatch '[^\x00-\x7F]') "$($file.Name) is not ASCII"
        }
    }
    Check 'install: a dry run lists the services, firewall and tasks and changes nothing' {
        $dry = Install ((InstallArguments $first -Backup '\\localhost\none\backup') + '-Caddy', "$work\definition.json", '-DryRun')
        AssertRun $dry 0 'Nothing was changed.'
        foreach ($text in 'would: create the service PharmacyApi', 'would: open port 443', 'would: register the task "Pharmacy backup"', "backup.ps1`" -Root `"$root`"") { Assert ($dry.Text.Contains($text)) "missing: $text in $($dry.Text)" }
        Assert (-not (Test-Path $root)) 'the folder was created'
        Assert (-not (Invoke-Admin "SELECT 1 FROM pg_roles WHERE rolname = '$id';")) 'the login was created'
    }
    Check 'install: refuses a wrong password, a damaged package and missing PostgreSQL tools, and leaves nothing' {
        if (-not $realTools) { AssertRun (Install ((InstallArguments $first) + '-NoServices') 'wrong') 1 'password authentication failed' }
        $damaged = "$work\pharmacy-0.9.9.zip"
        [IO.File]::WriteAllBytes($damaged, [IO.File]::ReadAllBytes($first)[0..5000])
        Copy-Item "$first.sha256" "$damaged.sha256"
        AssertRun (Install ((InstallArguments $damaged) + '-NoServices')) 1 'its checksum is wrong'
        $arguments = (InstallArguments $first) + '-NoServices'
        $arguments[[array]::IndexOf($arguments, '-PgBin') + 1] = $work
        AssertRun (Install $arguments) 1 'psql.exe is not in'
        Assert (-not (Test-Path $root)) 'the folder was created'
    }
    Check 'install: a failure half-way removes what was created' {
        AssertRun (Install ((InstallArguments (New-Package '0.9.0' 'start.fails')) + '-NoServices')) 1 'stopped again right after the start'
        Assert (-not (Invoke-Admin "SELECT 1 FROM pg_database WHERE datname = '$id' UNION ALL SELECT 1 FROM pg_roles WHERE rolname = '$id';")) 'database or login are still there'
        Assert (((Get-ChildItem $root).Name -join ',') -eq 'logs') 'only the logs may stay'
    }
    Check 'install: works in folders with spaces, and only once' {
        AssertRun (Install ((InstallArguments $first) + '-NoServices')) 0 'Version 1.0.0 installed'
        AssertRun (Install ((InstallArguments $first) + '-NoServices')) 1 'is not empty'
        AssertRun (Install ((InstallArguments $first "$work\second" "$work\second backup") + '-NoServices')) 1 'Another program uses port'
        $arguments = InstallArguments $first "$work\second" "$work\second backup"; $arguments[-1] = Get-FreePort
        AssertRun (Install ($arguments + '-NoServices')) 1 'exists already. Give another name'
        Assert (-not (Test-Path "$work\second")) 'the second folder was created'
    }

    $config = "$root\config\appsettings.Production.json"
    $released = "$root\releases\1.0.0\appsettings.Production.json"
    function Remove-Keys { Set-Config 'appsettings.Production.json' { param($s) $s.Auth.PSObject.Properties.Remove('MfaKey'); $s.PSObject.Properties.Remove('Encryption') } }
    function Test-Used { return (Get-FileHash -LiteralPath $config).Hash -eq (Get-FileHash -LiteralPath $released).Hash }
    Check 'keys: a new server has both, and an old one gets each once' {
        $before = Read-Json $config
        foreach ($key in $before.Auth.MfaKey, $before.Encryption.NationalIdKey) { Assert (Test-Key $key) 'install.ps1 wrote no key of 32 bytes' }
        Assert ($before.Auth.MfaKey -ne $before.Encryption.NationalIdKey) 'the two keys are the same'
        AssertRun (Run 'add-keys.ps1' @('-Root', $root)) 0 'the keys are there already'
        Assert ((Read-Json $config).Auth.MfaKey -eq $before.Auth.MfaKey) 'the key was replaced'
        Remove-Keys
        AssertRun (Run 'add-keys.ps1' @('-Root', $root)) 0 'Added: Auth:MfaKey, Encryption:NationalIdKey'
        $after = Read-Json $config
        foreach ($key in $after.Auth.MfaKey, $after.Encryption.NationalIdKey) { Assert (Test-Key $key) 'a key was not added' }
        Assert ($after.Auth.MfaKey -ne $before.Auth.MfaKey) 'no new key was made'
        Assert ((Test-Used) -and (Test-Api (Get-Server $root))) 'the running version does not have them'
        foreach ($s in $before, $after) { $s.Auth.PSObject.Properties.Remove('MfaKey'); $s.PSObject.Properties.Remove('Encryption') } # their place among the others does not matter
        Assert (($after | ConvertTo-Json -Depth 20) -eq ($before | ConvertTo-Json -Depth 20)) 'other settings were changed'
    }
    Check 'settings: a change is used only after apply-settings.ps1, and one that does not work is taken back' {
        AssertRun (Run 'apply-settings.ps1' @('-Root', $root)) 0 'Nothing to do'
        $old = (Read-Json $config).Encryption.NationalIdKey
        $new = New-Key
        Set-Config 'appsettings.Production.json' { param($s) $s.Encryption.NationalIdKey = $new; $s.Email.SmtpHost = 'mail.test'; $s.Email.SmtpPassword = 'mail-secret-77' }
        $names = 'Email:SmtpHost, Email:SmtpPassword, Encryption:NationalIdKey'
        AssertRun (Run 'status.ps1' @('-Root', $root)) 1 "the application does not use them yet: $names"
        $process = (Get-RehearsalProcess (Get-Server $root)).Id
        $applied = Run 'apply-settings.ps1' @('-Root', $root)
        AssertRun $applied 0 "uses the changed settings: $names"
        AssertRun $applied 0 'Encryption:NationalIdKey changes.'
        foreach ($secret in $old, $new, 'mail-secret-77') { Assert (-not $applied.Text.Contains($secret)) 'a secret was printed' }
        Assert ((Test-Used) -and (Read-Json $released).Encryption.NationalIdKey -eq $new) 'the running version does not have them'
        Assert ((Test-Api (Get-Server $root)) -and (Get-RehearsalProcess (Get-Server $root)).Id -ne $process) 'the application was not started again'
        Assert (@(Get-ChildItem "$root\config" -Filter '*.before-*.json' | Where-Object { (Read-Json $_.FullName).Encryption.NationalIdKey -eq $old }).Count -eq 1) 'the old key is gone'

        Set-Config 'appsettings.Production.json' { param($s) $s.Encryption.NationalIdKey = $new.Substring(0, 40) }
        AssertRun (Run 'apply-settings.ps1' @('-Root', $root)) 1 'Encryption:NationalIdKey is not a key'
        Write-Utf8 $config '{ "Auth": '
        AssertRun (Run 'apply-settings.ps1' @('-Root', $root)) 1 'cannot be read'
        Assert ((Read-Json $released).Encryption.NationalIdKey -eq $new) 'a file with a mistake was used'
        Copy-Item -LiteralPath $released $config -Force
        Set-Config 'appsettings.Production.json' { param($s) $s.Urls = 'nonsense' }
        AssertRun (Run 'apply-settings.ps1' @('-Root', $root)) 1 'runs with the settings from before'
        Assert ((Test-Used) -and (Read-Json $config).Urls -ne 'nonsense' -and (Test-Api (Get-Server $root))) 'the settings from before are not back'
    }

    # The real tables, and an uploaded file
    $settings = Read-Json "$root\config\appsettings.Production.json"
    $connection = $settings.ConnectionStrings.Default
    $env:ConnectionStrings__Default = $connection; $env:ASPNETCORE_ENVIRONMENT = 'Testing'
    try { Invoke-Program $realHost @('provision', "$work\definition.json") | Out-Null } finally { $env:ConnectionStrings__Default = $null; $env:ASPNETCORE_ENVIRONMENT = $null }
    Check 'keys: a lost one is not hidden by a new one' {
        Remove-Keys
        Invoke-Replica "INSERT INTO identity.user_mfa_factors (user_id, organization_id, encrypted_secret, created_at) VALUES (gen_random_uuid(), gen_random_uuid(), '\x00', now());"
        $lost = Run 'add-keys.ps1' @('-Root', $root)
        AssertRun $lost 1 'THE KEY Auth:MfaKey WAS NOT ADDED'
        AssertRun $lost 1 'Added: Encryption:NationalIdKey.'
        Assert (-not (Read-Json $config).Auth.MfaKey) 'a key was made'
        Set-Config 'appsettings.Production.json' { param($s) $s.PSObject.Properties.Remove('Encryption') }
        Invoke-Replica "DELETE FROM identity.user_mfa_factors; INSERT INTO patients.patients (id, organization_id, patient_code, full_name, name_normalized, mobile_phone_e164, national_id_encrypted, national_id_last4, status, created_at, created_by, updated_at, updated_by) VALUES (gen_random_uuid(), gen_random_uuid(), 'P-1', 'Sample', 'sample', '+201000000000', '\x00', '1234', 'Active', now(), gen_random_uuid(), now(), gen_random_uuid());"
        AssertRun (Run 'add-keys.ps1' @('-Root', $root)) 1 'THE KEY Encryption:NationalIdKey WAS NOT ADDED'
        AssertRun (Run 'add-keys.ps1' @('-Root', $root, '-OldKeyIsLost')) 0 'Added: Encryption:NationalIdKey'
        Invoke-Replica 'DELETE FROM patients.patients;'
        Remove-Keys # update.ps1 adds them below
        Get-ChildItem "$root\config" -Filter '*.before-*.json' | Remove-Item # counted below
    }
    $file = [guid]::NewGuid().ToString('N')
    $stored = "$root\files\$($file.Substring(0, 2))\$file"
    New-Item -ItemType Directory (Split-Path $stored) | Out-Null
    Write-Utf8 $stored 'a picture'
    $hash = (Get-FileHash -LiteralPath $stored).Hash.ToLowerInvariant()
    Invoke-Replica "INSERT INTO prescriptions.prescription_attachments (id, organization_id, branch_id, prescription_id, file_id, content_type, size_bytes, sha256, uploaded_by, uploaded_at) VALUES (gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), '$file', 'image/jpeg', 9, '$hash', gen_random_uuid(), now());"
    $receipt = [guid]::NewGuid().ToString('N') # of an expense
    New-Item -ItemType Directory "$root\files\$($receipt.Substring(0, 2))" -Force | Out-Null
    Write-Utf8 "$root\files\$($receipt.Substring(0, 2))\$receipt" 'a receipt'
    $receiptHash = (Get-FileHash -LiteralPath "$root\files\$($receipt.Substring(0, 2))\$receipt").Hash.ToLowerInvariant()
    Invoke-Replica "INSERT INTO finance.expense_attachments (id, organization_id, expense_id, file_id, content_type, size_bytes, sha256, created_at, created_by) VALUES (gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), '$receipt', 'image/jpeg', 9, '$receiptHash', now(), gen_random_uuid());"

    Check 'backup: database, files, figures and checksums' {
        AssertRun (Run 'backup.ps1' @('-Root', $root)) 0 'complete: database'
        $script:backup = (Get-Backups)[-1].FullName
        $manifest = Read-Json "$backup\backup.json"
        Assert ($manifest.figures -contains 'rows org.organizations|1' -and $manifest.files -eq 2 -and $manifest.version -eq '1.0.0') "$($manifest | ConvertTo-Json)"
        Assert ((Get-Content -LiteralPath "$backups\files\$($file.Substring(0, 2))\$file") -eq 'a picture') 'the uploaded file is missing'
        Assert ((Get-Content -LiteralPath "$backups\files\$($receipt.Substring(0, 2))\$receipt") -eq 'a receipt') 'the receipt of an expense is missing'
        $run = Get-LastRun
        Assert ($run -eq "Succeeded|$(Split-Path $backup -Leaf)|$((Get-Item -LiteralPath "$backup\database.dump").Length)|10|") "the application is told: $run"
    }
    Check 'backup: every failure ends with code 1, is in the log, and leaves the older backups alone' {
        $before = (Get-Backups).Count
        if (-not $realTools) {
            $env:STANDIN_FAIL = 'pg_dump'
            try { AssertRun (Run 'backup.ps1' @('-Root', $root)) 1 'BACKUP FAILED: pg_dump.exe failed with code 1' } finally { $env:STANDIN_FAIL = $null }
        }
        Set-Config 'appsettings.Production.json' { param($s) $s.ConnectionStrings.Default = $connection -replace 'Password=[^;]+', 'Password=wrong' }
        try { AssertRun (Run 'backup.ps1' @('-Root', $root)) 1 'password authentication failed' } finally { Set-Config 'appsettings.Production.json' { param($s) $s.ConnectionStrings.Default = $connection } }
        Set-Config 'server.json' { param($s) $s.backupPath = "$work\not there" }
        try { AssertRun (Run 'backup.ps1' @('-Root', $root)) 1 'cannot be reached' } finally { Set-Config 'server.json' { param($s) $s.backupPath = $backups } }
        Assert ((Get-LastRun) -like 'Failed|||10|The backup place *not there cannot be reached.*') "the application is told: $(Get-LastRun)"
        $held = [IO.File]::Open("$backups\.lock", 'OpenOrCreate', 'ReadWrite', 'None')
        try { AssertRun (Run 'backup.ps1' @('-Root', $root, '-WaitMinutes', '0')) 1 'still running' } finally { $held.Dispose() }
        Assert ((Get-Backups).Count -eq $before -and @(Get-ChildItem -LiteralPath $backups -Filter '*.partial').Count -eq 0) 'the backups changed'
        Assert (@(Select-String -LiteralPath "$root\logs\server.log" -Pattern 'ERROR BACKUP FAILED').Count -ge 3) 'not in the log'
    }
    Check 'backup: a lost file is reported with code 2, and the backup still has it' {
        foreach ($path in $stored, "$root\files\$($receipt.Substring(0, 2))\$receipt") {
            Rename-Item -LiteralPath $path "$(Split-Path $path -Leaf).away"
            try { AssertRun (Run 'backup.ps1' @('-Root', $root)) 2 "First: $(Split-Path $path -Leaf)" } finally { Rename-Item -LiteralPath "$path.away" (Split-Path $path -Leaf) }
            Assert ((Read-Json "$((Get-Backups)[-1].FullName)\backup.json").files -eq 2) 'the file is not in the backup'
            Assert ((Get-LastRun) -like 'Succeeded|pharmacy-*|10|1 uploaded file(s) are missing or damaged on the server.') "the application is told: $(Get-LastRun)"
        }
    }
    Check 'backup: a damaged copy of the same length is found in its turn and copied again' {
        # The names of the parts are in backup.ps1. Files for this turn and the next one, because the turn may change while this runs.
        $turn = [math]::Floor([datetime]::UtcNow.Ticks / [TimeSpan]::TicksPerMinute / 10)
        $sha = [Security.Cryptography.SHA256]::Create()
        $texts = foreach ($part in ($turn % 61), (($turn + 1) % 61)) {
            $number = 1000
            while ([Convert]::ToInt32(([BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::ASCII.GetBytes("picture $number"))) -replace '-').Substring(0, 4), 16) % 61 -ne $part) { $number++ }
            "picture $number"
        }
        $pictures = foreach ($text in $texts) {
            $name = [guid]::NewGuid().ToString('N')
            $path = "$($name.Substring(0, 2))\$name"
            New-Item -ItemType Directory (Split-Path "$root\files\$path") -Force | Out-Null
            [IO.File]::WriteAllText("$root\files\$path", $text)
            Invoke-Admin "SET session_replication_role = replica; INSERT INTO prescriptions.prescription_attachments (id, organization_id, branch_id, prescription_id, file_id, content_type, size_bytes, sha256, uploaded_by, uploaded_at) VALUES (gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), gen_random_uuid(), '$name', 'image/jpeg', $($text.Length), '$((Get-FileHash -LiteralPath "$root\files\$path").Hash.ToLowerInvariant())', gen_random_uuid(), now());" $id | Out-Null
            [pscustomobject]@{ Name = $name; Path = $path; Text = $text }
        }
        try {
            AssertRun (Run 'backup.ps1' @('-Root', $root)) 0 'complete'
            foreach ($picture in $pictures) { [IO.File]::WriteAllText("$backups\files\$($picture.Path)", ('x' * $picture.Text.Length)) }
            AssertRun (Run 'backup.ps1' @('-Root', $root)) 0 'on the backup disk were damaged'
            Assert (@($pictures | Where-Object { [IO.File]::ReadAllText("$backups\files\$($_.Path)") -eq $_.Text }).Count -eq 1) 'exactly the copy whose turn it is must be whole again'
        }
        finally {
            foreach ($picture in $pictures) {
                Invoke-Admin "SET session_replication_role = replica; DELETE FROM prescriptions.prescription_attachments WHERE file_id = '$($picture.Name)';" $id | Out-Null
                Remove-Item -LiteralPath "$root\files\$($picture.Path)", "$backups\files\$($picture.Path)" -Force -ErrorAction SilentlyContinue
            }
            Get-Backups | Where-Object { (Read-Json "$($_.FullName)\backup.json").files -gt 2 } | Remove-Item -Recurse -Force
        }
    }
    Check 'backup: retention keeps 48 hours, then one a day for 35 days, and always the newest 10' {
        $now = Get-Date
        $old = foreach ($hours in (1..70 | ForEach-Object { 12 * $_ })) { $now.AddHours(-$hours) }
        foreach ($time in $old) { New-Item -ItemType Directory ("$backups\pharmacy-{0:yyyyMMdd-HHmmss}" -f $time) | ForEach-Object { Write-Utf8 "$($_.FullName)\files.csv" '' } }
        AssertRun (Run 'backup.ps1' @('-Root', $root)) 0 'complete'
        $kept = Get-Backups | ForEach-Object { [datetime]::ParseExact($_.Name.Substring(9), 'yyyyMMdd-HHmmss', $null) }
        Assert (@($old | Where-Object { $_ -gt $now.AddHours(-47) -and "$_" -notin @($kept | ForEach-Object { "$_" }) }).Count -eq 0) 'one of the last 48 hours was deleted'
        Assert (@($kept | Where-Object { $_ -lt $now.AddDays(-35).AddMinutes(-5) }).Count -eq 0) 'one older than 35 days is still there'
        Assert ($kept.Count -ge 40) "too many were deleted: $($kept.Count) left"
        Assert (@($kept | Select-Object -First ($kept.Count - 10) | Where-Object { $_ -lt $now.AddHours(-49) } | Group-Object { $_.Date } | Where-Object { $_.Count -gt 1 }).Count -eq 0) 'more than one of a day is still there'
        Assert (Test-Path -LiteralPath "$backups\files\$($file.Substring(0, 2))\$file") 'a file that is still needed was deleted'
        Get-Backups | Where-Object { -not (Test-Path -LiteralPath "$($_.FullName)\backup.json") } | Remove-Item -Recurse -Force
    }
    Check 'restore: into a new database and folder, with equal figures' {
        AssertRun (Run 'restore.ps1' @('-Root', $root, '-Backup', $backup, '-Database', "${id}_a", '-FilesPath', "$work\files a")) 0 'all totals equal, 2 files'
        Assert ((Get-Content -LiteralPath "$work\files a\$($file.Substring(0, 2))\$file") -eq 'a picture') 'the uploaded file was not restored'
        Assert ((Get-Content -LiteralPath "$work\files a\$($receipt.Substring(0, 2))\$receipt") -eq 'a receipt') 'the receipt was not restored'
    }
    Check 'restore: refuses existing targets, and damaged or incomplete backups before it creates anything' {
        $refused = @{
            'exists already'                   = @($backup, $id, "$work\files b")
            'is not empty'                     = @($backup, "${id}_b", "$work\files a")
            'is not a complete backup'         = @("$work\files a", "${id}_b", "$work\files b")
        }
        foreach ($case in $refused.GetEnumerator()) { AssertRun (Run 'restore.ps1' @('-Root', $root, '-Backup', $case.Value[0], '-Database', $case.Value[1], '-FilesPath', $case.Value[2])) 1 $case.Key }
        function RestoreCopy([string]$Name, [scriptblock]$Damage, [string]$Text) {
            $place = "$work\copy $Name"
            New-Item -ItemType Directory $place | Out-Null
            Copy-Item -LiteralPath $backup, "$backups\files" $place -Recurse
            $copy = Join-Path $place (Split-Path $backup -Leaf)
            & $Damage $copy $place
            AssertRun (Run 'restore.ps1' @('-Root', $root, '-Backup', $copy, '-Database', "${id}_b", '-FilesPath', "$work\files b")) 1 $Text
        }
        RestoreCopy 'cut dump' { param($c) $bytes = [IO.File]::ReadAllBytes("$c\database.dump"); [IO.File]::WriteAllBytes("$c\database.dump", $bytes[0..($bytes.Length / 2)]) } 'is damaged'
        RestoreCopy 'no dump' { param($c) Remove-Item -LiteralPath "$c\database.dump" } 'is missing: the backup is not complete'
        RestoreCopy 'no files' { param($c, $p) Remove-Item -LiteralPath "$p\files" -Recurse } 'That folder belongs to the backup'
        Assert (-not (Invoke-Admin "SELECT 1 FROM pg_database WHERE datname = '${id}_b';") -and -not (Test-Path "$work\files b")) 'something was created'
    }
    Check 'update: a new version, with a backup before' {
        $before = (Get-Backups).Count
        AssertRun (Run 'update.ps1' @('-Root', $root, '-Package', (New-Package '1.1.0'))) 0 'Version 1.1.0 runs (before: 1.0.0)'
        $keys = Read-Json "$root\releases\1.1.0\appsettings.Production.json"
        Assert ((Test-Key $keys.Auth.MfaKey) -and (Test-Key $keys.Encryption.NationalIdKey)) 'the update did not add the missing keys'
        Assert ((Get-Backups).Count -eq $before + 1 -and (WebVersion) -eq '1.1.0') 'no backup or no web files'
    }
    Check 'update: after a failed backup, migration or start the version before runs again' {
        $broken = New-Package '1.2.0' 'migrate.fails'
        Set-Config 'server.json' { param($s) $s.backupPath = "$work\not there" }
        try { AssertRun (Run 'update.ps1' @('-Root', $root, '-Package', $broken)) 1 'No update without a backup' } finally { Set-Config 'server.json' { param($s) $s.backupPath = $backups } }
        $migration = Run 'update.ps1' @('-Root', $root, '-Package', $broken)
        AssertRun $migration 1 'injected migration fault'
        AssertRun $migration 1 'Version 1.1.0 runs again. The database may already have some migrations'
        AssertRun (Run 'update.ps1' @('-Root', $root, '-Package', (New-Package '1.3.0' 'start.fails'))) 1 'Version 1.1.0 runs again'
        Assert ((Get-CurrentVersion $root) -eq '1.1.0' -and (WebVersion) -eq '1.1.0' -and (Test-Api (Get-Server $root))) '1.1.0 does not run'
        Assert (((Get-ChildItem "$root\releases").Name -join ',') -eq '1.0.0,1.1.0') 'the broken version is still there'
    }
    Check 'update: back to the version before' {
        AssertRun (Run 'update.ps1' @('-Root', $root, '-BackTo', '7.0.0')) 1 'Installed: 1.0.0, 1.1.0'
        AssertRun (Run 'update.ps1' @('-Root', $root, '-BackTo', '1.0.0')) 0 'Version 1.0.0 runs (before: 1.1.0). The database was not changed.'
        Assert ((WebVersion) -eq '1.0.0') 'web files of the other version'
    }
    Check 'restore -GoLive: the application uses the restored data, and the settings from before are kept' {
        AssertRun (Run 'restore.ps1' @('-Root', $root, '-Backup', $backup, '-Database', "${id}_c", '-FilesPath', "$root\files c", '-GoLive')) 0 "runs with ${id}_c"
        $now = Read-Json "$root\releases\1.0.0\appsettings.Production.json"
        Assert ($now.ConnectionStrings.Default -like "*${id}_c*" -and $now.Files.RootPath -eq "$root\files c") 'the settings are the old ones'
        Assert (@(Get-ChildItem "$root\config" -Filter '*.before-*.json').Count -eq 1) 'the old settings are gone'
        AssertRun (Run 'backup.ps1' @('-Root', $root)) 0 'complete'
        Assert ((Read-Json "$((Get-Backups)[-1].FullName)\backup.json").database -eq "${id}_c") 'the backup is still of the old database'
    }
    Check 'status: code 0 when everything is in order, otherwise 1 with every problem' {
        Set-Config 'server.json' { param($s) $s.minimumFreePercent = 0 }
        AssertRun (Run 'status.ps1' @('-Root', $root)) 0 'Everything is in order.'
        Write-Utf8 "$root\logs\api-test.log" "{`"@t`":`"$((Get-Date).ToUniversalTime().ToString('o'))`",`"@m`":`"The audit log cannot be written.`",`"@l`":`"Error`"}"
        Stop-Api (Get-Server $root)
        $status = Run 'status.ps1' @('-Root', $root)
        AssertRun $status 1 'does not answer'
        AssertRun $status 1 'The audit log cannot be written, so changes are refused.'
    }
    Check 'install leaves no key in the key store of Windows' {
        Assert (-not [Security.Cryptography.CngKey]::Exists('')) 'a key without a name was stored'
    }
    Check 'no secret is in the output or in the log' {
        $now = Read-Json $config
        $password = [regex]::Match($connection, 'Password=([^;]+)').Groups[1].Value
        $text = ($everything -join "`n") + (Get-Content -LiteralPath "$root\logs\server.log" -Raw)
        foreach ($secret in $password, $DatabasePassword, $ownerPassword, $now.Auth.MfaKey, $now.Encryption.NationalIdKey, 'mail-secret-77', 'PRIVATE KEY') { Assert (-not $text.Contains($secret)) 'a secret was printed' }
    }
}
finally {
    if (Test-Path "$root\config\server.json") { Stop-Api (Get-Server $root) }
    foreach ($name in $id, "${id}_a", "${id}_b", "${id}_c") { Invoke-Admin "DROP DATABASE IF EXISTS $name WITH (FORCE);" | Out-Null }
    Invoke-Admin "DROP ROLE IF EXISTS $id;" | Out-Null
    $env:STANDIN_ADMIN = $null; $env:STANDIN_HOST = $null
    Remove-Item -LiteralPath $work -Recurse -Force
}
Write-Host "$failed failed, $([math]::Round($watch.Elapsed.TotalSeconds)) seconds$(if (-not $realTools) { '. psql, pg_dump and pg_restore were stand-ins.' })"
exit $(if ($failed) { 1 } else { 0 })

<#
.SYNOPSIS
  Sets up the pharmacy server on Windows without containers. Run it once, as administrator, on the server.

.DESCRIPTION
  Needed before: PostgreSQL 17 or later (installer of postgresql.org), caddy.exe (caddyserver.com), a release made by
  publish.ps1 with its .sha256 file, and a definition of the pharmacy like tools\provision.sample.json.

  It creates the folder with its access rights, a database with its own login, the settings with new keys, the
  pharmacy with its owner, two Windows services (PharmacyApi, PharmacyWeb), the firewall rule for HTTPS and two scheduled
  tasks (backup, check). It stops before the first change when anything of it exists already. When a step fails, what this
  run created is removed again; only the logs stay.

  The password of the PostgreSQL administrator is asked for (or taken from the variable PGPASSWORD) and not stored.

.PARAMETER DryRun
  Makes every check, lists what would be changed, and changes nothing. Needs no administrator.

.PARAMETER NoServices
  Rehearsal without an administrator: everything except access rights, services, firewall, tasks and the web server. The API
  runs as an ordinary process. Not for a real pharmacy.

.EXAMPLE
  .\install.ps1 -Package D:\pharmacy-1.0.0.zip -Definition D:\pharmacy.json -Address pharmacy.example -BackupPath E:\PharmacyBackup -PgBin 'C:\Program Files\PostgreSQL\17\bin' -Caddy D:\caddy.exe -DryRun
#>
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Definition,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9.\-]+(:\d+)?$')][string]$Address,
    [Parameter(Mandatory)][string]$BackupPath,
    [Parameter(Mandatory)][string]$PgBin,
    [string]$Caddy,
    [string]$Root = 'C:\Pharmacy',
    [string]$DatabaseHost = '127.0.0.1',
    [int]$DatabasePort = 5432,
    [string]$DatabaseAdministrator = 'postgres',
    [ValidatePattern('^[a-z][a-z0-9_]{0,62}$')][string]$Database = 'pharmacy',
    [ValidateRange(1, 65535)][int]$ApiPort = 5080,
    [ValidateRange(5, 1440)][int]$BackupEveryMinutes = 10,
    [switch]$NoServices,
    [switch]$DryRun
)
. (Join-Path $PSScriptRoot 'common.ps1')
$UseEventLog = $false # its source is created below

# The form in which PostgreSQL stores a password. Sent instead of the password, which could end up in the log of the server.
function Get-ScramVerifier([string]$Password) {
    [byte[]]$salt = New-Bytes 16
    $derive = New-Object Security.Cryptography.Rfc2898DeriveBytes $Password, $salt, 4096, ([Security.Cryptography.HashAlgorithmName]::SHA256)
    $hmac = New-Object Security.Cryptography.HMACSHA256
    $hmac.Key = $derive.GetBytes(32)
    $client = $hmac.ComputeHash([Text.Encoding]::ASCII.GetBytes('Client Key'))
    $server = $hmac.ComputeHash([Text.Encoding]::ASCII.GetBytes('Server Key'))
    $stored = [Security.Cryptography.SHA256]::Create().ComputeHash($client)
    return 'SCRAM-SHA-256$4096:' + [Convert]::ToBase64String($salt) + '$' + [Convert]::ToBase64String($stored) + ':' + [Convert]::ToBase64String($server)
}

# ES256 key for the access tokens, as PKCS #8 in PEM.
function New-SigningKey {
    $parameters = New-Object Security.Cryptography.CngKeyCreationParameters
    $parameters.ExportPolicy = 'AllowPlaintextExport'
    $key = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, [NullString]::Value, $parameters) # $null would become an empty name, and the key would be stored in Windows
    $text = [Convert]::ToBase64String($key.Export([Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob), 'InsertLineBreaks')
    $label = 'PRIVATE KEY'
    return "-----BEGIN $label-----`n$($text -replace "`r", '')`n-----END $label-----"
}

# One change: its description, what it does, and how to take it back ($args[0] is $Name).
$undo = New-Object Collections.Stack
function Step([string]$Text, [scriptblock]$Do, [scriptblock]$Back, [string]$Name) {
    if ($DryRun) { Write-Host "would: $Text"; return }
    Write-Host $Text
    . $Do
    if ($Back) { $script:undo.Push(@{ Back = $Back; Name = $Name }) }
}

try {
    # 1. Checks, before anything is changed
    $administrator = (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $NoServices -and -not $DryRun -and -not $administrator) { throw 'Start PowerShell as administrator.' }
    $Root = Get-FullPath $Root; $Package = Get-FullPath $Package; $Definition = Get-FullPath $Definition; $PgBin = Get-FullPath $PgBin; $BackupPath = Get-FullPath $BackupPath
    Assert-Package $Package
    Assert-PgTools $PgBin
    if (-not (Test-Path -LiteralPath $Definition)) { throw "$Definition does not exist." }
    Read-Json $Definition | Out-Null
    foreach ($place in $Root, $BackupPath) {
        if ("$place\" -eq [IO.Path]::GetPathRoot("$place\")) { throw "$place is a whole disk. Give a folder of its own, because the access rights of the folder are changed." }
        if (@(Get-ChildItem -LiteralPath $place -Force -ErrorAction SilentlyContinue | Where-Object { $place -ne $Root -or $_.Name -ne 'logs' }).Count -gt 0) { throw "$place is not empty. For a new version use update.ps1; otherwise give another folder." }
    }
    if (-not $NoServices) {
        if (-not $Caddy) { throw 'Give the path of caddy.exe with -Caddy.' }
        $Caddy = Get-FullPath $Caddy
        if (-not (Test-Path -LiteralPath $Caddy)) { throw "$Caddy does not exist." }
        if ([IO.Path]::GetPathRoot($BackupPath) -eq [IO.Path]::GetPathRoot($Root)) { throw 'The backup must be on another disk than the pharmacy: when the disk breaks, both would be lost.' }
        foreach ($service in $ApiService, $WebService) { if (Get-Service $service -ErrorAction SilentlyContinue) { throw "The service $service exists already. When the old installation is no longer needed, remove it with: sc.exe delete $service" } }
    }
    if ([Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port -contains $ApiPort) { throw "Another program uses port $ApiPort. Give another one with -ApiPort." }
    if (-not $env:PGPASSWORD) {
        $secure = Read-Host "Password of the PostgreSQL user $DatabaseAdministrator" -AsSecureString
        $env:PGPASSWORD = (New-Object Net.NetworkCredential '', $secure).Password
    }
    $env:PGHOST = $DatabaseHost; $env:PGPORT = "$DatabasePort"; $env:PGUSER = $DatabaseAdministrator
    Set-PgDefaults
    if ([int]"$(Invoke-Sql $PgBin 'SHOW server_version_num;' 'postgres')" -lt 170000) { throw 'PostgreSQL 17 or later is needed.' }
    if (Invoke-Sql $PgBin "SELECT 1 FROM pg_database WHERE datname = '$Database' UNION ALL SELECT 1 FROM pg_roles WHERE rolname = '$Database';" 'postgres') { throw "The database or the login $Database exists already. Give another name with -Database." }

    # 2. Folders, services and access rights
    Step "create the folders in $Root, and $BackupPath" {
        foreach ($folder in 'config', 'files', 'logs', 'releases', 'web', 'caddy', 'scripts') { New-Item -ItemType Directory (Join-Path $Root $folder) -Force | Out-Null }
        New-Item -ItemType Directory $BackupPath -Force | Out-Null
        Copy-Item (Join-Path $PSScriptRoot '*') (Join-Path $Root 'scripts') -Include '*.ps1', 'Caddyfile'
    } { Get-ChildItem -LiteralPath $Root -Force | Where-Object { $_.Name -ne 'logs' } | Remove-Item -Recurse -Force }
    if (-not $NoServices) {
        foreach ($service in @{ Name = $ApiService; Start = 'delayed-auto'; Text = 'Pharmacy API' }, @{ Name = $WebService; Start = 'auto'; Text = 'Pharmacy web server' }) {
            $name = $service.Name
            Step "create the service $name with the account NT SERVICE\$name; it starts again after a failure" {
                Invoke-Program 'sc.exe' @('create', $name, 'binPath=', 'later', 'start=', $service.Start, 'obj=', "NT SERVICE\$name", 'DisplayName=', $service.Text) | Out-Null
                Invoke-Program 'sc.exe' @('failure', $name, 'reset=', '86400', 'actions=', 'restart/5000/restart/30000/restart/60000') | Out-Null
            } { Stop-Service $args[0] -ErrorAction SilentlyContinue; Invoke-Program 'sc.exe' @('delete', $args[0]) | Out-Null } $name
        }
        Step "install the web server ($Caddy)" {
            Copy-Item -LiteralPath $Caddy (Join-Path $Root 'caddy\caddy.exe')
            Set-ServiceProgram $WebService "`"$Root\caddy\caddy.exe`" run --config `"$Root\config\Caddyfile`" --adapter caddyfile"
        }
        Step "allow only administrators and the system into $Root and $BackupPath; $ApiService may read releases and change files and logs; $WebService may read web and change caddy and logs" {
            Set-Access $Root
            Set-Access $BackupPath
            Set-Access (Join-Path $Root 'releases') "NT SERVICE\$ApiService" 'RX'
            Set-Access (Join-Path $Root 'files') "NT SERVICE\$ApiService" 'M'
            Set-Access (Join-Path $Root 'logs') "NT SERVICE\$ApiService" 'M'
            Invoke-Program 'icacls.exe' @((Join-Path $Root 'logs'), '/grant', "NT SERVICE\${WebService}:(OI)(CI)M") | Out-Null
            Set-Access (Join-Path $Root 'caddy') "NT SERVICE\$WebService" 'M'
            Set-Access (Join-Path $Root 'web') "NT SERVICE\$WebService" 'RX'
        }
        Step 'create the source "Pharmacy" in the Windows event log' { if (-not [Diagnostics.EventLog]::SourceExists('Pharmacy')) { New-EventLog -LogName Application -Source 'Pharmacy' } }
    }

    # 3. Database with its own login, which is no administrator of PostgreSQL. CREATEDB: restore.ps1 creates a new database.
    $password = -join (New-Bytes 32 | ForEach-Object { $_.ToString('x2') })
    Step "create the login $Database in PostgreSQL" {
        Invoke-Sql $PgBin "CREATE ROLE $Database LOGIN CREATEDB PASSWORD '$(Get-ScramVerifier $password)'; GRANT $Database TO CURRENT_USER;" 'postgres' | Out-Null
    } { Invoke-Sql $PgBin "DROP ROLE $Database;" 'postgres' | Out-Null }
    Step "create the database $Database" {
        Invoke-Sql $PgBin "CREATE DATABASE $Database OWNER $Database ENCODING 'UTF8' TEMPLATE template0;" 'postgres' | Out-Null
        Invoke-Sql $PgBin "ALTER DATABASE $Database SET max_parallel_workers_per_gather = 0;" 'postgres' | Out-Null # starting workers costs more than it saves on Windows (PERFORMANCE-RESULTS 4)
        Invoke-Sql $PgBin "REVOKE CONNECT ON DATABASE $Database FROM PUBLIC;" 'postgres' | Out-Null
    } { Invoke-Sql $PgBin "DROP DATABASE $Database WITH (FORCE);" 'postgres' | Out-Null }

    # 4. Settings
    Step "write the settings and new keys into $Root\config" {
        $logFile = [ordered]@{ path = "$Root\logs\api-.log"; rollingInterval = 'Day'; retainedFileCountLimit = 90; formatter = 'Serilog.Formatting.Compact.CompactJsonFormatter, Serilog.Formatting.Compact' }
        $settings = [ordered]@{
            ConnectionStrings = @{ Default = "Host=$DatabaseHost;Port=$DatabasePort;Username=$Database;Password=$password;Database=$Database" }
            Auth              = @{ SigningKeyPem = New-SigningKey; MfaKey = New-MfaKey }
            Encryption        = @{ NationalIdKey = [Convert]::ToBase64String((New-Bytes 32)) }
            App               = @{ PublicUrl = "https://$Address" }
            Files             = @{ RootPath = "$Root\files" }
            Urls              = "http://127.0.0.1:$ApiPort"
            Serilog           = [ordered]@{ Using = @('Serilog.Sinks.File'); MinimumLevel = [ordered]@{ Default = 'Information'; Override = @{ 'Microsoft.AspNetCore' = 'Warning' } }; WriteTo = @([ordered]@{ Name = 'File'; Args = $logFile }) }
            Email             = [ordered]@{ SmtpHost = ''; SmtpPort = 587; UseTls = $true; SmtpUser = ''; SmtpPassword = ''; From = '' }
            MalwareScanner    = @{ Host = '' }
        }
        Write-Utf8 (Join-Path $Root 'config\appsettings.Production.json') ($settings | ConvertTo-Json -Depth 6)
        Write-Utf8 (Join-Path $Root 'config\server.json') ([ordered]@{ apiPort = $ApiPort; pgBin = $PgBin; backupPath = $BackupPath; backupEveryMinutes = $BackupEveryMinutes; keepAllHours = 48; keepDays = 35; minimumFreePercent = 20; noServices = [bool]$NoServices } | ConvertTo-Json)
        $caddyfile = (Get-Content (Join-Path $PSScriptRoot 'Caddyfile') -Raw).Replace('__ADDRESS__', $Address).Replace('__ROOT__', $Root.Replace('\', '/')).Replace('__API_PORT__', "$ApiPort")
        Write-Utf8 (Join-Path $Root 'config\Caddyfile') $caddyfile
        if (-not $NoServices) { Invoke-Program 'icacls.exe' @((Join-Path $Root 'config\Caddyfile'), '/grant', "NT SERVICE\${WebService}:R") | Out-Null }
    }

    # 5. Application, pharmacy and owner
    Step "unpack $Package, create the tables, and create the pharmacy and its owner from $Definition" {
        $script:version = Add-Release $Root $Package
        Invoke-HostCommand $Root $version @('provision', $Definition) | Where-Object { $_ -like 'Provisioned*' } | Write-Host
        Copy-WebFiles $Root $version
    }

    # 6. Start
    Step "start the application on port $ApiPort of this computer" {
        $admin = $env:PGPASSWORD; $env:PGPASSWORD = $null # not for the program that starts here
        try { Start-Api (Get-Server $Root) $version } catch { Stop-Api (Get-Server $Root); throw } finally { $env:PGPASSWORD = $admin }
        $script:UseEventLog = $false
    } { Stop-Api (Get-Server $Root) }
    if (-not $NoServices) {
        Step "start the web server for https://$Address" { Start-Service $WebService }
        $webPort = if ($Address -match ':(\d+)$') { $Matches[1] } else { 443 }
        Step "open port $webPort in the firewall for private and domain networks" { New-NetFirewallRule -DisplayName 'Pharmacy (HTTPS)' -Direction Inbound -Protocol TCP -LocalPort $webPort -Action Allow -Profile Private, Domain | Out-Null } { Remove-NetFirewallRule -DisplayName 'Pharmacy (HTTPS)' }
        foreach ($task in @{ Name = 'Pharmacy backup'; Script = 'backup.ps1'; Minutes = $BackupEveryMinutes }, @{ Name = 'Pharmacy check'; Script = 'status.ps1'; Minutes = 60 }) {
            # The objects are also made in a dry run; only the registration changes the computer.
            $definitionOfTask = @{
                TaskName  = $task.Name
                Action    = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$Root\scripts\$($task.Script)`" -Root `"$Root`""
                Trigger   = New-ScheduledTaskTrigger -Once -At (Get-Date).Date -RepetitionInterval (New-TimeSpan -Minutes $task.Minutes)
                Principal = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -RunLevel Highest
                Settings  = New-ScheduledTaskSettingsSet -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 2)
            }
            $name = $task.Name
            Step "register the task `"$name`", every $($task.Minutes) minutes: powershell.exe $($definitionOfTask.Action.Arguments)" { Register-ScheduledTask @definitionOfTask | Out-Null } { Unregister-ScheduledTask -TaskName $args[0] -Confirm:$false } $name
        }
    }
    if ($DryRun) { Write-Host 'Nothing was changed.'; exit 0 }
    Write-ServerLog $Root "Version $version installed. Address: https://$Address"
    Write-Host "Keep a copy of Auth:MfaKey and Encryption:NationalIdKey from $Root\config\appsettings.Production.json in a safe place: they are not part of a backup, and two-step sign-in and stored national IDs need them after a restore on another server."
    Write-Host "Now delete $Definition : it contains the temporary password of the owner."
}
catch {
    Write-Host "NOT INSTALLED: $($_.Exception.Message)" -ForegroundColor Red
    if ($undo.Count -gt 0) { Write-Host 'Removing what was created ...' }
    while ($undo.Count -gt 0) {
        $step = $undo.Pop()
        try { & $step.Back $step.Name } catch { Write-Host "Not removed, do it by hand: {$($step.Back.ToString().Trim())} $($step.Name) $($_.Exception.Message)" -ForegroundColor Red }
    }
    exit 1
}
finally { Clear-PgEnvironment }

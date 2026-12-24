<#
.SYNOPSIS
  Sets up the pharmacy server on Windows without containers. Run it once, as administrator, on the server.

.DESCRIPTION
  Needed before: PostgreSQL 17 or later (installer of postgresql.org), caddy.exe (caddyserver.com), a release made by
  publish.ps1, and a definition of the pharmacy like tools\provision.sample.json.

  It creates the folder with its access rights, a database with its own login, the settings with a new signing key, the
  pharmacy with its owner, two Windows services (PharmacyApi, PharmacyWeb), the firewall rule for HTTPS and two scheduled
  tasks (backup, check). It stops when the settings or the database exist already.

  The password of the PostgreSQL administrator is asked for (or taken from the variable PGPASSWORD) and not stored.

.PARAMETER NoServices
  Rehearsal without an administrator: everything except access rights, services, firewall and tasks. The API runs as an
  ordinary process. Not for a real pharmacy.

.EXAMPLE
  .\install.ps1 -Package D:\pharmacy-1.0.0.zip -Definition D:\pharmacy.json -Address pharmacy.example -BackupPath E:\PharmacyBackup -PgBin 'C:\Program Files\PostgreSQL\17\bin' -Caddy D:\caddy.exe
#>
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Definition,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9.\-]+(:\d+)?$')][string]$Address,
    [Parameter(Mandatory)][string]$BackupPath,
    [Parameter(Mandatory)][string]$PgBin,
    [Parameter(Mandatory)][string]$Caddy,
    [string]$Root = 'C:\Pharmacy',
    [string]$DatabaseHost = '127.0.0.1',
    [int]$DatabasePort = 5432,
    [string]$DatabaseAdministrator = 'postgres',
    [ValidatePattern('^[a-z][a-z0-9_]{0,62}$')][string]$Database = 'pharmacy',
    [int]$BackupEveryMinutes = 15,
    [switch]$NoServices
)
. (Join-Path $PSScriptRoot 'common.ps1')

function New-Secret {
    $bytes = New-Object byte[] 32
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    $random.GetBytes($bytes)
    return -join ($bytes | ForEach-Object { $_.ToString('x2') })
}

# ES256 key for the access tokens, as PKCS #8 in PEM.
function New-SigningKey {
    $parameters = New-Object Security.Cryptography.CngKeyCreationParameters
    $parameters.ExportPolicy = 'AllowPlaintextExport'
    $key = [Security.Cryptography.CngKey]::Create([Security.Cryptography.CngAlgorithm]::ECDsaP256, $null, $parameters)
    $text = [Convert]::ToBase64String($key.Export([Security.Cryptography.CngKeyBlobFormat]::Pkcs8PrivateBlob), 'InsertLineBreaks')
    $label = 'PRIVATE KEY'
    return "-----BEGIN $label-----`n$($text -replace "`r", '')`n-----END $label-----"
}

# Only administrators, the system and the given service account. Everything below inherits it.
function Set-Access([string]$Path, [string]$Account, [string]$Right) {
    Invoke-Program 'icacls.exe' @($Path, '/inheritance:r', '/grant:r', '*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F') | Out-Null
    if ($Account) { Invoke-Program 'icacls.exe' @($Path, '/grant:r', "${Account}:(OI)(CI)$Right") | Out-Null }
}

# 1. Checks, before anything is changed
$administrator = (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole('Administrators')
if (-not $NoServices -and -not $administrator) { throw 'Start PowerShell as administrator.' }
foreach ($file in $Package, $Definition, $Caddy, (Join-Path $PgBin 'pg_dump.exe'), (Join-Path $PgBin 'psql.exe'), (Join-Path $PgBin 'pg_restore.exe')) { if (-not (Test-Path $file)) { throw "$file does not exist." } }
if (Test-Path (Join-Path $Root 'config')) { throw "$Root is already set up. Use update.ps1 for a new version." }
if (-not $NoServices -and [IO.Path]::GetPathRoot($BackupPath) -eq [IO.Path]::GetPathRoot($Root)) { throw 'The backup must be on another disk than the pharmacy: when the disk breaks, both would be lost.' }
if (-not $env:PGPASSWORD) {
    $secure = Read-Host "Password of the PostgreSQL user $DatabaseAdministrator" -AsSecureString
    $env:PGPASSWORD = (New-Object Net.NetworkCredential '', $secure).Password
}
$env:PGHOST = $DatabaseHost; $env:PGPORT = "$DatabasePort"; $env:PGUSER = $DatabaseAdministrator
try {
    if ([int](Invoke-Sql $PgBin 'SHOW server_version_num;' 'postgres')[0] -lt 170000) { throw 'PostgreSQL 17 or later is needed.' }
    if (Invoke-Sql $PgBin "SELECT 1 FROM pg_database WHERE datname = '$Database' UNION ALL SELECT 1 FROM pg_roles WHERE rolname = '$Database';" 'postgres') { throw "The database or the login $Database exists already. Nothing was changed. Give another name with -Database." }

    # 2. Folders and access rights
    foreach ($folder in 'config', 'files', 'logs', 'releases', 'web', 'caddy', 'scripts') { New-Item -ItemType Directory (Join-Path $Root $folder) -Force | Out-Null }
    New-Item -ItemType Directory $BackupPath -Force | Out-Null
    if (-not $NoServices) {
        Invoke-Program 'sc.exe' @('create', $ApiService, 'binPath=', 'placeholder', 'start=', 'delayed-auto', 'obj=', "NT SERVICE\$ApiService", 'DisplayName=', 'Pharmacy API') | Out-Null
        Invoke-Program 'sc.exe' @('create', $WebService, 'binPath=', "`"$Root\caddy\caddy.exe`" run --config `"$Root\config\Caddyfile`" --adapter caddyfile", 'start=', 'auto', 'obj=', "NT SERVICE\$WebService", 'DisplayName=', 'Pharmacy web server') | Out-Null
        foreach ($service in $ApiService, $WebService) { Invoke-Program 'sc.exe' @('failure', $service, 'reset=', '86400', 'actions=', 'restart/5000/restart/30000/restart/60000') | Out-Null }
        Set-Access $Root $null $null
        Set-Access $BackupPath $null $null
        Set-Access (Join-Path $Root 'releases') "NT SERVICE\$ApiService" 'RX'
        Set-Access (Join-Path $Root 'files') "NT SERVICE\$ApiService" 'M'
        Set-Access (Join-Path $Root 'logs') "NT SERVICE\$ApiService" 'M'
        Invoke-Program 'icacls.exe' @((Join-Path $Root 'logs'), '/grant', "NT SERVICE\${WebService}:(OI)(CI)M") | Out-Null
        Set-Access (Join-Path $Root 'caddy') "NT SERVICE\$WebService" 'M'
        Set-Access (Join-Path $Root 'web') "NT SERVICE\$WebService" 'RX'
        if (-not [Diagnostics.EventLog]::SourceExists('Pharmacy')) { New-EventLog -LogName Application -Source 'Pharmacy' }
    }
    Copy-Item (Join-Path $PSScriptRoot '*') (Join-Path $Root 'scripts') -Force
    Copy-Item $Caddy (Join-Path $Root 'caddy\caddy.exe')

    # 3. Database with its own login, which is no administrator of PostgreSQL
    $password = New-Secret
    Invoke-Sql $PgBin "SET password_encryption = 'scram-sha-256'; CREATE ROLE $Database LOGIN CREATEDB PASSWORD '$password';" 'postgres' | Out-Null
    Invoke-Sql $PgBin "GRANT $Database TO CURRENT_USER;" 'postgres' | Out-Null
    Invoke-Sql $PgBin "CREATE DATABASE $Database OWNER $Database ENCODING 'UTF8' TEMPLATE template0;" 'postgres' | Out-Null
    Invoke-Sql $PgBin "REVOKE CONNECT ON DATABASE $Database FROM PUBLIC;" 'postgres' | Out-Null

    # 4. Settings
    $logFile = [ordered]@{ path = "$Root\logs\api-.log"; rollingInterval = 'Day'; retainedFileCountLimit = 90; formatter = 'Serilog.Formatting.Compact.CompactJsonFormatter, Serilog.Formatting.Compact' }
    $settings = [ordered]@{
        ConnectionStrings = @{ Default = "Host=$DatabaseHost;Port=$DatabasePort;Username=$Database;Password=$password;Database=$Database" }
        Auth              = @{ SigningKeyPem = New-SigningKey }
        App               = @{ PublicUrl = "https://$Address" }
        Files             = @{ RootPath = "$Root\files" }
        Urls              = $ApiAddress
        Serilog           = [ordered]@{ MinimumLevel = [ordered]@{ Default = 'Information'; Override = @{ 'Microsoft.AspNetCore' = 'Warning' } }; WriteTo = @([ordered]@{ Name = 'File'; Args = $logFile }) }
        Email             = [ordered]@{ SmtpHost = ''; SmtpPort = 587; UseTls = $true; SmtpUser = ''; SmtpPassword = ''; From = '' }
        MalwareScanner    = @{ Host = '' }
    }
    Write-Utf8 (Join-Path $Root 'config\appsettings.Production.json') ($settings | ConvertTo-Json -Depth 6)
    Write-Utf8 (Join-Path $Root 'config\server.json') ([ordered]@{ pgBin = $PgBin; backupPath = $BackupPath; backupEveryMinutes = $BackupEveryMinutes; keepAllHours = 48; keepDays = 35; noServices = [bool]$NoServices } | ConvertTo-Json)
    $caddyfile = (Get-Content (Join-Path $PSScriptRoot 'Caddyfile') -Raw).Replace('__ADDRESS__', $Address).Replace('__ROOT__', $Root.Replace('\', '/'))
    Write-Utf8 (Join-Path $Root 'config\Caddyfile') $caddyfile
    if (-not $NoServices) { Invoke-Program 'icacls.exe' @((Join-Path $Root 'config\Caddyfile'), '/grant', "NT SERVICE\${WebService}:R") | Out-Null }

    # 5. Application, pharmacy and owner
    $version = Add-Release $Root $Package
    Invoke-Migrations $Root $version
    Push-Location (Join-Path $Root "releases\$version")
    try { Invoke-Program (Join-Path (Get-Location) 'Pharmacy.Host.exe') @('provision', (Resolve-Path $Definition).Path) | Where-Object { $_ -like 'Provisioned*' } | Write-Host } finally { Pop-Location }
    Copy-WebFiles $Root $version
    Write-Utf8 (Join-Path $Root 'config\current.txt') $version

    # 6. Services, firewall and tasks
    Start-Api (Get-Server $Root) $version
    if (-not $NoServices) {
        Start-Service $WebService
        New-NetFirewallRule -DisplayName 'Pharmacy (HTTPS)' -Direction Inbound -Protocol TCP -LocalPort $(if ($Address -match ':(\d+)$') { $Matches[1] } else { 443 }) -Action Allow -Profile Private, Domain | Out-Null
        $system = New-ScheduledTaskPrincipal -UserId 'SYSTEM' -RunLevel Highest
        $options = New-ScheduledTaskSettingsSet -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Hours 2)
        foreach ($task in @{ Name = 'Pharmacy backup'; Script = 'backup.ps1'; Minutes = $BackupEveryMinutes }, @{ Name = 'Pharmacy check'; Script = 'status.ps1'; Minutes = 60 }) {
            $action = New-ScheduledTaskAction -Execute 'powershell.exe' -Argument "-NoProfile -ExecutionPolicy Bypass -File `"$Root\scripts\$($task.Script)`" -Root `"$Root`""
            $trigger = New-ScheduledTaskTrigger -Once -At (Get-Date).Date -RepetitionInterval (New-TimeSpan -Minutes $task.Minutes)
            Register-ScheduledTask -TaskName $task.Name -Action $action -Trigger $trigger -Principal $system -Settings $options | Out-Null
        }
    }
    Write-ServerLog $Root "Version $version installed. Address: https://$Address"
}
finally { $env:PGPASSWORD = $null }

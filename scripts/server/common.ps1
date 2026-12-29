# Shared by the scripts in this folder. Windows PowerShell 5.1 or later; ASCII only, because 5.1 reads files without BOM as ANSI.
$ErrorActionPreference = 'Stop'
$ApiService = 'PharmacyApi'
$WebService = 'PharmacyWeb'
$OutputEncoding = New-Object Text.ASCIIEncoding # what is piped into psql; its SQL is ASCII, and a BOM would be an error
$UseEventLog = $true
Add-Type -AssemblyName System.IO.Compression.FileSystem # much faster than Expand-Archive of 5.1

# Runs a program and returns what it writes to its standard output, as lines of text. Stops with its messages when it fails.
function Invoke-Program([string]$Exe, [string[]]$Arguments, [string]$InputText) {
    $ErrorActionPreference = 'Continue' # 5.1 treats every line on stderr as an error otherwise
    if ($InputText) { $output = $InputText | & $Exe @Arguments 2>&1 } else { $output = & $Exe @Arguments 2>&1 }
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path $Exe -Leaf) failed with code ${LASTEXITCODE}: $(@($output | ForEach-Object { "$_" }) -join ' ')" }
    return @($output | Where-Object { $_ -isnot [Management.Automation.ErrorRecord] } | ForEach-Object { "$_" })
}

function Write-Utf8([string]$Path, [string]$Text) {
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding $false))
}

function Read-Json([string]$Path) {
    try { return Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json } catch { throw "$Path cannot be read: $($_.Exception.Message)" }
}

# A full path without a backslash at the end: 5.1 passes "C:\My folder\" to other programs with a broken quote.
function Get-FullPath([string]$Path) {
    return $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path).TrimEnd('\')
}

# server.json (paths) and appsettings.Production.json (settings of the application, with secrets) are in <root>\config.
function Get-Server([string]$Root) {
    $file = Join-Path $Root 'config\server.json'
    if (-not (Test-Path -LiteralPath $file)) { throw "$file does not exist. Run install.ps1 first, or give -Root." }
    $server = Read-Json $file
    $script:UseEventLog = -not $server.noServices
    $settings = Read-Json (Join-Path $Root 'config\appsettings.Production.json')
    $server | Add-Member Root $Root -Force
    $server | Add-Member Settings $settings -Force
    $server | Add-Member FilesPath $settings.Files.RootPath -Force
    $server | Add-Member Address "http://127.0.0.1:$($server.apiPort)" -Force
    return $server
}

function Get-CurrentVersion([string]$Root) { return (Get-Content -LiteralPath (Join-Path $Root 'config\current.txt') -Raw).Trim() }

function Assert-PgTools([string]$PgBin) {
    foreach ($tool in 'psql.exe', 'pg_dump.exe', 'pg_restore.exe') {
        if (-not (Test-Path -LiteralPath (Join-Path $PgBin $tool))) { throw "$tool is not in $PgBin. Correct pgBin in config\server.json (after an update of PostgreSQL its folder has another name)." }
    }
}

# Connects psql, pg_dump and pg_restore by environment variables, so the password is never on a command line.
function Set-PgEnvironment([string]$ConnectionString) {
    $c = New-Object Data.Common.DbConnectionStringBuilder
    $c.set_ConnectionString($ConnectionString)
    $env:PGHOST = $c['Host']
    $env:PGPORT = if ($c.ContainsKey('Port')) { $c['Port'] } else { '5432' }
    $env:PGUSER = $c['Username']
    $env:PGPASSWORD = $c['Password']
    $env:PGDATABASE = $c['Database']
    Set-PgDefaults
}

function Set-PgDefaults {
    $env:PGCLIENTENCODING = 'UTF8'
    $env:PGTZ = 'UTC' # times as text must be equal on every computer
    $env:PGCONNECT_TIMEOUT = '10'
}

function Clear-PgEnvironment {
    foreach ($name in 'PGHOST', 'PGPORT', 'PGUSER', 'PGPASSWORD', 'PGDATABASE', 'PGCLIENTENCODING', 'PGTZ', 'PGCONNECT_TIMEOUT') { [Environment]::SetEnvironmentVariable($name, $null) }
}

# Rows as text, columns separated by |. -w: never ask for a password, because nobody may be there to type it.
function Invoke-Sql([string]$PgBin, [string]$Sql, [string]$Database = $env:PGDATABASE) {
    return Invoke-Program (Join-Path $PgBin 'psql.exe') @('-X', '-w', '-A', '-t', '-q', '-v', 'ON_ERROR_STOP=1', '-d', $Database, '-f', '-') $Sql
}

function Write-ServerLog([string]$Root, [string]$Message, [switch]$Failure) {
    $line = '{0:yyyy-MM-dd HH:mm:ss} {1} {2}' -f (Get-Date), $(if ($Failure) { 'ERROR' } else { 'ok' }), $Message
    Write-Host $line -ForegroundColor $(if ($Failure) { 'Red' } else { 'Gray' })
    try { Add-Content -LiteralPath (Join-Path $Root 'logs\server.log') -Value $line -Encoding UTF8 } catch { Write-Host "(not written to the log: $($_.Exception.Message))" }
    if ($Failure -and $UseEventLog) {
        try { Write-EventLog -LogName Application -Source 'Pharmacy' -EntryType Error -EventId 1 -Message $Message } catch { Write-Host '(not written to the Windows event log)' }
    }
}

# Holds a file open so that two scripts do not disturb each other. Dispose the result to let go.
function Get-Lock([string]$Path, [int]$WaitMinutes, [string]$Busy) {
    $until = (Get-Date).AddMinutes($WaitMinutes)
    while ($true) {
        try { return [IO.File]::Open($Path, 'OpenOrCreate', 'ReadWrite', 'None') }
        catch [IO.IOException] { if ((Get-Date) -ge $until) { throw $Busy } }
        Start-Sleep -Seconds 2
    }
}

function New-Bytes([int]$Count) {
    $bytes = New-Object byte[] $Count
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    $random.GetBytes($bytes)
    return $bytes
}

# The keys that encrypt data in the database, and where that data is. Losing one: docs\operations\RUNBOOK.md.
$Keys = @(
    [pscustomobject]@{ Name = 'Auth:MfaKey'; Section = 'Auth'; Property = 'MfaKey'; What = 'Secrets of two-step sign-in'; Schema = 'identity'; Table = 'user_mfa_factors'; Column = 'encrypted_secret' }
    [pscustomobject]@{ Name = 'Encryption:NationalIdKey'; Section = 'Encryption'; Property = 'NationalIdKey'; What = 'National IDs of patients'; Schema = 'patients'; Table = 'patients'; Column = 'national_id_encrypted' }
)

function New-Key { return [Convert]::ToBase64String((New-Bytes 32)) }

function Test-Key([string]$Text) { try { return [Convert]::FromBase64String($Text).Length -eq 32 } catch { return $false } }

# For servers that were installed before there were such keys. An existing one is never replaced, and none is made when the database
# has data of a key that is gone: a new key would hide that the old one must be found. Added: names. Lost: rows of $Keys.
# The caller applies the settings.
function Add-MissingKeys($Server, [switch]$OldKeyIsLost) {
    $file = Join-Path $Server.Root 'config\appsettings.Production.json'
    $settings = Read-Json $file
    $result = [pscustomobject]@{ Added = @(); Lost = @() }
    foreach ($key in $Keys) {
        if ($settings.($key.Section) -and $settings.($key.Section).($key.Property)) { continue }
        if (-not $OldKeyIsLost -and (Test-EncryptedData $Server $key)) { $result.Lost += $key; continue }
        if (-not $settings.($key.Section)) { $settings | Add-Member $key.Section ([pscustomobject]@{}) -Force }
        $settings.($key.Section) | Add-Member $key.Property (New-Key) -Force
        $result.Added += $key.Name
    }
    if ($result.Added.Count -gt 0) { Write-Settings $file $settings }
    return $result
}

# Whether the database has data that was encrypted with this key. An older version may not have the table or the column yet.
function Test-EncryptedData($Server, $Key) {
    Assert-PgTools $Server.pgBin
    Set-PgEnvironment $Server.Settings.ConnectionStrings.Default
    try {
        if (-not (Invoke-Sql $Server.pgBin "SELECT 1 FROM information_schema.columns WHERE table_schema = '$($Key.Schema)' AND table_name = '$($Key.Table)' AND column_name = '$($Key.Column)';")) { return $false }
        return [bool](Invoke-Sql $Server.pgBin "SELECT 1 FROM $($Key.Schema).$($Key.Table) WHERE $($Key.Column) IS NOT NULL LIMIT 1;")
    }
    finally { Clear-PgEnvironment }
}

function Write-Settings([string]$File, $Settings) {
    Write-Utf8 "$File.new" ($Settings | ConvertTo-Json -Depth 20)
    Move-Item -LiteralPath "$File.new" $File -Force # in one step: a half written file would stop the application
}

# Every value of the settings by its name, for example Email:SmtpHost.
function Get-SettingValues($Node, [string]$Name, [hashtable]$Into) {
    if ($Node -is [Management.Automation.PSCustomObject]) { foreach ($p in $Node.PSObject.Properties) { Get-SettingValues $p.Value $(if ($Name) { "${Name}:$($p.Name)" } else { $p.Name }) $Into } }
    else { $Into[$Name] = ConvertTo-Json $Node -Depth 20 -Compress }
}

# The names of the settings in config that the current version does not use yet. Its own copy is in the folder of its release.
function Get-ChangedSettings($Server) {
    $wanted = @{}; $used = @{}
    Get-SettingValues $Server.Settings '' $wanted
    Get-SettingValues (Read-Json (Join-Path $Server.Root "releases\$(Get-CurrentVersion $Server.Root)\appsettings.Production.json")) '' $used
    return @(@($wanted.Keys) + @($used.Keys) | Select-Object -Unique | Where-Object { $wanted[$_] -cne $used[$_] } | Sort-Object)
}

# Gives the settings in config to the current version and starts it again. When it does not start, the settings from before come back
# in both places, so that they never differ. Returns where the settings from before are kept.
function Use-Settings($Server) {
    $version = Get-CurrentVersion $Server.Root
    $file = Join-Path $Server.Root 'config\appsettings.Production.json'
    $released = Join-Path $Server.Root "releases\$version\appsettings.Production.json"
    $time = Get-Date -Format 'yyyyMMdd-HHmmss'
    $before = Join-Path $Server.Root "config\appsettings.Production.before-$time.json"
    Copy-Item -LiteralPath $released $before
    try {
        Stop-Api $Server
        Copy-Item -LiteralPath $file $released -Force
        Start-Api (Get-Server $Server.Root) $version # the port may have changed, too
    }
    catch {
        $reason = $_.Exception.Message
        Stop-Api $Server
        $refused = Join-Path $Server.Root "config\appsettings.Production.refused-$time.json"
        Move-Item -LiteralPath $file $refused
        Copy-Item -LiteralPath $before $file
        Copy-Item -LiteralPath $before $released -Force
        Start-Api $Server $version
        throw "The application does not start with them, and runs with the settings from before. The refused ones are in $refused. $reason"
    }
    return $before
}

# Only administrators, the system and the given service account. Everything below inherits it.
function Set-Access([string]$Path, [string]$Account, [string]$Right) {
    Invoke-Program 'icacls.exe' @($Path, '/inheritance:r', '/grant:r', '*S-1-5-32-544:(OI)(CI)F', '*S-1-5-18:(OI)(CI)F') | Out-Null
    if ($Account) { Invoke-Program 'icacls.exe' @($Path, '/grant:r', "${Account}:(OI)(CI)$Right") | Out-Null }
}

# The program of a service. Not with sc.exe: 5.1 loses the quotes, and a path with spaces needs them.
function Set-ServiceProgram([string]$Name, [string]$CommandLine) {
    $result = Get-CimInstance Win32_Service -Filter "Name='$Name'" | Invoke-CimMethod -MethodName Change -Arguments @{ PathName = $CommandLine }
    if (-not $result -or $result.ReturnValue -ne 0) { throw "The program of the service $Name could not be changed (code $($result.ReturnValue))." }
}

# In a rehearsal (install.ps1 -NoServices) the program is started as an ordinary process instead of a service.
function Get-RehearsalProcess($Server) {
    $file = Join-Path $Server.Root 'host.pid'
    if (-not (Test-Path -LiteralPath $file)) { return $null }
    $process = Get-Process -Id ([int](Get-Content -LiteralPath $file)) -ErrorAction SilentlyContinue
    if ($process -and $process.Path -and $process.Path.StartsWith("$($Server.Root)\releases\", 'OrdinalIgnoreCase')) { return $process } # another program may have the number by now
}

function Stop-Api($Server) {
    if (-not $Server.noServices) { Stop-Service $ApiService; return }
    $process = Get-RehearsalProcess $Server
    if ($process) { $process | Stop-Process -Force -Confirm:$false; $process.WaitForExit() }
    Remove-Item -LiteralPath (Join-Path $Server.Root 'host.pid') -ErrorAction SilentlyContinue
}

# Starts a version, makes it the current one, and waits until it answers.
function Start-Api($Server, [string]$Version) {
    $folder = Join-Path $Server.Root "releases\$Version"
    $exe = Join-Path $folder 'Pharmacy.Host.exe'
    if (Test-Api $Server) { throw "Another program already answers at $($Server.Address)." }
    if (-not $Server.noServices) {
        Set-ServiceProgram $ApiService "`"$exe`""
        Write-Utf8 (Join-Path $Server.Root 'config\current.txt') $Version
        Start-Service $ApiService
    }
    else {
        Write-Utf8 (Join-Path $Server.Root 'config\current.txt') $Version
        $process = Start-Process $exe -WorkingDirectory $folder -WindowStyle Hidden -PassThru
        Write-Utf8 (Join-Path $Server.Root 'host.pid') "$($process.Id)"
    }
    for ($i = 0; $i -lt 120; $i++) {
        Start-Sleep -Milliseconds 500
        $running = if ($Server.noServices) { -not $process.HasExited } else { (Get-Service $ApiService).Status -ne 'Stopped' }
        if (-not $running) { throw "Version $Version stopped again right after the start. The reason is in $(Join-Path $Server.Root 'logs') or in the Windows event log (Application, source .NET Runtime)." }
        if (Test-Api $Server) { return }
    }
    throw "Version $Version does not answer at $($Server.Address)/health/live after 60 seconds. See $(Join-Path $Server.Root 'logs')."
}

function Test-Api($Server) {
    try { return (Invoke-WebRequest "$($Server.Address)/health/live" -UseBasicParsing -TimeoutSec 5).StatusCode -eq 200 } catch { return $false }
}

# Stops when a package is damaged or was copied only partly. publish.ps1 writes the checksum beside it.
function Assert-Package([string]$Package) {
    if (-not (Test-Path -LiteralPath $Package)) { throw "$Package does not exist." }
    if (-not (Test-Path -LiteralPath "$Package.sha256")) { throw "$Package.sha256 does not exist. Copy it together with the package." }
    if ((Get-FileHash -LiteralPath $Package -Algorithm SHA256).Hash -ne (Get-Content -LiteralPath "$Package.sha256" -Raw).Trim()) { throw "$Package is damaged: its checksum is wrong. Copy it again." }
}

# Unpacks a release beside the others and gives it the settings. Returns its version.
function Add-Release([string]$Root, [string]$Package) {
    Assert-Package $Package
    $unpacked = Join-Path $Root 'releases\unpacking'
    if (Test-Path -LiteralPath $unpacked) { Remove-Item -LiteralPath $unpacked -Recurse -Force } # of an interrupted run
    [IO.Compression.ZipFile]::ExtractToDirectory($Package, $unpacked)
    $versionFile = Join-Path $unpacked 'version.txt'
    if (-not (Test-Path -LiteralPath $versionFile) -or -not (Test-Path -LiteralPath (Join-Path $unpacked 'Pharmacy.Host.exe'))) { Remove-Item -LiteralPath $unpacked -Recurse -Force; throw "$Package is not a release made by publish.ps1." }
    $version = @(Get-Content -LiteralPath $versionFile)[0].Trim()
    $folder = Join-Path $Root "releases\$version"
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $unpacked -Recurse -Force; throw "Version $version is already installed in $folder. To run it use update.ps1 -BackTo $version. Every release needs its own version." }
    Copy-Item -LiteralPath (Join-Path $Root 'config\appsettings.Production.json') $unpacked
    Rename-Item -LiteralPath $unpacked $version
    return $version
}

# Applies the migrations of a release. Every script is one transaction: a failed one leaves nothing, but those before it stay.
function Invoke-Migrations([string]$Root, [string]$Version) {
    Invoke-HostCommand $Root $Version @('migrate') | Out-Null
}

function Invoke-HostCommand([string]$Root, [string]$Version, [string[]]$Arguments) {
    $folder = Join-Path $Root "releases\$Version"
    Push-Location -LiteralPath $folder # the settings are read from the current folder
    try { return Invoke-Program (Join-Path $folder 'Pharmacy.Host.exe') $Arguments } finally { Pop-Location }
}

# Files of the web application. Older files stay, because a page that is still open may ask for them.
function Copy-WebFiles([string]$Root, [string]$Version) {
    Copy-Item (Join-Path $Root "releases\$Version\web\*") (Join-Path $Root 'web') -Recurse -Force
}

# One line per table with its number of rows, then the totals that a restore must not change. The last line must end with 0.
$FiguresSql = @'
SELECT 'rows ' || n.nspname || '.' || c.relname || '|' ||
    (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', n.nspname, c.relname), false, true, '')))[1]::text
FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
WHERE c.relkind = 'r' AND n.nspname <> 'information_schema' AND n.nspname NOT LIKE 'pg\_%'
ORDER BY 1;
SELECT 'total stock on hand (base units)|' || COALESCE(sum(on_hand), 0) FROM inventory.batch_balances;
SELECT 'total stock ledger (base units)|' || COALESCE(sum(quantity_delta), 0) FROM inventory.stock_movements;
SELECT 'total stock value at cost|' || COALESCE(sum(round(l.on_hand * b.unit_cost, 2)), 0) FROM inventory.batch_balances l JOIN inventory.batches b ON b.id = l.batch_id;
SELECT 'total sales|' || COALESCE(sum(total_amount), 0) FROM sales.sales;
SELECT 'total payments|' || COALESCE(sum(amount), 0) FROM sales.payments;
SELECT 'total cash movements|' || COALESCE(sum(amount), 0) FROM sales.cash_movements;
SELECT 'newest audit entry|' || COALESCE(max(occurred_at)::text, 'none') FROM platform.audit_logs;
SELECT 'migrations|' || count(*) || ', newest applied ' || max(applied_at)::text FROM public.schema_migrations;
SELECT 'batches whose balance differs from the ledger|' || count(*) FROM inventory.batch_balances l
    LEFT JOIN (SELECT batch_id, sum(quantity_delta) AS total FROM inventory.stock_movements GROUP BY batch_id) m USING (batch_id) WHERE l.on_hand <> COALESCE(m.total, 0);
'@

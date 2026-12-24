# Shared by the scripts in this folder. Windows PowerShell 5.1 or later; ASCII only, because 5.1 reads files without BOM as ANSI.
$ErrorActionPreference = 'Stop'
$ApiService = 'PharmacyApi'
$WebService = 'PharmacyWeb'
$ApiAddress = 'http://127.0.0.1:5080'

# Runs a program and returns its output as lines of text. Stops with that text when the program fails.
function Invoke-Program([string]$Exe, [string[]]$Arguments, [string]$InputText) {
    $ErrorActionPreference = 'Continue' # 5.1 treats every line on stderr as an error otherwise
    if ($InputText) { $output = $InputText | & $Exe @Arguments 2>&1 } else { $output = & $Exe @Arguments 2>&1 }
    $code = $LASTEXITCODE
    $lines = @($output | ForEach-Object { "$_" })
    if ($code -ne 0) { throw "$(Split-Path $Exe -Leaf) failed with code ${code}: $($lines -join ' ')" }
    return $lines
}

function Write-Utf8([string]$Path, [string]$Text) {
    [IO.File]::WriteAllText($Path, $Text, (New-Object Text.UTF8Encoding $false))
}

# server.json (paths) and appsettings.Production.json (settings of the application, with secrets) are in <root>\config.
function Get-Server([string]$Root) {
    $file = Join-Path $Root 'config\server.json'
    if (-not (Test-Path $file)) { throw "$file does not exist. Run install.ps1 first, or give -Root." }
    $server = Get-Content $file -Raw -Encoding UTF8 | ConvertFrom-Json
    $server | Add-Member Root $Root -Force
    $settings = Get-Content (Join-Path $Root 'config\appsettings.Production.json') -Raw -Encoding UTF8 | ConvertFrom-Json
    $server | Add-Member Settings $settings -Force
    $server | Add-Member FilesPath $settings.Files.RootPath -Force
    return $server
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
    $env:PGCLIENTENCODING = 'UTF8'
    $env:PGTZ = 'UTC' # times as text must be equal on every computer
}

# Rows as text, columns separated by |.
function Invoke-Sql([string]$PgBin, [string]$Sql, [string]$Database = $env:PGDATABASE) {
    return Invoke-Program (Join-Path $PgBin 'psql.exe') @('-X', '-A', '-t', '-q', '-v', 'ON_ERROR_STOP=1', '-d', $Database, '-f', '-') $Sql
}

function Write-ServerLog([string]$Root, [string]$Message, [switch]$Failure) {
    $line = '{0:yyyy-MM-dd HH:mm:ss} {1} {2}' -f (Get-Date), $(if ($Failure) { 'ERROR' } else { 'ok' }), $Message
    Add-Content -Path (Join-Path $Root 'logs\server.log') -Value $line -Encoding UTF8
    if ($Failure) {
        Write-Host $line -ForegroundColor Red
        try { Write-EventLog -LogName Application -Source 'Pharmacy' -EntryType Error -EventId 1 -Message $Message } catch { Write-Host '(not written to the Windows event log: it needs an administrator)' }
    }
    else { Write-Host $line }
}

# The release that runs. In a rehearsal (install.ps1 -NoServices) the program is started as an ordinary process instead of a service.
function Stop-Api($Server) {
    if (-not $Server.noServices) { Stop-Service $ApiService; return }
    $file = Join-Path $Server.Root 'host.pid'
    if (Test-Path $file) {
        $process = Get-Process -Id ([int](Get-Content $file)) -ErrorAction SilentlyContinue
        if ($process -and $process.ProcessName -eq 'Pharmacy.Host') { $process | Stop-Process -Force; $process.WaitForExit() }
        Remove-Item $file
    }
}

function Start-Api($Server, [string]$Version) {
    $folder = Join-Path $Server.Root "releases\$Version"
    $exe = Join-Path $folder 'Pharmacy.Host.exe'
    if (-not $Server.noServices) {
        Invoke-Program 'sc.exe' @('config', $ApiService, 'binPath=', "`"$exe`"") | Out-Null
        Start-Service $ApiService
    }
    else {
        $process = Start-Process $exe -WorkingDirectory $folder -WindowStyle Hidden -PassThru
        Write-Utf8 (Join-Path $Server.Root 'host.pid') "$($process.Id)"
    }
    for ($i = 0; $i -lt 60; $i++) {
        Start-Sleep -Seconds 1
        if (Test-Api) { return }
    }
    throw "Version $Version does not answer at $ApiAddress/health/live after 60 seconds. See $(Join-Path $Server.Root 'logs')."
}

function Test-Api {
    try { return (Invoke-WebRequest "$ApiAddress/health/live" -UseBasicParsing -TimeoutSec 5).StatusCode -eq 200 } catch { return $false }
}

# Unpacks a release beside the others and gives it the settings. Returns its version.
function Add-Release([string]$Root, [string]$Package) {
    $version = [IO.Path]::GetFileNameWithoutExtension($Package) -replace '^pharmacy-', ''
    $folder = Join-Path $Root "releases\$version"
    if (Test-Path $folder) { throw "Version $version is already in $folder. Every release needs its own version." }
    Expand-Archive $Package $folder
    if (-not (Test-Path (Join-Path $folder 'Pharmacy.Host.exe'))) { Remove-Item $folder -Recurse -Force; throw "$Package is not a release made by publish.ps1." }
    Copy-Item (Join-Path $Root 'config\appsettings.Production.json') $folder
    return $version
}

# Applies the migrations of a release. Every script is one transaction, so a failed one changes nothing.
function Invoke-Migrations([string]$Root, [string]$Version) {
    $folder = Join-Path $Root "releases\$Version"
    Push-Location $folder
    try { Invoke-Program (Join-Path $folder 'Pharmacy.Host.exe') @('migrate') | Out-Null } finally { Pop-Location }
}

# Files of the web application. Older files stay, because a page that is still open may ask for them.
function Copy-WebFiles([string]$Root, [string]$Version) {
    Copy-Item (Join-Path $Root "releases\$Version\web\*") (Join-Path $Root 'web') -Recurse -Force
}

# One line per table with its number of rows, then the totals that must not change by a restore.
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
SELECT 'newest migration|' || max(name) FROM public.schema_migrations;
SELECT 'batches whose balance differs from the ledger|' || count(*) FROM inventory.batch_balances l
    LEFT JOIN (SELECT batch_id, sum(quantity_delta) AS total FROM inventory.stock_movements GROUP BY batch_id) m USING (batch_id) WHERE l.on_hand <> COALESCE(m.total, 0);
'@

<#
.SYNOPSIS
  Starts the local PostgreSQL, the API and the web app for development.

.DESCRIPTION
  db   - start PostgreSQL 18 on port 5434 (tools/db-local, no Docker, no installer)
  api  - run the ASP.NET Core host on http://localhost:5080
  web  - run the Vite dev server on http://localhost:5173
  all  - db, then api and web in two new windows

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts/dev/run.ps1 all
#>
param([ValidateSet('db', 'api', 'web', 'all')][string]$Target = 'all')

$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$connection = 'Host=127.0.0.1;Port=5434;Username=pms_owner;Password=pms_dev_password;Database=pharmacy_dev'

function Start-Db {
    Push-Location (Join-Path $root 'tools/db-local')
    try {
        if (-not (Test-Path node_modules)) { npm install --no-audit --no-fund }
        npm run --silent start
    }
    finally { Pop-Location }
}

switch ($Target) {
    'db' { Start-Db }
    'api' {
        $env:ConnectionStrings__Default = $connection
        dotnet run --project (Join-Path $root 'src/Host/Pharmacy.Host') --urls http://localhost:5080
    }
    'web' {
        Push-Location (Join-Path $root 'web')
        try {
            if (-not (Test-Path node_modules)) { npm install --no-audit --no-fund }
            npm run dev
        }
        finally { Pop-Location }
    }
    'all' {
        Start-Db
        Start-Process powershell -ArgumentList '-NoExit', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, 'api'
        Start-Process powershell -ArgumentList '-NoExit', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, 'web'
        Write-Host 'API: http://localhost:5080/health/live   Web: http://localhost:5173'
    }
}

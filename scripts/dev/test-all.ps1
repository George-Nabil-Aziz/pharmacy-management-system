<#
.SYNOPSIS
  Runs every check in one go: starts the local PostgreSQL if needed, then backend tests, frontend tests/build/lint,
  and the documentation validator. Exits with a non-zero code when anything fails.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts/dev/test-all.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$failures = @()

function Invoke-Step([string]$name, [scriptblock]$action) {
    Write-Host "`n=== $name ===" -ForegroundColor Cyan
    & $action
    if ($LASTEXITCODE -ne 0) {
        Write-Host "FAILED: $name" -ForegroundColor Red
        $script:failures += $name
    }
}

Push-Location $root
try {
    Invoke-Step 'Local PostgreSQL (tools/db-local)' {
        Push-Location tools/db-local
        if (-not (Test-Path node_modules)) { npm install --no-audit --no-fund | Out-Host }
        npm run --silent start | Out-Host
        Pop-Location
    }
    Invoke-Step 'Backend tests' { dotnet test --nologo | Out-Host }
    Invoke-Step 'Frontend tests' { Push-Location web; npx vitest run | Out-Host; Pop-Location }
    Invoke-Step 'Frontend type-check and build' { Push-Location web; npm run --silent build | Out-Host; Pop-Location }
    Invoke-Step 'Frontend lint' { Push-Location web; npm run --silent lint | Out-Host; Pop-Location }
    Invoke-Step 'Documentation validation' { node scripts/docs/docs-check.mjs | Out-Host }
}
finally {
    Pop-Location
}

if ($failures.Count -gt 0) {
    Write-Host "`n$($failures.Count) step(s) failed: $($failures -join ', ')" -ForegroundColor Red
    exit 1
}
Write-Host "`nAll checks passed." -ForegroundColor Green

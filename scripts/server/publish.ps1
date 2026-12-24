<#
.SYNOPSIS
  Builds a release on the development computer: artifacts\pharmacy-<version>.zip with the API, the web application and these scripts.

.DESCRIPTION
  The API contains the .NET runtime, so the server needs none. Run scripts\dev\test-all.ps1 first.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\server\publish.ps1 -Version 1.0.0
#>
param([Parameter(Mandatory)][ValidatePattern('^[0-9A-Za-z][0-9A-Za-z.\-]{0,30}$')][string]$Version, [string]$Output)
. (Join-Path $PSScriptRoot 'common.ps1')

$repository = Resolve-Path (Join-Path $PSScriptRoot '..\..')
if (-not $Output) { $Output = Join-Path $repository 'artifacts' }
$package = Join-Path $Output "pharmacy-$Version.zip"
if (Test-Path $package) { throw "$package exists already. Every release needs its own version." }
$folder = Join-Path $Output "build-$Version"
try {
    Invoke-Program 'dotnet' @('publish', "$repository\src\Host\Pharmacy.Host", '-c', 'Release', '-r', 'win-x64', '--self-contained', '-o', $folder, '--nologo', '-v', 'q') | Out-Null
    Remove-Item (Join-Path $folder 'appsettings.Development.json')
    Push-Location (Join-Path $repository 'web')
    try {
        if (-not (Test-Path node_modules)) { Invoke-Program 'npm.cmd' @('ci', '--no-audit', '--no-fund') | Out-Null }
        Invoke-Program 'npm.cmd' @('run', '--silent', 'build', '--', '--outDir', "$folder\web", '--emptyOutDir') | Out-Null
    }
    finally { Pop-Location }
    Copy-Item $PSScriptRoot "$folder\scripts" -Recurse
    Compress-Archive "$folder\*" $package
    Write-Host "$package ($([math]::Round((Get-Item $package).Length / 1MB)) MB)"
}
finally { if (Test-Path $folder) { Remove-Item $folder -Recurse -Force } }

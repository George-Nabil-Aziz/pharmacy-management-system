<#
.SYNOPSIS
  Builds a release on the development computer: artifacts\pharmacy-<version>.zip with the API, the web application and these
  scripts, and beside it the checksum. Copy both files to the server.

.DESCRIPTION
  The API contains the .NET runtime, so the server needs none. Run scripts\dev\test-all.ps1 first.
  version.txt in the package holds the version and the commit it was built from.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File scripts\server\publish.ps1 -Version 1.0.0
#>
param([Parameter(Mandatory)][ValidatePattern('^[0-9A-Za-z][0-9A-Za-z.\-]{0,30}$')][string]$Version, [string]$Output)
. (Join-Path $PSScriptRoot 'common.ps1')

$repository = Get-FullPath (Join-Path $PSScriptRoot '..\..')
$Output = if ($Output) { Get-FullPath $Output } else { Join-Path $repository 'artifacts' }
$package = Join-Path $Output "pharmacy-$Version.zip"
$folder = Join-Path $Output "build-$Version"
try {
    if (Test-Path -LiteralPath $package) { throw "$package exists already. Every release needs its own version." }
    $commit = "$(Invoke-Program 'git' @('-C', $repository, 'rev-parse', 'HEAD'))"
    if (Invoke-Program 'git' @('-C', $repository, 'status', '--porcelain')) { $commit += ' with changes that are not committed'; Write-Warning 'There are changes that are not committed. Do not install this package in a pharmacy.' }

    Invoke-Program 'dotnet' @('publish', "$repository\src\Host\Pharmacy.Host", '-c', 'Release', '-r', 'win-x64', '--self-contained', '-o', $folder, '--nologo', '-v', 'q') | Out-Null
    Remove-Item -LiteralPath (Join-Path $folder 'appsettings.Development.json')
    Push-Location -LiteralPath (Join-Path $repository 'web')
    try {
        if (-not (Test-Path node_modules)) { Invoke-Program 'npm.cmd' @('ci', '--no-audit', '--no-fund') | Out-Null }
        Invoke-Program 'npm.cmd' @('run', '--silent', 'build', '--', '--outDir', "$folder\web", '--emptyOutDir') | Out-Null
    }
    finally { Pop-Location }
    New-Item -ItemType Directory "$folder\scripts" | Out-Null
    Copy-Item "$PSScriptRoot\*.ps1", "$PSScriptRoot\Caddyfile" "$folder\scripts"
    Write-Utf8 "$folder\version.txt" "$Version`r`n$commit`r`n"
    [IO.Compression.ZipFile]::CreateFromDirectory($folder, "$folder.zip")
    Write-Utf8 "$package.sha256" (Get-FileHash -LiteralPath "$folder.zip" -Algorithm SHA256).Hash
    Move-Item -LiteralPath "$folder.zip" $package # only a complete package gets the name
    Write-Host "$package ($([math]::Round((Get-Item -LiteralPath $package).Length / 1MB)) MB)"
}
catch { Write-Host "NOT PUBLISHED: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
finally { foreach ($leftover in $folder, "$folder.zip") { if (Test-Path -LiteralPath $leftover) { Remove-Item -LiteralPath $leftover -Recurse -Force } } }

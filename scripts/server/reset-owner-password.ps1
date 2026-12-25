<#
.SYNOPSIS
  Gives an owner who forgot the password a temporary one. Only for an owner; the owner helps everybody else.

.DESCRIPTION
  Shows the password once on this screen and stores it nowhere. It ends a lockout and every session of the owner, who must
  choose a new password at the next sign-in. The audit log records it ("Password reset", by the operator).

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File C:\Pharmacy\scripts\reset-owner-password.ps1 -Email owner@pharmacy.example
#>
param([string]$Root = 'C:\Pharmacy', [Parameter(Mandatory)][string]$Email)
. (Join-Path $PSScriptRoot 'common.ps1')
$Root = Get-FullPath $Root
try {
    Get-Server $Root | Out-Null
    Invoke-HostCommand $Root (Get-CurrentVersion $Root) @('reset-owner-password', $Email) | Where-Object { $_ -notlike '{*' } | Write-Host # without lines of the log
}
catch { Write-Host "NOT CHANGED: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }

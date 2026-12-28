<#
.SYNOPSIS
  Lets an owner in again who forgot the password or lost the telephone of two-step sign-in. Only for an owner; the owner helps everybody else.

.DESCRIPTION
  Shows a temporary password once on this screen and stores it nowhere. It turns off two-step sign-in for this owner and ends a
  lockout and every session. The owner must choose a new password at the next sign-in and can then turn two-step sign-in on again.
  The audit log records it ("Password reset", by the operator).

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

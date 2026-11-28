[CmdletBinding()]
param(
    [switch]$RemoveCert
)

$ErrorActionPreference = 'Stop'

$packages = Get-AppxPackage -Name "Jiggy.Isla"
if ($packages) {
    $packages | Remove-AppxPackage
    Write-Host "Removed sparse package Jiggy.Isla."
} else {
    Write-Host "Sparse package Jiggy.Isla is not currently registered."
}

if ($RemoveCert) {
    $userCerts = Get-ChildItem -Path "Cert:\CurrentUser\My" | Where-Object { $_.Subject -eq "CN=Isla" }
    foreach ($c in $userCerts) {
        Remove-Item -Path $c.PSPath -Force
        Write-Host "Removed certificate $($c.Thumbprint) from Cert:\CurrentUser\My."
    }

    $machineCerts = Get-ChildItem -Path "Cert:\LocalMachine\TrustedPeople" -ErrorAction SilentlyContinue |
        Where-Object { $_.Subject -eq "CN=Isla" }
    if ($machineCerts) {
        $isElevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
            [Security.Principal.WindowsBuiltInRole]::Administrator
        )
        foreach ($c in $machineCerts) {
            if ($isElevated) {
                Remove-Item -Path $c.PSPath -Force
                Write-Host "Removed certificate $($c.Thumbprint) from Cert:\LocalMachine\TrustedPeople."
            } else {
                Write-Host "Run in an elevated PowerShell to remove machine trust:" -ForegroundColor Yellow
                Write-Host "  Remove-Item -Path `"$($c.PSPath)`" -Force" -ForegroundColor Cyan
            }
        }
    }

    $cerPath = Join-Path $PSScriptRoot "Isla.cer"
    if (Test-Path $cerPath) {
        Remove-Item -Path $cerPath -Force
        Write-Host "Removed exported certificate '$cerPath'."
    }
}

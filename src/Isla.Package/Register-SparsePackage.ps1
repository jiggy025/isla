[CmdletBinding()]
param(
    [string]$ExternalLocation,
    [switch]$BuildOnly,
    [string]$OutputMsix
)

$ErrorActionPreference = 'Stop'

function Find-WindowsSdkTool {
    param([Parameter(Mandatory)][string]$ToolName)

    $candidates = Get-ChildItem -Path "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\$ToolName" -ErrorAction SilentlyContinue |
        Sort-Object {
            $verText = $_.Directory.Parent.Name
            $parsed = [version]::new(0, 0)
            if ([version]::TryParse($verText, [ref]$parsed)) { $parsed } else { [version]::new(0, 0) }
        } -Descending

    $tool = $candidates | Select-Object -First 1
    if (-not $tool) {
        throw "Could not find $ToolName under 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64'. Install the Windows 10/11 SDK."
    }
    return $tool.FullName
}

$makeAppx = Find-WindowsSdkTool -ToolName "makeappx.exe"
$signTool = if (-not $BuildOnly) { Find-WindowsSdkTool -ToolName "signtool.exe" } else { $null }

$packageSourceDir = $PSScriptRoot
$manifestPath = Join-Path $packageSourceDir "AppxManifest.xml"
$assetsDir = Join-Path $packageSourceDir "Assets"

if (-not (Test-Path $manifestPath)) {
    throw "AppxManifest.xml not found at '$manifestPath'."
}
if (-not (Test-Path $assetsDir)) {
    throw "Assets directory not found at '$assetsDir'."
}

$msixPath = if ([string]::IsNullOrWhiteSpace($OutputMsix)) {
    Join-Path $packageSourceDir "Isla.msix"
} else {
    $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputMsix)
}

$msixParent = Split-Path -Parent $msixPath
if (-not [string]::IsNullOrWhiteSpace($msixParent) -and -not (Test-Path $msixParent)) {
    New-Item -ItemType Directory -Path $msixParent -Force | Out-Null
}

$stagingDir = Join-Path ([IO.Path]::GetTempPath()) ("IslaSparsePkg_" + [Guid]::NewGuid().ToString("N"))

try {
    New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null
    Copy-Item -Path $manifestPath -Destination (Join-Path $stagingDir "AppxManifest.xml") -Force
    Copy-Item -Path $assetsDir -Destination (Join-Path $stagingDir "Assets") -Recurse -Force

    Write-Host "Packing sparse package via: $makeAppx"
    & $makeAppx pack /o /d $stagingDir /p $msixPath /nv
    if ($LASTEXITCODE -ne 0) {
        throw "makeappx.exe failed with exit code $LASTEXITCODE."
    }

    if ($BuildOnly) {
        Write-Host "BuildOnly complete. Built package: $msixPath"
        return
    }

    if ([string]::IsNullOrWhiteSpace($ExternalLocation)) {
        $defaultRelease = Join-Path $packageSourceDir "..\Isla\bin\Release\net10.0-windows10.0.19041.0"
        $ExternalLocation = [IO.Path]::GetFullPath($defaultRelease)
    } else {
        $ExternalLocation = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ExternalLocation)
    }

    $externalExe = Join-Path $ExternalLocation "Isla.exe"
    if (-not (Test-Path $externalExe)) {
        throw "Isla.exe was not found in ExternalLocation '$ExternalLocation'. Build Isla first or pass -ExternalLocation."
    }

    $now = Get-Date
    $cert = Get-ChildItem -Path "Cert:\CurrentUser\My" |
        Where-Object {
            $_.HasPrivateKey -and
            $_.Subject -eq "CN=Isla" -and
            $_.NotAfter -gt $now -and
            ($_.EnhancedKeyUsageList | Where-Object { $_.ObjectId -eq "1.3.6.1.5.5.7.3.3" })
        } |
        Sort-Object NotAfter -Descending |
        Select-Object -First 1

    if (-not $cert) {
        Write-Host "Creating self-signed code-signing certificate CN=Isla in Cert:\CurrentUser\My..."
        $cert = New-SelfSignedCertificate `
            -Type Custom `
            -Subject "CN=Isla" `
            -KeyUsage DigitalSignature `
            -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3") `
            -CertStoreLocation "Cert:\CurrentUser\My"
    } else {
        Write-Host "Reusing existing CN=Isla certificate ($($cert.Thumbprint))."
    }

    $cerPath = Join-Path $packageSourceDir "Isla.cer"
    Export-Certificate -Cert $cert -FilePath $cerPath | Out-Null

    $trustedPath = "Cert:\LocalMachine\TrustedPeople\$($cert.Thumbprint)"
    if (-not (Test-Path $trustedPath)) {
        $isElevated = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
            [Security.Principal.WindowsBuiltInRole]::Administrator
        )
        $importCmd = "Import-Certificate -FilePath `"$cerPath`" -CertStoreLocation Cert:\LocalMachine\TrustedPeople"

        if ($isElevated) {
            $reply = Read-Host "Certificate CN=Isla ($($cert.Thumbprint)) is not yet in Cert:\LocalMachine\TrustedPeople. Import it now? [y/N]"
            if ($reply -match '^[Yy]') {
                Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\LocalMachine\TrustedPeople" | Out-Null
            } else {
                throw "Certificate trust is required before registering. Run (elevated): $importCmd"
            }
        } else {
            Write-Host ""
            Write-Host "Certificate CN=Isla is not trusted in LocalMachine\TrustedPeople yet." -ForegroundColor Yellow
            Write-Host "Run this command once in an elevated (Administrator) PowerShell:" -ForegroundColor Yellow
            Write-Host "  $importCmd" -ForegroundColor Cyan
            Write-Host ""
            throw "Certificate is not yet in Cert:\LocalMachine\TrustedPeople. Trust it first, then re-run Register-SparsePackage.ps1."
        }
    }

    Write-Host "Signing package with thumbprint $($cert.Thumbprint)..."
    & $signTool sign /fd SHA256 /sha1 $cert.Thumbprint $msixPath
    if ($LASTEXITCODE -ne 0) {
        throw "signtool.exe failed with exit code $LASTEXITCODE."
    }

    $existingPackages = Get-AppxPackage -Name "Jiggy.Isla"
    if ($existingPackages) {
        Write-Host "Removing existing sparse package registration for Jiggy.Isla..."
        $existingPackages | Remove-AppxPackage
    }

    Write-Host "Registering sparse package Jiggy.Isla with ExternalLocation '$ExternalLocation'..."
    Add-AppxPackage -Path $msixPath -ExternalLocation $ExternalLocation
    Write-Host "Sparse package Jiggy.Isla registered successfully."
}
finally {
    if (Test-Path $stagingDir) {
        Remove-Item -Path $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

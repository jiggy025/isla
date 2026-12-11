<#
.SYNOPSIS
    Builds a self-contained Windows x64 release of Isla:
    - Isla-win-Setup.exe (1-click Velopack installer, no admin UAC, no .NET prerequisite, GitHub auto-updates)
    - Isla-win-Portable.zip
    - Velopack delta/full update feed files for GitHub Releases
    - Optional Microsoft Store MSIX (-IncludeStoreMsix)
#>
[CmdletBinding()]
param(
    [string]$Version = "1.0.0",
    [string]$OutputDir = "releases",
    [string]$ModulesDir = "",
    [switch]$IncludeStoreMsix,
    [string]$StorePackageName = "Jiggy.Isla",
    [string]$StorePublisher = "CN=Isla",
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$solutionPath = Join-Path $repoRoot "Isla.slnx"
$appProject = Join-Path $repoRoot "src\Isla\Isla.csproj"
$hookProject = Join-Path $repoRoot "src\Isla.Hook\Isla.Hook.csproj"
$iconPath = Join-Path $repoRoot "src\Isla\Assets\Isla.ico"
$storeManifestTemplate = Join-Path $repoRoot "src\Isla.Package\AppxManifest.Store.xml"
$packageAssetsDir = Join-Path $repoRoot "src\Isla.Package\Assets"

$resolvedOutput = if ([IO.Path]::IsPathRooted($OutputDir)) { $OutputDir } else { Join-Path $repoRoot $OutputDir }
$stagingRoot = Join-Path ([IO.Path]::GetTempPath()) ("IslaRelease_" + [Guid]::NewGuid().ToString("N"))
$publishDir = Join-Path $stagingRoot "publish"
$hookPublishDir = Join-Path $stagingRoot "hook"
$msixStageDir = Join-Path $stagingRoot "msix"

function Find-MakeAppx {
    $candidates = Get-ChildItem -Path "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\makeappx.exe" -ErrorAction SilentlyContinue |
        Sort-Object {
            $verText = $_.Directory.Parent.Name
            $parsed = [version]::new(0, 0)
            if ([version]::TryParse($verText, [ref]$parsed)) { $parsed } else { [version]::new(0, 0) }
        } -Descending
    $tool = $candidates | Select-Object -First 1
    if (-not $tool) {
        throw "Could not find makeappx.exe under 'C:\Program Files (x86)\Windows Kits\10\bin\*\x64'. Install the Windows 10/11 SDK."
    }
    return $tool.FullName
}

try {
    if (-not $SkipTests) {
        Write-Host "==> Running Release test suite..." -ForegroundColor Cyan
        & dotnet test $solutionPath -c Release
        if ($LASTEXITCODE -ne 0) { throw "Release tests failed." }
    }

    New-Item -ItemType Directory -Path $publishDir, $hookPublishDir, $resolvedOutput -Force | Out-Null

    Write-Host "==> Publishing self-contained Isla (win-x64, v$Version)..." -ForegroundColor Cyan
    & dotnet publish $appProject `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:Version=$Version `
        -p:PublishReadyToRun=false `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish Isla failed." }

    Write-Host "==> Publishing self-contained Isla.Hook (win-x64, v$Version)..." -ForegroundColor Cyan
    & dotnet publish $hookProject `
        -c Release `
        -r win-x64 `
        --self-contained true `
        -p:Version=$Version `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -o $hookPublishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish Isla.Hook failed." }

    # Ensure the self-contained Isla.Hook.exe + runtimeconfig sit cleanly alongside Isla.exe.
    foreach ($hookFile in @("Isla.Hook.exe", "Isla.Hook.dll", "Isla.Hook.deps.json", "Isla.Hook.runtimeconfig.json")) {
        $src = Join-Path $hookPublishDir $hookFile
        if (Test-Path $src) {
            Copy-Item -Path $src -Destination (Join-Path $publishDir $hookFile) -Force
        }
    }

    if (-not (Test-Path (Join-Path $publishDir "Isla.exe"))) { throw "Published Isla.exe missing." }
    if (-not (Test-Path (Join-Path $publishDir "Isla.Hook.exe"))) { throw "Published Isla.Hook.exe missing." }

    # Package identity for the Inbox: a small signed "sparse" package shipped next to Isla.exe.
    # The installer hooks register it for the install folder (see SparsePackageSetup.cs).
    # Needs the Windows SDK and the CN=Isla code-signing cert; without them (e.g. CI) the
    # release still builds, just without notifications.
    Write-Host "==> Building package identity (Isla.Identity.msix)..." -ForegroundColor Cyan
    $identityMsix = Join-Path $publishDir "Isla.Identity.msix"
    $signTool = Get-ChildItem -Path "C:\Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
        Sort-Object { $v = [version]::new(0, 0); [void][version]::TryParse($_.Directory.Parent.Name, [ref]$v); $v } -Descending |
        Select-Object -First 1
    $identityCert = Get-ChildItem -Path "Cert:\CurrentUser\My" |
        Where-Object {
            $_.HasPrivateKey -and $_.Subject -eq "CN=Isla" -and $_.NotAfter -gt (Get-Date) -and
            ($_.EnhancedKeyUsageList | Where-Object { $_.ObjectId -eq "1.3.6.1.5.5.7.3.3" })
        } |
        Sort-Object NotAfter -Descending | Select-Object -First 1
    if (-not $signTool -or -not $identityCert) {
        Write-Warning "Skipping Isla.Identity.msix (needs signtool.exe and the CN=Isla certificate). The Inbox will stay off in this build."
    } else {
        & (Join-Path $repoRoot "src\Isla.Package\Register-SparsePackage.ps1") -BuildOnly -OutputMsix $identityMsix | Out-Null
        & $signTool.FullName sign /fd SHA256 /sha1 $identityCert.Thumbprint $identityMsix | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "Signing Isla.Identity.msix failed." }
        Write-Host "    signed with $($identityCert.Thumbprint)"
    }

    if (-not [string]::IsNullOrWhiteSpace($ModulesDir)) {
        if (-not (Test-Path $ModulesDir)) {
            throw "ModulesDir '$ModulesDir' does not exist."
        }
        $stagedModulesDir = Join-Path $publishDir "modules"
        New-Item -ItemType Directory -Path $stagedModulesDir -Force | Out-Null
        Write-Host "==> Bundling external modules from '$ModulesDir'..." -ForegroundColor Cyan
        Copy-Item -Path (Join-Path $ModulesDir "*") -Destination $stagedModulesDir -Recurse -Force
    }

    Write-Host "==> Restoring Velopack CLI tool (vpk)..." -ForegroundColor Cyan
    Push-Location $repoRoot
    try {
        & dotnet tool restore
        if ($LASTEXITCODE -ne 0) { throw "dotnet tool restore failed." }

        Write-Host "==> Packing Velopack installer (Isla-win-Setup.exe + Portable.zip)..." -ForegroundColor Cyan
        & dotnet vpk pack `
            --packId Isla `
            --packVersion $Version `
            --packDir $publishDir `
            --mainExe Isla.exe `
            --packTitle "Isla" `
            --packAuthors "Jiggy" `
            --runtime win-x64 `
            --icon $iconPath `
            --outputDir $resolvedOutput
        if ($LASTEXITCODE -ne 0) { throw "vpk pack failed." }
    }
    finally {
        Pop-Location
    }

    if ($IncludeStoreMsix) {
        Write-Host "==> Packing Microsoft Store MSIX (v$Version)..." -ForegroundColor Cyan
        $makeAppx = Find-MakeAppx
        New-Item -ItemType Directory -Path $msixStageDir -Force | Out-Null
        Copy-Item -Path (Join-Path $publishDir "*") -Destination $msixStageDir -Recurse -Force
        Copy-Item -Path $packageAssetsDir -Destination (Join-Path $msixStageDir "Assets") -Recurse -Force

        # Stamp version, package name, and publisher into AppxManifest.xml for Store submission.
        [xml]$manifestXml = Get-Content -Path $storeManifestTemplate -Raw -Encoding UTF8
        $manifestVersion = if ($Version -match '^\d+\.\d+\.\d+\.\d+$') { $Version } else { "$Version.0" }
        $manifestXml.Package.Identity.Version = $manifestVersion
        $manifestXml.Package.Identity.Name = $StorePackageName
        $manifestXml.Package.Identity.Publisher = $StorePublisher
        $stagedManifest = Join-Path $msixStageDir "AppxManifest.xml"
        $manifestXml.Save($stagedManifest)

        $msixOutput = Join-Path $resolvedOutput "Isla-$Version-store.msix"
        & $makeAppx pack /o /d $msixStageDir /p $msixOutput
        if ($LASTEXITCODE -ne 0) { throw "makeappx.exe failed with exit code $LASTEXITCODE." }
        Write-Host "    Store MSIX: $msixOutput" -ForegroundColor Green
    }

    Write-Host ""
    Write-Host "==> Release artifacts ready in: $resolvedOutput" -ForegroundColor Green
    Get-ChildItem -Path $resolvedOutput | Select-Object Name, @{Name="SizeMB";Expression={[Math]::Round($_.Length / 1MB, 2)}} | Format-Table -AutoSize
}
finally {
    if (Test-Path $stagingRoot) {
        Remove-Item -Path $stagingRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}

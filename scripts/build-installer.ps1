<#
.SYNOPSIS
    Publishes Mochi as a self-contained win-x64 application and compiles the Inno Setup .exe installer.

.PARAMETER Version
    Semantic version for the build and installer filename. Defaults to <Version> in Mochi.App.csproj.

.PARAMETER Runtime
    Target .NET RuntimeIdentifier. Defaults to win-x64.

.PARAMETER OutputDir
    Directory where the compiled installer .exe is placed. Defaults to <repo>\artifacts.

.PARAMETER CertThumbprint
    Optional SHA-1 thumbprint of a trusted code-signing certificate in the Windows Cert Store.
    When provided, signs published app binaries and the generated installer .exe.

.PARAMETER TimestampUrl
    RFC 3161 timestamp server URL used when signing. Defaults to http://timestamp.digicert.com.

.PARAMETER SkipPublish
    Skips dotnet publish and packages the existing publish\<Runtime> directory.
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$Runtime = "win-x64",
    [string]$OutputDir,
    [string]$CertThumbprint,
    [string]$TimestampUrl = "http://timestamp.digicert.com",
    [switch]$SkipPublish
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$appProj = Join-Path (Join-Path (Join-Path $repoRoot "src") "Mochi.App") "Mochi.App.csproj"
$issPath = Join-Path (Join-Path $repoRoot "installer") "Mochi.iss"
$publishRoot = Join-Path $repoRoot "publish"
$publishDir = Join-Path $publishRoot $Runtime

if ([string]::IsNullOrWhiteSpace($OutputDir)) {
    $OutputDir = Join-Path $repoRoot "artifacts"
}
elseif (-not [System.IO.Path]::IsPathRooted($OutputDir)) {
    $OutputDir = [System.IO.Path]::GetFullPath((Join-Path $repoRoot $OutputDir))
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$projXml = Get-Content $appProj
    $verNode = $projXml.Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
    if ($verNode -is [System.Xml.XmlElement]) {
        $Version = $verNode.InnerText.Trim()
    }
    elseif ($verNode) {
        $Version = $verNode.ToString().Trim()
    }
    if ([string]::IsNullOrWhiteSpace($Version)) {
        $Version = "1.0.0"
    }
}

function Find-InnoSetupCompiler {
    $cmd = Get-Command "ISCC.exe" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
    )
    foreach ($candidate in $candidates) {
        if ($candidate -and (Test-Path $candidate)) {
            return $candidate
        }
    }
    return $null
}

function Find-SignTool {
    $cmd = Get-Command "signtool.exe" -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }

    $kitsRoot = Join-Path ${env:ProgramFiles(x86)} "Windows Kits\10\bin"
    if (Test-Path $kitsRoot) {
        $found = Get-ChildItem -Path $kitsRoot -Filter "signtool.exe" -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match "\\x64\\" } |
            Sort-Object FullName -Descending |
            Select-Object -First 1
        if ($found) { return $found.FullName }
    }
    return $null
}

function Invoke-CodeSign {
    param(
        [string]$SignToolPath,
        [string]$Thumbprint,
        [string]$Timestamp,
        [string[]]$Files
    )

    foreach ($file in $Files) {
        & $SignToolPath sign /sha1 $Thumbprint /fd SHA256 /tr $Timestamp /td SHA256 $file
        if ($LASTEXITCODE -ne 0) {
            throw "signtool.exe failed signing '$file' with exit code $LASTEXITCODE."
        }
    }
}

if (-not $SkipPublish) {
    Write-Host "==> Publishing Mochi ($Runtime, v$Version)..." -ForegroundColor Cyan
    if (Test-Path $publishDir) {
        Remove-Item -Path $publishDir -Recurse -Force
    }

    & dotnet publish $appProj `
        -c Release `
        -r $Runtime `
        --self-contained true `
        -p:PublishSingleFile=false `
        -p:DebugType=none `
        -p:DebugSymbols=false `
        -p:Version=$Version `
        -o $publishDir

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    # Remove native symbol files and core dump helper so the installer stays lean.
    Get-ChildItem -Path $publishDir -Filter "*.pdb" -Recurse -File | Remove-Item -Force
    $createdump = Join-Path $publishDir "createdump.exe"
    if (Test-Path $createdump) {
        Remove-Item -Path $createdump -Force
    }
}

if (-not (Test-Path (Join-Path $publishDir "Mochi.exe"))) {
    throw "Published binary not found at '$publishDir\Mochi.exe'."
}

$signTool = $null
if (-not [string]::IsNullOrWhiteSpace($CertThumbprint)) {
    $signTool = Find-SignTool
    if (-not $signTool) {
        throw "CertThumbprint was specified, but signtool.exe (Windows SDK) was not found."
    }

    Write-Host "==> Signing published binaries..." -ForegroundColor Cyan
    $targets = Get-ChildItem -Path $publishDir -Recurse -File -Include *.exe,*.dll | Select-Object -ExpandProperty FullName
    Invoke-CodeSign -SignToolPath $signTool -Thumbprint $CertThumbprint -Timestamp $TimestampUrl -Files $targets
}

$iscc = Find-InnoSetupCompiler
if (-not $iscc) {
    throw "Inno Setup 6 (ISCC.exe) was not found. Install it via: winget install JRSoftware.InnoSetup"
}

New-Item -ItemType Directory -Path $OutputDir -Force | Out-Null

Write-Host "==> Compiling Inno Setup installer..." -ForegroundColor Cyan
& $iscc `
    "/DMyAppVersion=$Version" `
    "/DPublishDir=$publishDir" `
    "/DOutputDir=$OutputDir" `
    $issPath

if ($LASTEXITCODE -ne 0) {
    throw "ISCC.exe failed with exit code $LASTEXITCODE."
}

$installerPath = Join-Path $OutputDir "Mochi-Setup-$Version-$Runtime.exe"
if (-not (Test-Path $installerPath)) {
    throw "Expected installer output not found at '$installerPath'."
}

if ($signTool) {
    Write-Host "==> Signing installer executable..." -ForegroundColor Cyan
    Invoke-CodeSign -SignToolPath $signTool -Thumbprint $CertThumbprint -Timestamp $TimestampUrl -Files @($installerPath)
}

$info = Get-Item $installerPath
$hash = (Get-FileHash $installerPath -Algorithm SHA256).Hash
$sizeMB = [math]::Round($info.Length / 1MB, 2)

Write-Host ""
Write-Host "Installer created successfully:" -ForegroundColor Green
Write-Host "  Path:   $($info.FullName)"
Write-Host "  Size:   $sizeMB MB"
Write-Host "  SHA256: $hash"

# Builds a distributable Topiary installer:
#   1. Builds the React UI (Topiary.UI/dist)
#   2. Publishes the desktop app self-contained for win-x64 (no .NET install needed)
#   3. Bundles the UI into the publish output as ui/
#   4. Fetches and VERIFIES the WebView2 Evergreen bootstrapper
#   5. Signs the application binaries, if a certificate is configured
#   6. Compiles the Inno Setup script -> installer/output/TopiarySetup-<version>.exe
#   7. Signs the installer and writes a SHA-256 checksum next to it
#
# Usage:  .\build-installer.ps1 [-Version 1.0.0] [-SkipSigning]
# Requires: .NET 8 SDK, Node 20.19+ or 22.12+, Inno Setup 6 (https://jrsoftware.org/isinfo.php)
#
# Code signing (optional but required for a public release — see docs/RELEASING.md):
#   $env:TOPIARY_SIGN_THUMBPRINT  SHA-1 thumbprint of a cert in the current user's store
#   $env:TOPIARY_SIGN_PFX         path to a .pfx, as an alternative to the thumbprint
#   $env:TOPIARY_SIGN_PFX_PASSWORD
#   $env:TOPIARY_SIGN_TIMESTAMP   RFC-3161 timestamp server (default: DigiCert)
# Without any of these the script builds an UNSIGNED installer and says so loudly.

param(
    [string]$Version = "1.0.0",
    [switch]$SkipSigning
)

$ErrorActionPreference = "Stop"

# A tag may be a pre-release (1.0.0-rc1). The assembly version and the
# installer name keep the suffix; Windows file-version metadata cannot, so
# Inno Setup gets the numeric part on its own.
$numericVersion = ($Version -split "[-+]")[0]
if ($numericVersion -notmatch '^\d+(\.\d+){0,3}$') {
    throw "Version '$Version' does not start with a numeric version like 1.2.3."
}

$installerDir = $PSScriptRoot
$repoRoot = Split-Path $installerDir -Parent
$publishDir = Join-Path $installerDir "publish"

# --------------------------------------------------------------------------
# Signing helpers
# --------------------------------------------------------------------------

function Get-SignToolPath {
    $candidates = Get-ChildItem -Path "${env:ProgramFiles(x86)}\Windows Kits\10\bin" -Filter signtool.exe -Recurse -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match "\\x64\\" } |
        Sort-Object FullName -Descending
    if ($candidates) { return $candidates[0].FullName }
    $onPath = Get-Command signtool.exe -ErrorAction SilentlyContinue
    if ($onPath) { return $onPath.Source }
    return $null
}

function Test-SigningConfigured {
    return -not $SkipSigning -and ($env:TOPIARY_SIGN_THUMBPRINT -or $env:TOPIARY_SIGN_PFX)
}

function Invoke-Sign {
    param([string[]]$Paths, [string]$Description)

    if (-not (Test-SigningConfigured)) { return }

    $signtool = Get-SignToolPath
    if (-not $signtool) { throw "Signing was requested but signtool.exe was not found (install the Windows SDK)." }

    $timestamp = if ($env:TOPIARY_SIGN_TIMESTAMP) { $env:TOPIARY_SIGN_TIMESTAMP } else { "http://timestamp.digicert.com" }

    $arguments = @("sign", "/fd", "sha256", "/td", "sha256", "/tr", $timestamp, "/d", $Description)
    if ($env:TOPIARY_SIGN_THUMBPRINT) {
        $arguments += @("/sha1", $env:TOPIARY_SIGN_THUMBPRINT)
    }
    else {
        $arguments += @("/f", $env:TOPIARY_SIGN_PFX)
        if ($env:TOPIARY_SIGN_PFX_PASSWORD) { $arguments += @("/p", $env:TOPIARY_SIGN_PFX_PASSWORD) }
    }

    foreach ($path in $Paths) {
        Write-Host "    signing $(Split-Path $path -Leaf)" -ForegroundColor DarkGray
        & $signtool @arguments $path
        if ($LASTEXITCODE -ne 0) { throw "signtool failed for $path" }
    }
}

# --------------------------------------------------------------------------
# 1-2. Build
# --------------------------------------------------------------------------

Write-Host "==> Building React UI" -ForegroundColor Cyan
Push-Location (Join-Path $repoRoot "Topiary.UI")
try {
    npm ci
    if ($LASTEXITCODE -ne 0) { throw "npm ci failed" }
    npm run build
    if ($LASTEXITCODE -ne 0) { throw "npm run build failed" }
}
finally { Pop-Location }

Write-Host "==> Publishing Topiary.Desktop (self-contained win-x64)" -ForegroundColor Cyan
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
dotnet publish (Join-Path $repoRoot "Topiary.Desktop\Topiary.Desktop.csproj") `
    --configuration Release `
    --runtime win-x64 `
    --self-contained true `
    --output $publishDir `
    -p:Version=$Version `
    -p:ContinuousIntegrationBuild=true
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Write-Host "==> Bundling UI into publish output" -ForegroundColor Cyan
Copy-Item (Join-Path $repoRoot "Topiary.UI\dist") (Join-Path $publishDir "ui") -Recurse

# --------------------------------------------------------------------------
# 3. WebView2 bootstrapper — fetched from a redirect that Microsoft can change at
#    any time, so what comes back is verified before it is shipped to anyone.
# --------------------------------------------------------------------------

$bootstrapper = Join-Path $installerDir "MicrosoftEdgeWebview2Setup.exe"
if (-not (Test-Path $bootstrapper)) {
    Write-Host "==> Downloading WebView2 Evergreen bootstrapper" -ForegroundColor Cyan
    Invoke-WebRequest -Uri "https://go.microsoft.com/fwlink/p/?LinkId=2124703" -OutFile $bootstrapper -UseBasicParsing
}

Write-Host "==> Verifying WebView2 bootstrapper" -ForegroundColor Cyan
$signature = Get-AuthenticodeSignature $bootstrapper
if ($signature.Status -ne "Valid") {
    Remove-Item $bootstrapper -Force
    throw "The WebView2 bootstrapper is not validly signed (status: $($signature.Status)). Refusing to ship it."
}
if ($signature.SignerCertificate.Subject -notmatch "O=Microsoft Corporation") {
    Remove-Item $bootstrapper -Force
    throw "The WebView2 bootstrapper is signed by an unexpected publisher: $($signature.SignerCertificate.Subject)"
}
$bootstrapperHash = (Get-FileHash $bootstrapper -Algorithm SHA256).Hash
Write-Host "    publisher: $($signature.SignerCertificate.Subject)" -ForegroundColor DarkGray
Write-Host "    sha256:    $bootstrapperHash" -ForegroundColor DarkGray

# An optional pin, for builds that must be bit-for-bit reproducible. Record the
# hash above in this file to freeze the bootstrapper version.
$pinFile = Join-Path $installerDir "webview2-bootstrapper.sha256"
if (Test-Path $pinFile) {
    $expected = (Get-Content $pinFile -Raw).Trim()
    if ($expected -and $expected -ne $bootstrapperHash) {
        throw "WebView2 bootstrapper hash mismatch.`n  expected: $expected`n  actual:   $bootstrapperHash`nDelete $bootstrapper to re-download, or update the pin deliberately."
    }
}

# --------------------------------------------------------------------------
# 4-5. Sign application binaries, then build the installer
# --------------------------------------------------------------------------

if (Test-SigningConfigured) {
    Write-Host "==> Signing application binaries" -ForegroundColor Cyan
    $binaries = @(Join-Path $publishDir "Topiary.Desktop.exe")
    $binaries += (Get-ChildItem $publishDir -Filter "Topiary.*.dll" | ForEach-Object { $_.FullName })
    Invoke-Sign -Paths $binaries -Description "Topiary Disk Space Analyzer"
}
else {
    Write-Warning "No signing certificate configured - this build will be UNSIGNED."
    Write-Warning "Windows SmartScreen will warn users. See docs/RELEASING.md before publishing."
}

Write-Host "==> Compiling installer" -ForegroundColor Cyan
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found - install from https://jrsoftware.org/isinfo.php" }

& $iscc "/DAppVersion=$Version" "/DNumericVersion=$numericVersion" "/DPublishDir=$publishDir" (Join-Path $installerDir "Topiary.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }

# --------------------------------------------------------------------------
# 6. Sign the installer and publish a checksum
# --------------------------------------------------------------------------

$output = Join-Path $installerDir "output\TopiarySetup-$Version.exe"
if (-not (Test-Path $output)) { throw "Expected installer at $output but it was not produced." }

Invoke-Sign -Paths @($output) -Description "Topiary Disk Space Analyzer Setup"

$hash = (Get-FileHash $output -Algorithm SHA256).Hash
Set-Content -Path "$output.sha256" -Value "$hash  $(Split-Path $output -Leaf)" -Encoding ascii

Write-Host ""
Write-Host "==> Done: $output" -ForegroundColor Green
Write-Host "    sha256: $hash" -ForegroundColor Green
if (-not (Test-SigningConfigured)) {
    Write-Host "    signed: NO - not suitable for public distribution" -ForegroundColor Yellow
}
else {
    Write-Host "    signed: yes" -ForegroundColor Green
}

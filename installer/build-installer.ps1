# Builds a distributable Topiary installer:
#   1. Builds the React UI (Topiary.UI/dist)
#   2. Publishes the desktop app self-contained for win-x64 (no .NET install needed)
#   3. Bundles the UI into the publish output as ui/
#   4. Downloads the WebView2 Evergreen bootstrapper (if not already present)
#   5. Compiles the Inno Setup script -> installer/output/TopiarySetup-<version>.exe
#
# Usage:  .\build-installer.ps1 [-Version 1.0.0]
# Requires: .NET 8 SDK, Node 18+, Inno Setup 6 (https://jrsoftware.org/isinfo.php)

param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"
$installerDir = $PSScriptRoot
$repoRoot = Split-Path $installerDir -Parent
$publishDir = Join-Path $installerDir "publish"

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
    -p:Version=$Version
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }

Write-Host "==> Bundling UI into publish output" -ForegroundColor Cyan
Copy-Item (Join-Path $repoRoot "Topiary.UI\dist") (Join-Path $publishDir "ui") -Recurse

$bootstrapper = Join-Path $installerDir "MicrosoftEdgeWebview2Setup.exe"
if (-not (Test-Path $bootstrapper)) {
    Write-Host "==> Downloading WebView2 Evergreen bootstrapper" -ForegroundColor Cyan
    Invoke-WebRequest -Uri "https://go.microsoft.com/fwlink/p/?LinkId=2124703" -OutFile $bootstrapper
}

Write-Host "==> Compiling installer" -ForegroundColor Cyan
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup 6 not found - install from https://jrsoftware.org/isinfo.php" }

& $iscc "/DAppVersion=$Version" "/DPublishDir=$publishDir" (Join-Path $installerDir "Topiary.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC failed" }

$output = Join-Path $installerDir "output\TopiarySetup-$Version.exe"
Write-Host "==> Done: $output" -ForegroundColor Green

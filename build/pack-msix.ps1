# Builds the Microsoft Store package (MSIX) from artifacts/publish (run build/pack.ps1 -Step publish
# first). The identity comes from Partner Center > Product management > Product identity. The
# package is left unsigned: the Store signs it.
#
# Usage: pwsh build/pack-msix.ps1 -Version 1.0.0 -IdentityName <Package/Identity/Name>
#            -Publisher "CN=..." -PublisherDisplayName "<name>" [-LayoutOnly]
# -LayoutOnly stops at the folder (artifacts/msix-layout). With Developer Mode on, it installs for a
# test without packing or signing: Add-AppxPackage -Register artifacts/msix-layout/AppxManifest.xml
param(
    [string]$Version = "1.0.0",
    [Parameter(Mandatory)][string]$IdentityName,
    [Parameter(Mandatory)][string]$Publisher,
    [Parameter(Mandatory)][string]$PublisherDisplayName,
    [switch]$LayoutOnly
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$publish = Join-Path $root "artifacts/publish"
$layout = Join-Path $root "artifacts/msix-layout"
$store = Join-Path $root "artifacts/store"
if (-not (Test-Path (Join-Path $publish "Witnix.exe"))) { throw "artifacts/publish is empty: run build/pack.ps1 -Step publish first" }

Remove-Item -Recurse -Force $layout -ErrorAction SilentlyContinue
Copy-Item $publish $layout -Recurse
Copy-Item (Join-Path $PSScriptRoot "msix/Assets") (Join-Path $layout "Assets") -Recurse

# MSIX versions have four parts, and the Store wants the last one to be 0
$escape = { param($s) [System.Security.SecurityElement]::Escape($s) }
$manifest = (Get-Content (Join-Path $PSScriptRoot "msix/AppxManifest.xml") -Raw).
    Replace('$IDENTITY_NAME$', (& $escape $IdentityName)).
    Replace('$PUBLISHER$', (& $escape $Publisher)).
    Replace('$PUBLISHER_DISPLAY_NAME$', (& $escape $PublisherDisplayName)).
    Replace('$VERSION$', "$Version.0")
Set-Content (Join-Path $layout "AppxManifest.xml") $manifest -Encoding utf8

# the SDK tools, newest first
$kits = Join-Path ${env:ProgramFiles(x86)} "Windows Kits/10/bin"
function Find-Tool($name) {
    Get-ChildItem $kits -Recurse -Filter $name -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\x64\\' } | Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
}

# resources.pri picks the taskbar and Start icons by size (the targetsize-* files)
$makepri = Find-Tool "makepri.exe"
if ($makepri) {
    $config = Join-Path ([IO.Path]::GetTempPath()) "witnix-priconfig.xml"
    & $makepri createconfig /cf $config /dq en-US /pv 10.0.0 /o | Out-Null
    & $makepri new /pr $layout /cf $config /of (Join-Path $layout "resources.pri") /o | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "makepri failed" }
} else {
    Write-Warning "makepri.exe not found (Windows SDK): the package goes without resources.pri"
}

if ($LayoutOnly) { Write-Host "Layout in $layout"; return }

$makeappx = Find-Tool "makeappx.exe"
if (-not $makeappx) { throw "makeappx.exe not found: install the Windows SDK" }
New-Item -ItemType Directory -Force $store | Out-Null
$msix = Join-Path $store "Witnix-$Version-x64.msix"
& $makeappx pack /d $layout /p $msix /o
if ($LASTEXITCODE -ne 0) { throw "makeappx pack failed" }
Write-Host "Package: $msix"

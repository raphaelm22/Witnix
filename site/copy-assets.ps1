# Copies the screenshots and icons from docs/ into site/ for a local preview.
# The Pages workflow does the same at deploy time; docs/ stays the single source.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$img = Join-Path $PSScriptRoot 'img'
New-Item -ItemType Directory -Force $img | Out-Null
$shots = Join-Path $root 'docs/screenshots'
if (Test-Path $shots) { Copy-Item (Join-Path $shots '*.png') $img -Force }
else { Write-Warning 'docs/screenshots not found yet; screenshots will be missing.' }
Copy-Item (Join-Path $root 'docs/icon.ico') (Join-Path $PSScriptRoot 'favicon.ico') -Force
Copy-Item (Join-Path $root 'docs/witnix-icon.svg') (Join-Path $img 'icon.svg') -Force
Write-Host 'Assets copied into site/.'

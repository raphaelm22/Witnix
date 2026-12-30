# Builds TinyASR (the light transcription engine: recognizer and language detection, C API) from a
# pinned commit of its source and keeps the DLL and its license in third_party/tinyasr. Upstream
# publishes no Windows binary, so the source is compiled here, with a pinned Rust.
#
# Needs git and Rust (https://rustup.rs) with the VS C++ Build Tools. Usage: pwsh build/build-tinyasr.ps1
$ErrorActionPreference = "Stop"
$repo = "https://github.com/dkaraush/tinyasr.git"
$commit = "c2e03f26442ab2e4b9e14c3919a85eede2f86d84"
$rust = "1.101.0"
$root = Split-Path $PSScriptRoot -Parent
$dest = Join-Path $root "third_party/tinyasr"
$stamp = Join-Path $dest "VERSION"
$version = "$commit rust-$rust"

if ((Test-Path $stamp) -and ((Get-Content $stamp -Raw).Trim() -eq $version) -and (Test-Path (Join-Path $dest "tinyasr.dll"))) {
    Write-Host "TinyASR $($commit.Substring(0, 8)) already in $dest"; return
}
if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
    throw "cargo was not found. TinyASR is built from source: install Rust from https://rustup.rs (with the VS C++ Build Tools) and run again."
}

$source = Join-Path ([IO.Path]::GetTempPath()) "tinyasr-$($commit.Substring(0, 12))"
Remove-Item -Recurse -Force $source -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $source | Out-Null
git -C $source init --quiet
if ($LASTEXITCODE -ne 0) { throw "git init failed" }
git -C $source fetch --quiet --depth 1 $repo $commit
if ($LASTEXITCODE -ne 0) { throw "git fetch of $commit from $repo failed" }
git -C $source -c advice.detachedHead=false checkout --quiet FETCH_HEAD
if ($LASTEXITCODE -ne 0) { throw "git checkout of $commit failed" }
$head = (git -C $source rev-parse HEAD).Trim()
if ($head -ne $commit) { throw "fetched $head instead of the pinned commit $commit" }

$toolchain = $env:RUSTUP_TOOLCHAIN
$env:RUSTUP_TOOLCHAIN = $rust
Push-Location $source
try {
    if (Get-Command rustup -ErrorAction SilentlyContinue) {
        rustup toolchain install $rust --profile minimal
        if ($LASTEXITCODE -ne 0) { throw "rustup could not install Rust $rust" }
    }
    $locked = @()
    if (Test-Path "Cargo.lock") { $locked = @("--locked") }
    cargo rustc --release --features c-api --crate-type cdylib --target-dir target @locked
    if ($LASTEXITCODE -ne 0) { throw "cargo build of TinyASR failed" }
} finally {
    Pop-Location
    $env:RUSTUP_TOOLCHAIN = $toolchain
}

Remove-Item -Recurse -Force $dest -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item (Join-Path $source "target/release/tinyasr.dll") $dest
Copy-Item (Join-Path $source "LICENSE") (Join-Path $dest "LICENSE-tinyasr.txt")
Set-Content $stamp $version
Remove-Item -Recurse -Force $source -ErrorAction SilentlyContinue
Write-Host "TinyASR built into $dest"

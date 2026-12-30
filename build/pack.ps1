# Builds the Windows installer with Velopack: publishes the four executables (the UI and the MCP
# server as NativeAOT, the others self-contained) into one folder and packs it. Output in artifacts/releases (Setup.exe, full and delta nupkg).
#
# Usage: pwsh build/pack.ps1 [-Version 1.0.0] [-Step all|publish|pack]
# The release workflow runs "publish", signs the Witnix binaries in artifacts/publish, then "pack".
param([string]$Version = "1.0.0", [ValidateSet("all", "publish", "pack")][string]$Step = "all")
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$publish = Join-Path $root "artifacts/publish"
$releases = Join-Path $root "artifacts/releases"

if ($Step -ne "pack") {
    Remove-Item -Recurse -Force $publish -ErrorAction SilentlyContinue
    & (Join-Path $PSScriptRoot "fetch-openvino.ps1")
    & (Join-Path $PSScriptRoot "build-tinyasr.ps1")

    # NativeAOT finds the linker through vswhere, which is not on PATH outside a VS prompt
    $installer = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
    if ((Test-Path $installer) -and ($env:PATH -notlike "*$installer*")) { $env:PATH += ";$installer" }

    # the UI is NativeAOT: its window shows in ~0.45 s instead of ~1.5 s (build/measure-startup.ps1).
    # It goes first: its publish also copies the Host it references, without the runtime, and the
    # Host's own publish below puts that back
    dotnet publish (Join-Path $root "src/Witnix.App") -c Release -r win-x64 -p:PublishAot=true -o $publish -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw "publish Witnix.App failed (NativeAOT needs the VS C++ Build Tools)" }
    foreach ($project in "Witnix.Host", "Witnix.Worker") {
        dotnet publish (Join-Path $root "src/$project") -c Release -r win-x64 --self-contained -o $publish -p:Version=$Version
        if ($LASTEXITCODE -ne 0) { throw "publish $project failed" }
}
    # the MCP server too, which every AI tool starts for itself: it answers in ~40 ms instead of ~240.
    # Last, over the copy the UI's publish made of it
    dotnet publish (Join-Path $root "src/Witnix.Mcp") -c Release -r win-x64 -p:PublishAot=true -o $publish -p:Version=$Version
    if ($LASTEXITCODE -ne 0) { throw "publish Witnix.Mcp failed (NativeAOT needs the VS C++ Build Tools)" }

# native packages ship their debug symbols (SkiaSharp's alone is 81 MB), and so do the NativeAOT
# builds (the UI's 130 MB, the MCP server's 78 MB); the other Witnix ones stay for stack traces
Get-ChildItem $publish -Filter *.pdb | Where-Object { $_.Name -notlike "Witnix*" -or $_.Name -in "Witnix.pdb", "Witnix.Mcp.pdb" } | Remove-Item
}
if ($Step -eq "publish") { return }

dotnet tool restore
# no delta packages: the full one updates as well, and building deltas runs a bundled zstd.exe
# that locked-down machines refuse to start
dotnet vpk pack --packId Witnix --packVersion $Version --packDir $publish --mainExe Witnix.exe --packTitle "Witnix" --outputDir $releases --delta none
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed" }

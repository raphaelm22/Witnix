# Publishes the UI three ways into artifacts/startup, for measure-startup.ps1 to compare:
#   jit  self-contained, as the installer ships it today
#   r2r  the same, precompiled (ReadyToRun)
#   aot  NativeAOT (one native Witnix.exe; needs the VS C++ Build Tools)
# The Host, Worker and MCP server sit next to each, published as the installer does: only the
# UI's start is being compared.
#
# Usage: pwsh build/publish-startup.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root "artifacts/startup"
& (Join-Path $PSScriptRoot "fetch-openvino.ps1")

# NativeAOT finds the linker through vswhere, which is not on PATH outside a VS prompt
$installer = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
if ((Test-Path $installer) -and ($env:PATH -notlike "*$installer*")) { $env:PATH += ";$installer" }

$variants = [ordered]@{
    jit = @()
    r2r = @("-p:PublishReadyToRun=true")
    aot = @("-p:PublishAot=true")
}
foreach ($name in $variants.Keys) {
    $dir = Join-Path $out $name
    Remove-Item -Recurse -Force $dir -ErrorAction SilentlyContinue
    $publishArgs = @("publish", (Join-Path $root "src/Witnix.App"), "-c", "Release", "-r", "win-x64", "-o", $dir)
    if ($name -ne "aot") { $publishArgs += "--self-contained" }
    $publishArgs += @($variants[$name] | Where-Object { $_ })
    dotnet @publishArgs
    if ($LASTEXITCODE -ne 0) { throw "publish Witnix.App ($name) failed" }
    # after the UI: its publish copies the Host it references, without the runtime
    foreach ($project in "Witnix.Host", "Witnix.Worker", "Witnix.Mcp") {
        dotnet publish (Join-Path $root "src/$project") -c Release -r win-x64 --self-contained -o $dir
        if ($LASTEXITCODE -ne 0) { throw "publish $project failed" }
    }
    Get-ChildItem $dir -Filter *.pdb | Where-Object { $_.Name -notlike "Witnix*" } | Remove-Item
    $mb = [math]::Round((Get-ChildItem $dir -Recurse | Measure-Object Length -Sum).Sum / 1MB)
    Write-Host "$name -> $dir ($mb MB)"
}

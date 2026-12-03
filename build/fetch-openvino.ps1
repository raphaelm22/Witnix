# Downloads the OpenVINO GenAI runtime (C API: Whisper and the speaker embedder) and keeps only
# the DLLs the Worker needs, in third_party/openvino. The pip wheel ships no C API, and there is
# no NuGet package, so the official archive is used, checked against its published SHA-256.
#
# Usage: pwsh build/fetch-openvino.ps1
$ErrorActionPreference = "Stop"
$version = "2026.4.1"
$name = "openvino_genai_windows_$version.0_x86_64"
$url = "https://storage.openvinotoolkit.org/repositories/openvino_genai/packages/$version/windows/$name.zip"
$sha256 = "437dc85e0fa60d2231b28f323c9b06ee27bc5eb4d3285fb266f9dd5fb012d0b8"
$root = Split-Path $PSScriptRoot -Parent
$dest = Join-Path $root "third_party/openvino"
$stamp = Join-Path $dest "VERSION"

if ((Test-Path $stamp) -and ((Get-Content $stamp -Raw).Trim() -eq $version)) { Write-Host "OpenVINO $version already in $dest"; return }

$zip = Join-Path ([IO.Path]::GetTempPath()) "$name.zip"
if (-not (Test-Path $zip) -or (Get-FileHash $zip -Algorithm SHA256).Hash -ne $sha256.ToUpper()) {
    Write-Host "Downloading $url"
    Invoke-WebRequest $url -OutFile $zip
}
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
if ($hash -ne $sha256.ToUpper()) { throw "SHA-256 mismatch for $name.zip: $hash" }

$files = @(
    "runtime/bin/intel64/Release/openvino.dll",
    "runtime/bin/intel64/Release/openvino_c.dll",
    "runtime/bin/intel64/Release/openvino_genai.dll",
    "runtime/bin/intel64/Release/openvino_genai_c.dll",
    "runtime/bin/intel64/Release/openvino_tokenizers.dll",
    "runtime/bin/intel64/Release/openvino_intel_cpu_plugin.dll",
    "runtime/bin/intel64/Release/openvino_intel_gpu_plugin.dll",
    "runtime/bin/intel64/Release/openvino_auto_plugin.dll",
    "runtime/bin/intel64/Release/openvino_ir_frontend.dll",
    "runtime/bin/intel64/Release/openvino_onnx_frontend.dll",
    "runtime/bin/intel64/Release/cache.json",
    "runtime/3rdparty/tbb/bin/tbb12.dll",
    "runtime/3rdparty/tbb/bin/tbbmalloc.dll",
    "runtime/3rdparty/tbb/bin/tbbbind_2_5.dll",
    "docs/licensing/LICENSE"
)
Remove-Item -Recurse -Force $dest -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $dest | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    foreach ($f in $files) {
        $entry = $archive.Entries | Where-Object { $_.FullName -eq "$name/$f" }
        if (-not $entry) { if ($f -like "docs/*") { continue } else { throw "missing $f in the archive" } }
        $target = if ($f -like "docs/*") { Join-Path $dest "LICENSE-openvino.txt" } else { Join-Path $dest (Split-Path $f -Leaf) }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $true)
    }
} finally { $archive.Dispose() }
Set-Content $stamp $version
Write-Host "OpenVINO $version extracted to $dest"

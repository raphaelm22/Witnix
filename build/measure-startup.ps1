# Measures how long Witnix takes from launch to its window on screen, for each build
# variant in artifacts/startup (jit, r2r, aot...). The first run of each is "cold" (files not
# in the OS cache yet); the median of the others is the warm start. The table is also saved to
# artifacts/startup/results.txt.
#
# Only the UI is closed between runs: the Host keeps running, as it does when the window is
# closed, so this measures the UI's own start (what JIT/R2R/AOT change). Start a Host first
# (any variant's Witnix.Host.exe) when none is running. Do not run it during a recording.
#
# The installed copy (%LOCALAPPDATA%\Witnix\current, the jit build) is measured too:
# where policy blocks freshly built executables from being started by another program, it is
# the only JIT build that can be.
#
# Usage: pwsh build/measure-startup.ps1 [-Runs 6]
param([int]$Runs = 6)
$root = Join-Path (Split-Path $PSScriptRoot -Parent) "artifacts/startup"
$out = Join-Path $root "results.txt"

function Stop-Witnix {
    Get-Process Witnix -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 800
}

if (-not (Get-Process Witnix.Host -ErrorAction SilentlyContinue)) {
    Write-Host "No Witnix.Host running: start one (e.g. artifacts\startup\aot\Witnix.Host.exe) and run this again."
    Read-Host "Enter to close"
    exit 1
}

$results = @()
$problems = @()
$targets = @(Get-ChildItem $root -Directory | ForEach-Object { [pscustomobject]@{ Name = $_.Name; FullName = $_.FullName } })
$installed = Join-Path $env:LOCALAPPDATA "Witnix\current"
if (Test-Path (Join-Path $installed "Witnix.exe")) { $targets += [pscustomobject]@{ Name = "installed"; FullName = $installed } }
foreach ($variant in $targets) {
    $exe = Join-Path $variant.FullName "Witnix.exe"
    if (-not (Test-Path $exe)) { continue }
    Write-Host "Measuring $($variant.Name)..."
    $times = @()
    for ($i = 0; $i -lt $Runs; $i++) {
        Stop-Witnix
        try {
            $sw = [Diagnostics.Stopwatch]::StartNew()
            $p = Start-Process $exe -PassThru -ErrorAction Stop
            while ($sw.Elapsed.TotalSeconds -lt 30 -and -not $p.HasExited) {
                $p.Refresh()
                if ($p.MainWindowHandle -ne 0) { break }
                Start-Sleep -Milliseconds 5
            }
            if ($p.HasExited) { $problems += "$($variant.Name) run $($i + 1): the app exited (code $($p.ExitCode))"; continue }
            if ($p.MainWindowHandle -eq 0) { $problems += "$($variant.Name) run $($i + 1): no window after 30 s"; continue }
            $times += [int]$sw.Elapsed.TotalMilliseconds
        }
        catch {
            $problems += "$($variant.Name) run $($i + 1): $($_.Exception.Message)"
        }
    }
    Stop-Witnix
    if ($times.Count -eq 0) { continue }
    $warm = @($times | Select-Object -Skip 1 | Sort-Object)
    $median = if ($warm.Count -gt 0) { $warm[[int][Math]::Floor($warm.Count / 2)] } else { $null }
    $results += [pscustomobject]@{ Variant = $variant.Name; ColdMs = $times[0]; WarmMedianMs = $median; Runs = ($times -join ", ") }
}

$text = ($results | Format-Table -AutoSize | Out-String) + ($problems -join [Environment]::NewLine)
$text | Set-Content $out
Write-Host $text
Write-Host "Saved to $out"
Read-Host "Enter to close"

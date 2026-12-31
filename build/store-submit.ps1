# Sends a version to the Microsoft Store: the package, and what is new in it in each language of the
# listing. The rest of the listing stays as the last published submission has it. Needs Microsoft's
# CLI (https://github.com/microsoft/msstore-cli) signed in with "msstore reconfigure".
# .github/workflows/store.yml runs it.
#
# Usage: pwsh build/store-submit.ps1 -Version 1.8.0 -Package Witnix-1.8.0-x64.msix [-ReplaceDraft] [-CheckOnly]
# -ReplaceDraft goes ahead when Partner Center has a submission in progress, which is deleted.
# -CheckOnly checks the texts and the package, and sends nothing.
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Package,
    [string]$ProductId = "9NP84SMBV7NN",
    [string]$WhatsNew = (Join-Path $PSScriptRoot "msix/whats-new"),
    [switch]$ReplaceDraft,
    [switch]$CheckOnly
)
$ErrorActionPreference = "Stop"
$PSNativeCommandUseErrorActionPreference = $false # the exit codes are checked here, with a message
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

# what is new, one file per language of the listing
$texts = @{}
foreach ($language in "en-us", "pt-br") {
    $file = Join-Path $WhatsNew "$Version/$language.txt"
    if (-not (Test-Path $file)) { throw "$file is missing: write what is new in $Version, then run the Microsoft Store workflow by hand" }
    $text = (Get-Content $file -Raw -Encoding utf8) -replace "`r`n", "`n"
    $text = "$text".Trim()
    if ($text.Length -eq 0) { throw "$file is empty" }
    if ($text.Length -gt 1500) { throw "$file has $($text.Length) characters, and the Store takes 1500" }
    $texts[$language] = $text
}

# the package is of this version
$Package = (Resolve-Path $Package).Path
$zip = [IO.Compression.ZipFile]::OpenRead($Package)
try {
    $reader = [IO.StreamReader]::new($zip.GetEntry("AppxManifest.xml").Open())
    $packed = ([xml]$reader.ReadToEnd()).Package.Identity.Version
} finally { $zip.Dispose() }
if ($packed -ne "$Version.0") { throw "$Package is version $packed, not $Version.0" }
Write-Host "Texts and package of $Version are fine"
if ($CheckOnly) { return }

function Invoke-Store {
    $out = & msstore @args
    if ($LASTEXITCODE -ne 0) { $out | Out-Host; throw "msstore $($args[0..1] -join ' ') failed ($LASTEXITCODE)" }
    $out
}
# the commands that answer with JSON may write a line of progress before it
function Read-Store {
    $out = (Invoke-Store @args) -join "`n"
    $start = $out.IndexOf("{")
    if ($start -lt 0) { throw "msstore $($args[0..1] -join ' ') gave no JSON: $out" }
    $out.Substring($start, $out.LastIndexOf("}") - $start + 1) | ConvertFrom-Json
}

# "msstore publish" deletes a submission in progress without asking, one made by hand included
$pending = (Read-Store apps get $ProductId).PendingApplicationSubmission
if ($pending.Id -and -not $ReplaceDraft) {
    throw "Partner Center has a submission in progress, and sending this one would delete it. Finish or delete it there, or run the Microsoft Store workflow by hand with replace_draft"
}

# the package goes first: this starts a new submission from the published one, not committed yet
Invoke-Store publish $Package -id $ProductId --noCommit | Out-Host

$submission = Read-Store submission get $ProductId
foreach ($language in $texts.Keys) {
    $listing = $submission.Listings.$language.BaseListing
    if (-not $listing) { throw "The submission has no listing in $language" }
    $listing | Add-Member ReleaseNotes $texts[$language] -Force
}
$file = Join-Path ([IO.Path]::GetTempPath()) "witnix-store-submission.json"
[IO.File]::WriteAllText($file, ($submission | ConvertTo-Json -Depth 100))
Invoke-Store submission updateMetadata $ProductId $file | Out-Null

# only what was read back is sent for certification
$saved = Read-Store submission get $ProductId
foreach ($language in $texts.Keys) {
    $got = "$($saved.Listings.$language.BaseListing.ReleaseNotes)" -replace "`r`n", "`n"
    if ($got.Trim() -ne $texts[$language]) { throw "What is new in $language was not saved: nothing was sent for certification" }
}
Invoke-Store submission publish $ProductId | Out-Host
Write-Host "Witnix $Version was sent for certification"

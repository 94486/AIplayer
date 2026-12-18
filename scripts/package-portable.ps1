<#
.SYNOPSIS
Builds AIplayer and assembles a self-contained portable ("green") folder + zip.

.DESCRIPTION
1. dotnet publish AIplayer for win-x64 (self-contained, ReadyToRun).
2. Copies the runtime bundle (asr-worker/crispasr, ffmpeg, voxnexus, models)
   from -WorkerDirectory or an existing asr-worker folder beside the project.
3. Verifies every runtime/model file against dependencies.json (size + SHA-256).
4. Copies docs, README, LICENSE, THIRD_PARTY_NOTICES.md, screenshot.png, dependencies.json.
5. Optionally compresses the folder into dist\AIplayer-<Version>-portable-win-x64.zip
   and writes a <zip>.sha256 checksum file next to it.

The version comes from AIplayer\Package.appxmanifest (single source of truth);
the optional -Version parameter is only accepted when it matches the manifest.

.EXAMPLE
pwsh scripts\package-portable.ps1 -WorkerDirectory D:\build\asr-worker
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Version,
    [string]$WorkerDirectory,
    [string]$OutputDirectory,
    [switch]$SkipPublish,
    [switch]$SkipZip,
    [switch]$SkipWorker,
    [switch]$NoRestore
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root "AIplayer\AIplayer.csproj"
if (-not (Test-Path $project)) { throw "AIplayer.csproj not found under $root" }

# Single source of truth for the version: Package.appxmanifest -> 2.0.0.0 becomes 2.0.0.
[xml]$manifest = Get-Content (Join-Path $root "AIplayer\Package.appxmanifest") -Raw -Encoding UTF8
$manifestVersion = [string]$manifest.Package.Identity.Version
$versionParts = $manifestVersion.Split('.')
$manifestShort = if ($versionParts.Count -ge 4) { ($versionParts[0..2] -join '.') } else { $manifestVersion }
if (-not $Version) { $Version = $manifestShort }
elseif ($Version -ne $manifestShort) {
    throw "Version '$Version' does not match Package.appxmanifest ($manifestVersion). Update the manifest instead of passing -Version."
}

if ($SkipWorker) {
    $WorkerDirectory = $null
}
elseif (-not $WorkerDirectory) {
    $candidate = Join-Path $root "asr-worker"
    if (Test-Path $candidate) { $WorkerDirectory = $candidate }
    else { throw "Specify -WorkerDirectory pointing at a prepared asr-worker folder (crispasr, ffmpeg, voxnexus, models), or pass -SkipWorker for an app-only (lite) package." }
}
if (-not $SkipWorker) {
    foreach ($required in @("crispasr\crispasr.dll", "ffmpeg\ffmpeg.exe", "voxnexus\voxnexus-mt-cli.exe", "models\Qwen3-ASR-1.7B-Q4_K_M.gguf", "models\Qwen3-ASR-0.6B-Q4_K_M.gguf", "models\qwen3-forced-aligner-0.6b-q8_0.gguf", "models\parakeet-tdt-0.6b-v3-Q4_K_M.gguf", "models\VoxNexus-MT-0.6B-Q4_0.gguf")) {
        $p = Join-Path $WorkerDirectory $required
        if (-not (Test-Path $p)) { throw "Missing runtime asset: $p" }
    }
}

$packageSuffix = if ($SkipWorker) { "-lite" } else { "" }
if (-not $OutputDirectory) {
    $OutputDirectory = Join-Path $root "dist\AIplayer-$Version-portable-win-x64$packageSuffix"
}
if (Test-Path $OutputDirectory) { Remove-Item -Recurse -Force $OutputDirectory }
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null

if (-not $SkipPublish) {
    Write-Host "Publishing AIplayer $Version ($Configuration, win-x64)..." -ForegroundColor Cyan
    $publishArguments = @("publish", $project, "-c", $Configuration, "-r", "win-x64", "--self-contained", "true", "-p:Platform=x64", "-o", $OutputDirectory, "--nologo")
    if ($NoRestore) { $publishArguments += "--no-restore" }
    & dotnet @publishArguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with code $LASTEXITCODE" }
}
if (-not (Test-Path (Join-Path $OutputDirectory "AIplayer.exe"))) {
    throw "Publish output does not contain AIplayer.exe: $OutputDirectory"
}

# Trim publish bloat that slows cold start and inflates the archive:
#  - AIplayer/Core debug symbols are not needed in a portable release.
#  - WinUI ships MUI resources for ~85 UI languages; AIplayer only supports five.
$keepLocales = @("en-us", "zh-CN", "zh-TW", "ja-JP", "ko-KR")
Get-ChildItem -LiteralPath $OutputDirectory -File -Filter "*.pdb" | Remove-Item -Force
Get-ChildItem -LiteralPath $OutputDirectory -Directory |
    Where-Object { $_.Name -match '^[a-z]{2,3}(-[A-Za-z]{2,4})+$' -and $_.Name -notin $keepLocales } |
    Remove-Item -Recurse -Force

Write-Host "Copying runtime, models and documentation..." -ForegroundColor Cyan
if ($SkipWorker) {
    Write-Host "Skipping asr-worker (lite package): ship the offline resource pack separately." -ForegroundColor Yellow
}
else {
    $workerDest = Join-Path $OutputDirectory "asr-worker"
    New-Item -ItemType Directory -Force -Path $workerDest | Out-Null
    foreach ($dir in @("crispasr", "ffmpeg", "voxnexus", "models")) {
        $src = Join-Path $WorkerDirectory $dir
        if (Test-Path $src) {
            Copy-Item -Path $src -Destination $workerDest -Recurse -Force
        }
    }
}
foreach ($file in @("README.md", "CHANGELOG.md", "LICENSE", "THIRD_PARTY_NOTICES.md", "screenshot.png", "dependencies.json")) {
    $src = Join-Path $root $file
    if (Test-Path $src) { Copy-Item $src (Join-Path $OutputDirectory $file) -Force }
}
if (Test-Path (Join-Path $root "docs")) {
    Copy-Item (Join-Path $root "docs") (Join-Path $OutputDirectory "docs") -Recurse -Force
}

Write-Host "Verifying runtime/model hashes against dependencies.json..." -ForegroundColor Cyan
if ($SkipWorker) {
    & (Join-Path $PSScriptRoot "verify-deps.ps1") -RootDirectory $OutputDirectory -ExcludeAsrWorker
}
else {
    & (Join-Path $PSScriptRoot "verify-deps.ps1") -RootDirectory $OutputDirectory
}
if ($LASTEXITCODE -ne 0) { throw "Dependency verification failed for $OutputDirectory" }

if (-not $SkipZip) {
    $dist = Join-Path $root "dist"
    New-Item -ItemType Directory -Force -Path $dist | Out-Null
    $zip = Join-Path $dist "AIplayer-$Version-portable-win-x64$packageSuffix.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Write-Host "Compressing $zip..." -ForegroundColor Cyan
    Compress-Archive -Path (Join-Path $OutputDirectory "*") -DestinationPath $zip -CompressionLevel Optimal
    $zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
    "$zipHash *$(Split-Path -Leaf $zip)" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
    Write-Host "SHA-256: $zipHash" -ForegroundColor Cyan
}
Write-Host "Portable package ready: $OutputDirectory" -ForegroundColor Green
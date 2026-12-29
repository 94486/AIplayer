<#
.SYNOPSIS
Builds a standalone offline "asr-worker" resource pack (runtime + models) split from the app package.

.DESCRIPTION
Packages one of the two complete asr-worker resource packs into a zip with a root
pack.json manifest (schemaVersion, kind, version, variant, createdAt, files[]).
Hashes come from dependencies.json; every source file is verified before it is added.
Both packs include the CrispASR 0.8.61 runtime, FFmpeg, Parakeet TDT 0.6B v3 and
VoxNexus translation. -Variant selects the primary ASR model:
  cohere -> Cohere Transcribe 2.0 2B Q4_K  (AIplayer-resource-pack-cohere-2b-...)
  qwen3  -> Qwen3-ASR 1.7B Q4_K_M          (AIplayer-resource-pack-qwen3-1.7b-...)
Users import exactly one pack; Settings lets them switch between the two later by
importing the other pack. The resulting zip can be imported from Settings ->
ASR installation -> "Import offline pack…".

.EXAMPLE
pwsh scripts\package-resource-pack.ps1 -WorkerDirectory D:\build\asr-worker -Variant cohere -PackVersion 2.0.0
pwsh scripts\package-resource-pack.ps1 -WorkerDirectory D:\build\asr-worker -Variant qwen3 -PackVersion 2.0.0
#>
[CmdletBinding()]
param(
    [string]$WorkerDirectory,
    [ValidateSet("cohere", "qwen3")]
    [string]$Variant = "cohere",
    [string]$PackVersion = "2.0.0",
    [string]$OutputPath,
    [string]$DependenciesPath
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (-not $WorkerDirectory) { $WorkerDirectory = Join-Path $root "asr-worker" }
if (-not (Test-Path -LiteralPath $WorkerDirectory)) {
    throw "Specify -WorkerDirectory pointing at a prepared asr-worker folder (crispasr, ffmpeg, voxnexus, models)."
}
if (-not $DependenciesPath) { $DependenciesPath = Join-Path $root "dependencies.json" }
if (-not (Test-Path -LiteralPath $DependenciesPath)) { throw "Dependency manifest not found: $DependenciesPath" }
if (-not $PackVersion) { throw "PackVersion is required." }

$manifest = Get-Content -LiteralPath $DependenciesPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1) { throw "Unsupported dependencies.json schemaVersion: $($manifest.schemaVersion)" }
$allWorkerFiles = @($manifest.files | Where-Object { ([string]$_.path).StartsWith("asr-worker/", [StringComparison]::OrdinalIgnoreCase) } | Sort-Object path)
if ($allWorkerFiles.Count -eq 0) { throw "dependencies.json has no asr-worker entries." }
function Test-IncludedInVariant([object]$entry) {
    if (-not [string]::IsNullOrWhiteSpace([string]$entry.modelPack)) { return $false }
    $pack = [string]$entry.pack
    if ([string]::IsNullOrWhiteSpace($pack) -or $pack -eq "common") { return $true }
    return $pack -eq $Variant
}
$workerFiles = @($allWorkerFiles | Where-Object { Test-IncludedInVariant $_ })
$skippedFiles = @($allWorkerFiles | Where-Object { -not (Test-IncludedInVariant $_) })
if ($workerFiles.Count -eq 0) { throw "dependencies.json has no asr-worker entries for variant '$Variant'." }
foreach ($entry in $skippedFiles) {
    Write-Host "Skipping $($entry.path) (not part of variant '$Variant')." -ForegroundColor Yellow
}

Write-Host "Verifying $($workerFiles.Count) source files against dependencies.json..." -ForegroundColor Cyan
$packFiles = [System.Collections.Generic.List[object]]::new()
foreach ($file in $workerFiles) {
    $relative = ([string]$file.path).Substring("asr-worker/".Length) -replace '/', '\'
    $source = Join-Path $WorkerDirectory $relative
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing runtime/model file: $source" }
    $info = Get-Item -LiteralPath $source
    if ($info.Length -ne [int64]$file.bytes) { throw "Size mismatch for $($file.path): $($info.Length) != $($file.bytes)" }
    $hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne ([string]$file.sha256).ToLowerInvariant()) { throw "SHA-256 mismatch for $($file.path)" }
    $packFiles.Add([ordered]@{ path = [string]$file.path; bytes = [int64]$file.bytes; sha256 = $hash })
}

$packManifest = [ordered]@{
    schemaVersion = 1
    kind          = "asr-worker"
    version       = $PackVersion
    variant       = $Variant
    createdAt     = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
    files         = $packFiles.ToArray()
}
$manifestJson = $packManifest | ConvertTo-Json -Depth 6

if (-not $OutputPath) {
    $variantLabel = if ($Variant -eq "cohere") { "cohere-2b" } else { "qwen3-1.7b" }
    $OutputPath = Join-Path $root "dist\AIplayer-resource-pack-$variantLabel-v$PackVersion-win-x64.zip"
}
$OutputPath = [IO.Path]::GetFullPath($OutputPath)
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutputPath) | Out-Null
if (Test-Path -LiteralPath $OutputPath) { Remove-Item -LiteralPath $OutputPath -Force }

Write-Host "Creating $OutputPath..." -ForegroundColor Cyan
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [System.IO.Compression.ZipFile]::Open($OutputPath, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    $manifestEntry = $archive.CreateEntry("pack.json", [System.IO.Compression.CompressionLevel]::Optimal)
    $writer = [System.IO.StreamWriter]::new($manifestEntry.Open(), [System.Text.UTF8Encoding]::new($false))
    try { $writer.Write($manifestJson) } finally { $writer.Dispose() }

    foreach ($file in $packFiles) {
        $relative = ([string]$file.path).Substring("asr-worker/".Length) -replace '/', '\'
        $source = Join-Path $WorkerDirectory $relative
        Write-Host "  + $($file.path)"
        [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $archive, $source, [string]$file.path, [System.IO.Compression.CompressionLevel]::Optimal)
    }
}
finally {
    $archive.Dispose()
}

$zipHash = (Get-FileHash -LiteralPath $OutputPath -Algorithm SHA256).Hash.ToLowerInvariant()
"$zipHash *$(Split-Path -Leaf $OutputPath)" | Set-Content -LiteralPath "$OutputPath.sha256" -Encoding ascii
$sizeMb = [math]::Round((Get-Item -LiteralPath $OutputPath).Length / 1MB, 1)
Write-Host "SHA-256: $zipHash" -ForegroundColor Cyan
Write-Host "Offline resource pack ready: $OutputPath ($sizeMb MB)" -ForegroundColor Green
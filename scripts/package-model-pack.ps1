<#
.SYNOPSIS
Builds a standalone optional model pack (models only) that can be imported into an existing install.

.DESCRIPTION
Packages the models flagged with "modelPack": "<id>" in dependencies.json (currently only
Qwen3-ASR 1.7B) into a zip with a root pack.json manifest
(schemaVersion=1, kind="asr-model", packId, version, createdAt, files[].path/bytes/sha256).
Files keep their asr-worker/models/... paths; hashes come from dependencies.json and every
source file is verified before it is added. The main offline resource pack
(scripts/package-resource-pack.ps1) does not contain these models.

The resulting zip can be imported from Settings -> ASR installation -> "Import offline pack…"
next to an already installed runtime; only model files are written and existing files are
skipped after SHA-256 verification.

.EXAMPLE
pwsh scripts\package-model-pack.ps1 -WorkerDirectory D:\build\asr-worker -ModelPack qwen3-asr-1.7b -PackVersion 1.0.0
#>
[CmdletBinding()]
param(
    [string]$WorkerDirectory,
    [string]$ModelPack = "qwen3-asr-1.7b",
    [string]$PackVersion = "1.0.0",
    [string]$OutputPath,
    [string]$DependenciesPath
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if (-not $WorkerDirectory) { $WorkerDirectory = Join-Path $root "asr-worker" }
if (-not (Test-Path -LiteralPath $WorkerDirectory)) {
    throw "Specify -WorkerDirectory pointing at a prepared asr-worker folder that contains models."
}
if (-not $DependenciesPath) { $DependenciesPath = Join-Path $root "dependencies.json" }
if (-not (Test-Path -LiteralPath $DependenciesPath)) { throw "Dependency manifest not found: $DependenciesPath" }
if (-not $ModelPack) { throw "ModelPack is required." }
if (-not $PackVersion) { throw "PackVersion is required." }

$manifest = Get-Content -LiteralPath $DependenciesPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1) { throw "Unsupported dependencies.json schemaVersion: $($manifest.schemaVersion)" }
$packFiles = @($manifest.files | Where-Object {
    [string]$_.modelPack -eq $ModelPack -and ([string]$_.path).StartsWith("asr-worker/", [StringComparison]::OrdinalIgnoreCase)
} | Sort-Object path)
if ($packFiles.Count -eq 0) {
    $available = @($manifest.files | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_.modelPack) } | ForEach-Object { [string]$_.modelPack } | Sort-Object -Unique) -join ", "
    throw "dependencies.json has no model files flagged with `"modelPack`: `"$ModelPack`"` (available: $available)."
}
foreach ($file in $packFiles) {
    if (-not ([string]$file.path).StartsWith("asr-worker/models/", [StringComparison]::OrdinalIgnoreCase)) {
        throw "Model pack entry must live under asr-worker/models/: $($file.path)"
    }
}

Write-Host "Verifying $($packFiles.Count) model file(s) for pack '$ModelPack' against dependencies.json..." -ForegroundColor Cyan
$verifiedFiles = [System.Collections.Generic.List[object]]::new()
foreach ($file in $packFiles) {
    $relative = ([string]$file.path).Substring("asr-worker/".Length) -replace '/', '\'
    $source = Join-Path $WorkerDirectory $relative
    if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Missing model file: $source" }
    $info = Get-Item -LiteralPath $source
    if ($info.Length -ne [int64]$file.bytes) { throw "Size mismatch for $($file.path): $($info.Length) != $($file.bytes)" }
    $hash = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne ([string]$file.sha256).ToLowerInvariant()) { throw "SHA-256 mismatch for $($file.path)" }
    $verifiedFiles.Add([ordered]@{ path = [string]$file.path; bytes = [int64]$file.bytes; sha256 = $hash })
}

$packManifest = [ordered]@{
    schemaVersion = 1
    kind          = "asr-model"
    packId        = $ModelPack
    version       = $PackVersion
    createdAt     = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
    files         = $verifiedFiles.ToArray()
}
$manifestJson = $packManifest | ConvertTo-Json -Depth 6

if (-not $OutputPath) { $OutputPath = Join-Path $root "dist\AIplayer-model-pack-$ModelPack-v$PackVersion-win-x64.zip" }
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

    foreach ($file in $verifiedFiles) {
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
Write-Host "Optional model pack ready: $OutputPath ($sizeMb MB)" -ForegroundColor Green

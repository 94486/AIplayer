<#
.SYNOPSIS
Verifies bundled third-party runtimes and models against dependencies.json.

.DESCRIPTION
Reads dependencies.json and checks the byte length and SHA-256 of every listed file.
For each entry the script looks for <RootDirectory>/<path> and, when the entry has a
runtimePath (the portable layout), <RootDirectory>/<runtimePath>.

.EXAMPLE
pwsh scripts\verify-deps.ps1
pwsh scripts\verify-deps.ps1 -RootDirectory dist\AIplayer-2.0.0-portable-win-x64
#>
[CmdletBinding()]
param(
    [string]$RootDirectory,
    [string]$ManifestPath,
    [switch]$AllowMissing,
    [switch]$ExcludeAsrWorker,
    [ValidateSet("cohere", "qwen3")]
    [string]$PackVariant
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $RootDirectory) { $RootDirectory = $repoRoot }
if (-not $ManifestPath) { $ManifestPath = Join-Path $repoRoot "dependencies.json" }
$RootDirectory = [IO.Path]::GetFullPath($RootDirectory)
if (-not (Test-Path -LiteralPath $ManifestPath)) { throw "Dependency manifest not found: $ManifestPath" }

$manifest = Get-Content -LiteralPath $ManifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
if ($manifest.schemaVersion -ne 1) { throw "Unsupported dependencies.json schemaVersion: $($manifest.schemaVersion)" }

$failures = [System.Collections.Generic.List[string]]::new()
$missing = [System.Collections.Generic.List[string]]::new()
$verified = 0

foreach ($entry in $manifest.files) {
    if ($ExcludeAsrWorker -and ([string]$entry.path).StartsWith("asr-worker/", [StringComparison]::OrdinalIgnoreCase)) { continue }
    if ($PackVariant) {
        $pack = [string]$entry.pack
        if (-not [string]::IsNullOrWhiteSpace($pack) -and $pack -ne "common" -and $pack -ne $PackVariant) { continue }
    }
    $candidates = @((Join-Path $RootDirectory ($entry.path -replace '/', '\')))
    if ($entry.runtimePath) { $candidates += (Join-Path $RootDirectory ($entry.runtimePath -replace '/', '\')) }
    $file = $candidates | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (-not $file) {
        $missing.Add($entry.path)
        continue
    }
    $info = Get-Item -LiteralPath $file
    if ($info.Length -ne [int64]$entry.bytes) {
        $failures.Add("$($entry.path): size $($info.Length) != expected $($entry.bytes) ($file)")
        continue
    }
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $entry.sha256.ToLowerInvariant()) {
        $failures.Add("$($entry.path): sha256 $hash != expected $($entry.sha256) ($file)")
        continue
    }
    $verified++
}

if ($missing.Count -gt 0) {
    $label = if ($AllowMissing) { "WARN missing" } else { "MISSING" }
    foreach ($m in $missing) { Write-Host "${label}: $m" -ForegroundColor Yellow }
    if (-not $AllowMissing) { $failures.Add("$($missing.Count) file(s) missing under $RootDirectory") }
}
foreach ($f in $failures) { Write-Host "FAIL: $f" -ForegroundColor Red }

if ($failures.Count -gt 0) {
    Write-Host "Dependency verification failed: $verified ok, $($missing.Count) missing, $($failures.Count) error(s)." -ForegroundColor Red
    exit 1
}
Write-Host "Dependency verification passed: $verified file(s) matched dependencies.json." -ForegroundColor Green
exit 0
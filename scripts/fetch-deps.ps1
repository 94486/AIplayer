<#
.SYNOPSIS
Prepares and verifies the third-party runtimes and models listed in dependencies.json.

.DESCRIPTION
Two ways to satisfy the dependency manifest (see dependencies.json):

  1. Copy from an existing prepared folder (a portable release directory, an
     extracted green package, or an asr-worker folder):
        pwsh scripts\fetch-deps.ps1 -FromDirectory dist\AIplayer-2.0.0-portable-win-x64

  2. Download the publicly hosted files (5 GGUF models, CrispASR archive)
     from the URLs recorded in dependencies.json:
        pwsh scripts\fetch-deps.ps1 -Download

     mpv-2.dll, voxnexus and the pinned FFmpeg full_build (GPLv3) are not
     available as fixed public archives; combine -Download with -FromDirectory
     or place them manually (see dependencies.json components.mpv /
     components.ffmpeg / components.voxnexus).

Afterwards every file is checked against the pinned byte length and SHA-256.
#>
[CmdletBinding()]
param(
    [string]$FromDirectory,
    [string]$Destination,
    [string]$MpvDirectory,
    [switch]$Download
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
if (-not $Destination) { $Destination = Join-Path $repoRoot "asr-worker" }
if (-not $MpvDirectory) { $MpvDirectory = Join-Path $repoRoot "Libs" }
$manifestPath = Join-Path $repoRoot "dependencies.json"
$manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding UTF8 | ConvertFrom-Json
$Destination = [IO.Path]::GetFullPath($Destination)
$MpvDirectory = [IO.Path]::GetFullPath($MpvDirectory)

function Test-FileMatches([string]$Path, $Entry) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    $info = Get-Item -LiteralPath $Path
    if ($info.Length -ne [int64]$Entry.bytes) { return $false }
    return (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() -eq $Entry.sha256.ToLowerInvariant()
}

function Save-Url([string]$Url, [string]$OutFile) {
    $temp = "$OutFile.download"
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force }
    Write-Host "Downloading $Url"
    Invoke-WebRequest -Uri $Url -OutFile $temp -UseBasicParsing
    return $temp
}

if ($FromDirectory) {
    $source = [IO.Path]::GetFullPath($FromDirectory)
    if (-not (Test-Path -LiteralPath $source)) { throw "FromDirectory not found: $source" }
    $sourceWorker = Join-Path $source "asr-worker"
    if (-not (Test-Path -LiteralPath $sourceWorker)) { $sourceWorker = $source }
    if (-not (Test-Path -LiteralPath (Join-Path $sourceWorker "models"))) {
        throw "No asr-worker folder with models found under $source"
    }
    Write-Host "Copying runtime and models from $sourceWorker"
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    Copy-Item -Path (Join-Path $sourceWorker "*") -Destination $Destination -Recurse -Force
    foreach ($mpvName in @("mpv-2.dll", "Libs\mpv-2.dll", "Libs\*.dll")) {
        $candidate = Join-Path $source $mpvName
        $found = @(Get-ChildItem -Path $candidate -ErrorAction SilentlyContinue | Where-Object { -not $_.PSIsContainer })
        if ($found.Count -gt 0) {
            New-Item -ItemType Directory -Force -Path $MpvDirectory | Out-Null
            foreach ($f in $found) { Copy-Item -LiteralPath $f.FullName -Destination (Join-Path $MpvDirectory $f.Name) -Force }
            break
        }
    }
}

if ($Download) {
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    foreach ($entry in $manifest.files) {
        $rel = $entry.path -replace '/', '\'
        if ($entry.downloadUrl) {
            $target = Join-Path $Destination ($rel.Substring("asr-worker\".Length))
            if (Test-FileMatches $target $entry) { Write-Host "OK (cached) $($entry.path)"; continue }
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
            $temp = Save-Url $entry.downloadUrl $target
            $size = (Get-Item -LiteralPath $temp).Length
            if ($size -ne [int64]$entry.bytes) { Remove-Item -LiteralPath $temp -Force; throw "Size mismatch for $($entry.path): got $size, expected $($entry.bytes)" }
            Move-Item -LiteralPath $temp -Destination $target -Force
        }
    }

    # CrispASR archive -> asr-worker\crispasr
    $crispEntry = $manifest.files | Where-Object { $_.archiveUrl -and $_.path -like 'asr-worker/crispasr/*' } | Select-Object -First 1
    $crispDll = Join-Path $Destination "crispasr\crispasr.dll"
    if ($crispEntry -and -not (Test-Path -LiteralPath $crispDll)) {
        $archive = Save-Url $crispEntry.archiveUrl (Join-Path $env:TEMP "aiplayer-crispasr-$([guid]::NewGuid().ToString('N')).tar.gz")
        $extract = Join-Path $env:TEMP "aiplayer-crispasr-$([guid]::NewGuid().ToString('N'))"
        try {
            New-Item -ItemType Directory -Force -Path $extract | Out-Null
            & tar.exe -xzf $archive -C $extract
            if ($LASTEXITCODE -ne 0) { throw "tar.exe failed to extract $archive" }
            $dll = Get-ChildItem -LiteralPath $extract -Recurse -Filter crispasr.dll | Select-Object -First 1
            if (-not $dll) { throw "crispasr.dll not found inside the archive" }
            $crispDest = Join-Path $Destination "crispasr"
            New-Item -ItemType Directory -Force -Path $crispDest | Out-Null
            Copy-Item -Path (Join-Path $dll.DirectoryName "*") -Destination $crispDest -Recurse -Force
            foreach ($notice in @("LICENSE", "THIRD_PARTY_NOTICES.txt")) {
                $n = Get-ChildItem -LiteralPath $extract -Recurse -Filter $notice | Where-Object { $_.DirectoryName -ne $dll.DirectoryName } | Select-Object -First 1
                if ($n) { Copy-Item -LiteralPath $n.FullName -Destination (Join-Path $crispDest $n.Name) -Force }
            }
        }
        finally {
            Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $extract -Recurse -Force -ErrorAction SilentlyContinue
        }
    }

    # FFmpeg zip -> asr-worker\ffmpeg
    $ffmpegEntry = $manifest.files | Where-Object { $_.archiveUrl -and $_.path -like 'asr-worker/ffmpeg/*' } | Select-Object -First 1
    $ffmpegExe = Join-Path $Destination "ffmpeg\ffmpeg.exe"
    if ($ffmpegEntry -and -not (Test-Path -LiteralPath $ffmpegExe)) {
        $archive = Save-Url $ffmpegEntry.archiveUrl (Join-Path $env:TEMP "aiplayer-ffmpeg-$([guid]::NewGuid().ToString('N')).zip")
        $extract = Join-Path $env:TEMP "aiplayer-ffmpeg-$([guid]::NewGuid().ToString('N'))"
        try {
            Expand-Archive -LiteralPath $archive -DestinationPath $extract -Force
            $exe = Get-ChildItem -LiteralPath $extract -Recurse -Filter ffmpeg.exe | Select-Object -First 1
            if (-not $exe) { throw "ffmpeg.exe not found inside the archive" }
            $ffmpegDest = Join-Path $Destination "ffmpeg"
            New-Item -ItemType Directory -Force -Path $ffmpegDest | Out-Null
            Copy-Item -Path (Join-Path $exe.DirectoryName "*") -Destination $ffmpegDest -Recurse -Force
        }
        finally {
            Remove-Item -LiteralPath $archive -Force -ErrorAction SilentlyContinue
            Remove-Item -LiteralPath $extract -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

& (Join-Path $PSScriptRoot "verify-deps.ps1") -RootDirectory $repoRoot
if ($LASTEXITCODE -ne 0) {
    Write-Host "If mpv-2.dll, ffmpeg or voxnexus is missing, copy it from a portable package with -FromDirectory or see dependencies.json." -ForegroundColor Yellow
    exit 1
}
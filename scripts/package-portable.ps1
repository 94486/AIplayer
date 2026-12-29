<#
.SYNOPSIS
Builds AIplayer and assembles a self-contained portable ("green") folder + zip.

.DESCRIPTION
1. dotnet publish AIplayer for win-x64 (self-contained, ReadyToRun) into a clean staging folder.
2. Copies the runtime bundle (asr-worker/crispasr, ffmpeg, voxnexus, models)
   from -WorkerDirectory or an existing asr-worker folder beside the project.
3. Verifies every runtime/model file against dependencies.json (size + SHA-256).
4. Copies docs, licenses, README, LICENSE, THIRD_PARTY_NOTICES.md, screenshot.png, dependencies.json.
5. Builds the distributable zip from the clean staging folder (always a fresh package)
   and writes a <zip>.sha256 checksum file next to it.
6. Updates the portable folder in overwrite-upgrade mode: an existing folder (or the
   previous version's folder in dist) is kept in place and only program/documentation
   files are overwritten, preserving asr-worker/, settings.json, recent.json, Logs/,
   Cache/ and any other user data. Use -FreshFolder only when a clean folder is wanted.

The version comes from AIplayer\Package.appxmanifest (single source of truth);
the optional -Version parameter is only accepted when it matches the manifest.

.EXAMPLE
pwsh scripts\package-portable.ps1 -SkipWorker
.EXAMPLE
pwsh scripts\package-portable.ps1 -WorkerDirectory D:\build\asr-worker
#>
[CmdletBinding()]
param(
    [string]$Configuration = "Release",
    [string]$Version,
    [string]$WorkerDirectory,
    [string]$OutputDirectory,
    [string]$UpgradeFrom,
    [switch]$SkipPublish,
    [switch]$SkipZip,
    [switch]$SkipWorker,
    [switch]$NoRestore,
    [switch]$FreshFolder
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
    foreach ($required in @("crispasr\crispasr.dll", "ffmpeg\ffmpeg.exe", "voxnexus\voxnexus-mt-cli.exe", "models\parakeet-tdt-0.6b-v3-Q4_K_M.gguf", "models\VoxNexus-MT-0.6B-Q4_0.gguf")) {
        $p = Join-Path $WorkerDirectory $required
        if (-not (Test-Path $p)) { throw "Missing runtime asset: $p" }
    }
    $mainModels = @("models\cohere-transcribe-2-q4_k.gguf", "models\Qwen3-ASR-1.7B-Q4_K_M.gguf")
    if (-not ($mainModels | Where-Object { Test-Path -LiteralPath (Join-Path $WorkerDirectory $_) })) {
        throw "Missing primary ASR model: include either models\cohere-transcribe-2-q4_k.gguf (Cohere pack) or models\Qwen3-ASR-1.7B-Q4_K_M.gguf (Qwen pack)."
    }
}

function Copy-TreeContents {
    param([string]$Source, [string]$Destination)
    New-Item -ItemType Directory -Force -Path $Destination | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $Source -Force) {
        $destPath = Join-Path $Destination $item.Name
        if ($item.PSIsContainer) {
            if (Test-Path -LiteralPath $destPath -PathType Leaf) { Remove-Item -LiteralPath $destPath -Force }
            Copy-TreeContents -Source $item.FullName -Destination $destPath
        }
        else {
            if (Test-Path -LiteralPath $destPath -PathType Container) { Remove-Item -LiteralPath $destPath -Recurse -Force }
            Copy-Item -LiteralPath $item.FullName -Destination $destPath -Force
        }
    }
}

function Update-PortableSettingsPath {
    param([string]$SettingsPath, [string]$OldRoot, [string]$NewRoot)
    if (-not (Test-Path -LiteralPath $SettingsPath -PathType Leaf)) { return }
    $raw = Get-Content -LiteralPath $SettingsPath -Raw -Encoding UTF8
    if ([string]::IsNullOrEmpty($raw)) { return }
    $oldJson = $OldRoot.Replace('\', '\\')
    $newJson = $NewRoot.Replace('\', '\\')
    $updated = $raw.Replace($oldJson, $newJson).Replace($OldRoot, $NewRoot)
    if ($updated -ne $raw) {
        [System.IO.File]::WriteAllText($SettingsPath, $updated, [System.Text.UTF8Encoding]::new($false))
        Write-Host "Updated stored folder paths in settings.json to $NewRoot" -ForegroundColor Yellow
    }
}

$packageSuffix = if ($SkipWorker) { "-lite" } else { "" }
$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$packageName = "AIplayer-$Version-portable-win-x64$packageSuffix"
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $dist $packageName }
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)

# Decide where the fresh build goes (always a clean staging folder) and what the folder target is.
$upgradeSource = $null
if ($FreshFolder) {
    if (Test-Path -LiteralPath $OutputDirectory) { Remove-Item -LiteralPath $OutputDirectory -Recurse -Force }
}
elseif (-not (Test-Path -LiteralPath $OutputDirectory)) {
    if ($UpgradeFrom) {
        if (-not (Test-Path -LiteralPath $UpgradeFrom -PathType Container)) { throw "Upgrade source folder not found: $UpgradeFrom" }
        $upgradeSource = (Resolve-Path -LiteralPath $UpgradeFrom).Path
    }
    else {
        $escapedSuffix = [regex]::Escape($packageSuffix)
        $pattern = "^AIplayer-\d+\.\d+\.\d+-portable-win-x64$escapedSuffix$"
        $candidates = @(Get-ChildItem -LiteralPath $dist -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -match $pattern })
        if ($candidates.Count -eq 1) {
            $upgradeSource = $candidates[0].FullName
        }
        elseif ($candidates.Count -gt 1) {
            $names = ($candidates | ForEach-Object { $_.Name }) -join ", "
            throw "Multiple previous portable folders found in dist ($names). Pass -UpgradeFrom <folder> to pick the one to keep in place, or -FreshFolder for a clean folder."
        }
    }
    if ($upgradeSource) {
        Write-Host "Found existing portable folder for overwrite upgrade: $upgradeSource" -ForegroundColor Cyan
    }
}

$StagingDirectory = Join-Path $dist (".staging-$packageName-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory -Force -Path $StagingDirectory | Out-Null

try {
    if (-not $SkipPublish) {
        Write-Host "Publishing AIplayer $Version ($Configuration, win-x64)..." -ForegroundColor Cyan
        $publishArguments = @("publish", $project, "-c", $Configuration, "-r", "win-x64", "--self-contained", "true", "-p:Platform=x64", "-o", $StagingDirectory, "--nologo")
        if ($NoRestore) { $publishArguments += "--no-restore" }
        & dotnet @publishArguments
        if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with code $LASTEXITCODE" }
    }
    if (-not (Test-Path (Join-Path $StagingDirectory "AIplayer.exe"))) {
        throw "Publish output does not contain AIplayer.exe: $StagingDirectory"
    }

    # Trim publish bloat that slows cold start and inflates the archive:
    #  - AIplayer/Core debug symbols are not needed in a portable release.
    #  - WinUI ships MUI resources for ~85 UI languages; AIplayer only supports five.
    $keepLocales = @("en-us", "zh-CN", "zh-TW", "ja-JP", "ko-KR")
    Get-ChildItem -LiteralPath $StagingDirectory -File -Filter "*.pdb" | Remove-Item -Force
    Get-ChildItem -LiteralPath $StagingDirectory -Directory |
        Where-Object { $_.Name -match '^[a-z]{2,3}(-[A-Za-z]{2,4})+$' -and $_.Name -notin $keepLocales } |
        Remove-Item -Recurse -Force

    Write-Host "Copying runtime, models and documentation..." -ForegroundColor Cyan
    if ($SkipWorker) {
        Write-Host "Skipping asr-worker (lite package): ship the offline resource pack separately." -ForegroundColor Yellow
    }
    else {
        $workerDest = Join-Path $StagingDirectory "asr-worker"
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
        if (Test-Path $src) { Copy-Item $src (Join-Path $StagingDirectory $file) -Force }
    }
    if (Test-Path (Join-Path $root "docs")) {
        Copy-Item (Join-Path $root "docs") (Join-Path $StagingDirectory "docs") -Recurse -Force
    }
    if (Test-Path (Join-Path $root "licenses")) {
        Copy-Item (Join-Path $root "licenses") (Join-Path $StagingDirectory "licenses") -Recurse -Force
    }

    Write-Host "Verifying runtime/model hashes against dependencies.json..." -ForegroundColor Cyan
    if ($SkipWorker) {
        & (Join-Path $PSScriptRoot "verify-deps.ps1") -RootDirectory $StagingDirectory -ExcludeAsrWorker
    }
    else {
        & (Join-Path $PSScriptRoot "verify-deps.ps1") -RootDirectory $StagingDirectory
    }
    if ($LASTEXITCODE -ne 0) { throw "Dependency verification failed for $StagingDirectory" }

    # Distributable packages must never contain per-machine/user data from the build PC.
    foreach ($forbidden in @("settings.json", "recent.json", "Logs", "Cache")) {
        $leak = Join-Path $StagingDirectory $forbidden
        if (Test-Path -LiteralPath $leak) { throw "Refusing to package user-specific data: $leak" }
    }
    $strayTemp = @(Get-ChildItem -LiteralPath $StagingDirectory -Recurse -Force -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -like "*.tmp" -or $_.Name -like "settings.json.*" })
    if ($strayTemp.Count -gt 0) { throw "Refusing to package temporary settings files: $($strayTemp[0].FullName)" }

    # The distributable zip is always built from the clean staging folder.
    if (-not $SkipZip) {
        $zip = Join-Path $dist "AIplayer-$Version-portable-win-x64$packageSuffix.zip"
        if (Test-Path $zip) { Remove-Item $zip -Force }
        Write-Host "Compressing $zip (fresh package)..." -ForegroundColor Cyan
        Compress-Archive -Path (Join-Path $StagingDirectory "*") -DestinationPath $zip -CompressionLevel Optimal
        $zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
        "$zipHash *$(Split-Path -Leaf $zip)" | Set-Content -LiteralPath "$zip.sha256" -Encoding ascii
        Write-Host "SHA-256: $zipHash" -ForegroundColor Cyan
    }

    # Portable folder: overwrite-upgrade existing folder by default, preserving runtime and user data.
    if ($FreshFolder) {
        Move-Item -LiteralPath $StagingDirectory -Destination $OutputDirectory
    }
    elseif (Test-Path -LiteralPath $OutputDirectory -PathType Container) {
        Write-Host "Overwriting program files in existing portable folder (preserving asr-worker, settings.json, recent.json, Logs, Cache): $OutputDirectory" -ForegroundColor Cyan
        Copy-TreeContents -Source $StagingDirectory -Destination $OutputDirectory
    }
    elseif ($upgradeSource) {
        $targetParent = Split-Path -Parent $OutputDirectory
        New-Item -ItemType Directory -Force -Path $targetParent | Out-Null
        if ((Split-Path -Parent $upgradeSource) -eq $targetParent) {
            Rename-Item -LiteralPath $upgradeSource -NewName (Split-Path -Leaf $OutputDirectory)
        }
        else {
            Move-Item -LiteralPath $upgradeSource -Destination $OutputDirectory
        }
        Update-PortableSettingsPath -SettingsPath (Join-Path $OutputDirectory "settings.json") -OldRoot $upgradeSource -NewRoot $OutputDirectory
        Write-Host "Overwriting program files in upgraded portable folder (preserving asr-worker, settings.json, recent.json, Logs, Cache): $OutputDirectory" -ForegroundColor Cyan
        Copy-TreeContents -Source $StagingDirectory -Destination $OutputDirectory
    }
    else {
        Move-Item -LiteralPath $StagingDirectory -Destination $OutputDirectory
    }

    if (Test-Path -LiteralPath $StagingDirectory) { Remove-Item -LiteralPath $StagingDirectory -Recurse -Force }
    $StagingDirectory = $null

    Write-Host "Verifying portable folder runtime/model hashes..." -ForegroundColor Cyan
    if ($SkipWorker) {
        & (Join-Path $PSScriptRoot "verify-deps.ps1") -RootDirectory $OutputDirectory -ExcludeAsrWorker
    }
    else {
        & (Join-Path $PSScriptRoot "verify-deps.ps1") -RootDirectory $OutputDirectory
    }
    if ($LASTEXITCODE -ne 0) { throw "Dependency verification failed for $OutputDirectory" }
    Write-Host "Portable folder ready: $OutputDirectory" -ForegroundColor Green
}
finally {
    if ($StagingDirectory -and (Test-Path -LiteralPath $StagingDirectory)) {
        Remove-Item -LiteralPath $StagingDirectory -Recurse -Force -ErrorAction SilentlyContinue
    }
}
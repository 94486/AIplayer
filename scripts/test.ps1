[CmdletBinding()]
param(
    [ValidateSet('auto', 'dotnet', 'inprocess')]
    [string]$Runner = 'auto',
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration = 'Debug',
    [string]$DotnetPath = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($DotnetPath)) {
    $candidates = @()
    if ($env:DOTNET_ROOT) { $candidates += (Join-Path $env:DOTNET_ROOT 'dotnet.exe') }
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($command) { $candidates += $command.Source }
    $candidates += (Join-Path $env:LOCALAPPDATA 'dotnet-sdk-11\dotnet.exe')
    foreach ($candidate in $candidates) {
        if (-not (Test-Path -LiteralPath $candidate)) { continue }
        $sdks = & $candidate --list-sdks 2>$null
        if ($LASTEXITCODE -eq 0 -and ($sdks -match '^11\.')) {
            $DotnetPath = $candidate
            break
        }
    }
    if ([string]::IsNullOrWhiteSpace($DotnetPath)) {
        throw '找不到 .NET 11 SDK。请安装 SDK 11.0.100，或通过 -DotnetPath 指定 dotnet.exe。'
    }
}

Push-Location $root
try {
    # Local/offline builds skip the online NuGet vulnerability feed; remove this property when online.
    & $DotnetPath build 'tests/AIplayer.Tests/AIplayer.Tests.csproj' -c $Configuration -v:q -warnaserror -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    if ($Runner -ne 'inprocess') {
        & $DotnetPath test 'tests/AIplayer.Tests/AIplayer.Tests.csproj' -c $Configuration --no-build --logger 'console;verbosity=minimal'
        if ($LASTEXITCODE -eq 0) { exit 0 }
        if ($Runner -eq 'dotnet') { exit $LASTEXITCODE }
        Write-Warning 'dotnet test 失败（VSTest testhost 不可用），改用进程内 runner。'
    }

    & $DotnetPath build 'tools/AIplayer.TestRunner/AIplayer.TestRunner.csproj' -c $Configuration -v:q -warnaserror -p:NuGetAudit=false
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    & $DotnetPath (Join-Path $root "tools/AIplayer.TestRunner/bin/$Configuration/net11.0/AIplayer.TestRunner.dll")
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
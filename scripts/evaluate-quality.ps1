[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Write-Host 'Fixed offline quality baseline (CER + timestamp MAE; no media uploaded):'
Write-Host '  Fixture: tests/fixtures/evaluation/baseline-zh-cn.json'
Write-Host '  The test suite validates the baseline thresholds before packaging.'
& pwsh (Join-Path $root 'scripts\test.ps1') -Runner inprocess
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host 'Quality evaluation baseline passed.'
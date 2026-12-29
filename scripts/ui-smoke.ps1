[CmdletBinding()]
param(
    [string]$ExePath = '',
    [int]$TimeoutSeconds = 40,
    [switch]$KeepOpen
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($ExePath)) {
    $candidates = @(
        (Join-Path $root 'AIplayer/bin/x64/Debug/net11.0-windows10.0.26100.0/win-x64/AIplayer.exe'),
        (Join-Path $root 'AIplayer/bin/x64/Release/net11.0-windows10.0.26100.0/win-x64/AIplayer.exe')
    )
    $ExePath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if ([string]::IsNullOrWhiteSpace($ExePath) -or -not (Test-Path -LiteralPath $ExePath)) {
    throw "找不到 AIplayer.exe。请先构建项目，或通过 -ExePath 指定路径。"
}

Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('AIplayerUiSmoke-' + [guid]::NewGuid().ToString('N'))
$settingsPath = Join-Path $tempRoot 'settings.json'
$logDir = Join-Path $tempRoot 'logs'
New-Item -ItemType Directory -Path $tempRoot, $logDir -Force | Out-Null
$env:AIPLAYER_SETTINGS_PATH = $settingsPath
$env:AIPLAYER_LOG_DIR = $logDir

function Find-ById {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Id)
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Wait-ById {
    param([System.Windows.Automation.AutomationElement]$Root, [string]$Id, [int]$Seconds = 12)
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $element = Find-ById -Root $Root -Id $Id
        if ($null -ne $element) { return $element }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw "等待控件超时：$Id"
}

function Get-ElementText {
    param([System.Windows.Automation.AutomationElement]$Element)
    if ($null -eq $Element) { return '' }
    $pattern = $null
    if ($Element.TryGetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern, [ref]$pattern)) {
        return [string]$pattern.DocumentRange.GetText(-1)
    }
    return [string]$Element.Current.Name
}

function Invoke-Element {
    param([System.Windows.Automation.AutomationElement]$Element, [string]$Label)
    $pattern = $null
    if (-not $Element.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) {
        throw "控件不支持 Invoke：$Label"
    }
    $pattern.Invoke()
}

function Toggle-Element {
    param([System.Windows.Automation.AutomationElement]$Element, [string]$Label)
    $pattern = $null
    if (-not $Element.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$pattern)) {
        throw "控件不支持 Toggle：$Label"
    }
    $pattern.Toggle()
    Start-Sleep -Milliseconds 400
    return $pattern.Current.ToggleState
}

function Wait-SettingsWindow {
    param(
        [System.Windows.Automation.AutomationElement]$Root,
        [long]$MainHandle,
        [int]$Seconds = 15
    )
    $deadline = [DateTime]::UtcNow.AddSeconds($Seconds)
    do {
        $elements = $Root.FindAll(
            [System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
        foreach ($element in $elements) {
            try {
                if ($element.Current.ControlType -ne [System.Windows.Automation.ControlType]::Window) { continue }
                if ($element.Current.NativeWindowHandle -eq 0 -or $element.Current.NativeWindowHandle -eq $MainHandle) { continue }
                if ($null -ne (Find-ById -Root $element -Id 'SettingsDiagnosticsButton')) { return $element }
            }
            catch { }
        }
        Start-Sleep -Milliseconds 150
    } while ([DateTime]::UtcNow -lt $deadline)
    throw '等待设置窗口超时。'
}

function Get-AncestorWindow {
    param([System.Windows.Automation.AutomationElement]$Element)
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $current = $Element
    while ($null -ne $current) {
        if ($current.Current.ControlType -eq [System.Windows.Automation.ControlType]::Window) { return $current }
        $current = $walker.GetParent($current)
    }
    return $null
}

function Close-WindowElement {
    param([System.Windows.Automation.AutomationElement]$Window, [string]$Label)
    $pattern = $null
    if ($Window.TryGetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern, [ref]$pattern)) {
        $pattern.Close()
        return
    }
    throw "窗口不支持 WindowPattern.Close：$Label"
}

$process = $null
$success = $false
$steps = [System.Collections.Generic.List[string]]::new()
try {
    $startInfo = [System.Diagnostics.ProcessStartInfo]::new()
    $startInfo.FileName = $ExePath
    $startInfo.WorkingDirectory = Split-Path -Parent $ExePath
    $startInfo.UseShellExecute = $false
    $process = [System.Diagnostics.Process]::Start($startInfo)
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $mainHandle = [IntPtr]::Zero
    while ([DateTime]::UtcNow -lt $deadline) {
        if ($process.HasExited) { throw "AIplayer 启动后提前退出，退出码 $($process.ExitCode)。" }
        $process.Refresh()
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) {
            $mainHandle = $process.MainWindowHandle
            try {
                $candidate = [System.Windows.Automation.AutomationElement]::FromHandle($mainHandle)
                if ($null -ne (Find-ById -Root $candidate -Id 'AiRuntimeStatusButton')) { break }
            }
            catch { }
        }
        Start-Sleep -Milliseconds 200
    }
    if ($mainHandle -eq [IntPtr]::Zero) { throw '等待主窗口超时。' }

    $mainWindow = [System.Windows.Automation.AutomationElement]::FromHandle($mainHandle)
    $runtimeButton = Wait-ById -Root $mainWindow -Id 'AiRuntimeStatusButton'
    $runtimeText = Wait-ById -Root $mainWindow -Id 'AiRuntimeStatusText'
    $generateToggle = Wait-ById -Root $mainWindow -Id 'GenerateStatusToggle'
    $translateToggle = Wait-ById -Root $mainWindow -Id 'TranslateStatusToggle'
    $runtimeSummary = Get-ElementText $runtimeText
    if ([string]::IsNullOrWhiteSpace($runtimeSummary)) { throw '统一 AI 状态条文本为空。' }
    $steps.Add("主窗口 AI 状态条：$($runtimeSummary.Trim())")

    # Let the reveal animation and startup preparation settle before driving the UI.
    Start-Sleep -Milliseconds 1200

    # Clicking the runtime status opens Settings directly on the Speech section.
    $runtimeButton = Wait-ById -Root $mainWindow -Id 'AiRuntimeStatusButton'
    Invoke-Element -Element $runtimeButton -Label 'AiRuntimeStatusButton'
    $settingsWindow = Wait-SettingsWindow -Root $mainWindow -MainHandle $mainHandle.ToInt64()

    $diagnosticsButton = Wait-ById -Root $settingsWindow -Id 'SettingsDiagnosticsButton'
    $commonButton = Wait-ById -Root $settingsWindow -Id 'SettingsCommonButton'
    $advancedButton = Wait-ById -Root $settingsWindow -Id 'SettingsAdvancedButton'
    $modelCombo = Wait-ById -Root $settingsWindow -Id 'AsrModelCombo'
    if ($null -eq $modelCombo) { throw '语音设置中缺少语音识别模型选项。' }
    $steps.Add('设置窗口在语音页打开，并包含语音识别模型选项')

    Invoke-Element -Element $diagnosticsButton -Label 'SettingsDiagnosticsButton'
    $refreshButton = Wait-ById -Root $settingsWindow -Id 'DiagnosticsRefreshButton'
    $telemetryCheck = Wait-ById -Root $settingsWindow -Id 'DiagnosticsTelemetryCheck'
    $runtimeDiagnostics = Wait-ById -Root $settingsWindow -Id 'DiagnosticsRuntimeText'
    Invoke-Element -Element $refreshButton -Label 'DiagnosticsRefreshButton'
    Start-Sleep -Milliseconds 900
    $diagnosticText = (Get-ElementText (Find-ById -Root $settingsWindow -Id 'DiagnosticsRuntimeText')).Trim()
    $summaryText = (Get-ElementText (Find-ById -Root $settingsWindow -Id 'DiagnosticsPerformanceSummaryText')).Trim()
    if ([string]::IsNullOrWhiteSpace($diagnosticText)) { throw '诊断页刷新后运行状态为空。' }
    if ([string]::IsNullOrWhiteSpace($summaryText)) { throw '诊断页未显示性能汇总。' }
    $steps.Add('诊断页可刷新运行状态、性能汇总并包含性能记录开关')

    Invoke-Element -Element $advancedButton -Label 'SettingsAdvancedButton'
    Start-Sleep -Milliseconds 300
    Invoke-Element -Element $commonButton -Label 'SettingsCommonButton'
    Start-Sleep -Milliseconds 300
    if ($null -eq (Find-ById -Root $settingsWindow -Id 'AsrModelCombo')) {
        throw '切换设置分层后语音页控件不可见。'
    }
    $steps.Add('常用/高级/诊断分层切换正常')

    Close-WindowElement -Window $settingsWindow -Label 'SettingsWindow'
    Start-Sleep -Milliseconds 500
    if ($process.HasExited) { throw '关闭设置窗口后主程序退出。' }

    # Feature toggles must be real ToggleButtons and work from the playback UI.
    $generateToggle = Wait-ById -Root $mainWindow -Id 'GenerateStatusToggle'
    $translateToggle = Wait-ById -Root $mainWindow -Id 'TranslateStatusToggle'
    $translateLanguageCombo = Wait-ById -Root $mainWindow -Id 'TranslateLanguageCombo'
    $state = Toggle-Element -Element $generateToggle -Label 'GenerateStatusToggle'
    if ($state -ne [System.Windows.Automation.ToggleState]::On) { throw '识别开关第一次切换后未进入开启状态。' }
    $state = Toggle-Element -Element $generateToggle -Label 'GenerateStatusToggle'
    if ($state -ne [System.Windows.Automation.ToggleState]::Off) { throw '识别开关第二次切换后未回到关闭状态。' }
    $state = Toggle-Element -Element $translateToggle -Label 'TranslateStatusToggle'
    if ($state -ne [System.Windows.Automation.ToggleState]::On) { throw '翻译开关第一次切换后未进入开启状态。' }
    $state = Toggle-Element -Element $translateToggle -Label 'TranslateStatusToggle'
    if ($state -ne [System.Windows.Automation.ToggleState]::Off) { throw '翻译开关第二次切换后未回到关闭状态。' }
    $languageBounds = $translateLanguageCombo.Current.BoundingRectangle
    $toggleBounds = $translateToggle.Current.BoundingRectangle
    if ($languageBounds.IsEmpty -or $languageBounds.Left -lt ($toggleBounds.Right - 4) -or $languageBounds.Left -gt ($toggleBounds.Right + 80)) {
        throw '翻译语种下拉框不在播放条翻译开关附近。'
    }
    $steps.Add('播放界面识别/翻译开关可切换，翻译语种下拉框紧邻翻译开关')

    Close-WindowElement -Window $mainWindow -Label 'MainWindow'
    if (-not $process.WaitForExit(10000)) {
        throw '关闭主窗口后进程未在 10 秒内退出。'
    }
    $steps.Add("主程序正常退出（退出码 $($process.ExitCode)）")

    $success = $true
    Write-Output 'UI_SMOKE=PASS'
    foreach ($step in $steps) { Write-Output "  - $step" }
}
finally {
    if ($null -ne $process -and -not $process.HasExited) {
        try { $process.Kill($true) } catch { }
    }
    if (-not $KeepOpen -and (Test-Path -LiteralPath $tempRoot)) {
        try { Remove-Item -LiteralPath $tempRoot -Recurse -Force } catch { }
    }
    elseif ($KeepOpen) {
        Write-Output "保留临时目录：$tempRoot"
    }
    $env:AIPLAYER_SETTINGS_PATH = $null
    $env:AIPLAYER_LOG_DIR = $null
}
if (-not $success) { exit 1 }

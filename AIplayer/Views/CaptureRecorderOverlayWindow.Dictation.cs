using System.Globalization;
using System.Runtime.InteropServices;
using AIplayer.Asr;
using AIplayer.Capture;
using AIplayer.Diagnostics;
using AIplayer.Llm;
using AIplayer.Localization;
using AIplayer.Network;
using AIplayer.Settings;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace AIplayer.Views;

public sealed partial class CaptureRecorderOverlayWindow
{
    private async void OnDictationClick(object sender, RoutedEventArgs e)
    {
        if (_dictationArmed || _dictation.IsRunning || _startingDictationCapture)
        {
            await StopDictationAsync();
            return;
        }

        DictationButton.IsEnabled = false;
        DictationButton.IsChecked = true;
        _acceptDictationResults = false;
        _dictationTarget = 0;
        try
        {
            if (!File.Exists(AsrRuntimePaths.CrispAsrDllPath))
            {
                ShowStatus(L("AsrInstallRequiredMessage"));
                return;
            }

            ShowStatus(L("StatusLoadingAsr"));
            var runtimeDirectory = AsrRuntimePaths.GetCrispAsrRuntimeDirectory(_settings.Asr.CrispAsrRuntimeDirectory);
            await _dictationAsr.StartAsync(runtimeDirectory);
            var acceptingLoadProgress = true;
            var progress = new Progress<AsrEvent>(_ => { if (acceptingLoadProgress) ShowStatus(L("StatusLoadingAsr")); });
            try
            {
                await _dictationAsr.LoadModelAsync(
                    _settings.Asr.ModelPath ?? AsrSettings.DefaultModelId,
                    _settings.Asr.AlignerPath,
                    _settings.Asr.Device.ToString(),
                    _settings.Asr.Precision.ToString(),
                    progress);
            }
            finally
            {
                acceptingLoadProgress = false;
            }

            _dictationArmed = true;
            ShowStatus(L("DictationReady"));
            _statusHideTimer.Stop();
        }
        catch (UnauthorizedAccessException)
        {
            _acceptDictationResults = false;
            ShowStatus(L("MicrophonePermissionMessage"));
        }
        catch (Exception exception)
        {
            _acceptDictationResults = false;
            await HandleActionErrorAsync(L("LiveAsrErrorTitle"), "CAPTURE_DICTATION_START_ERROR", exception);
        }
        finally
        {
            DictationButton.IsEnabled = true;
            DictationButton.IsChecked = _dictationArmed || _dictation.IsRunning;
        }
    }

    private async Task StartDictationAtTargetAsync(nint target)
    {
        if (!_dictationArmed || _dictation.IsRunning || _startingDictationCapture || !IsExternalWindow(target)) return;
        _startingDictationCapture = true;
        _dictationTarget = target;
        _injectedDictationText = string.Empty;
        _dictationStabilizer.Reset();
        _dictationStabilizer.Language = _settings.Asr.Language;
        try
        {
            await _dictation.StartAsync(_settings.Capture.MicrophoneDeviceId, _settings.Asr.Language);
            if (!_dictationArmed)
            {
                await _dictation.StopAsync();
                return;
            }
            _acceptDictationResults = true;
            ShowStatus(L("DictationListening"));
        }
        catch (UnauthorizedAccessException)
        {
            _dictationArmed = false;
            _acceptDictationResults = false;
            ShowStatus(L("MicrophonePermissionMessage"));
        }
        catch (Exception exception)
        {
            _dictationArmed = false;
            _acceptDictationResults = false;
            await HandleActionErrorAsync(L("LiveAsrErrorTitle"), "CAPTURE_DICTATION_START_ERROR", exception);
        }
        finally
        {
            _startingDictationCapture = false;
            DictationButton.IsEnabled = true;
            DictationButton.IsChecked = _dictationArmed || _dictation.IsRunning;
        }
    }

    private async Task StopDictationAsync()
    {
        DictationButton.IsEnabled = false;
        _dictationArmed = false;
        _acceptDictationResults = false;
        try
        {
            if (_dictation.IsRunning) await _dictation.StopAsync();
            ShowStatus(L("DictationStopped"));
        }
        catch (Exception exception)
        {
            await HandleActionErrorAsync(L("LiveAsrErrorTitle"), "CAPTURE_DICTATION_STOP_ERROR", exception);
        }
        finally
        {
            _dictationTarget = 0;
            _injectedDictationText = string.Empty;
            _dictationStabilizer.Reset();
            DictationButton.IsChecked = false;
            DictationButton.IsEnabled = true;
        }
    }

    private void OnDictationReceived(object? sender, AsrEvent result) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_acceptDictationResults) return;
        var text = _dictationStabilizer.UpdateState(result).DisplayText;
        if (string.IsNullOrWhiteSpace(text)) return;
        InjectDictationText(text);
    });

    private void OnDictationFailed(object? sender, Exception exception) => DispatcherQueue.TryEnqueue(async () =>
    {
        _dictationArmed = false;
        _acceptDictationResults = false;
        DictationButton.IsChecked = _dictation.IsRunning;
        await HandleActionErrorAsync(L("LiveAsrErrorTitle"), "CAPTURE_DICTATION_ERROR", exception);
    });

    private static bool IsExternalWindow(nint window)
    {
        if (window == 0 || !IsWindow(window) || !IsWindowVisible(window)) return false;
        GetWindowThreadProcessId(window, out var processId);
        return processId != (uint)Environment.ProcessId;
    }

    private void InjectDictationText(string text)
    {
        if (!IsExternalWindow(_dictationTarget) || GetForegroundWindow() != _dictationTarget) return;

        var commonLength = 0;
        var maximum = Math.Min(_injectedDictationText.Length, text.Length);
        while (commonLength < maximum && _injectedDictationText[commonLength] == text[commonLength]) commonLength++;
        if (commonLength > 0 && commonLength < maximum && char.IsLowSurrogate(text[commonLength])) commonLength--;

        var inputs = new List<INPUT>();
        for (var index = commonLength; index < _injectedDictationText.Length; index++)
        {
            if (char.IsLowSurrogate(_injectedDictationText[index])) continue;
            AddKeyStroke(inputs, VkBack, '\0', 0);
        }
        foreach (var character in text.AsSpan(commonLength))
            AddKeyStroke(inputs, 0, character, KeyEventUnicode);

        if (inputs.Count == 0 || SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>()) == inputs.Count)
            _injectedDictationText = text;
        else
            ShowStatus(L("DictationInputFailed"));
    }

    private static void AddKeyStroke(List<INPUT> inputs, ushort virtualKey, char scanCode, uint flags)
    {
        inputs.Add(new INPUT { Type = InputKeyboard, Data = new InputUnion { Keyboard = new KEYBDINPUT { VirtualKey = virtualKey, ScanCode = scanCode, Flags = flags } } });
        inputs.Add(new INPUT { Type = InputKeyboard, Data = new InputUnion { Keyboard = new KEYBDINPUT { VirtualKey = virtualKey, ScanCode = scanCode, Flags = flags | KeyEventKeyUp } } });
    }
}

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.Foundation;
using Windows.Foundation.Collections;
using Windows.Storage;
using AIplayer.Settings;
using AIplayer.Asr;
using AIplayer.Localization;
using AIplayer.Diagnostics;
using AIplayer.Hardware;
using AIplayer.Llm;
using AIplayer.Media;
using AIplayer.Network;
using AIplayer.Playback;
using AIplayer.Views;

// To learn more about WinUI, the WinUI project structure,
// and more about our project templates, see: http://aka.ms/winui-project-info.

namespace AIplayer
{
    /// <summary>
    /// Provides application-specific behavior to supplement the default Application class.
    /// </summary>
    public partial class App : Application
    {
        private Window? _window;
        private readonly SettingsService _settingsService;
        private readonly AppSettings _startupSettings;
        private readonly bool _captureOnly;
        private readonly object _activationGate = new();
        private readonly Queue<string[]> _pendingExternalActivations = new();
        private const int MaxRecoverableUnhandledExceptions = 3;
        private static readonly TimeSpan UnhandledExceptionWindow = TimeSpan.FromSeconds(60);
        private readonly Queue<DateTime> _recentUnhandledExceptions = new();
        private readonly object _unhandledGate = new();

        /// <summary>
        /// Initializes the singleton application object.  This is the first line of authored code
        /// executed, and as such is the logical equivalent of main() or WinMain().
        /// </summary>
        public App() : this(captureOnly: false)
        {
        }

        private App(bool captureOnly)
        {
            _captureOnly = captureOnly;
            // Stability net: an exception escaping a XAML handler used to terminate the
            // process (0xc000027b). Isolated failures are logged and kept alive; a storm of
            // failures is treated as unrecoverable so the process can exit and be restarted.
            UnhandledException += OnUnhandledXamlException;
            AppDomain.CurrentDomain.UnhandledException += (_, args) =>
                _ = AppLog.WriteAsync("error", "stability", "UNHANDLED_DOMAIN", args.ExceptionObject?.ToString() ?? "unknown");
            TaskScheduler.UnobservedTaskException += (_, args) =>
            {
                _ = AppLog.WriteAsync("error", "stability", "UNOBSERVED_TASK", args.Exception?.ToString() ?? "unknown");
                args.SetObserved();
            };
            StartupProfiler.Mark("app-constructor");
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            _settingsService = SettingsService.CreateDefault();
            // Application.RequestedTheme must be selected during startup. Doing this before
            // any Window XAML is created prevents the default light resources from producing
            // a white first frame when the saved preference is Dark. The settings file is a
            // few KB; one synchronous read is faster than reading it twice (theme + async load)
            // and keeps hardware probing completely out of the window-creation critical path.
            StartupProfiler.Mark("settings-load-start");
            _startupSettings = _settingsService.Load();
            PerformanceTelemetry.Enabled = _startupSettings.Diagnostics.RecordPerformanceHistory;
            StartupProfiler.Mark("settings-load-end");
            var startupTheme = _startupSettings.General.Theme;
            StartupProfiler.Mark("app-xaml-start");
            InitializeComponent();
            ApplyStartupTheme(startupTheme);
            StartupProfiler.Mark("app-xaml-end");
            if (!_captureOnly)
                Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().Activated += OnAppInstanceActivated;
        }

        private void OnUnhandledXamlException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
        {
            bool recoverable;
            lock (_unhandledGate)
            {
                var now = DateTime.UtcNow;
                while (_recentUnhandledExceptions.Count > 0 && now - _recentUnhandledExceptions.Peek() > UnhandledExceptionWindow)
                    _recentUnhandledExceptions.Dequeue();
                _recentUnhandledExceptions.Enqueue(now);
                recoverable = _recentUnhandledExceptions.Count <= MaxRecoverableUnhandledExceptions;
            }
            _ = AppLog.WriteAsync(recoverable ? "error" : "critical", "stability",
                recoverable ? "UNHANDLED_XAML_RECOVERED" : "UNHANDLED_XAML_FATAL", args.Message, args.Exception);
            // Handled = false lets the process terminate cleanly instead of running on in an
            // unknown state; the next launch (or the user) recovers from a fresh process.
            args.Handled = recoverable;
        }

        private void ApplyStartupTheme(AppTheme theme)
        {
            // Leaving RequestedTheme unchanged preserves the Windows app-mode preference.
            if (theme == AppTheme.System) return;
            RequestedTheme = theme == AppTheme.Light ? ApplicationTheme.Light : ApplicationTheme.Dark;
        }

        /// <summary>
        /// Applies the hardware-recommended preset after the main window is already
        /// visible. Hardware detection is kept off the launch critical path; first AI
        /// pipeline starts await this task through IAiWorkflowHost.StartupPreparation.
        /// </summary>
        private static async Task ApplyDevicePresetAsync(SettingsService settingsService, AppSettings settings)
        {
            try
            {
                var hardware = await Task.Run(HardwareCapabilityService.Detect).ConfigureAwait(false);
                var workerDirectory = AsrRuntimePaths.ResolveWorkerDirectory(settings.Asr.WorkerDirectory);
                bool Installed(AsrModelChoice choice) =>
                    AsrModelAvailability.IsModelFilePresent(
                        System.IO.Path.Combine(workerDirectory, "models"),
                        AsrModels.FileNameFor(choice));
                var voxGpuBackend = VoxNexusRuntimePaths.HasGpuBackend(settings.Llm.VoxNexusRuntimeDirectory);
                var hardwareChanged = DevicePresetService.IsHardwareChanged(settings.DevicePreset, hardware);
                var previousGpu = settings.DevicePreset.GpuName;
                var previousVram = settings.DevicePreset.VramMegabytes;
                var previousCuda = settings.DevicePreset.CudaAvailable;
                var changed = DevicePresetService.ApplyRecommended(
                    settings,
                    hardware,
                    Installed,
                    voxNexusGpuBackendAvailable: voxGpuBackend);
                if (!changed) return;
                await settingsService.SaveAsync(settings).ConfigureAwait(false);
                await AppLog.WriteAsync("info", "hardware",
                    hardwareChanged ? "DEVICE_PRESET_REAPPLIED_ON_HARDWARE_CHANGE" : "DEVICE_PRESET_APPLIED",
                    $"gpu={hardware.GpuName ?? "none"} vram={hardware.VramLabel} cuda={hardware.CudaAvailable} tier={settings.DevicePreset.Tier} " +
                    $"asr={settings.Asr.Model} device={settings.Asr.Device} vox={settings.Llm.VoxNexusAcceleration} " +
                    $"voxGpuBackend={voxGpuBackend} previousGpu={previousGpu ?? "none"} previousVramMb={previousVram} previousCuda={previousCuda}").ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or ArgumentException)
            {
                await AppLog.WriteAsync("warning", "hardware", "DEVICE_PRESET_FAILED", exception.Message, exception).ConfigureAwait(false);
            }
        }

        private const string SingleInstanceKey = "AIplayer.SingleInstance";
        private const string CaptureInstanceKey = "AIplayer.CaptureInstance";

        /// <summary>
        /// Custom entry point. Enforces a single running instance: a secondary launch
        /// redirects its activation (for example a file opened from Explorer) to the
        /// already running instance and then exits immediately.
        /// </summary>
        [STAThread]
        public static void Main(string[] args)
        {
            StartupProfiler.Start();
            WinRT.ComWrappersSupport.InitializeComWrappers();
            var captureOnly = IsCaptureOnlyLaunch(args);

            Microsoft.Windows.AppLifecycle.AppInstance primaryInstance;
            try
            {
                primaryInstance = Microsoft.Windows.AppLifecycle.AppInstance.FindOrRegisterForKey(
                    captureOnly ? CaptureInstanceKey : SingleInstanceKey);
            }
            catch { primaryInstance = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent(); }

            if (!primaryInstance.IsCurrent)
            {
                try
                {
                    // RedirectActivationToAsync must run to completion before this process exits,
                    // and blocking the STA thread is discouraged, so redirect on a worker thread
                    // and wait for it to finish.
                    var activationArgs = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
                    using var redirectCompleted = new ManualResetEventSlim(false);
                    ThreadPool.QueueUserWorkItem(_ =>
                    {
                        try { primaryInstance.RedirectActivationToAsync(activationArgs).AsTask().Wait(); }
                        catch (Exception swallowed) { AIplayer.Diagnostics.AppLog.Swallow(swallowed); }
                        finally { redirectCompleted.Set(); }
                    });
                    redirectCompleted.Wait(TimeSpan.FromSeconds(5));
                }
                catch { /* The running instance may not accept redirection; exit anyway. */ }
                return;
            }

            Microsoft.UI.Xaml.Application.Start(_ =>
            {
                var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
                SynchronizationContext.SetSynchronizationContext(context);
                new App(captureOnly);
            });
        }

        private static bool IsCaptureOnlyLaunch(IEnumerable<string> args) =>
            args.Any(value => string.Equals(value, "-capture", StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Invoked when the application is launched.
        /// </summary>
        /// <param name="args">Details about the launch request and process.</param>
        protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
        {
            try
            {
                var launchSource = GetLaunchSource();
                var settings = _startupSettings;
                AsrRuntimePaths.SetWorkerDirectory(settings.Asr.WorkerDirectory);
                var preflight = PortablePreflight.Check(settings);
                if (preflight.IsHealthy)
                {
                    _ = AppLog.WriteAsync("info", "portable", "PORTABLE_PREFLIGHT_OK",
                        $"worker={AsrRuntimePaths.WorkerDirectory} model={settings.Asr.Model}");
                }
                else
                {
                    _ = AppLog.WriteAsync("warning", "portable", "PORTABLE_PREFLIGHT_WARNING",
                        preflight.Summary);
                }
                UiFontService.Apply(settings.General.UiFontFamily);
                StartupProfiler.Mark("localization-apply-start");
                LocalizationService.Apply(settings.General.Language);
                StartupProfiler.Mark("localization-apply-end");
                StartupProfiler.Mark("main-window-create-start");
                if (_captureOnly)
                {
                    var captureWindow = new CaptureRecorderOverlayWindow(initialSettings: settings);
                    captureWindow.Closed += OnCaptureOnlyWindowClosed;
                    _window = captureWindow;
                    _window.Activate();
                    StartupProfiler.Mark("window-activated");
                    return;
                }

                var mainWindow = new MainWindow(launchSource, settings);
                mainWindow.SetStartupPreparation(ApplyDevicePresetAsync(_settingsService, settings));
                mainWindow.ApplySavedWindowPlacement(settings.Window);
                string[][] pendingActivations;
                lock (_activationGate)
                {
                    _window = mainWindow;
                    pendingActivations = _pendingExternalActivations.ToArray();
                    _pendingExternalActivations.Clear();
                }
                _window.Activate();
                StartupProfiler.Mark("window-activated");
                foreach (var filePaths in pendingActivations)
                    mainWindow.ActivateFromExternalLaunch(filePaths);
                _ = MigrateWebDavCredentialsAsync(settings);
            }
            catch (Exception exception)
            {
                _ = AppLog.WriteAsync("critical", "startup", "STARTUP_ERROR", exception.Message, exception);
                throw;
            }
        }

        private void OnCaptureOnlyWindowClosed(object sender, WindowEventArgs args)
        {
            if (sender is CaptureRecorderOverlayWindow captureWindow)
                captureWindow.Closed -= OnCaptureOnlyWindowClosed;
            _window = null;
            Exit();
        }

        private void OnAppInstanceActivated(object? sender, AppActivationArguments args)
        {
            var filePaths = GetActivatedFilePaths(args);
            MainWindow? window;
            lock (_activationGate)
            {
                window = _window as MainWindow;
                if (window is null)
                {
                    _pendingExternalActivations.Enqueue(filePaths);
                    return;
                }
            }

            window.DispatcherQueue.TryEnqueue(() => window.ActivateFromExternalLaunch(filePaths));
        }

        private static string[] GetActivatedFilePaths(AppActivationArguments activation)
        {
            try
            {
                if (activation.Kind == ExtendedActivationKind.File && activation.Data is IFileActivatedEventArgs fileActivation)
                    return fileActivation.Files.OfType<StorageFile>().Select(file => file.Path).ToArray();

                // Unpackaged file associations invoke `AIplayer.exe "%1"`. Windows App SDK
                // reports that redirection as a Launch activation, not a File activation.
                if (activation.Kind == ExtendedActivationKind.Launch && activation.Data is ILaunchActivatedEventArgs launchActivation)
                    return ParseLaunchFilePaths(launchActivation.Arguments);
            }
            catch (Exception exception) when (exception is InvalidOperationException or COMException)
            {
            }

            return [];
        }

        private static string[] ParseLaunchFilePaths(string arguments)
        {
            if (string.IsNullOrWhiteSpace(arguments)) return [];

            // Prefix a synthetic argv[0] because CommandLineToArgvW applies special parsing
            // rules to the first token. The remaining tokens are the forwarded shell arguments.
            var argv = CommandLineToArgvW($"AIplayer.exe {arguments}", out var argumentCount);
            if (argv == IntPtr.Zero) return [];
            try
            {
                return Enumerable.Range(1, Math.Max(0, argumentCount - 1))
                    .Select(index => Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, index * IntPtr.Size)))
                    .Where(value => !string.IsNullOrWhiteSpace(value) && File.Exists(value))
                    .Select(value => System.IO.Path.GetFullPath(value!))
                    .Where(path => MediaFileClassifier.IsPlayable(path) || MediaFileClassifier.IsSubtitle(path))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
            finally { LocalFree(argv); }
        }

        private static async Task MigrateWebDavCredentialsAsync(AppSettings settings)
        {
            try
            {
                var webDavCredentials = new WebDavCredentialStore(new WindowsCredentialService());
                var migratedWebDavCredentials = false;
                foreach (var server in settings.Network.WebDavServers) migratedWebDavCredentials |= webDavCredentials.MigrateLegacy(server);
                if (migratedWebDavCredentials) await SettingsService.CreateDefault().SaveAsync(settings);
            }
            catch (Exception exception) { await AppLog.WriteAsync("warning", "credentials", "WEBDAV_CREDENTIAL_MIGRATION_ERROR", exception.Message, exception); }
        }

        private static string? GetLaunchSource()
        {
            try
            {
                var activation = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent().GetActivatedEventArgs();
                if (activation?.Kind == ExtendedActivationKind.File && activation.Data is IFileActivatedEventArgs fileActivation)
                {
                    var activatedFile = fileActivation.Files.OfType<StorageFile>().FirstOrDefault();
                    if (activatedFile is not null) return activatedFile.Path;
                }
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException) { }

            return Environment.GetCommandLineArgs().Skip(1).FirstOrDefault(value =>
                File.Exists(value) ||
                Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https");
        }

        [DllImport("shell32.dll", SetLastError = true)]
        private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string commandLine, out int argumentCount);

        [DllImport("kernel32.dll")]
        private static extern IntPtr LocalFree(IntPtr memory);

    }
}

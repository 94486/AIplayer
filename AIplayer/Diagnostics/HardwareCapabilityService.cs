using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using AIplayer.Asr;
using AIplayer.Hardware;
using Microsoft.Win32;

namespace AIplayer.Diagnostics;

/// <summary>
/// Detects the primary GPU and its VRAM. nvidia-smi is authoritative on NVIDIA
/// systems (WMI's AdapterRAM is a 32-bit field and reports 4 GB for larger cards);
/// the display-adapter registry is used as a fallback for AMD/Intel/unknown setups.
/// </summary>
public static class HardwareCapabilityService
{
    private const string DisplayClassPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
    private static readonly Lazy<HardwareProfile> Cached = new(DetectCore, isThreadSafe: true);

    private static readonly TimeSpan NvidiaSmiTimeout = TimeSpan.FromMilliseconds(800);

    public static HardwareProfile Detect() => Cached.Value;

    private static HardwareProfile DetectCore()
    {
        var cores = Environment.ProcessorCount;
        // Registry probing takes a few milliseconds. nvidia-smi is spawned only when
        // the registry cannot identify an NVIDIA adapter (or its 64-bit VRAM value is
        // missing) and the CUDA driver is actually present; on typical NVIDIA systems
        // this keeps the whole probe off the subprocess path.
        var adapters = TryQueryDisplayAdapters();
        if (adapters.Count > 0)
        {
            var selected = adapters
                .OrderByDescending(adapter => IsNvidia(adapter.Name, adapter.Provider))
                .ThenByDescending(adapter => adapter.VramBytes)
                .ThenByDescending(adapter => IsDiscrete(adapter.Name))
                .First();
            var nvidia = IsNvidia(selected.Name, selected.Provider);
            var vramMb = selected.VramBytes > 0 ? selected.VramBytes / (1024L * 1024L) : 0;
            if (nvidia)
            {
                if (vramMb == 0)
                {
                    var smi = TryQueryNvidiaSmi();
                    if (smi is not null)
                        return new HardwareProfile(smi.Value.Name, smi.Value.VramMegabytes, Nvidia: true,
                            CudaAvailable: smi.Value.VramMegabytes > 0 || ThreadBudget.CudaAvailable, cores);
                }
                return new HardwareProfile(selected.Name, vramMb, Nvidia: true, CudaAvailable: ThreadBudget.CudaAvailable, cores);
            }
            if (ThreadBudget.CudaAvailable)
            {
                var smi = TryQueryNvidiaSmi();
                if (smi is not null)
                    return new HardwareProfile(smi.Value.Name, smi.Value.VramMegabytes, Nvidia: true,
                        CudaAvailable: smi.Value.VramMegabytes > 0 || ThreadBudget.CudaAvailable, cores);
            }
            return new HardwareProfile(selected.Name, vramMb, Nvidia: false, CudaAvailable: false, cores);
        }

        var cudaOnly = ThreadBudget.CudaAvailable;
        if (cudaOnly)
        {
            var smi = TryQueryNvidiaSmi();
            if (smi is not null)
                return new HardwareProfile(smi.Value.Name, smi.Value.VramMegabytes, Nvidia: true,
                    CudaAvailable: smi.Value.VramMegabytes > 0 || ThreadBudget.CudaAvailable, cores);
            return new HardwareProfile(null, 0, Nvidia: true, CudaAvailable: true, cores);
        }
        return new HardwareProfile(null, 0, Nvidia: false, CudaAvailable: false, cores);
    }

    private static (string Name, long VramMegabytes)? TryQueryNvidiaSmi()
    {
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "nvidia-smi",
                Arguments = "--query-gpu=name,memory.total --format=csv,noheader,nounits",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(startInfo);
            if (process is null) return null;
            // Read stdout/stderr asynchronously before waiting: calling ReadToEnd()
            // synchronously would block past the timeout if a driver stalls the query.
            var outputTask = process.StandardOutput.ReadToEndAsync();
            var errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit((int)NvidiaSmiTimeout.TotalMilliseconds))
            {
                try { process.Kill(entireProcessTree: true); } catch (Exception exception) { AppLog.Swallow(exception); }
                return null;
            }
            string output;
            try { output = outputTask.WaitAsync(TimeSpan.FromMilliseconds(150)).GetAwaiter().GetResult(); }
            catch (TimeoutException) { return null; }
            _ = errorTask;
            if (process.ExitCode != 0) return null;
            foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.Trim();
                if (line.Length == 0) continue;
                var comma = line.LastIndexOf(',');
                if (comma <= 0) continue;
                var name = line[..comma].Trim();
                var value = line[(comma + 1)..].Trim();
                var match = Regex.Match(value, @"-?\d+(?:\.\d+)?");
                var megabytes = match.Success && double.TryParse(match.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
                    ? Math.Max(0, (long)Math.Round(parsed))
                    : 0;
                if (name.Length > 0) return (name, megabytes);
            }
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
        }
        return null;
    }

    private static List<RegistryAdapter> TryQueryDisplayAdapters()
    {
        var adapters = new List<RegistryAdapter>();
        try
        {
            using var displayClass = Registry.LocalMachine.OpenSubKey(DisplayClassPath);
            if (displayClass is null) return adapters;
            foreach (var name in displayClass.GetSubKeyNames().Where(name => name.Length == 4 && name.All(char.IsDigit)))
            {
                using var key = displayClass.OpenSubKey(name);
                if (key is null) continue;
                var description = key.GetValue("DriverDesc") as string;
                if (string.IsNullOrWhiteSpace(description)) continue;
                var provider = key.GetValue("ProviderName") as string;
                var vramBytes = ReadAdapterMemoryBytes(key);
                adapters.Add(new RegistryAdapter(description.Trim(), provider, vramBytes));
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
        }
        return adapters;
    }

    private static long ReadAdapterMemoryBytes(RegistryKey key)
    {
        try
        {
            foreach (var name in new[] { "HardwareInformation.qwMemorySize", "HardwareInformation.MemorySize" })
            {
                var value = key.GetValue(name);
                switch (value)
                {
                    case byte[] bytes when bytes.Length == 8:
                    {
                        var number = BitConverter.ToInt64(bytes, 0);
                        if (number > 0) return number;
                        break;
                    }
                    case byte[] bytes when bytes.Length == 4:
                    {
                        var number = (uint)BitConverter.ToInt32(bytes, 0);
                        if (number > 0) return number;
                        break;
                    }
                    case long number when number > 0:
                        return number;
                    case int number when number > 0:
                        return number;
                    case string text when ulong.TryParse(text, out var number) && number > 0:
                        return (long)Math.Min(number, long.MaxValue);
                }
            }
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or System.Security.SecurityException) { }
        return 0;
    }

    private static bool IsNvidia(string name, string? provider)
    {
        var combined = $"{provider} {name}";
        return combined.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsDiscrete(string name) =>
        !name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase) &&
        !name.Contains("Remote", StringComparison.OrdinalIgnoreCase);

    private readonly record struct RegistryAdapter(string Name, string? Provider, long VramBytes);
}
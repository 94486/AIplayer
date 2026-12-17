using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AIplayer.Diagnostics;

/// <summary>
/// Binds spawned worker processes (FFmpeg, VoxNexus CLI, diagnostics tools) to this process
/// through a Windows Job Object with <c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>. When the app
/// exits or crashes, the OS closes the job handle and terminates every attached child, so
/// workers cannot outlive the player. Nested jobs are supported on Windows 8 and later.
/// </summary>
public static class ChildProcessJob
{
    private const uint JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;

    private static readonly nint JobHandle = CreateKillOnCloseJob();
    private static readonly object AttachGate = new();

    /// <summary>Best-effort: attaches a started child process to the kill-on-close job.</summary>
    public static bool TryAttach(Process? process)
    {
        if (process is null || JobHandle == nint.Zero) return false;
        try
        {
            lock (AttachGate) return AssignProcessToJobObject(JobHandle, process.Handle);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException or NotSupportedException)
        {
            return false;
        }
    }

    private static nint CreateKillOnCloseJob()
    {
        if (!OperatingSystem.IsWindows()) return nint.Zero;
        var handle = CreateJobObjectW(nint.Zero, null);
        if (handle == nint.Zero) return nint.Zero;
        var information = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION { LimitFlags = JobObjectLimitKillOnJobClose }
        };
        var size = Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(information, buffer, false);
            if (SetInformationJobObject(handle, JobObjectExtendedLimitInformation, buffer, (uint)size)) return handle;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        CloseHandle(handle);
        return nint.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IO_COUNTERS
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
        public IO_COUNTERS IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateJobObjectW(nint jobAttributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(nint job, uint infoType, nint jobObjectInfo, uint infoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(nint job, nint process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint handle);
}
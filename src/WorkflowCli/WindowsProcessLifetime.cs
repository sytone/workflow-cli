using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace WorkflowCli;

/// <summary>Contains a Windows host and every subsequently created descendant in an OS-owned lifetime.</summary>
[SupportedOSPlatform("windows")]
internal static class WindowsProcessLifetime
{
    // Closing this handle kills the current process too, so retain it until the OS tears the host down.
    private static readonly Lazy<SafeFileHandle> Lifetime = new(Create);

    /// <summary>Establishes inherited containment before any tool can spawn, eliminating a post-start assignment race.</summary>
    internal static void EnsureOwned() => _ = Lifetime.Value;

    /// <summary>Stops this launcher's remaining job members before draining pipes that background descendants may still hold open.</summary>
    internal static async Task StopDescendants()
    {
        var capacity = 16;
        while (true)
        {
            var size = checked(8 + capacity * IntPtr.Size);
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (!QueryInformationJobObject(Lifetime.Value, 3, buffer, (uint)size, out _))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == 234)
                    {
                        capacity = checked(capacity * 2);
                        continue;
                    }
                    throw new Win32Exception(error, "Cannot inspect process lifetime job.");
                }
                var count = Marshal.ReadInt32(buffer, 4);
                var descendants = Enumerable.Range(0, count)
                    .Select(index => Marshal.ReadIntPtr(buffer, 8 + index * IntPtr.Size).ToInt32())
                    .Where(id => id != Environment.ProcessId).ToArray();
                if (descendants.Length == 0) return;
                foreach (var id in descendants)
                {
                    try
                    {
                        using var process = Process.GetProcessById(id);
                        if (!IsProcessInJob(process.SafeHandle, Lifetime.Value, out var belongs))
                            throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot verify process lifetime membership.");
                        if (belongs && !process.HasExited)
                        {
                            process.Kill();
                            await process.WaitForExitAsync();
                        }
                    }
                    catch (ArgumentException)
                    {
                        // The job member exited before its process handle could be opened.
                    }
                    catch (InvalidOperationException)
                    {
                        // The captured process exited between inspection and termination.
                    }
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }

    /// <summary>Creates a non-inheritable kill-on-close job and assigns this process before it launches descendants.</summary>
    private static SafeFileHandle Create()
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot create process lifetime job.");
        try
        {
            var limits = new ExtendedLimitInformation
            {
                BasicLimitInformation = new BasicLimitInformation { LimitFlags = 0x2000 }
            };
            if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimitInformation>()))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot configure process lifetime job.");
            using var current = Process.GetCurrentProcess();
            if (!AssignProcessToJobObject(job, current.SafeHandle))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Cannot contain process execution in this Windows host.");
            return job;
        }
        catch
        {
            job.Dispose();
            throw;
        }
    }

    /// <summary>Matches the native job limit layout, including pointer-sized fields on both Windows architectures.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
    {
        internal long PerProcessUserTimeLimit;
        internal long PerJobUserTimeLimit;
        internal uint LimitFlags;
        internal nuint MinimumWorkingSetSize;
        internal nuint MaximumWorkingSetSize;
        internal uint ActiveProcessLimit;
        internal nuint Affinity;
        internal uint PriorityClass;
        internal uint SchedulingClass;
    }

    /// <summary>Preserves the native I/O counter layout inside extended job limits.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        internal ulong ReadOperationCount;
        internal ulong WriteOperationCount;
        internal ulong OtherOperationCount;
        internal ulong ReadTransferCount;
        internal ulong WriteTransferCount;
        internal ulong OtherTransferCount;
    }

    /// <summary>Supplies the complete native structure required when enabling kill-on-close behavior.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimitInformation
    {
        internal BasicLimitInformation BasicLimitInformation;
        internal IoCounters IoInfo;
        internal nuint ProcessMemoryLimit;
        internal nuint JobMemoryLimit;
        internal nuint PeakProcessMemoryUsed;
        internal nuint PeakJobMemoryUsed;
    }

    /// <summary>Creates an unnamed job whose handle is private to the current process.</summary>
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    /// <summary>Applies extended lifetime limits before this host becomes a member.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int informationClass, ref ExtendedLimitInformation information, uint length);

    /// <summary>Adds this host to the job so future children inherit membership atomically at process creation.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);

    /// <summary>Lists members of this launcher's job, including descendants in nested jobs.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(SafeFileHandle job, int informationClass, IntPtr information, uint length, out uint returnedLength);

    /// <summary>Verifies an opened process still belongs to this job before terminating its exact handle.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, [MarshalAs(UnmanagedType.Bool)] out bool belongs);
}

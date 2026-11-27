using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace NeveMedia.Infrastructure.Ai;

/// <summary>Owns the Python supervisor AND its engine descendants, including after the supervisor dies.
/// Assign before sending any command that can create the engine process.</summary>
internal sealed class AiProcessJob : IDisposable
{
    private readonly SafeFileHandle handle;
    public AiProcessJob(Process process)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("AI worker host yêu cầu Windows.");
        handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Không tạo được Job Object cho AI worker.");
        try
        {
            var limits = new ExtendedLimits { Basic = new BasicLimits { LimitFlags = 0x2000 /* KILL_ON_JOB_CLOSE */ } };
            int size = Marshal.SizeOf<ExtendedLimits>();
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(limits, buffer, false);
                if (!SetInformationJobObject(handle, 9 /* JobObjectExtendedLimitInformation */, buffer, (uint)size))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Không đặt được giới hạn vòng đời AI worker.");
            }
            finally { Marshal.FreeHGlobal(buffer); }
            if (!AssignProcessToJobObject(handle, process.Handle)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Không quản lý được process con AI; đã dừng khởi chạy.");
        }
        catch { handle.Dispose(); throw; }
    }
    public void Terminate()
    {
        if (!handle.IsClosed && !TerminateJobObject(handle, 1)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Không dừng được cây process AI.");
    }
    public void Dispose() => handle.Dispose();
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessUserTime, JobUserTime;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, IntPtr info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);
}

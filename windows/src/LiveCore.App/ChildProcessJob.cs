using System.Diagnostics;
using System.Runtime.InteropServices;

namespace LiveCore.App;

/// <summary>A Windows job object that kills every ffmpeg child when LiveCore exits, even after a crash.</summary>
static class ChildProcessJob
{
    const int ExtendedLimitInformation = 9;
    const uint KillOnJobClose = 0x2000;

    static readonly IntPtr Job = Create();

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimits { public long A, B; public uint Flags; public UIntPtr C, D; public uint E; public UIntPtr F; public uint G, H; }

    [StructLayout(LayoutKind.Sequential)]
    struct ExtendedLimits { public BasicLimits Basic; public ulong Io1, Io2, Io3, Io4, Io5, Io6; public UIntPtr Mem1, Mem2, Mem3, Mem4; }

    [DllImport("kernel32.dll")] static extern IntPtr CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref ExtendedLimits info, int size);
    [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    static IntPtr Create()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        var info = new ExtendedLimits { Basic = new BasicLimits { Flags = KillOnJobClose } };
        SetInformationJobObject(job, ExtendedLimitInformation, ref info, Marshal.SizeOf<ExtendedLimits>());
        return job;
    }

    public static void Add(Process p)
    {
        try { AssignProcessToJobObject(Job, p.Handle); } catch (InvalidOperationException) { } // already exited
    }
}

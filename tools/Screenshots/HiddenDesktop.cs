using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace WBFonts.Screenshots;

/// <summary>
/// A Windows desktop of this run's own, which nobody sees: a window opened there can't appear on the screen, take the focus or
/// reach the mouse and keyboard. A program goes there by starting itself again; that copy asks Windows where it is, and
/// opens nothing unless it really is there.
/// </summary>
internal static class HiddenDesktop
{
    private const string Prefix = "WBFontsShots-", Variable = "WBFONTS_HIDDEN_DESKTOP";

    /// <summary>
    /// Call this before there is any window. Null: this is the copy on the hidden desktop, go on. Otherwise the copy has
    /// run, or was refused, and this is the exit code to end with.
    /// </summary>
    public static int? Rerun()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } name) return RunCopy(Prefix + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable(Variable, null);
        if (Current() is var at && at == name && name.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        Console.Error.WriteLine($"No window was opened: this is the desktop \"{at}\", not the hidden one \"{name}\".");
        return 3;
    }

    /// <summary>The desktop this thread's windows open on.</summary>
    public static string Current()
    {
        var name = new StringBuilder(256);
        return GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2 /* UOI_NAME */, name, name.Capacity * 2, out _) ? name.ToString() : throw new Win32Exception();
    }

    private static int RunCopy(string name)
    {
        if (CreateDesktop(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000 /* GENERIC_ALL */, IntPtr.Zero) == IntPtr.Zero) throw new Win32Exception();
        // The copy, with everything it starts, ends when this process does.
        IntPtr job = CreateJobObject(IntPtr.Zero, null);
        var limits = new JobLimits { Flags = 0x2000 /* KILL_ON_JOB_CLOSE */ };
        if (!SetInformationJobObject(job, 9 /* ExtendedLimitInformation */, ref limits, Marshal.SizeOf<JobLimits>())) throw new Win32Exception();
        var start = new Startup { Size = Marshal.SizeOf<Startup>(), Desktop = name, Flags = 0x100 /* USESTDHANDLES */, Input = GetStdHandle(-10), Output = GetStdHandle(-11), Error = GetStdHandle(-12) };
        foreach (var handle in new[] { start.Input, start.Output, start.Error }) SetHandleInformation(handle, 1, 1);
        Environment.SetEnvironmentVariable(Variable, name);
        bool started = CreateProcess(Environment.ProcessPath, new StringBuilder(Marshal.PtrToStringUni(GetCommandLine())), IntPtr.Zero, IntPtr.Zero, true, 4 /* SUSPENDED */, IntPtr.Zero, null, ref start, out var made);
        int problem = Marshal.GetLastWin32Error();
        Environment.SetEnvironmentVariable(Variable, null);
        if (!started) throw new Win32Exception(problem);
        if (!AssignProcessToJobObject(job, made.Process))
        {
            problem = Marshal.GetLastWin32Error();
            TerminateProcess(made.Process, 3);
            throw new Win32Exception(problem);
        }
        ResumeThread(made.Thread);
        WaitForSingleObject(made.Process, uint.MaxValue);
        return GetExitCodeProcess(made.Process, out int code) ? code : throw new Win32Exception();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Startup
    {
        public int Size; public string? Reserved; public string? Desktop; public string? Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags; public short Show, More; public IntPtr Extra, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Made { public IntPtr Process, Thread; public int Id, ThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
    {
        public long ProcessTime, JobTime; public uint Flags; public UIntPtr Least, Most; public uint Processes; public UIntPtr Affinity; public uint Priority, Scheduling;
        public ulong Io1, Io2, Io3, Io4, Io5, Io6; public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder text, int bytes, out int needed);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetCommandLine();
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int which);
    [DllImport("kernel32.dll")] private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcess(string? program, StringBuilder command, IntPtr process, IntPtr thread, bool inherit, uint flags, IntPtr environment, string? folder, ref Startup start, out Made made);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr security, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref JobLimits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] private static extern bool TerminateProcess(IntPtr process, uint code);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetExitCodeProcess(IntPtr process, out int code);
}

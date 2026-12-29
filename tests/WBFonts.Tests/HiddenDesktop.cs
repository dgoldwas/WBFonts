using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace WBFonts.Tests;

/// <summary>
/// A Windows desktop of this test run's own, which nobody sees: a window opened there can't appear on the screen, take the
/// focus or reach the mouse and keyboard, however the tests are started. The thread for the windows comes from <see cref="Start"/>.
/// </summary>
internal static class HiddenDesktop
{
    /// <summary>Its own name, so that no other desktop, hidden or not, passes for it.</summary>
    public static string Name { get; } = $"WBFonts.Tests-{Environment.ProcessId}-{Guid.NewGuid():N}";

    /// <summary>Open for as long as the process runs.</summary>
    private static readonly Lazy<IntPtr> Desktop = new(() =>
        CreateDesktop(Name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000 /* GENERIC_ALL */, IntPtr.Zero) is var made && made != IntPtr.Zero
            ? made : throw new Win32Exception());

    /// <summary>
    /// Runs this on a new window thread on the hidden desktop, once Windows confirms that it is there; the task ends with it.
    /// An ordinary STA thread can't go to another desktop: it already has a window of COM's when it starts. This one moves first.
    /// </summary>
    public static Task Start(Action work)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ThreadStart body = () =>
        {
            try
            {
                if (!SetThreadDesktop(Desktop.Value))
                    throw new InvalidOperationException("No window was opened: the thread can't go to the hidden desktop. " + new Win32Exception().Message);
                Require();
                Marshal.ThrowExceptionForHR(CoInitializeEx(IntPtr.Zero, 2 /* STA */));
                work();
                ended.SetResult();
            }
            catch (Exception ex) { ended.SetException(ex); }
        };
        lock (Bodies) Bodies.Add(body); // Windows holds only a pointer to it
        var thread = CreateThread(IntPtr.Zero, IntPtr.Zero, body, IntPtr.Zero, 0, IntPtr.Zero);
        if (thread == IntPtr.Zero) throw new Win32Exception();
        CloseHandle(thread);
        return ended.Task;
    }

    private static readonly List<ThreadStart> Bodies = [];

    /// <summary>Refuses to go on when this thread's windows would open anywhere else. Asks Windows, not a setting.</summary>
    public static void Require()
    {
        if (Current() is var at && at != Name)
            throw new InvalidOperationException($"No window was opened: this thread is on the desktop \"{at}\", not on the tests' hidden one.");
    }

    /// <summary>The desktop this thread's windows open on.</summary>
    public static string Current() => NameOf(GetThreadDesktop(GetCurrentThreadId()));

    /// <summary>The desktop a window is on.</summary>
    public static string Of(IntPtr window) => NameOf(GetThreadDesktop(GetWindowThreadProcessId(window, IntPtr.Zero)));

    private static string NameOf(IntPtr desktop)
    {
        var name = new StringBuilder(256);
        return GetUserObjectInformation(desktop, 2 /* UOI_NAME */, name, name.Capacity * 2, out _) ? name.ToString() : throw new Win32Exception();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool GetUserObjectInformation(IntPtr handle, int index, StringBuilder text, int bytes, out int needed);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateThread(IntPtr security, IntPtr stack, ThreadStart body, IntPtr argument, uint flags, IntPtr id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("ole32.dll")] private static extern int CoInitializeEx(IntPtr reserved, uint model);
}

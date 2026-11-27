using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WBFonts.Core.Activation;

/// <summary>The operating-system side of activation, separated so it can be replaced in tests.</summary>
public interface IFontLoader
{
    /// <summary>Loads a font resource for the whole sign-in session. Returns the number of faces added, 0 on failure.</summary>
    int Add(string activationString);
    /// <summary>Unloads one reference to a font resource. Returns false when nothing was loaded.</summary>
    bool Remove(string activationString);
    /// <summary>Tells running applications that the set of available fonts changed.</summary>
    void BroadcastChange();
}

/// <summary>Remembers whether WBFonts has already restored activations in this Windows sign-in session.</summary>
public interface ISessionMarker
{
    bool IsMarked { get; }
    void Mark();
    /// <summary>Identifies this sign-in session once it is marked, so a catalogue can tell whether it was closed in the same session.</summary>
    string? Token => null;
}

public sealed class GdiFontLoader : IFontLoader
{
    private const int WM_FONTCHANGE = 0x001D;
    private static readonly IntPtr HWND_BROADCAST = new(0xFFFF);
    private const uint SMTO_ABORTIFHUNG = 0x0002;

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int AddFontResourceExW(string name, uint flags, IntPtr reserved);

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveFontResourceExW(string name, uint flags, IntPtr reserved);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    public int Add(string activationString) => AddFontResourceExW(activationString, 0, IntPtr.Zero);

    public bool Remove(string activationString) => RemoveFontResourceExW(activationString, 0, IntPtr.Zero);

    // Posted rather than sent so that one unresponsive application cannot stall activation.
    public void BroadcastChange() => PostMessageW(HWND_BROADCAST, WM_FONTCHANGE, IntPtr.Zero, IntPtr.Zero);
}

/// <summary>
/// Uses a volatile registry key under HKCU. Windows discards it when the user signs out, which is
/// also when session-loaded fonts disappear, so its presence means "fonts loaded earlier are still loaded".
/// </summary>
public sealed class RegistrySessionMarker : ISessionMarker
{
    private const string KeyPath = @"Software\WBFonts\Session";

    public bool IsMarked
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(KeyPath); return key is not null; }
    }

    public void Mark()
    {
        using var key = Registry.CurrentUser.CreateSubKey(KeyPath, true, RegistryOptions.Volatile);
        // Keep the first value: it is the session's token, and catalogues closed earlier in the session compare against it.
        if (key?.GetValue("Started") is null) key?.SetValue("Started", DateTime.UtcNow.ToString("o"));
    }

    public string? Token
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(KeyPath); return key?.GetValue("Started") as string; }
    }
}

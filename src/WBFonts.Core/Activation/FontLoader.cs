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

    private const uint FR_PRIVATE = 0x10, FR_NOT_ENUM = 0x20;

    /// <summary>
    /// Whether Windows accepts a font: it is loaded for this process alone (no other app sees it, nothing is broadcast)
    /// and unloaded straight away.
    /// </summary>
    public static bool CanLoadPrivately(string activationString)
    {
        int faces = AddFontResourceExW(activationString, FR_PRIVATE | FR_NOT_ENUM, IntPtr.Zero);
        if (faces > 0) RemoveFontResourceExW(activationString, FR_PRIVATE | FR_NOT_ENUM, IntPtr.Zero);
        return faces > 0;
    }

    // Posted rather than sent so that one unresponsive application cannot stall activation.
    public void BroadcastChange() => PostMessageW(HWND_BROADCAST, WM_FONTCHANGE, IntPtr.Zero, IntPtr.Zero);
}

/// <summary>
/// Uses a volatile registry key under HKCU. Windows discards it when the user signs out, which is
/// also when session-loaded fonts disappear, so its presence means "fonts loaded earlier are still loaded".
/// </summary>
/// <summary>
/// Marks the sign-in session in HKCU\Software\WBFonts\Session. The key is volatile, so Windows normally drops it at
/// sign-out, but that isn't enough on its own: a key that once existed as an ordinary key stays ordinary, and the user's
/// registry hive can stay loaded after sign-out. So the key also records the boot time and the logon session, and only
/// counts when both still match; a stale key is replaced. Without this, fonts activated Temporary looked active after a
/// restart although nothing had loaded them.
/// </summary>
public sealed class RegistrySessionMarker : ISessionMarker
{
    private readonly string _keyPath;
    private readonly Func<DateTime> _bootTime;
    private readonly Func<string> _logon;

    public RegistrySessionMarker(string keyPath = @"Software\WBFonts\Session", Func<DateTime>? bootTime = null, Func<string>? logon = null)
    {
        _keyPath = keyPath;
        _bootTime = bootTime ?? (() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64));
        _logon = logon ?? CurrentLogon;
    }

    public bool IsMarked
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
            if (key is null) return false;
            // Written before this session began: left over from before a restart.
            if (key.GetValue("Started") is not string started
                || !DateTime.TryParse(started, null, System.Globalization.DateTimeStyles.RoundtripKind, out var when)
                || when.ToUniversalTime() < _bootTime().AddMinutes(-2)) return false;
            // Another sign-in (keys from before this check have no logon value; the boot time covers those).
            return key.GetValue("Logon") is not string logon || logon == _logon();
        }
    }

    public void Mark()
    {
        if (!IsMarked)
        {
            // Start again with a fresh volatile key, so an old non-volatile one doesn't carry over.
            try { Registry.CurrentUser.DeleteSubKeyTree(_keyPath, throwOnMissingSubKey: false); } catch (UnauthorizedAccessException) { }
        }
        using var key = Registry.CurrentUser.CreateSubKey(_keyPath, true, RegistryOptions.Volatile);
        // Keep the first value: it is the session's token, and catalogues closed earlier in the session compare against it.
        if (key?.GetValue("Started") is null) key?.SetValue("Started", DateTime.UtcNow.ToString("o"));
        if (key?.GetValue("Logon") is null) key?.SetValue("Logon", _logon());
    }

    public string? Token
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(_keyPath); return key?.GetValue("Started") as string; }
    }

    /// <summary>The logon session's identifier (its LUID), which changes with every sign-in.</summary>
    private static string CurrentLogon()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var buffer = new byte[64];
            if (GetTokenInformation(identity.Token, TokenStatistics, buffer, buffer.Length, out _))
                return BitConverter.ToUInt64(buffer, 8).ToString("x"); // TOKEN_STATISTICS.AuthenticationId follows TokenId
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { }
        return "";
    }

    private const int TokenStatistics = 10;
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, byte[] info, int length, out int returned);
}

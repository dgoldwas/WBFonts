# A Windows desktop of this run's own, which nobody sees: a window opened there can't appear on the screen, take the focus or reach
# the mouse and keyboard. Dot-source this file. Windows itself is asked where things are, never a setting.
Add-Type @'
using System; using System.ComponentModel; using System.Runtime.InteropServices; using System.Text;
public static class HiddenDesktop {
  [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] struct Startup { public int cb; public string a, desktop, title; public int x,y,w,h,cx,cy,fill,flags; public short show, more; public IntPtr extra, stdin, stdout, stderr; }
  [StructLayout(LayoutKind.Sequential)] struct Made { public IntPtr process, thread; public int pid, tid; }
  delegate bool Each(IntPtr window, IntPtr data);
  [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern IntPtr CreateDesktop(string name, IntPtr d, IntPtr m, int flags, uint access, IntPtr sa);
  [DllImport("user32.dll")] static extern IntPtr GetThreadDesktop(uint thread);
  [DllImport("user32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool GetUserObjectInformation(IntPtr h, int index, StringBuilder text, int bytes, out int needed);
  [DllImport("user32.dll")] static extern bool EnumDesktopWindows(IntPtr desktop, Each each, IntPtr data);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
  [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
  [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int which);
  [DllImport("kernel32.dll")] static extern bool SetHandleInformation(IntPtr h, uint mask, uint flags);
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern bool CreateProcess(string app, StringBuilder cmd, IntPtr a, IntPtr b, bool inherit, int flags, IntPtr env, string dir, ref Startup s, out Made m);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  static IntPtr desktop;
  public static string Name;
  public static string Current() {
    var name = new StringBuilder(256); int needed;
    if (!GetUserObjectInformation(GetThreadDesktop(GetCurrentThreadId()), 2, name, 512, out needed)) throw new Win32Exception();
    return name.ToString();
  }
  public static string Make() {
    if (desktop == IntPtr.Zero) {
      Name = "WBTest-" + Guid.NewGuid().ToString("N");
      desktop = CreateDesktop(Name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero);
      if (desktop == IntPtr.Zero) throw new Win32Exception();
    }
    return Name;
  }
  public static int Start(string command, string folder, bool output) {
    Make();
    var s = new Startup(); s.cb = Marshal.SizeOf(typeof(Startup)); s.desktop = Name; Made m;
    if (output) { s.flags = 0x100; s.stdin = GetStdHandle(-10); s.stdout = GetStdHandle(-11); s.stderr = GetStdHandle(-12); foreach (var h in new[] { s.stdin, s.stdout, s.stderr }) SetHandleInformation(h, 1, 1); }
    if (!CreateProcess(null, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, output, 0, IntPtr.Zero, folder, ref s, out m)) throw new Win32Exception();
    CloseHandle(m.thread); CloseHandle(m.process);
    return m.pid;
  }
  // Whether this process has windows, shown or not, on the hidden desktop.
  public static bool Has(int pid) {
    bool found = false;
    EnumDesktopWindows(desktop, (w, d) => { int p; GetWindowThreadProcessId(w, out p); if (p == pid) found = true; return true; }, IntPtr.Zero);
    return found;
  }
}
'@

# Starts a program on the hidden desktop and gives its process.
function Start-Hidden([Parameter(Mandatory)][string]$FilePath, [string]$Arguments = '', [switch]$Output) {
  $id = [HiddenDesktop]::Start("`"$FilePath`" $Arguments", (Get-Location -PSProvider FileSystem).ProviderPath, $Output)
  $process = Get-Process -Id $id -ErrorAction Stop
  [void]$process.Handle   # keeps its exit code readable
  $process
}

# True in the copy of a script that runs on the hidden desktop. A script that starts with
#   if (!(Test-Hidden)) { Invoke-Hidden $PSCommandPath $PSBoundParameters; exit $LASTEXITCODE }
# runs itself again there, with the same arguments, and can go on after that line only if Windows says that it is there.
function Test-Hidden {
  $name = $env:WB_HIDDEN_DESKTOP
  if (!$name) { return $false }
  $at = [HiddenDesktop]::Current()
  if ($at -cne $name -or $name -notlike 'WBTest-*') { throw "No window was opened: this is the desktop `"$at`", not the hidden one `"$name`"." }
  $true
}

function Invoke-Hidden([string]$Script, [Collections.IDictionary]$Parameters) {
  $file = Join-Path ([IO.Path]::GetTempPath()) "wb-hidden-$([guid]::NewGuid().ToString('N'))"
  $plain = @{}
  foreach ($key in $Parameters.Keys) { $plain[$key] = if ($Parameters[$key] -is [switch]) { [bool]$Parameters[$key] } else { $Parameters[$key] } }
  $plain | Export-Clixml -LiteralPath "$file.xml"
  $quoted = { "'" + $args[0].Replace("'", "''") + "'" }
  "`$env:WB_HIDDEN_DESKTOP = '$([HiddenDesktop]::Make())'; `$p = Import-Clixml -LiteralPath $(& $quoted "$file.xml"); & $(& $quoted $Script) @p; exit `$LASTEXITCODE" | Set-Content -LiteralPath "$file.ps1" -Encoding UTF8
  try {
    $process = Start-Hidden (Get-Process -Id $PID).Path "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$file.ps1`"" -Output
    $process.WaitForExit()
    $global:LASTEXITCODE = $process.ExitCode
  }
  finally { Remove-Item -LiteralPath "$file.xml", "$file.ps1" -Force -ErrorAction SilentlyContinue }
}

# For scripts that work on the windows of another program: stops unless this script is on a hidden desktop itself.
function Assert-Hidden {
  $at = [HiddenDesktop]::Current()
  if ($at -notlike 'WBTest-*') { throw "This script works only on a hidden desktop, and this is `"$at`". Start it, and the program it looks at, from a script that begins with the line shown above Test-Hidden in HiddenDesktop.ps1." }
}

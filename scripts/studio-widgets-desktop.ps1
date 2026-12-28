# The Studio widgets on a real Windows desktop: pictures of it, and checks of what only Windows can show (that they stand behind
# the other windows and survive Show desktop, dragging, the menus, a press opening Studio at its page, closing the window, starting
# the app again, quitting from the tray, scaling).
# Run by studio-widgets-windows.yml on a runner that is thrown away: it changes the resolution, the wallpaper and the desktop's
# icons, so never run it on a computer someone uses.
# -Part scaling is only the last part, for a screen whose scaling can be changed (a remote session's cannot).
# -Renders: the pictures WidgetFrames drew (AUN_WIDGET_FRAMES); the wallpapers are taken from there.
# The app runs in its demo mode with made-up figures and never asks a server. Everything lands in -Out: PNGs, results.txt, logs.
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Out, [Parameter(Mandatory)][string]$Renders, [int]$Width = 2560, [int]$Height = 1440, [ValidateSet('all', 'scaling')][string]$Part = 'all')
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This changes the desktop it runs on: only for a CI runner' }
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class Desk
{
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct Mode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        public short SpecVersion, DriverVersion, Size, DriverExtra;
        public int Fields, X, Y, Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public short LogPixels;
        public int Bits, Width, Height, Flags, Frequency, IcmMethod, IcmIntent, Media, Dither, R1, R2, PanWidth, PanHeight;
    }
    delegate bool Each(IntPtr window, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Each each, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr window, StringBuilder name, int most);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr window, StringBuilder text, int most);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] public static extern int GetWindowLongW(IntPtr window, int index);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point at);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int how);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int index, ref Mode mode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsW(ref Mode mode, int flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr w, string l, uint flags, uint wait, out IntPtr result);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SystemParametersInfoW(uint action, uint param, string value, uint flags);

    [StructLayout(LayoutKind.Sequential)] struct IconId { public int Size; public IntPtr Window; public uint Id; public Guid Guid; }
    [DllImport("shell32.dll")] static extern int Shell_NotifyIconGetRect(ref IconId id, out Rect rect);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern uint GetPixel(IntPtr dc, int x, int y);

    /// 0 is found and 1 is found under the arrow; anything else is an error
    public static bool TrayIcon(IntPtr window, uint number)
    {
        var id = new IconId { Size = Marshal.SizeOf(typeof(IconId)), Window = window, Id = number };
        Rect rect; var answer = Shell_NotifyIconGetRect(ref id, out rect);
        return answer == 0 || answer == 1;
    }
    public static int Brightness(int x, int y)
    {
        ThisThreadPhysical();
        var dc = GetDC(IntPtr.Zero); var c = GetPixel(dc, x, y); ReleaseDC(IntPtr.Zero, dc);
        return (int)((c & 255) + (c >> 8 & 255) + (c >> 16 & 255)) / 3;
    }

    // The scaling of a display, as Settings changes it: two undocumented kinds of a documented call
    [StructLayout(LayoutKind.Sequential)] struct Scaling { public int Type, Size; public uint Low; public int High; public uint Id; public int A, B, C; }
    [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] path, ref uint modes, byte[] mode, IntPtr topology);
    [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(ref Scaling packet);
    [DllImport("user32.dll")] static extern int DisplayConfigSetDeviceInfo(ref Scaling packet);

    public static void Physical() { if (!SetProcessDpiAwarenessContext(new IntPtr(-4))) SetThreadDpiAwarenessContext(new IntPtr(-4)); }
    public static void ThisThreadPhysical() { SetThreadDpiAwarenessContext(new IntPtr(-4)); }
    /// Tells every window that Windows' own colours changed
    public static void Colours() { IntPtr result; SendMessageTimeoutW(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, "ImmersiveColorSet", 2, 3000, out result); }
    public static int[] Screen() { ThisThreadPhysical(); return new[] { GetSystemMetrics(0), GetSystemMetrics(1) }; }

    public static string Class(IntPtr window) { var name = new StringBuilder(256); GetClassNameW(window, name, 256); return name.ToString(); }
    public static string Title(IntPtr window) { var text = new StringBuilder(1024); GetWindowTextW(window, text, 1024); return text.ToString(); }
    public static int Owner(IntPtr window) { uint id; GetWindowThreadProcessId(window, out id); return (int)id; }

    /// All top-level windows, the front one first
    public static List<IntPtr> All()
    {
        var all = new List<IntPtr>();
        EnumWindows(delegate(IntPtr w, IntPtr d) { all.Add(w); return true; }, IntPtr.Zero);
        return all;
    }

    public static IntPtr At(int x, int y) { ThisThreadPhysical(); return GetAncestor(WindowFromPoint(new Point { X = x, Y = y }), 2); }

    public static List<string> Modes()
    {
        var modes = new List<string>();
        var mode = new Mode { Size = (short)Marshal.SizeOf(typeof(Mode)) };
        for (var i = 0; EnumDisplaySettingsW(null, i, ref mode); i++) { var name = mode.Width + "x" + mode.Height; if (!modes.Contains(name)) modes.Add(name); }
        return modes;
    }

    public static int Resolution(int width, int height)
    {
        var mode = new Mode { Size = (short)Marshal.SizeOf(typeof(Mode)) };
        EnumDisplaySettingsW(null, -1, ref mode);
        mode.Width = width; mode.Height = height; mode.Fields = 0x180000;
        return ChangeDisplaySettingsW(ref mode, 0);
    }

    /// 0 when it took; the steps are 100, 125, 150, 175, 200 and so on, counted from the one Windows recommends
    public static int Scale(int percent)
    {
        var steps = new List<int> { 100, 125, 150, 175, 200, 225, 250, 300, 350 };
        uint paths, modes;
        const uint active = 2;
        var error = GetDisplayConfigBufferSizes(active, out paths, out modes);
        if (error != 0) return error;
        var path = new byte[paths * 72]; var mode = new byte[modes * 64];
        error = QueryDisplayConfig(active, ref paths, path, ref modes, mode, IntPtr.Zero);
        if (error != 0) return error;
        var packet = new Scaling { Type = -3, Size = 32, Low = BitConverter.ToUInt32(path, 0), High = BitConverter.ToInt32(path, 4), Id = BitConverter.ToUInt32(path, 8) };
        error = DisplayConfigGetDeviceInfo(ref packet);
        if (error != 0) return error;
        packet.A = steps.IndexOf(percent) + packet.A;
        if (packet.A > packet.C) return -1;
        packet.Type = -4; packet.Size = 24;
        return DisplayConfigSetDeviceInfo(ref packet);
    }

    static void Mouse(uint flags, int x, int y)
    {
        ThisThreadPhysical();
        mouse_event(flags | 0x8001, (uint)((x * 65536L + 32768) / GetSystemMetrics(0)), (uint)((y * 65536L + 32768) / GetSystemMetrics(1)), 0, UIntPtr.Zero);
    }
    public static void Move(int x, int y) { Mouse(0, x, y); }
    public static void ScrollDown(int notches) { for (var i = 0; i < notches; i++) mouse_event(0x800, 0, 0, unchecked((uint)-120), UIntPtr.Zero); }
    public static void Down(int x, int y) { Mouse(2, x, y); }
    public static void Up(int x, int y) { Mouse(4, x, y); }
    public static void Right(int x, int y) { Mouse(8, x, y); Mouse(16, x, y); }
}
'@
[Desk]::Physical()
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$Exe = (Resolve-Path $Exe).Path
$Renders = (Resolve-Path $Renders).Path
$Out = (New-Item -ItemType Directory -Force $Out).FullName
$thumbs = (Resolve-Path (Join-Path $PSScriptRoot '../tests/fixtures/studio-thumbs')).Path
$script:failed = 0
function Note([string]$line) { Write-Output $line; Add-Content (Join-Path $Out 'results.txt') $line }
function Check([string]$what, [bool]$ok, [string]$seen = '') {
  Note ("{0}  {1}{2}" -f ($(if ($ok) { 'PASS' } else { 'FAIL' })), $what, $(if ($seen) { " ($seen)" } else { '' }))
  if (-not $ok) { $script:failed++ }
}
function Wait-For([scriptblock]$is, [int]$seconds = 30) {
  $until = (Get-Date).AddSeconds($seconds)
  while ((Get-Date) -lt $until) { if (& $is) { return $true }; Start-Sleep -Milliseconds 200 }
  return [bool](& $is)
}
function Shoot([string]$name) {
  [Desk]::ThisThreadPhysical()
  $size = [Desk]::Screen()
  $picture = [System.Drawing.Bitmap]::new($size[0], $size[1])
  $canvas = [System.Drawing.Graphics]::FromImage($picture)
  $canvas.CopyFromScreen(0, 0, 0, 0, $picture.Size)
  $canvas.Dispose()
  $picture.Save((Join-Path $Out "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
  $picture.Dispose()
}
function Widgets { @([Desk]::All() | Where-Object { [Desk]::Class($_) -eq 'AlUmmahNowStudioWidget' -and [Desk]::IsWindowVisible($_) }) }
function Hub { [Desk]::All() | Where-Object { [Desk]::Class($_) -eq 'AlUmmahNowStudioWidgets' } | Select-Object -First 1 }
# Studio's own window
function Main-Windows { @([Desk]::All() | Where-Object { [Desk]::IsWindowVisible($_) -and [Desk]::Owner($_) -eq $script:app.Id -and [Desk]::Class($_) -eq 'WinUIDesktopWin32WindowClass' }) }
function Main-Window { Main-Windows | Select-Object -First 1 }
function Box($window) { $r = [Desk+Rect]::new(); [void][Desk]::GetWindowRect($window, [ref]$r); $r }
function Named([string]$start) { Widgets | Where-Object { [Desk]::Title($_).StartsWith($start) } | Select-Object -First 1 }
function Menu-Window { [Desk]::All() | Where-Object { [Desk]::Class($_) -eq '#32768' -and [Desk]::IsWindowVisible($_) } | Select-Object -First 1 }
# This desktop as two monitors side by side for the app (AUN_DEMO_WIDGET_SCREENS): a runner has only one. The second is at 125%
function Screens([string[]]$others = @('side')) {
  $half = [int]($screen[0] / 2)
  $lines = @("desk|Desk 27|0|0|$half|$($screen[1])|1|1")
  foreach ($other in $others) { $lines += "$other|$(if ($other -eq 'side') { 'Side 24' } else { 'Meeting room' })|$half|0|$half|$($screen[1])|1.25|0" }
  Set-Content $script:screensFile $lines
  # What Windows tells every window when a monitor comes or goes
  if (Hub) { [void][Desk]::PostMessageW((Hub), 0x7E, [IntPtr]32, [IntPtr]::Zero) }
}
# How many widgets are whole on one half: 0 is the left one
function On-Half([int]$at) {
  $half = [int]($screen[0] / 2); $shadow = 15
  @(Widgets | Where-Object { $r = Box $_; $r.Left + $shadow -ge $at * $half -and $r.Right - $shadow -le ($at + 1) * $half }).Count
}
function Places { (Widgets | ForEach-Object { $r = Box $_; "$($r.Left),$($r.Top) $($r.Right - $r.Left)x$($r.Bottom - $r.Top)" } | Sort-Object) -join '; ' }
# The pointer over nothing
function Park { $size = [Desk]::Screen(); [Desk]::Move([int]($size[0] * 0.2), [int]($size[1] * 0.8)) }
# The panel of a widget at 100%: its window without the room for its shadow, 12 all around
function Panel($window) { $r = Box $window; [pscustomobject]@{ Left = $r.Left + 12; Top = $r.Top + 12; Right = $r.Right - 12; Bottom = $r.Bottom - 12; Title = [Desk]::Title($window) } }
# Pairs of widgets that lie over each other, and those that are not whole on the screen
function Clashes {
  $all = @(Widgets | ForEach-Object { Panel $_ })
  for ($i = 0; $i -lt $all.Count; $i++) {
    $a = $all[$i]
    if ($a.Left -lt 0 -or $a.Top -lt 0 -or $a.Right -gt $screen[0] -or $a.Bottom -gt $screen[1]) { "off the screen: $($a.Title.Split(',')[0])" }
    for ($k = 0; $k -lt $i; $k++) { $b = $all[$k]; if ($a.Left -lt $b.Right -and $b.Left -lt $a.Right -and $a.Top -lt $b.Bottom -and $b.Top -lt $a.Bottom) { "$($a.Title.Split(',')[0]) over $($b.Title.Split(',')[0])" } }
  }
}
# The widget of a kind that says a channel's name
function Of([string]$start, [string]$channel) { Widgets | Where-Object { $t = [Desk]::Title($_); $t.StartsWith($start) -and $t.Contains($channel) } | Select-Object -First 1 }
function Saved { (Get-Content $script:board -Raw | ConvertFrom-Json).Widgets }
function Keys([string[]]$keys) { foreach ($key in $keys) { [System.Windows.Forms.SendKeys]::SendWait($key); Start-Sleep -Milliseconds 350 } }
function Press($element) { $element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
# Whether Studio's window has these words somewhere
function Says([string]$words, [int]$seconds = 20) {
  $by = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty, $words)
  Wait-For { $w = (Main-Window); $w -and [bool][System.Windows.Automation.AutomationElement]::FromHandle($w).FindFirst('Descendants', $by) } $seconds
}
# A control of Studio's window by its automation id
function Control([string]$id, [int]$seconds = 20) {
  $by = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
  $script:control = $null
  [void](Wait-For { $w = (Main-Window); if ($w) { $script:control = [System.Windows.Automation.AutomationElement]::FromHandle($w).FindFirst('Descendants', $by) }; [bool]$script:control } $seconds)
  $script:control
}
# One part of the run: what goes wrong in it is a failed check, and the next part still runs
function Part([string]$name, [scriptblock]$do) {
  Note "-- $name"
  try { & $do } catch { Check $name $false "$_ at line $($_.InvocationInfo.ScriptLineNumber)" } finally { Stop-App }
}
# The wallpaper, and Windows' own light or dark with it
function Wallpaper([string]$which) {
  $colours = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize'
  if (-not (Test-Path $colours)) { [void](New-Item $colours -Force) }
  foreach ($name in 'SystemUsesLightTheme', 'AppsUseLightTheme') { Set-ItemProperty $colours $name ([int]($which -eq 'light')) -Type DWord }
  [Desk]::Colours()
  # 1 | 2: saved, and told to every window
  [void][Desk]::SystemParametersInfoW(20, 0, (Join-Path $Renders "wallpaper-$which.png"), 3)
  Start-Sleep -Milliseconds 1500
}
$boards = @{
  all    = 'Channel:Large,Latest:Large,Audience:Large,Top:Large,Views:Medium,Live:Medium,Subscribers:Small,WatchTime:Small'
  medium = 'Channel:Medium,Views:Medium,Top:Medium,Live:Small,Subscribers:Small'
  # The third is the channel, of demo-c1 (a logo), demo-c4 (none, so its initials) and demo-c5 (a long name); the fourth the period
  channels = 'Channel:Large:demo-c1,Views:Medium:demo-c1,Latest:Medium:demo-c1,Subscribers:Small:demo-c1,Live:Small:demo-c1,Views:Medium:demo-c4,Channel:Medium:demo-c4,Top:Medium:demo-c4,Subscribers:Small:demo-c4,Live:Small:demo-c4,Views:Medium:demo-c5,Views:Small:demo-c5:Days7,WatchTime:Small:demo-c5,Audience:Medium:demo-c5'
  # One of them is gone: the others are as they were
  oneGone = 'Views:Medium:demo-c1,Channel:Medium:demo-c4,Views:Medium:demo-gone,Subscribers:Small:demo-gone,Subscribers:Small:demo-c5'
  few = 'Views:Medium:demo-c1,Subscribers:Small:demo-c1,Views:Medium:demo-c4'
  states = 'Channel:Large,Views:Medium,Top:Medium,Live:Small,Subscribers:Small,WatchTime:Medium,Latest:Medium'
}
$script:board = Join-Path $env:RUNNER_TEMP "widgets-$Part.json"
function Start-Studio([hashtable]$with = @{}, [string]$widgets = 'all', [string[]]$arguments = @('--widgets'), [string]$more = '') {
  $list = $boards[$widgets] -split ',' | ForEach-Object {
    $kind, $size, $channel, $period = $_ -split ':'
    $entry = [ordered]@{ Kind = $kind; Size = $size }
    if ($channel) { $entry.Channels = @{ 'demo-1' = $channel } }
    if ($period) { $entry.Period = $period }
    $entry | ConvertTo-Json -Compress
  }
  $script:count = @($list).Count
  Set-Content $script:board "{`"Widgets`":[$($list -join ',')]$more}"
  $script:app = Launch $with $arguments
}
function Launch([hashtable]$with, [string[]]$arguments) {
  $values = @{ AUN_DEMO = '1'; AUN_STORE_SHOT = '1'; AUN_DEMO_TODAY = '2026-12-23'; AUN_DEMO_THUMBS = $thumbs; AUN_LANG = 'en'; AUN_THEME = 'dark'; AUN_TAB = ''; AUN_SCENE = ''; AUN_PAGE_END = ''; AUN_WINDOW_SIZE = ''; AUN_DEMO_WIDGET_BOARD = $script:board; AUN_DEMO_WIDGET_STATE = 'onair'; AUN_DEMO_WIDGET_CHANNELS = ''; AUN_DEMO_WIDGET_SCREENS = '' }
  foreach ($key in $with.Keys) { $values[$key] = $with[$key] }
  foreach ($key in $values.Keys) { [Environment]::SetEnvironmentVariable($key, $(if ($values[$key]) { $values[$key] } else { $null })) }
  $start = @{ FilePath = $Exe; PassThru = $true }
  if ($arguments.Count) { $start.ArgumentList = $arguments }
  $process = Start-Process @start
  # Kept open, so its end can be read later
  [void]$process.Handle
  $process
}
# All the widgets are up, with their figures: each says the time those are from ("Last 28 days" is there while it loads)
function Wait-Widgets([switch]$figures) {
  $up = Wait-For { (Widgets).Count -eq $script:count } 60
  if ($figures) { [void](Wait-For { @(Widgets | Where-Object { [Desk]::Title($_) -match '\d:\d\d' }).Count -eq $script:count } 30) }
  Start-Sleep -Seconds 2
  $up
}
function Stop-App {
  if ($script:app -and -not $script:app.HasExited) { Stop-Process -Id $script:app.Id -Force; [void]$script:app.WaitForExit(5000) }
  $script:app = $null
  Park
  Start-Sleep -Milliseconds 500
}

# ---- The desktop ----
Note "Windows $([Environment]::OSVersion.Version), $((Get-CimInstance Win32_OperatingSystem).Caption)"
$answer = 0
if (([Desk]::Screen() -join 'x') -ne "${Width}x$Height") { $answer = [Desk]::Resolution($Width, $Height); Start-Sleep -Seconds 3 }
$screen = [Desk]::Screen()
Note "Asked for ${Width}x${Height}: answer $answer, the screen is now $($screen[0])x$($screen[1]) at $([Desk]::GetDpiForSystem()) dpi"
Note "The desktop is run by explorer: $([bool](Get-Process explorer -ErrorAction SilentlyContinue))"
# A few plain icons in place of the runner's own shortcuts
$desktop = [Environment]::GetFolderPath('Desktop')
Remove-Item (Join-Path $env:PUBLIC 'Desktop\*'), (Join-Path $desktop '*') -Recurse -Force -ErrorAction SilentlyContinue
foreach ($folder in 'Projects', 'Pictures') { [void](New-Item -ItemType Directory -Force (Join-Path $desktop $folder)) }
Set-Content (Join-Path $desktop 'Notes.txt') 'Notes'
Set-Content (Join-Path $desktop 'Plan.txt') 'Plan'
# The runner's own consoles
foreach ($window in [Desk]::All()) { if ([Desk]::IsWindowVisible($window) -and [Desk]::Title($window) -and [Desk]::Class($window) -notin 'Progman', 'WorkerW', 'Shell_TrayWnd') { [void][Desk]::ShowWindow($window, 0) } }
Park

try {
 if ($Part -eq 'all') {
  # ---- The four desktops, and each theme over the other wallpaper ----
  foreach ($one in @(@('en', 'dark', 'dark'), @('ar', 'dark', 'dark'), @('en', 'light', 'light'), @('ar', 'light', 'light'), @('en', 'dark', 'light'), @('ar', 'light', 'dark'))) {
    $lang, $theme, $wall = $one
    Part "$lang, $theme, on a $wall wallpaper" {
      Wallpaper $wall
      Start-Studio @{ AUN_LANG = $lang; AUN_THEME = $theme }
      $up = Wait-Widgets -figures
      Check "every widget is on the desktop, $lang $theme on a $wall wallpaper" $up "$((Widgets).Count) of $script:count"
      Shoot "desktop-$lang-$theme-on-$wall-wallpaper"
      if ($lang -eq 'en' -and $theme -eq 'dark' -and $wall -eq 'dark') {
        Check 'started for the widgets, the window stays closed' ((Main-Windows).Count -eq 0)
        Check 'they did not take the focus' ((Widgets) -notcontains [Desk]::GetForegroundWindow())
        $styles = Widgets | ForEach-Object { [Desk]::GetWindowLongW($_, -20) }
        Check 'they are not on the taskbar or in Alt+Tab, and never take the focus' (@($styles | Where-Object { ($_ -band 0x80) -and ($_ -band 0x8000000) -and -not ($_ -band 0x40000) }).Count -eq $script:count)
        foreach ($w in Widgets) { $r = Box $w; Note "      $([Desk]::Title($w).Split(',')[0]): $($r.Left),$($r.Top) to $($r.Right),$($r.Bottom)" }
        Check 'they have words for a screen reader' ([Desk]::Title((Named 'Views')) -match '^Views, .*\d') ([Desk]::Title((Named 'Views')))
        Check 'their places are saved, without figures or titles' ((Get-Content $script:board -Raw) -match '"FromRight": ?true' -and (Get-Content $script:board -Raw) -notmatch 'Title|Views": ?\d|Token')
      }
    }
  }

  # ---- The states ----
  Wallpaper 'dark'
  foreach ($one in @(@('en', 'loading'), @('en', 'signedout'), @('en', 'old'), @('en', 'offline'), @('en', 'noaccess'), @('en', 'gone'), @('ar', 'signedout'), @('ar', 'old'))) {
    $lang, $state = $one
    Part "state $state, $lang" {
      Start-Studio @{ AUN_LANG = $lang; AUN_DEMO_WIDGET_STATE = $state } 'states'
      Check "every widget says how it is, $state $lang" (Wait-Widgets) "$((Widgets).Count) of $script:count"
      Shoot "state-$state-$lang-dark"
    }
  }

  # ---- Several channels side by side ----
  $names = @{ en = @('Noor Channel', 'Family Weekly', 'Community Voices from Every Town'); ar = @('قناة النور', 'مجلة الأسرة', 'أصوات المجتمع من كل مدينة وقرية') }
  foreach ($one in @(@('en', 'dark'), @('ar', 'dark'), @('en', 'light'), @('ar', 'light'))) {
    $lang, $theme = $one
    Part "three channels, $lang $theme" {
      Wallpaper $theme
      Start-Studio @{ AUN_LANG = $lang; AUN_THEME = $theme; AUN_DEMO_WIDGET_CHANNELS = '1' } 'channels'
      Check "the widgets of three channels are on the desktop, $lang $theme" (Wait-Widgets -figures) "$((Widgets).Count) of $script:count"
      $clashes = @(Clashes)
      Check "none lies over another, $lang $theme" ($clashes.Count -eq 0) ($clashes -join '; ')
      $views = $(if ($lang -eq 'ar') { 'المشاهدات' } else { 'Views' })
      $said = @($names[$lang] | ForEach-Object { $w = Of $views $_; if ($w) { [Desk]::Title($w) } })
      Check "each Views says its channel, with numbers of its own, $lang $theme" ($said.Count -eq 3 -and @($said | ForEach-Object { ($_ -replace '\D', '') } | Select-Object -Unique).Count -eq 3) ($said -join ' | ')
      Shoot "channels-$lang-$theme"
    }
  }
  Part 'one channel is gone' {
    Wallpaper 'dark'
    Start-Studio @{ AUN_DEMO_WIDGET_CHANNELS = '1' } 'oneGone'
    [void](Wait-Widgets); Start-Sleep -Seconds 3
    $gone = @(Widgets | Where-Object { [Desk]::Title($_).Contains('Channel not found') }).Count
    Check 'a channel that is gone is said on its own widgets only' ($gone -eq 2 -and [Desk]::Title((Of 'Views' 'Noor Channel')) -match '\d' -and [Desk]::Title((Of 'Subscribers' 'Community Voices')) -match '\d') "$gone"
    Shoot 'channels-one-gone-en-dark'
  }
  Part 'a desktop from before' {
    $boards.before = 'Views:Medium,Subscribers:Small,Channel:Medium'
    Start-Studio @{ AUN_DEMO_WIDGET_CHANNELS = '1' } 'before' @('--widgets') ',"Channels":{"demo-1":"demo-c4"},"Period":"Days7"'
    [void](Wait-Widgets -figures)
    $kept = @(Widgets | Where-Object { $t = [Desk]::Title($_); $t.Contains('Family Weekly') -and $t.Contains('Last 7 days') }).Count
    Check 'a desktop from before keeps its widgets, their channel and their period' ($kept -eq 3) "$kept of 3"
    Shoot 'channels-from-before-en-dark'
  }
  Part 'the channel in a widget''s menu' {
    Start-Studio @{ AUN_DEMO_WIDGET_CHANNELS = '1' } 'few'
    [void](Wait-Widgets -figures)
    $r = Panel (Of 'Views' 'Noor Channel')
    [Desk]::Move($r.Left + 200, $r.Top + 110); Start-Sleep -Milliseconds 400
    [Desk]::Right($r.Left + 200, $r.Top + 110); Start-Sleep -Seconds 1
    # Open, Refresh, three sizes, then Channel
    Keys @('{DOWN}', '{DOWN}', '{DOWN}', '{DOWN}', '{DOWN}', '{DOWN}', '{RIGHT}')
    Shoot 'menu-channel-en-dark'
    # The one open in Studio, then the channels: the last is Community Voices
    Keys @('{UP}', '{ENTER}')
    $now = Wait-For { [bool](Of 'Views' 'Community Voices') } 10
    Check 'the channel chosen in a widget''s menu is that widget''s only' ($now -and [bool](Of 'Subscribers' 'Noor Channel') -and [bool](Of 'Views' 'Family Weekly')) ((Widgets | ForEach-Object { ([Desk]::Title($_) -split ',')[0..1] -join ',' }) -join ' | ')
    Park; Start-Sleep -Seconds 2
    Shoot 'channels-after-the-menu-en-dark'
    [Desk]::Move($screen[0] - 260, $screen[1] - 60); Start-Sleep -Milliseconds 300
    [void][Desk]::PostMessageW((Hub), 0x8002, [IntPtr]::Zero, [IntPtr]0x7B); Start-Sleep -Seconds 1
    Keys @('{DOWN}', '{DOWN}', '{RIGHT}')
    Shoot 'tray-menu-channels-en-dark'
    Keys @('{ESC}', '{ESC}', '{ESC}')
    $r = Panel (Of 'Views' 'Family Weekly')
    [Desk]::Move($r.Left + 200, $r.Top + 110); Start-Sleep -Milliseconds 300
    [Desk]::Down($r.Left + 200, $r.Top + 110); [Desk]::Up($r.Left + 200, $r.Top + 110)
    Check 'a press opens Analytics' ([bool](Control 'AnalyticsRange'))
    Check 'of that widget''s channel' (Says 'Family Weekly')
    Start-Sleep -Seconds 3
    Shoot 'pressed-other-channel-en-dark'
  }
  foreach ($one in @(@('en', 'dark', 'Essential'), @('ar', 'light', 'Analytics'))) {
    $lang, $theme, $set = $one
    Part "adding a set, $lang $theme" {
      Wallpaper $theme
      Start-Studio @{ AUN_LANG = $lang; AUN_THEME = $theme; AUN_TAB = 'widgets'; AUN_WINDOW_SIZE = '1560x1240'; AUN_DEMO_WIDGET_CHANNELS = '1' } 'few' @()
      [void](Wait-For { (Main-Windows).Count -gt 0 } 60)
      [void](Wait-Widgets -figures)
      [void][Desk]::SetWindowPos((Main-Window), [IntPtr]::Zero, 60, 60, 0, 0, 1); Start-Sleep -Seconds 3
      Shoot "widgets-page-channels-$lang-$theme"
      $was = @(Widgets | ForEach-Object { $r = Box $_; "$($r.Left),$($r.Top)" })
      $add = Control "WidgetSet_$set"
      $add.SetFocus(); Start-Sleep -Seconds 1
      Press $add
      $pick = Control 'WidgetFor_demo-c5' 10
      Check "adding asks for which channel, $lang" ([bool]$pick)
      Start-Sleep -Seconds 1
      Shoot "add-set-which-channel-$lang-$theme"
      Press $pick
      $script:count = 3 + $(if ($set -eq 'Essential') { 4 } else { 5 })
      Check "the whole set comes at once, $set" (Wait-Widgets -figures) "$((Widgets).Count) of $script:count"
      Check 'all of it for that channel' (@(Saved | Where-Object { $_.Channels.'demo-1' -eq 'demo-c5' }).Count -eq $script:count - 3)
      $still = @(Widgets | ForEach-Object { $r = Box $_; "$($r.Left),$($r.Top)" } | Where-Object { $was -contains $_ }).Count
      Check 'those that were there did not move' ($still -eq 3) "$still of 3"
      $new = @(Widgets | Where-Object { $r = Box $_; $was -notcontains "$($r.Left),$($r.Top)" } | ForEach-Object { Panel $_ })
      $wide = ($new.Right | Measure-Object -Maximum).Maximum - ($new.Left | Measure-Object -Minimum).Minimum
      Check 'the set stands together in one column' ($wide -eq 464) "$wide"
      $clashes = @(Clashes)
      Check 'and none lies over another' ($clashes.Count -eq 0) ($clashes -join '; ')
      Start-Sleep -Seconds 2
      Shoot "set-added-page-$lang-$theme"
      # The examples to add one by one are further down
      [Desk]::Move(1000, 800); Start-Sleep -Milliseconds 300; [Desk]::ScrollDown(12); Start-Sleep -Seconds 2
      Shoot "widgets-page-one-by-one-$lang-$theme"
      [void][Desk]::PostMessageW((Main-Window), 0x10, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Seconds 2
      Shoot "set-added-$lang-$theme"
    }
  }
  $boards.many = ('demo-c1', 'demo-c4', 'demo-c5' | ForEach-Object { $c = $_; 'Channel:Medium', 'Views:Medium', 'Latest:Medium', 'Top:Medium', 'Audience:Medium', 'Subscribers:Small', 'WatchTime:Small', 'Live:Small' | ForEach-Object { "${_}:$c" } }) -join ','
  Part 'everything for three channels' {
    Wallpaper 'dark'
    Start-Studio @{ AUN_DEMO_WIDGET_CHANNELS = '1' } 'many'
    $up = Wait-Widgets -figures
    $clashes = @(Clashes)
    Check "all 24 widgets have a place at $($screen -join 'x'), none over another" ($up -and $clashes.Count -eq 0) "$((Widgets).Count) of $script:count $($clashes -join '; ')"
    Shoot 'channels-everything-en-dark'
  }

  # ---- Which monitor they are on, on a desktop that stands for two ----
  $boards.screens = 'Views:Medium:demo-c1,Subscribers:Small:demo-c1,Live:Small:demo-c1,Channel:Medium:demo-c4,Views:Medium:demo-c4'
  $script:screensFile = Join-Path $env:RUNNER_TEMP 'screens.txt'
  foreach ($lang in 'en', 'ar') {
    Part "two screens, $lang" {
      Wallpaper 'dark'
      # The wallpaper once for each half, and a line where one monitor ends
      $wall = [System.Drawing.Image]::FromFile((Join-Path $Renders 'wallpaper-dark.png'))
      $both = [System.Drawing.Bitmap]::new($screen[0], $screen[1]); $canvas = [System.Drawing.Graphics]::FromImage($both); $half = [int]($screen[0] / 2)
      foreach ($at in 0, 1) { $canvas.DrawImage($wall, [System.Drawing.Rectangle]::new($at * $half, 0, $half, $screen[1]), [int]($wall.Width / 4), 0, [int]($wall.Width / 2), $wall.Height, [System.Drawing.GraphicsUnit]::Pixel) }
      $canvas.FillRectangle([System.Drawing.Brushes]::Black, $half - 6, 0, 12, $screen[1])
      $canvas.Dispose(); $wall.Dispose()
      $path = Join-Path $env:RUNNER_TEMP "two-screens-$lang.png"; $both.Save($path, [System.Drawing.Imaging.ImageFormat]::Png); $both.Dispose()
      [void][Desk]::SystemParametersInfoW(20, 0, $path, 3); Start-Sleep -Milliseconds 1500
      $chosen = { (Get-Content $script:board -Raw | ConvertFrom-Json).Screen }
      $first, $second = $names[$lang][0..1]
      $views = $(if ($lang -eq 'ar') { 'المشاهدات' } else { 'Views' })
      Screens
      # In Arabic with their places locked: that is for dragging, not for a choice of a screen
      Start-Studio @{ AUN_LANG = $lang; AUN_TAB = 'widgets'; AUN_WINDOW_SIZE = '1240x1340'; AUN_DEMO_WIDGET_CHANNELS = '1'; AUN_DEMO_WIDGET_SCREENS = $script:screensFile } 'screens' @() $(if ($lang -eq 'ar') { ',"Locked":true' })
      [void](Wait-For { (Main-Windows).Count -gt 0 } 60)
      [void](Wait-Widgets -figures)
      [void][Desk]::SetWindowPos((Main-Window), [IntPtr]::Zero, 15, 15, 0, 0, 1); Start-Sleep -Seconds 2
      $main = Control 'WidgetsScreen_main'
      $main.SetFocus(); Start-Sleep -Seconds 1
      Check "two screens, ${lang}: they begin on the main one, which is what is chosen" ((On-Half 0) -eq 5 -and $main.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected) (Places)
      Check "each choice says its name, size and whether it is the main one, $lang" ((Control 'WidgetsScreen_1').Current.Name.Contains('Desk 27') -and (Control 'WidgetsScreen_2').Current.Name.Contains('Side 24')) "$((Control 'WidgetsScreen_1').Current.Name) | $((Control 'WidgetsScreen_2').Current.Name)"
      Shoot "screens-page-$lang-dark"
      $onFirst = Places
      if ($lang -eq 'en') {
        # The second monitor in the picture, which is before the choices
        $at = $main.Current.BoundingRectangle
        $x = [int]($at.Left - 126); $y = [int]($at.Top + 99)
        [Desk]::Move($x, $y); Start-Sleep -Milliseconds 400; [Desk]::Down($x, $y); Start-Sleep -Milliseconds 80; [Desk]::Up($x, $y)
      } else {
        [Desk]::Move($screen[0] - 260, $screen[1] - 60); Start-Sleep -Milliseconds 300
        [void][Desk]::PostMessageW((Hub), 0x8002, [IntPtr]::Zero, [IntPtr]0x7B); Start-Sleep -Seconds 1
        # Open Studio, the two channels, Add widgets, then the screens
        Keys @('{DOWN}', '{DOWN}', '{DOWN}', '{DOWN}', '{DOWN}', '{ENTER}')
        Shoot "screens-tray-$lang-dark"
        Keys @('{DOWN}', '{DOWN}', '{ENTER}')
      }
      $there = Wait-For { (On-Half 1) -eq 5 } 10
      Park; Start-Sleep -Seconds 2
      $clashes = @(Clashes)
      Check "the second one chosen, ${lang}: all are there and none lies over another" ($there -and (& $chosen) -eq 'side' -and $clashes.Count -eq 0) "$(& $chosen); $(Places) $($clashes -join '; ')"
      Check "as large as its scaling asks, $lang" (@(Widgets | Where-Object { $r = Box $_; [math]::Abs($r.Right - $r.Left - 610) -le 3 }).Count -eq 3) (Places)
      Check "the page shows it, $lang" ((Control 'WidgetsScreen_2').GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected)
      Shoot "screens-on-the-second-$lang-dark"
      $onSecond = Places
      if ($lang -eq 'en') {
        Press (Control 'WidgetsShowNumbers')
        $numbers = { @([Desk]::All() | Where-Object { [Desk]::Class($_) -eq 'Static' -and [Desk]::IsWindowVisible($_) -and [Desk]::Owner($_) -eq $script:app.Id }) }
        Check 'a number is on each screen' (Wait-For { (& $numbers).Count -eq 2 } 3) ((& $numbers | ForEach-Object { [Desk]::Title($_) }) -join ', ')
        Start-Sleep -Milliseconds 700; Shoot "screens-numbers-$lang-dark"
        Check 'and gone after a moment' (Wait-For { (& $numbers).Count -eq 0 } 5)
      }
      # Another monitor in its place: the page says that the chosen one is away
      Screens @('other')
      $guests = Wait-For { (On-Half 0) -eq 5 } 10
      Check "the chosen one unplugged, ${lang}: they are on the main screen where they were, and the choice is kept" ($guests -and (Places) -eq $onFirst -and (& $chosen) -eq 'side') "$(& $chosen); $(Places)"
      Check "and the page says so, $lang" ([bool](Control 'WidgetsScreen_away'))
      Start-Sleep -Seconds 1
      Shoot "screens-away-page-$lang-dark"
      [void][Desk]::PostMessageW((Main-Window), 0x10, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Seconds 2
      Screens @()
      Start-Sleep -Seconds 3
      Check "with one screen left, $lang" ((Places) -eq $onFirst) (Places)
      Shoot "screens-unplugged-$lang-dark"
      Screens
      [void](Wait-For { (On-Half 1) -eq 5 } 10); Start-Sleep -Seconds 1
      Check "back again, ${lang}: each is where it was on the second" ((Places) -eq $onSecond) (Places)
      # One alone from its own menu, then all of a channel
      foreach ($one in @(@($first, '{UP 7}', 1, 'one'), @($second, '{UP 6}', 3, 'channel'))) {
        $channel, $up, $moved, $what = $one
        $r = Box (Of $views $channel)
        [Desk]::Move($r.Left + 260, $r.Top + 150); Start-Sleep -Milliseconds 500
        [Desk]::Right($r.Left + 260, $r.Top + 150); Start-Sleep -Seconds 1
        Keys @($up, '{ENTER}')
        Shoot "screens-menu-$what-$lang-dark"
        Keys @('{ENTER}')
        $alone = Wait-For { (On-Half 0) -eq $moved } 10
        Park; Start-Sleep -Seconds 1
        Check "sent to the first screen from its menu, $what ${lang}: only that" ($alone -and (On-Half 1) -eq 5 - $moved -and (& $chosen) -eq 'side') (Places)
        Shoot "screens-moved-$what-$lang-dark"
      }
    }
  }

  # ---- Behind the other windows, and Show desktop ----
  Part 'other windows and Show desktop' {
    Start-Studio @{}
    [void](Wait-Widgets -figures)
    Start-Process explorer.exe $env:USERPROFILE
    [void](Wait-For { [Desk]::All() | Where-Object { [Desk]::Class($_) -eq 'CabinetWClass' -and [Desk]::IsWindowVisible($_) } } 20)
    Start-Sleep -Seconds 2
    $explorer = [Desk]::All() | Where-Object { [Desk]::Class($_) -eq 'CabinetWClass' } | Select-Object -First 1
    if (-not $explorer) { throw 'No window of another program opened' }
    $views = Box (Named 'Views')
    [void][Desk]::SetWindowPos($explorer, [IntPtr]::Zero, $views.Left - 1000, $views.Top - 300, 1250, 760, 0)
    [void][Desk]::SetForegroundWindow($explorer)
    Start-Sleep -Seconds 2
    $x = $views.Left + 100; $y = $views.Top + 60
    Check 'an ordinary window covers them' ([Desk]::At($x, $y) -eq $explorer) ([Desk]::Class([Desk]::At($x, $y)))
    Shoot 'desktop-en-dark-with-a-window'
    $shell = New-Object -ComObject Shell.Application
    $shell.ToggleDesktop()
    # A slow runner lifts the desktop late: wait for the widgets as long as the app looks for it
    $onShow = { @(Widgets | Where-Object { $r = Box $_; [Desk]::At([int](($r.Left + $r.Right) / 2), [int](($r.Top + $r.Bottom) / 2)) -eq $_ }).Count }
    Start-Sleep -Seconds 2
    [void](Wait-For { (& $onShow) -eq $script:count } 10)
    $on = & $onShow
    Check 'Show desktop (what Win+D does) leaves them on show' ($on -eq $script:count) "$on of $script:count; in front is $([Desk]::Class([Desk]::GetForegroundWindow()))"
    Shoot 'show-desktop-en-dark'
    $shell.ToggleDesktop()
    Start-Sleep -Seconds 2
    [void][Desk]::SetForegroundWindow($explorer)
    Start-Sleep -Seconds 2
    Check 'after it they go behind the other window again' ([Desk]::At($x, $y) -eq $explorer) ([Desk]::Class([Desk]::At($x, $y)))
    [void][Desk]::PostMessageW($explorer, 0x10, [IntPtr]::Zero, [IntPtr]::Zero)
    Start-Sleep -Seconds 1
  }

  # ---- The pointer: the buttons, the menu, dragging, a press ----
  Part 'the pointer' {
    Start-Studio @{} 'medium'
    [void](Wait-Widgets -figures)
    $views = Named 'Views'; $r = Box $views
    [Desk]::Move($r.Left + 200, $r.Top + 120); Start-Sleep -Milliseconds 300; [Desk]::Move($r.Left + 205, $r.Top + 122); Start-Sleep -Seconds 1
    Shoot 'pointer-over-en-dark'
    [Desk]::Right($r.Left + 205, $r.Top + 122); Start-Sleep -Seconds 1
    Check 'the right button opens a menu' ([bool](Menu-Window))
    Shoot 'menu-en-dark'
    [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep -Milliseconds 700
    $fromX = $r.Left + 205; $fromY = $r.Top + 122
    [Desk]::Move($fromX, $fromY); [Desk]::Down($fromX, $fromY)
    for ($i = 1; $i -le 20; $i++) { [Desk]::Move($fromX - 40 * $i, $fromY + [int]($i / 3)); Start-Sleep -Milliseconds 25 }
    [Desk]::Up($fromX - 800, $fromY + 6); Start-Sleep -Milliseconds 800
    $moved = Box $views
    Check 'dragging moves it' ([math]::Abs($moved.Left - ($r.Left - 800)) -le 16) "$($r.Left),$($r.Top) to $($moved.Left),$($moved.Top)"
    Check 'dragging it does not open Studio' ((Main-Windows).Count -eq 0)
    Park; Start-Sleep -Seconds 1
    Shoot 'dragged-en-dark'
    [Desk]::Move($moved.Left + 205, $moved.Top + 122); Start-Sleep -Milliseconds 300
    [Desk]::Down($moved.Left + 205, $moved.Top + 122); [Desk]::Up($moved.Left + 205, $moved.Top + 122)
    Check 'a press on Views opens Studio at Analytics' ([bool](Control 'AnalyticsRange'))
    Check 'Studio is in front then' ((Main-Windows) -contains [Desk]::GetForegroundWindow()) ([Desk]::Class([Desk]::GetForegroundWindow()))
    Start-Sleep -Seconds 3
    Shoot 'pressed-views-en-dark'
  }

  # ---- The tray, starting the app again, and quitting ----
  Part 'the tray' {
    Start-Studio @{} 'medium'
    [void](Wait-Widgets -figures)
    Check 'its icon is in the tray' ([Desk]::TrayIcon((Hub), 1))
    $quiet = Launch @{} @('--widgets')
    Check 'a second start for the widgets ends by itself' ($quiet.WaitForExit(20000) -and (Main-Windows).Count -eq 0 -and (Widgets).Count -eq $script:count)
    $second = Launch @{} @()
    $opened = Wait-For { (Main-Windows).Count -gt 0 } 20
    Check 'starting Studio again brings up the window of the one that runs' ($opened -and $second.WaitForExit(10000) -and (Widgets).Count -eq $script:count) "window: $opened, second ended: $($second.HasExited)"
    [void][Desk]::PostMessageW((Main-Window), 0x10, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Seconds 2
    [Desk]::Move($screen[0] - 260, $screen[1] - 60); Start-Sleep -Milliseconds 300
    [void][Desk]::PostMessageW((Hub), 0x8002, [IntPtr]::Zero, [IntPtr]0x7B); Start-Sleep -Seconds 1
    Shoot 'tray-menu-en-dark'
    $menu = Menu-Window
    if ($menu) { $r = Box $menu; Check 'the menu is dark on a dark Windows' ([Desk]::Brightness($r.Right - 12, $r.Top + 12) -lt 90) "$([Desk]::Brightness($r.Right - 12, $r.Top + 12)) of 255" }
    else { Check 'the tray icon has a menu' $false }
    [System.Windows.Forms.SendKeys]::SendWait('{UP}{ENTER}')
    $ended = Wait-For { $script:app.HasExited } 20
    Check 'Quit in the tray menu ends the app and takes the widgets away' ($ended -and (Widgets).Count -eq 0)
  }

  # ---- With Studio's window: closing it leaves them, the tray brings it back; the page and Settings ----
  Part 'the window' {
    Start-Studio @{ AUN_TAB = 'widgets'; AUN_WINDOW_SIZE = '1560x1240' } 'medium' @()
    $open = Wait-For { (Main-Windows).Count -gt 0 -and (Widgets).Count -eq $script:count } 60
    Check 'started by a person, the window opens with the widgets' $open
    [void](Wait-Widgets -figures)
    $main = (Main-Window)
    [void][Desk]::SetWindowPos($main, [IntPtr]::Zero, 60, 60, 0, 0, 1); Start-Sleep -Seconds 3
    Shoot 'widgets-page-en-dark'
    [void][Desk]::PostMessageW($main, 0x10, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Seconds 3
    Check 'closing the window leaves the widgets and the app' (-not $script:app.HasExited -and (Widgets).Count -eq $script:count -and -not [Desk]::IsWindowVisible($main)) "ended: $($script:app.HasExited), widgets: $((Widgets).Count), window: $([Desk]::IsWindowVisible($main))"
    Shoot 'window-closed-en-dark'
    if (-not $script:app.HasExited) {
      [void][Desk]::PostMessageW((Hub), 0x8002, [IntPtr]::Zero, [IntPtr]0x400)
      Check 'the tray icon brings the window back' (Wait-For { [Desk]::IsWindowVisible($main) } 10)
    }
  }
  Part 'without widgets' {
    Set-Content $script:board '{"Widgets":[]}'
    $quiet = Launch @{} @('--widgets')
    Check 'started for widgets that are not there, it ends' ($quiet.WaitForExit(20000))
    $script:app = Launch @{} @()
    [void](Wait-For { (Main-Windows).Count -gt 0 } 60); Start-Sleep -Seconds 4
    Check 'there is no tray icon without widgets' (-not (Hub) -or -not [Desk]::TrayIcon((Hub), 1))
    [void][Desk]::PostMessageW((Main-Window), 0x10, [IntPtr]::Zero, [IntPtr]::Zero)
    Check 'closing the window ends the app, as before' ($script:app.WaitForExit(20000))
  }
  foreach ($one in @(@('ar', 'dark', 'widgets', '', ''), @('en', 'light', 'widgets', '', ''), @('ar', 'light', 'widgets', '', ''), @('en', 'dark', 'widgets', '', '1'), @('ar', 'dark', 'widgets', '', '1'),
      @('en', 'dark', 'settings', 'widgets-settings', ''), @('ar', 'dark', 'settings', 'widgets-settings', ''), @('en', 'light', 'settings', 'widgets-settings', ''))) {
    $lang, $theme, $tab, $scene, $end = $one
    Part "the $tab page, $lang $theme$(if ($end) { ', its end' })" {
      Wallpaper $theme
      Start-Studio @{ AUN_LANG = $lang; AUN_THEME = $theme; AUN_TAB = $tab; AUN_SCENE = $scene; AUN_PAGE_END = $end; AUN_WINDOW_SIZE = '1560x1240' } 'medium' @()
      [void](Wait-For { (Main-Windows).Count -gt 0 } 60)
      [void](Wait-Widgets -figures)
      [void][Desk]::SetWindowPos((Main-Window), [IntPtr]::Zero, 60, 60, 0, 0, 1)
      if ($tab -eq 'settings') {
        # The scene scrolls to the card five seconds in
        Start-Sleep -Seconds 6
        $radios = Control 'SettingsWidgetPace'
        $items = @($radios.FindAll('Descendants', [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::RadioButton)))
        $on = @($items | Where-Object { $_.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected })
        Check "Settings has the six choices, near real time first and every 15 minutes chosen, $lang" ($items.Count -eq 6 -and $on.Count -eq 1 -and $on[0].Current.Name -eq $items[2].Current.Name) (($items | ForEach-Object { $_.Current.Name }) -join ' | ')
        Shoot "settings-$lang-$theme"
        $items[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        Start-Sleep -Seconds 2
        Shoot "settings-near-real-time-$lang-$theme"
        (Control 'SettingsOpenWidgets').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $box = Control 'WidgetPace'
        $shown = $box.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
        Check "the Widgets page shows what Settings chose, $lang" ($shown.Count -eq 1 -and $shown[0].Current.Name -eq $items[0].Current.Name) "$($shown | ForEach-Object { $_.Current.Name })"
        Start-Sleep -Seconds 2
        Shoot "widgets-page-near-real-time-$lang-$theme"
      } else {
        Start-Sleep -Seconds 3
        Shoot "widgets-page$(if ($end) { '-end' })-$lang-$theme"
      }
    }
  }

  # ---- Arabic's menu ----
  Part 'the menu in Arabic' {
    Wallpaper 'dark'
    Start-Studio @{ AUN_LANG = 'ar' } 'medium'
    [void](Wait-Widgets -figures)
    $r = Box (Named 'المشاهدات')
    [Desk]::Move($r.Left + 240, $r.Top + 122); Start-Sleep -Milliseconds 500
    [Desk]::Right($r.Left + 240, $r.Top + 122); Start-Sleep -Seconds 1
    Shoot 'menu-ar-dark'
  }

  # ---- Locked, with clicks going through; on top ----
  Part 'locked, and on top' {
    Start-Studio @{} 'medium' @('--widgets') ',"Locked":true,"ClickThrough":true'
    [void](Wait-Widgets -figures)
    $r = Box (Named 'Views')
    $under = [Desk]::At($r.Left + 200, $r.Top + 120)
    Check 'locked with click-through, a click reaches the desktop' ((Widgets) -notcontains $under) ([Desk]::Class($under))
    Stop-App
    Start-Studio @{} 'medium' @('--widgets') ',"OnTop":true'
    [void](Wait-Widgets)
    Check 'Keep on top puts them over the other windows' (@(Widgets | Where-Object { [Desk]::GetWindowLongW($_, -20) -band 8 }).Count -eq $script:count)
  }
 }

  # ---- Scaling, changed while they are on the desktop ----
 if ($Part -eq 'scaling') {
  # ---- More than a small screen has room for ----
  Part 'many widgets on a small screen' {
    Wallpaper 'dark'
    $boards.many = ('demo-c1', 'demo-c4', 'demo-c5' | ForEach-Object { $c = $_; 'Channel:Medium', 'Views:Medium', 'Latest:Medium', 'Top:Medium', 'Audience:Medium', 'Subscribers:Small', 'WatchTime:Small', 'Live:Small' | ForEach-Object { "${_}:$c" } }) -join ','
    Start-Studio @{ AUN_DEMO_WIDGET_CHANNELS = '1'; AUN_TAB = 'widgets'; AUN_WINDOW_SIZE = '1500x980' } 'many' @()
    [void](Wait-For { (Widgets).Count -gt 0 -and (Main-Windows).Count -gt 0 } 60); Start-Sleep -Seconds 6
    $clashes = @(Clashes); $shown = (Widgets).Count
    Check "at $($screen -join 'x') those with a place do not lie over each other" ($shown -ge 9 -and $clashes.Count -eq 0) "$shown of $script:count $($clashes -join '; ')"
    Check "the desktop's icons are not covered" (@(Widgets | Where-Object { (Panel $_).Left -lt 80 }).Count -eq 0)
    Check 'the others stay in the list' (@(Saved).Count -eq $script:count) "$(@(Saved).Count)"
    Check 'and are said to wait for room' (Says 'No room for it on the desktop. It shows when there is.')
    Shoot 'many-page-en-dark'
    [void][Desk]::PostMessageW((Main-Window), 0x10, [IntPtr]::Zero, [IntPtr]::Zero); Start-Sleep -Seconds 2
    Shoot 'many-en-dark'
  }
  Part 'scaling' {
    Wallpaper 'dark'
    # One medium above the other: what fits a 1920 x 1080 screen at 200%
    $boards.scaling = 'Channel:Medium,Views:Medium,Subscribers:Small'
    Start-Studio @{} 'scaling'
    [void](Wait-Widgets -figures)
    $first = (Widgets | ForEach-Object { $r = Box $_; "$($r.Left),$($r.Top)" } | Sort-Object) -join '; '
    foreach ($percent in 125, 150, 175, 200) {
      $error1 = [Desk]::Scale($percent)
      if ($error1 -ne 0) { Note "SKIP  scaling to $percent% is not possible on this runner (answer $error1)"; continue }
      Start-Sleep -Seconds 4
      $boxes = Widgets | ForEach-Object { Box $_ }
      $views = Box (Named 'Views')
      # The panel is 464 wide, and its shadow is around it
      $wide = ($views.Right - $views.Left) / ($percent / 100)
      Check "at $percent% they grow with it and stay on the screen" ($wide -ge 464 -and $wide -le 560 -and @($boxes | Where-Object { $_.Right -gt $screen[0] + 60 -or $_.Left -lt -60 -or $_.Bottom -gt $screen[1] + 60 }).Count -eq 0) (($boxes | ForEach-Object { "$($_.Left),$($_.Top) $($_.Right - $_.Left)x$($_.Bottom - $_.Top)" }) -join '; ')
      Shoot "scaling-$percent-en-dark"
    }
    if ([Desk]::Scale(100) -eq 0) {
      Start-Sleep -Seconds 4
      $after = (Widgets | ForEach-Object { $r = Box $_; "$($r.Left),$($r.Top)" } | Sort-Object) -join '; '
      Check 'back at 100% each is where it was' ($after -eq $first) "$first, then $after"
    }
  }
 }
} finally {
  Stop-App
  # A demo run keeps its log in a folder of its own under Temp; a crash is written to the app's own folder
  $crash = Join-Path $env:LOCALAPPDATA 'AlUmmahNowStudio\logs\crash.log'
  if (Test-Path $crash) { Copy-Item $crash $Out }
  $runs = @(Get-ChildItem ([IO.Path]::GetTempPath()) -Directory -Filter 'aun-studio-*' | ForEach-Object { Join-Path $_.FullName 'logs\studio.log' } | Where-Object { Test-Path $_ })
  $runs | ForEach-Object { Get-Content $_ } | Set-Content (Join-Path $Out 'studio.log')
}
Check 'Studio did not crash' (-not (Test-Path (Join-Path $Out 'crash.log')))
$bad = @(Select-String -Path (Join-Path $Out 'studio.log') -CaseSensitive -Pattern '(WARNING|ERROR) (\[widgets\]|\[task\].*widgets)')
Check 'the widgets logged no error' ($runs.Count -gt 0 -and $bad.Count -eq 0) "$($runs.Count) logs$(if ($bad.Count) { ': ' + $bad[0].Line })"
Note "$($script:failed) checks failed"
if ($script:failed) { exit 1 }

# One owner-review screenshot of the Studio window only (no desktop, taskbar or other windows):
# demo data without the demo notice (AUN_STORE_SHOT=1), a forced Light/Dark theme and window size.
# Studio signals ready once its page, scene, popups and decoded images settle; fails fast if readiness or exit stalls.
# Usage: windows-studio-shot.ps1 <exe> <lang> <light|dark> <WIDTHxHEIGHT> <scene> <name> <out folder> [tab] [demo: 1|0 (signed out)]
param([string]$Exe, [string]$Lang, [string]$Theme, [string]$Size, [string]$Scene, [string]$Name, [string]$Out, [string]$Tab = "uploads", [string]$Demo = "1")
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing
if (-not ("AunShot.Win" -as [type])) {
  Add-Type -Namespace AunShot -Name Win -MemberDefinition @"
[DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
[DllImport("user32.dll")] public static extern int GetSystemMetrics(int index);
[DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint count, INPUT[] input, int size);
[StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int X, Y; public uint Data, Flags, Time; public IntPtr Extra; }
[StructLayout(LayoutKind.Sequential)] public struct INPUT { public uint Type; public MOUSEINPUT Mouse; }
// A real pointer move: Studio gets no input from SetCursorPos on the runner
public static bool MoveTo(int x, int y) {
  var i = new INPUT[1];
  i[0].Mouse.X = (int)Math.Round(x * 65535.0 / (GetSystemMetrics(0) - 1));
  i[0].Mouse.Y = (int)Math.Round(y * 65535.0 / (GetSystemMetrics(1) - 1));
  i[0].Mouse.Flags = 0x8001;
  return SendInput(1, i, Marshal.SizeOf(typeof(INPUT))) == 1;
}
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
[DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
[StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
"@
}

$processName = [IO.Path]::GetFileNameWithoutExtension($Exe)
foreach ($stale in @(Get-Process -Name $processName -ErrorAction SilentlyContinue)) {
  try {
    Stop-Process -InputObject $stale -Force -ErrorAction SilentlyContinue
    Wait-Process -InputObject $stale -Timeout 2 -ErrorAction SilentlyContinue
  } finally {
    $stale.Dispose()
  }
}

$maxReadySeconds = if ($Scene -in "diagnostics", "highcontrastswitch", "editor", "editor-titles", "preencode") { 15 } else { 10 }
$resultFile = Join-Path $Out "$Name.txt"
$end = "$resultFile.end"
$placed = "$end.placed"
$pngFile = Join-Path $Out "$Name.png"

foreach ($f in $resultFile, "$resultFile.pending", "$resultFile.crash.txt", "$resultFile.hang.txt", $end, $placed, $pngFile) {
  if (Test-Path -LiteralPath $f) { Remove-Item -LiteralPath $f -Force }
}

$env:AUN_LANG = $Lang
$env:AUN_TAB = $Tab
$env:AUN_AUTOMATION = $(if ($Demo -eq "1") { "shell" } else { "" })
$env:AUN_DEMO = $Demo
$env:AUN_STORE_SHOT = "1"
$env:AUN_THEME = $Theme
$env:AUN_WINDOW_SIZE = $Size
$env:AUN_SCENE = $Scene
$env:AUN_EXIT_AFTER = "$maxReadySeconds"
$env:AUN_RESULT = $resultFile
$env:AUN_END_FILE = $end

if ($Scene -eq "highcontrastswitch") {
  & "$PSScriptRoot/high-contrast.ps1" load
}

function Focus-Window([IntPtr]$hwnd, [int]$procId) {
  if ([AunShot.Win]::GetForegroundWindow() -eq $hwnd) { return }
  if (-not [AunShot.Win]::SetForegroundWindow($hwnd)) {
    (New-Object -ComObject WScript.Shell).AppActivate($procId) | Out-Null
  }
}

function Invoke-HoverScene([IntPtr]$hwnd) {
  $bounds = New-Object AunShot.Win+RECT
  [AunShot.Win]::DwmGetWindowAttribute($hwnd, 9, [ref]$bounds, 16) | Out-Null
  if ($Scene -eq "searchhover") {
    $cx = [int](($bounds.Left + $bounds.Right) / 2)
    foreach ($d in 200, 60, 4, 0) {
      if (-not [AunShot.Win]::MoveTo($cx - 20, $bounds.Top + 24 + $d)) { throw "the pointer cannot be moved" }
      Start-Sleep -Milliseconds 80
    }
  } elseif ($Scene -eq "cardhover") {
    $cx = if ($Lang -eq "ar") { $bounds.Right - 420 } else { $bounds.Left + 420 }
    foreach ($d in 200, 60, 4, 0) {
      if (-not [AunShot.Win]::MoveTo($cx, $bounds.Top + 275 + $d)) { throw "the pointer cannot be moved" }
      Start-Sleep -Milliseconds 80
    }
  }
}

$totalSw = [Diagnostics.Stopwatch]::StartNew()
$p = $null
$r = New-Object AunShot.Win+RECT
$diagnosticsError = $null

try {
  $p = Start-Process -FilePath $Exe -PassThru
  $openSw = [Diagnostics.Stopwatch]::StartNew()
  $h = [IntPtr]::Zero
  while ($openSw.Elapsed.TotalSeconds -lt 12) {
    if ($p.HasExited) { throw "FAST-FAIL: Studio exited before opening a window for $Name (exit=$($p.ExitCode))" }
    $p.Refresh()
    $h = $p.MainWindowHandle
    if ($h -ne [IntPtr]::Zero) { break }
    Start-Sleep -Milliseconds 100
  }
  if ($h -eq [IntPtr]::Zero) {
    throw "FAST-FAIL: Studio did not open a window within 12s for $Name"
  }

  [AunShot.Win]::ShowWindow($h, 9) | Out-Null                                            # SW_RESTORE
  [AunShot.Win]::SetWindowPos($h, [IntPtr]::new(-1), 0, 0, 0, 0, 0x0001) | Out-Null     # topmost, keep size (SWP_NOSIZE)
  Focus-Window $h $p.Id

  # Scene "highcontrastswitch": let Studio paint in normal theme first, then switch High Contrast on while running.
  if ($Scene -eq "highcontrastswitch") {
    Start-Sleep -Milliseconds 500
    & "$PSScriptRoot/high-contrast.ps1" on | Tee-Object (Join-Path $Out "high-contrast.txt") | Out-Host
  }

  Set-Content -LiteralPath $placed -Value ""
  $readySw = [Diagnostics.Stopwatch]::StartNew()
  $nextHoverMs = 200

  while (-not (Test-Path -LiteralPath $resultFile)) {
    if ($p.HasExited) {
      throw "FAST-FAIL: Studio exited before writing validation result for $Name (exit=$($p.ExitCode))"
    }
    if ($Scene -in "searchhover", "cardhover" -and $readySw.ElapsedMilliseconds -ge $nextHoverMs) {
      Focus-Window $h $p.Id
      Invoke-HoverScene $h
      $nextHoverMs = $readySw.ElapsedMilliseconds + 1200
    } elseif ($Scene -eq "searchfocus" -and $readySw.ElapsedMilliseconds -ge $nextHoverMs) {
      Focus-Window $h $p.Id
      $nextHoverMs = $readySw.ElapsedMilliseconds + 500
    }
    if ($readySw.Elapsed.TotalSeconds -ge ($maxReadySeconds + 3)) {
      throw "FAST-FAIL: Frame $Name waited $([math]::Round($readySw.Elapsed.TotalSeconds, 2))s for ready signal (limit ${maxReadySeconds}s)"
    }
    Start-Sleep -Milliseconds 80
  }
  $readyElapsed = $readySw.Elapsed.TotalSeconds

  Focus-Window $h $p.Id
  if ([AunShot.Win]::DwmGetWindowAttribute($h, 9, [ref]$r, 16) -ne 0) {
    throw "Could not measure DWM frame bounds for $Name"
  }
  # Without the frame's one-pixel border: it is translucent, and the desktop showed through it.
  $r.Left += 1; $r.Top += 1; $r.Right -= 1; $r.Bottom -= 1
  $w = $r.Right - $r.Left; $hgt = $r.Bottom - $r.Top
  $bmp = New-Object System.Drawing.Bitmap $w, $hgt
  try {
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
      $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size $w, $hgt))
      $bmp.Save($pngFile, [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
      $g.Dispose()
    }
  } finally {
    $bmp.Dispose()
  }

  if ($Scene -eq "diagnostics") {
    try {
      & "$PSScriptRoot/windows-assert-diagnostics.ps1" $h $Lang -Studio
    } catch { $diagnosticsError = $_ }
  }

  Set-Content -LiteralPath $end -Value ""
  $exitSw = [Diagnostics.Stopwatch]::StartNew()
  if (-not $p.WaitForExit(5000)) {
    $p.Kill()
    "EXIT HANG" | Add-Content "$resultFile.hang.txt"
    throw "FAST-FAIL: Studio hung on exit (>5s after capture) for $Name"
  }
  $exitElapsed = $exitSw.Elapsed.TotalSeconds

  $printed = & "$PSScriptRoot/windows-result.ps1" $resultFile
  $printed | Out-Host
  Write-Host ("[shot {0:N2}s: ready={1:N2}s exit={2:N2}s] {3}" -f $totalSw.Elapsed.TotalSeconds, $readyElapsed, $exitElapsed, $Name)

  if ("$printed" -match "\btimedOut=True\b" -or "$printed" -match "\bsettled=False\b" -or $readyElapsed -ge $maxReadySeconds) {
    throw "FAST-FAIL: Frame $Name waited $([math]::Round($readyElapsed, 2))s to settle (limit ${maxReadySeconds}s): $printed"
  }
  if ($diagnosticsError) { throw $diagnosticsError }
} finally {
  if ($null -ne $p) {
    if (-not $p.HasExited) {
      try { $p.Kill() } catch {}
    }
    $p.Dispose()
  }
  foreach ($cleanupFile in $end, $placed) {
    if (Test-Path -LiteralPath $cleanupFile) { Remove-Item -LiteralPath $cleanupFile -Force -ErrorAction SilentlyContinue }
  }
  $env:AUN_END_FILE = ""
  if ($Scene -in "searchhover", "cardhover" -and $r.Right -gt 0) {
    [AunShot.Win]::MoveTo($r.Right + 200, $r.Bottom - 60) | Out-Null
  }
}

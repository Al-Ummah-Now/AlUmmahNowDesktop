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
if (-not ("AunShot.Pixels" -as [type])) {
  Add-Type -Namespace AunShot -Name Pixels -MemberDefinition @"
// Of every second pixel from row 'top' down (32-bit BGRA), the share that differs from the first one:
// 0 when only the window's background is on screen and Studio's content has not been presented yet.
public static double DrawnShare(byte[] bgra, int stride, int width, int height, int top) {
  if (height <= top || width < 1) return 0;
  int first = top * stride;
  int b = bgra[first], g = bgra[first + 1], r = bgra[first + 2];
  long drawn = 0, all = 0;
  for (int y = top; y < height; y += 2) {
    int row = y * stride;
    for (int x = 0; x < width; x += 2) {
      int i = row + x * 4;
      if (Math.Abs(bgra[i] - b) + Math.Abs(bgra[i + 1] - g) + Math.Abs(bgra[i + 2] - r) > 24) drawn++;
      all++;
    }
  }
  return (double)drawn / all;
}
// Of every second pixel from row 'top' down, the share that differs between two copies of the window.
public static double ChangedShare(byte[] before, byte[] after, int stride, int width, int height, int top) {
  if (height <= top || width < 1 || before.Length != after.Length) return 1;
  long changed = 0, all = 0;
  for (int y = top; y < height; y += 2) {
    int row = y * stride;
    for (int x = 0; x < width; x += 2) {
      int i = row + x * 4;
      if (Math.Abs(before[i] - after[i]) + Math.Abs(before[i + 1] - after[i + 1]) + Math.Abs(before[i + 2] - after[i + 2]) > 24) changed++;
      all++;
    }
  }
  return (double)changed / all;
}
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

$maxReadySeconds = if ($Scene -in "diagnostics", "highcontrastswitch", "editor", "editor-titles", "editor-save-failed", "preencode") { 15 } else { 10 }
$resultFile = Join-Path $Out "$Name.txt"
$end = "$resultFile.end"
# Studio writes each step of its end here, so an exit that is late says where it was
$exitTrail = "$resultFile.exit.txt"
$placed = "$end.placed"
$pngFile = Join-Path $Out "$Name.png"

foreach ($f in $resultFile, "$resultFile.pending", "$resultFile.crash.txt", "$resultFile.hang.txt", $exitTrail, $end, $placed, $pngFile) {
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
  # Studio's ready signal says its tree is laid out, not that the compositor has put that frame on screen: copied at
  # once, a frame could be the bare window (its background and caption buttons), a picture not yet painted or a switch
  # still sliding. Copy until the content is there and the window holds still: three copies 150 ms apart that differ
  # in under 0.5% of their pixels (a placeholder becoming its picture is about 2%; a busy ring is well under). A window
  # that never holds still within 8 s fails the shot, so no half-drawn frame is kept.
  $presentSw = [Diagnostics.Stopwatch]::StartNew()
  $drawn = 0.0
  $changed = 1.0
  $still = 0
  $previous = $null
  $presented = $false
  $held = $false
  while ($true) {
    $bmp = New-Object System.Drawing.Bitmap $w, $hgt
    try {
      $g = [System.Drawing.Graphics]::FromImage($bmp)
      try {
        $g.CopyFromScreen($r.Left, $r.Top, 0, 0, (New-Object System.Drawing.Size $w, $hgt))
      } finally {
        $g.Dispose()
      }
      $bits = $bmp.LockBits((New-Object System.Drawing.Rectangle 0, 0, $w, $hgt), [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
      try {
        $bytes = New-Object byte[] ($bits.Stride * $hgt)
        [Runtime.InteropServices.Marshal]::Copy($bits.Scan0, $bytes, 0, $bytes.Length)
        # Below the 48-pixel title bar, whose caption buttons are drawn even when the content is not.
        $drawn = [AunShot.Pixels]::DrawnShare($bytes, $bits.Stride, $w, $hgt, 48)
        $stride = $bits.Stride
      } finally {
        $bmp.UnlockBits($bits)
      }
      # A presented page draws far more than this (the sparsest review frame draws about 7% of its pixels).
      $presented = $drawn -ge 0.01
      if ($presented) {
        if ($null -ne $previous) {
          $changed = [AunShot.Pixels]::ChangedShare($previous, $bytes, $stride, $w, $hgt, 48)
          $still = if ($changed -lt 0.005) { $still + 1 } else { 0 }
        }
        $previous = $bytes
        $held = $still -ge 2
      } else {
        $still = 0
        $previous = $null
      }
      if ($held) {
        $bmp.Save($pngFile, [System.Drawing.Imaging.ImageFormat]::Png)
        break
      }
      if ($presentSw.Elapsed.TotalSeconds -ge 8) {
        # Kept for the log's reader; the shot fails below.
        $bmp.Save($pngFile, [System.Drawing.Imaging.ImageFormat]::Png)
        break
      }
    } finally {
      $bmp.Dispose()
    }
    if ($p.HasExited) { throw "FAST-FAIL: Studio exited before its content was on screen for $Name (exit=$($p.ExitCode))" }
    Start-Sleep -Milliseconds 150
  }
  $presentElapsed = $presentSw.Elapsed.TotalSeconds
  if (-not $presented) {
    throw "FAST-FAIL: Frame $Name is blank on screen $([math]::Round($presentElapsed, 2))s after Studio was ready (drawn=$([math]::Round($drawn, 4)))"
  }
  if (-not $held) {
    throw "FAST-FAIL: Frame $Name never held still on screen in $([math]::Round($presentElapsed, 2))s after Studio was ready (last change=$([math]::Round($changed, 4)))"
  }

  if ($Scene -eq "diagnostics") {
    try {
      & "$PSScriptRoot/windows-assert-diagnostics.ps1" $h $Lang -Studio
    } catch { $diagnosticsError = $_ }
  }

  Set-Content -LiteralPath $end -Value ""
  $exitSw = [Diagnostics.Stopwatch]::StartNew()
  if (-not $p.WaitForExit(5000)) {
    # Still a failure. First what held it: whether the app's own end (at most 22 s) got there, where its trail stopped,
    # and what its threads were doing
    $endedLate = $p.WaitForExit(20000)
    $threads = ""
    if (-not $endedLate) {
      $p.Refresh()
      $threads = ($p.Threads | ForEach-Object { "$($_.Id):$($_.ThreadState)$(if ($_.ThreadState -eq 'Wait') { '/' + $_.WaitReason })" }) -join " "
      $p.Kill()
    }
    $trail = if (Test-Path -LiteralPath $exitTrail) { (Get-Content -LiteralPath $exitTrail) -join "`n" } else { "(no trail)" }
    $hang = "EXIT HANG after=$([math]::Round($exitSw.Elapsed.TotalSeconds, 2))s endedByItself=$endedLate`n$trail$(if ($threads) { "`nthreads: $threads" })"
    $hang | Add-Content "$resultFile.hang.txt"
    Write-Host $hang
    throw "FAST-FAIL: Studio hung on exit (>5s after capture) for $Name"
  }
  $exitElapsed = $exitSw.Elapsed.TotalSeconds
  # Usually about 0.2 s: one that is slow but in time shows its trail, before it is ever late
  if ($exitElapsed -ge 1.5 -and (Test-Path -LiteralPath $exitTrail)) {
    Write-Host "SLOW EXIT ${exitElapsed}s for ${Name}:`n$((Get-Content -LiteralPath $exitTrail) -join "`n")"
  }

  $printed = & "$PSScriptRoot/windows-result.ps1" $resultFile
  $printed | Out-Host
  Write-Host ("[shot {0:N2}s: ready={1:N2}s presented={2:N2}s exit={3:N2}s] {4}" -f $totalSw.Elapsed.TotalSeconds, $readyElapsed, $presentElapsed, $exitElapsed, $Name)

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
  foreach ($cleanupFile in $end, $placed, $exitTrail) {
    if (Test-Path -LiteralPath $cleanupFile) { Remove-Item -LiteralPath $cleanupFile -Force -ErrorAction SilentlyContinue }
  }
  $env:AUN_END_FILE = ""
  if ($Scene -in "searchhover", "cardhover" -and $r.Right -gt 0) {
    [AunShot.Win]::MoveTo($r.Right + 200, $r.Bottom - 60) | Out-Null
  }
}

# Runs one viewer scenario on a CI desktop session and captures the screen.
param([string]$Exe, [string]$Lang, [string]$Theme, [string]$Automation, [string]$Name, [string]$Out, [int]$ShotAfter = 20, [int]$ExitAfter = 26, [string]$Contrast = "", [switch]$CropWindow, [switch]$WaitForPlayback)
Add-Type -AssemblyName System.Drawing, System.Windows.Forms
if ($CropWindow -and -not ("AunViewerShot.Win" -as [type])) {
  Add-Type -Namespace AunViewerShot -Name Win -MemberDefinition @"
[DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
[StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
"@
}
$env:AUN_LANG = $Lang; $env:AUN_THEME = $Theme; $env:AUN_AUTOMATION = $Automation; $env:AUN_EXIT_AFTER = "$ExitAfter"
$env:AUN_RESULT = Join-Path $Out "$Name.txt"
$env:AUN_EXPECT_HIGH_CONTRAST = $(if ($Contrast) { "1" } else { "" })
# High contrast can take time to apply. Diagnostics also needs the process alive through its UI Automation check.
$diagnostics = $Automation -eq "diagnostics"
$waitForCapture = $diagnostics -or ($Contrast -eq "switch") -or $WaitForPlayback
$end = "$env:AUN_RESULT.end"
$ready = "$end.ready"
$env:AUN_END_FILE = $(if ($waitForCapture) { $end } else { "" })
if ($waitForCapture -and (Test-Path -LiteralPath $end)) { Remove-Item -LiteralPath $end }
if ($WaitForPlayback -and (Test-Path -LiteralPath $ready)) { Remove-Item -LiteralPath $ready }
if ($Contrast -eq "switch") {
  & "$PSScriptRoot/high-contrast.ps1" load
}
$p = Start-Process -FilePath $Exe -PassThru
if ($Contrast -eq "switch") {
  Start-Sleep -Seconds ($ShotAfter - 11)
  & "$PSScriptRoot/high-contrast.ps1" on | Tee-Object (Join-Path $Out "high-contrast-switch.txt") | Out-Host
  Start-Sleep -Seconds 3
} else { Start-Sleep -Seconds $ShotAfter }
$captureError = $null
try {
  if ($WaitForPlayback) {
    # The first local clip on a cold runner can take longer than the scheduled shot.
    # Keep this deadline inside the app's 60-second wait for capture.
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-Path -LiteralPath $ready) -and -not $p.HasExited -and $timer.Elapsed.TotalSeconds -lt 45) {
      Start-Sleep -Milliseconds 200
    }
    if (-not (Test-Path -LiteralPath $ready)) { $captureError = "Viewer did not show the waiting update during live playback for $Name" }
  }

  if ($diagnostics) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
      $p.Refresh()
      if ($p.HasExited) { throw "Viewer process $($p.Id) exited before capturing $Name" }
      $hwnd = $p.MainWindowHandle
      if ($hwnd -ne [IntPtr]::Zero) { break }
      Start-Sleep -Milliseconds 200
    } while ($timer.Elapsed.TotalSeconds -lt 15)
    if ($hwnd -eq [IntPtr]::Zero) { throw "No Viewer window owned by process $($p.Id) for $Name" }
  }

  $captureRect = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  if ($CropWindow) {
    $p.Refresh()
    $cropHwnd = $p.MainWindowHandle
    if ($cropHwnd -ne [IntPtr]::Zero) {
      $r = New-Object AunViewerShot.Win+RECT
      if ([AunViewerShot.Win]::DwmGetWindowAttribute($cropHwnd, 9, [ref]$r, 16) -eq 0 -and ($r.Right - $r.Left) -gt 200 -and ($r.Bottom - $r.Top) -gt 200) {
        $wa = [System.Windows.Forms.Screen]::PrimaryScreen.WorkingArea
        $left = [Math]::Max($r.Left, $wa.Left)
        $top = [Math]::Max($r.Top, $wa.Top)
        $right = [Math]::Min($r.Right, $wa.Right)
        $bottom = [Math]::Min($r.Bottom, $wa.Bottom)
        if ($right -gt $left -and $bottom -gt $top) {
          $captureRect = New-Object System.Drawing.Rectangle $left, $top, ($right - $left), ($bottom - $top)
        }
      }
    }
  }
  $bmp = New-Object System.Drawing.Bitmap $captureRect.Width, $captureRect.Height
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  try {
    $g.CopyFromScreen($captureRect.Location, [System.Drawing.Point]::Empty, $captureRect.Size)
    $bmp.Save((Join-Path $Out "$Name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
  } finally {
    $g.Dispose()
    $bmp.Dispose()
  }
  if ($diagnostics) {
    & "$PSScriptRoot/windows-assert-diagnostics.ps1" -Handle $hwnd -Lang $Lang -ExpectedProcessId $p.Id
  }
} catch {
  $captureError = $_
} finally {
  if ($waitForCapture) { Set-Content -LiteralPath $end -Value "" }
}
if (-not $p.WaitForExit(25000)) { $p.Kill(); "EXIT HANG" | Add-Content "$env:AUN_RESULT.hang.txt" }
if ($waitForCapture) { Remove-Item -LiteralPath $end; $env:AUN_END_FILE = "" }
if ($WaitForPlayback -and (Test-Path -LiteralPath $ready)) { Remove-Item -LiteralPath $ready }
"exit=$($p.ExitCode)"
& "$PSScriptRoot/windows-result.ps1" $env:AUN_RESULT
if ($captureError) { throw $captureError }

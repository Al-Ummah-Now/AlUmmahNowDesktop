# Release builds carry no demo or automation hooks (DEMO_HOOKS, scripts/no-test-hooks.mjs), so an installed app cannot be scripted:
# this starts it as a person would, and passes when it is still running with a window after a while. Captures the screen.
param([string]$Exe, [string]$Name, [string]$Out)
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
$result = Join-Path $Out "$Name.txt"
$p = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 18
$b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
$bmp.Save((Join-Path $Out "$Name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
$running = -not $p.HasExited
$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$windows = @($root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond))
$pass = $running -and $windows.Count -gt 0
"LAUNCH $Name running=$running windows=$($windows.Count) RESULT $(if ($pass) { 'PASS' } else { 'FAIL' })" | Set-Content $result
Get-Content $result
if ($running) {
  [void]$p.CloseMainWindow()
  if (-not $p.WaitForExit(15000)) { $p.Kill(); $p.WaitForExit() }
}

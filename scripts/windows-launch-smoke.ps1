# Release builds carry no demo or automation hooks (DEMO_HOOKS, scripts/no-test-hooks.mjs), so a packaged app cannot be scripted:
# this starts it as a person would (from its own folder, like a Start-menu shortcut), and passes when it is still running with a
# window after a while. Captures the screen; on a failure prints the exit code, the Application event log and the app's logs.
param([string]$Exe, [string]$Name, [string]$Out, [int]$Seconds = 20)
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
$result = Join-Path $Out "$Name.txt"
$since = Get-Date
$p = Start-Process -FilePath $Exe -WorkingDirectory (Split-Path $Exe) -PassThru
$root = [System.Windows.Automation.AutomationElement]::RootElement
$cond = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $p.Id)
$windows = 0
for ($i = 0; $i -lt $Seconds; $i++) {
  Start-Sleep -Seconds 1
  if ($p.HasExited) { break }
  $windows = @($root.FindAll([System.Windows.Automation.TreeScope]::Children, $cond)).Count
}
$b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
$bmp.Save((Join-Path $Out "$Name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
$running = -not $p.HasExited
$exit = if ($running) { "none" } else { "0x{0:X8}" -f $p.ExitCode }
$pass = $running -and $windows -gt 0
"LAUNCH $Name running=$running windows=$windows exit=$exit screen=$($b.Width)x$($b.Height) RESULT $(if ($pass) { 'PASS' } else { 'FAIL' })" | Set-Content $result
Get-Content $result
if ($running) {
  [void]$p.CloseMainWindow()
  if (-not $p.WaitForExit(15000)) { $p.Kill(); $p.WaitForExit() }
}
if (-not $pass) {
  "--- Application event log"
  Get-WinEvent -FilterHashtable @{ LogName = "Application"; StartTime = $since } -ErrorAction SilentlyContinue |
    Where-Object { $_.ProviderName -in ".NET Runtime", "Application Error", "Windows Error Reporting", "SideBySide" } |
    ForEach-Object { "[$($_.TimeCreated)] $($_.ProviderName) $($_.Id)"; $_.Message } | Select-Object -First 80
  "--- logs and crash reports written since the start"
  Get-ChildItem -Recurse -File $env:LOCALAPPDATA, (Split-Path $Exe) -ErrorAction SilentlyContinue |
    Where-Object { $_.LastWriteTime -ge $since -and ($_.Extension -eq ".log" -or $_.Name -like "*crash*") -and $_.FullName -notmatch '\\(Packages|Microsoft|Temp)\\' } |
    ForEach-Object { "--- $($_.FullName)"; Get-Content $_.FullName -Tail 60 }
}

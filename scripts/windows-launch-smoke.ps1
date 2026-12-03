# Release builds carry no demo or automation hooks (DEMO_HOOKS, scripts/no-test-hooks.mjs), so a packaged app cannot be scripted:
# this starts it as a person would (from its own folder, like a Start-menu shortcut), and passes when it is still running with a
# window after a while. Captures the screen; on a failure prints the exit code, the Application event log and the app's logs.
param([string]$Exe, [string]$Name, [string]$Out, [int]$Seconds = 20)
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
function Test-Launch([string]$Name) {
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
  if (-not $pass) { throw "$Name did not start" }
}

Test-Launch $Name
$isStudio = (Split-Path -Leaf $Exe) -eq "AlUmmahNowStudio.exe"
$data = if ($isStudio) { Join-Path $env:LOCALAPPDATA AlUmmahNowStudio } else { Join-Path $env:LOCALAPPDATA AlUmmahNow }
$log = Join-Path $data $(if ($isStudio) { "logs/studio.log" } else { "logs/viewer.log" })
New-Item -ItemType Directory -Force $data | Out-Null
$settings = Join-Path $data settings.json
$updates = Join-Path $data updates.json
$saved = @{}
foreach ($file in $settings, $updates) {
  if (Test-Path $file) { $saved[$file] = [IO.File]::ReadAllBytes($file) }
}
$previousZone = tzutil /g
if ($LASTEXITCODE -ne 0) { throw "could not read the runner time zone" }
try {
  '{"Language":"ar"}' | Set-Content $settings
  '{"Enabled":true,"LastChecked":"2026-01-15T12:00:00Z"}' | Set-Content $updates
  $logLines = @(Get-Content $log -ErrorAction SilentlyContinue).Count
  tzutil /s "Eastern Standard Time"
  if ($LASTEXITCODE -ne 0) { throw "could not set Eastern Standard Time" }
  Test-Launch "$Name-ar-eastern"
  $newLog = Get-Content $log | Select-Object -Skip $logLines
  $newLog | Set-Content (Join-Path $Out "$Name-ar-eastern-app.log")
  if ($newLog -match 'Could not format the last update check') { throw "the saved update check required fallback text" }
} finally {
  foreach ($file in $settings, $updates) {
    if ($saved.ContainsKey($file)) { [IO.File]::WriteAllBytes($file, $saved[$file]) }
    elseif (Test-Path $file) { Remove-Item $file }
  }
  tzutil /s $previousZone
  if ($LASTEXITCODE -ne 0) { throw "could not restore the runner time zone" }
}

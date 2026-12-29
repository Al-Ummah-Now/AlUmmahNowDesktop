# The sign-in screen's language switch, pressed as a person does: Studio starts again in the other language, laid out in
# its direction, and stays in it the next time it is opened. $Lang is the device's language, with nothing chosen yet.
param([string]$Exe, [string]$Lang, [string]$Out)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
$other = @{ en = "ar"; ar = "en" }[$Lang]
# What the switch says in each language: the other one, by its own name.
$says = @{ en = "العربية"; ar = "English" }
# No demo, no simulated uploads: those start with new data each time, and this is about a kept choice.
foreach ($n in "AUN_DEMO", "AUN_SIMULATE_UPLOADS", "AUN_EXIT_AFTER", "AUN_SCENE", "AUN_TAB", "AUN_RESULT", "AUN_THEME") { Remove-Item "env:$n" -ErrorAction SilentlyContinue }
$env:AUN_AUTOMATION = "language"; $env:AUN_LANG = $Lang

$process = [IO.Path]::GetFileNameWithoutExtension($Exe)
$automation = [System.Windows.Automation.AutomationElement]
$byId = New-Object System.Windows.Automation.PropertyCondition ($automation::AutomationIdProperty), "LanguageSwitch"

# The switch of a running Studio other than process $not, once it says $words. Its window comes with it.
function Wait-Switch([string]$words, [int]$not = 0) {
  $seen = "no window"
  $deadline = (Get-Date).AddSeconds(90)
  while ((Get-Date) -lt $deadline) {
    foreach ($p in @(Get-Process $process -ErrorAction SilentlyContinue | Where-Object Id -ne $not)) {
      $ofApp = New-Object System.Windows.Automation.PropertyCondition ($automation::ProcessIdProperty), $p.Id
      foreach ($w in $automation::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $ofApp)) {
        $button = $w.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $byId)
        if (-not $button) { continue }
        $seen = $button.Current.Name
        if ($seen -eq $words) { return @{ Id = $p.Id; Button = $button; Window = $w } }
      }
    }
    Start-Sleep -Milliseconds 500
  }
  throw "the switch does not say '$words' ($seen)"
}

# Top right in English, top left in Arabic.
function Assert-Side($found, [string]$lang) {
  Start-Sleep -Seconds 3
  $b = $found.Button.Current.BoundingRectangle; $w = $found.Window.Current.BoundingRectangle
  $right = ($b.X + $b.Width / 2) -gt ($w.X + $w.Width / 2)
  if ($right -ne ($lang -eq "en")) { throw "the $lang window is not laid out in its direction: switch $b in $w" }
}

function Save-Screen([string]$name) {
  $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
  [System.Drawing.Graphics]::FromImage($bmp).CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
  $bmp.Save((Join-Path $Out "$name.png"), [System.Drawing.Imaging.ImageFormat]::Png)
}

try {
  Start-Process -FilePath $Exe
  $first = Wait-Switch $says[$Lang]
  Assert-Side $first $Lang
  Save-Screen "windows-signin-switch-$Lang"
  $first.Button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()

  $second = Wait-Switch $says[$other] $first.Id
  Assert-Side $second $other
  Save-Screen "windows-signin-switch-$Lang.pressed"
  if (Get-Process -Id $first.Id -ErrorAction SilentlyContinue) { throw "the first Studio is still running" }

  # Closed and opened again: the choice is kept, whatever the device's language.
  Stop-Process -Id $second.Id -Force
  Wait-Process -Id $second.Id -Timeout 30 -ErrorAction SilentlyContinue
  Start-Process -FilePath $Exe
  Assert-Side (Wait-Switch $says[$other] $second.Id) $other
  "PASS: $Lang to $other, and still $other when opened again"
} catch {
  Save-Screen "windows-signin-switch-$Lang.failed"
  throw
} finally {
  Get-Process $process -ErrorAction SilentlyContinue | Stop-Process -Force
}

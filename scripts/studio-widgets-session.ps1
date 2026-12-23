# Runs studio-widgets-desktop.ps1 on a 2560 x 1440 desktop. A runner's own screen ends at 1920 x 1080, but Windows gives a remote session
# any size: this opens one from the runner to itself, for a user made for it with a password nobody sees, and runs the checks there.
# Only for a runner that is thrown away.
param([Parameter(Mandatory)][string]$Exe, [Parameter(Mandatory)][string]$Out, [Parameter(Mandatory)][string]$Renders, [int]$Width = 2560, [int]$Height = 1440)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'This changes the computer it runs on: only for a CI runner' }
$Exe = (Resolve-Path $Exe).Path
$Renders = (Resolve-Path $Renders).Path
$Out = (New-Item -ItemType Directory -Force $Out).FullName
$user = 'widgets'
$password = 'Aa1!' + [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(16))
Write-Output "::add-mask::$password"
New-LocalUser $user -Password (ConvertTo-SecureString $password -AsPlainText -Force) -PasswordNeverExpires | Out-Null
foreach ($group in 'Administrators', 'Remote Desktop Users') { Add-LocalGroupMember $group $user }
# Nothing opens by itself at the first sign-in
foreach ($one in @(
    @('HKLM:\SOFTWARE\Microsoft\ServerManager', 'DoNotOpenServerManagerAtLogon', 1),
    @('HKLM:\SOFTWARE\Policies\Microsoft\Windows\OOBE', 'DisablePrivacyExperience', 1),
    @('HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server', 'fDenyTSConnections', 0),
    # This computer's own certificate is not one the client knows
    @('HKCU:\Software\Microsoft\Terminal Server Client', 'AuthenticationLevelOverride', 0))) {
  if (-not (Test-Path $one[0])) { [void](New-Item $one[0] -Force) }
  Set-ItemProperty $one[0] $one[1] $one[2] -Type DWord
}
[void](New-Item 'HKLM:\SYSTEM\CurrentControlSet\Control\Network\NewNetworkWindowOff' -Force)
Start-Service TermService
cmdkey /generic:TERMSRV/127.0.0.2 /user:$user /pass:$password | Out-Null
Set-Content (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'Default.rdp') -Encoding unicode @"
screen mode id:i:1
smart sizing:i:1
session bpp:i:32
connection type:i:6
networkautodetect:i:0
bandwidthautodetect:i:0
disable wallpaper:i:0
allow font smoothing:i:1
allow desktop composition:i:1
disable themes:i:0
authentication level:i:0
redirectclipboard:i:0
redirectprinters:i:0
audiomode:i:2
"@
$client = Start-Process mstsc.exe "/v:127.0.0.2 /w:$Width /h:$Height" -PassThru
$account = (Get-LocalUser $user).SID.Value
$session = $null
$until = (Get-Date).AddMinutes(3)
while (-not $session -and (Get-Date) -lt $until) {
  Start-Sleep -Seconds 3
  $session = Get-CimInstance Win32_Process -Filter "Name = 'explorer.exe'" | Where-Object { (Invoke-CimMethod $_ -MethodName GetOwnerSid).Sid -eq $account } | Select-Object -First 1
}
if (-not $session) {
  # What stands in the way is on the runner's screen
  Add-Type -AssemblyName System.Drawing, System.Windows.Forms
  $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $picture = [System.Drawing.Bitmap]::new($bounds.Width, $bounds.Height)
  [System.Drawing.Graphics]::FromImage($picture).CopyFromScreen(0, 0, 0, 0, $picture.Size)
  $picture.Save((Join-Path $Out 'no-session.png'))
  query user
  throw "No $Width x $Height session opened"
}
Write-Output "The session is open: $($session.SessionId)"
Start-Sleep -Seconds 15

$log = Join-Path $Out 'session.log'; $done = Join-Path $env:RUNNER_TEMP 'session.done'
$inside = Join-Path $env:RUNNER_TEMP 'session.ps1'
Set-Content $inside @"
`$env:GITHUB_ACTIONS = 'true'; `$env:RUNNER_TEMP = '$env:RUNNER_TEMP'; `$env:DOTNET_ROOT = '$env:DOTNET_ROOT'
& '$PSScriptRoot\studio-widgets-desktop.ps1' -Exe '$Exe' -Out '$Out' -Renders '$Renders' -Width $Width -Height $Height *> '$log'
Set-Content '$done' `$(if (`$?) { `$LASTEXITCODE } else { 1 })
"@
$task = @{
  Action = New-ScheduledTaskAction -Execute (Get-Process -Id $PID).Path -Argument "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$inside`""
  Principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Highest
}
Register-ScheduledTask -TaskName studio-widgets-desktop @task | Out-Null
Start-ScheduledTask studio-widgets-desktop
$until = (Get-Date).AddMinutes(30)
while (-not (Test-Path $done) -and (Get-Date) -lt $until) { Start-Sleep -Seconds 3 }
Get-Content $log -ErrorAction SilentlyContinue
Stop-Process -Id $client.Id -Force -ErrorAction SilentlyContinue
if (-not (Test-Path $done)) { Write-Output '::error::The run in the session did not end'; logoff $session.SessionId; exit 1 }
logoff $session.SessionId
# Empty when the run ended without a code: it went well
$answer = "$(Get-Content $done -Raw)".Trim()
if ($answer -and $answer -ne '0') { exit 1 }
exit 0

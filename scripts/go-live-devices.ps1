# The go-live trial's devices on a Windows runner: two virtual cameras (tests/Studio.Trial.Camera) and the
# VB-Audio virtual cable, whose far end is a microphone. They keep running after this script.
$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
$folder = "C:\StudioTrialCamera"
if (-not (Get-WindowsFeature Server-Media-Foundation).Installed) { Install-WindowsFeature Server-Media-Foundation | Format-List }
[Environment]::OSVersion.VersionString
# What a person allows under Settings > Privacy
foreach ($device in "webcam", "microphone") {
  foreach ($root in "HKLM:", "HKCU:") {
    foreach ($key in "$root\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\$device",
                     "$root\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\$device\NonPackaged") {
      New-Item $key -Force | Out-Null
      Set-ItemProperty $key Value Allow
    }
  }
}
& "$PSScriptRoot/../tests/Studio.Trial.Camera/build.ps1" -Out $folder

# A driver file signed by VB-Audio; the runner is thrown away after the job
$zip = "$env:RUNNER_TEMP\cable.zip"
Invoke-WebRequest "https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack45.zip" -OutFile $zip
if ((Get-FileHash $zip).Hash -ne "b950e39f01af1d04ea623c8f6d8eb9b6ea5c477c637295fabf20631c85116bfb") { throw "The virtual cable is not the pinned one" }
Expand-Archive $zip "$env:RUNNER_TEMP\cable" -Force
Get-Service Audiosrv, AudioEndpointBuilder, FrameServer, FrameServerMonitor -ErrorAction Continue | Format-Table Name, Status, StartType
Set-Service Audiosrv -StartupType Automatic
Start-Service Audiosrv
Get-ChildItem "$env:RUNNER_TEMP\cable" -Filter *.cat | ForEach-Object {
  $signer = (Get-AuthenticodeSignature $_.FullName).SignerCertificate
  "{0}: {1}" -f $_.Name, $signer.Subject
  $store = [Security.Cryptography.X509Certificates.X509Store]::new("TrustedPublisher", "LocalMachine")
  $store.Open("ReadWrite"); $store.Add($signer); $store.Close()
}
Start-Process "$env:RUNNER_TEMP\cable\VBCABLE_Setup_x64.exe" "-i -h" -Wait
Get-PnpDevice -Class AudioEndpoint, MEDIA -ErrorAction Continue | Format-Table Status, FriendlyName
# Programs that outlive this step, with their own input held open
$info = [Diagnostics.ProcessStartInfo]::new("cmd.exe", "/c ping -n 3600 127.0.0.1 | `"$folder\TrialCamera.exe`" `"$folder\TrialCamera.dll`" > `"$folder\camera.txt`" 2>&1")
$info.UseShellExecute = $true; $info.WindowStyle = "Hidden"
[Diagnostics.Process]::Start($info) | Out-Null
$info = [Diagnostics.ProcessStartInfo]::new("cmd.exe", "/c ffplay -nodisp -loglevel error -f lavfi `"sine=frequency=440:sample_rate=48000,volume=4`" > `"$folder\tone.txt`" 2>&1")
$info.UseShellExecute = $true; $info.WindowStyle = "Hidden"
[Diagnostics.Process]::Start($info) | Out-Null
Start-Sleep 12
Get-Content "$folder\*.txt"
if (-not (Select-String "$folder\camera.txt" -Pattern "camera 2 ready" -Quiet)) { throw "The virtual camera did not start" }

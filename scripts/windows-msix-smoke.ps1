param([string]$Package, [string]$Exe, [string]$Out)
$ErrorActionPreference = "Stop"
$work = Join-Path $env:RUNNER_TEMP ("msix-smoke-" + [guid]::NewGuid())
$files = Join-Path $work unpacked
$testPackage = Join-Path $work smoke.msix
$kit = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\makeappx.exe" |
  Sort-Object FullName -Descending | Select-Object -First 1
$cert = $null
$installed = $null
New-Item -ItemType Directory $work | Out-Null
try {
  & $kit.FullName unpack /p $Package /d $files /o | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "could not unpack the smoke MSIX" }
  $reporter = Join-Path $files AlUmmahNowCrashReporter.exe
  $check = Start-Process $reporter -ArgumentList "--version" -Wait -PassThru -NoNewWindow
  if ($check.ExitCode -ne 0) { throw "the MSIX crash reporter did not start" }

  # Install a temporary copy with a runner-only signer. The release package is untouched.
  $manifest = Join-Path $files AppxManifest.xml
  [xml]$xml = Get-Content $manifest
  $id = $xml.Package.Identity.Name
  $publisher = "CN=AlUmmahNowSmoke"
  $xml.Package.Identity.Publisher = $publisher
  $xml.Save($manifest)
  $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $publisher -CertStoreLocation Cert:\CurrentUser\My
  $publicCert = Join-Path $work smoke.cer
  Export-Certificate -Cert $cert -FilePath $publicCert | Out-Null
  Import-Certificate -FilePath $publicCert -CertStoreLocation Cert:\LocalMachine\TrustedPeople | Out-Null
  & $kit.FullName pack /d $files /p $testPackage /o | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "could not repack the smoke MSIX" }
  & (Join-Path $kit.DirectoryName signtool.exe) sign /fd SHA256 /sha1 $cert.Thumbprint $testPackage | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "could not sign the smoke MSIX" }
  Add-AppxPackage -Path $testPackage
  $installed = Get-AppxPackage -Name $id
  if (-not $installed) { throw "could not find the installed smoke MSIX" }
  $appId = $xml.Package.Applications.Application.Id
  ./scripts/windows-launch-smoke.ps1 (Join-Path $installed.InstallLocation $Exe) msix $Out `
    -AppUserModelId "$($installed.PackageFamilyName)!$appId" -PackageFamilyName $installed.PackageFamilyName
} finally {
  if ($installed) { Remove-AppxPackage -Package $installed.PackageFullName }
  if ($cert) {
    Remove-Item "Cert:\LocalMachine\TrustedPeople\$($cert.Thumbprint)" -ErrorAction SilentlyContinue
    Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -ErrorAction SilentlyContinue
  }
  Remove-Item $work -Recurse -Force
}

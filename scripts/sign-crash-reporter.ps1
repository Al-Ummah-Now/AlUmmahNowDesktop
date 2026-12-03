param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference = "Stop"
if (-not $env:PFX -or -not $env:PFX_PASSWORD) { return }

$pfx = Join-Path $env:RUNNER_TEMP ("crash-reporter-" + [guid]::NewGuid() + ".pfx")
[IO.File]::WriteAllBytes($pfx, [Convert]::FromBase64String($env:PFX))
try {
  $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" |
    Sort-Object FullName -Descending | Select-Object -First 1
  & $tool.FullName sign /fd SHA256 /f $pfx /p $env:PFX_PASSWORD /tr http://timestamp.digicert.com /td SHA256 $Path
  if ($LASTEXITCODE -ne 0) { throw "crash reporter signing failed" }
  & $tool.FullName verify /pa $Path
  if ($LASTEXITCODE -ne 0) { throw "crash reporter signature verification failed" }
} finally {
  Remove-Item $pfx -Force
}

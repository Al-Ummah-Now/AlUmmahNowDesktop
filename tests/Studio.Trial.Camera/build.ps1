# Builds the trial's virtual camera with the runner's Visual Studio, where the camera service can read it.
param([string]$Out = "C:\StudioTrialCamera")
$ErrorActionPreference = "Stop"
$vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw "No Visual C++ tools on this runner" }
New-Item -ItemType Directory -Force $Out | Out-Null
$libs = "ole32.lib oleaut32.lib advapi32.lib mfplat.lib mf.lib mfuuid.lib mfsensorgroup.lib ksuser.lib strmiids.lib runtimeobject.lib"
$flags = "/nologo /std:c++17 /EHsc /O2 /MT /W3 /D_WIN32_WINNT=0x0A00 /DNTDDI_VERSION=0x0A00000C /DUNICODE /D_UNICODE"
$source = Join-Path $PSScriptRoot "windows.cpp"
@"
call "$vs\VC\Auxiliary\Build\vcvars64.bat" || exit /b 1
cd /d "$Out" || exit /b 1
cl $flags /DTRIAL_CAMERA_DLL /LD "$source" /Fe:TrialCamera.dll /Fo:dll.obj /link $libs /EXPORT:DllGetClassObject,PRIVATE /EXPORT:DllCanUnloadNow,PRIVATE || exit /b 1
cl $flags "$source" /Fe:TrialCamera.exe /Fo:exe.obj /link $libs || exit /b 1
"@ | Set-Content "$Out\build.cmd" -Encoding ascii
cmd /c "$Out\build.cmd"
if ($LASTEXITCODE) { throw "The trial camera did not build" }
icacls $Out /grant "*S-1-1-0:(OI)(CI)RX" | Out-Null

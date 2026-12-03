# Fails unless every given Windows app is per-monitor DPI aware (PerMonitorV2).
# Without it Windows draws the window at 96 DPI and stretches the bitmap at 125% or 150% scaling, and
# every text looks soft (the owner's report on v0.1.0-preview.3). Each argument is an .exe, or an .msix
# whose exes are checked. The embedded manifest (resource #1) is read with the Windows SDK's mt.exe.
#   ./scripts/check-dpi-manifest.ps1 out/publish/AlUmmahNowStudio.exe out/msix/Studio.msix
param([Parameter(Mandatory = $true, ValueFromRemainingArguments = $true)][string[]]$Paths)
$ErrorActionPreference = "Stop"

$mt = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\mt.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1
if (-not $mt) { throw "mt.exe not found in the Windows SDK" }

$work = Join-Path ([IO.Path]::GetTempPath()) ("dpi-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force $work | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem

$exes = @()
foreach ($p in $Paths) {
    $full = (Resolve-Path $p).Path
    if ($full -like "*.msix") {
        $dir = Join-Path $work ([IO.Path]::GetFileNameWithoutExtension($full))
        New-Item -ItemType Directory -Force $dir | Out-Null
        $zip = [IO.Compression.ZipFile]::OpenRead($full)
        try {
            # The exes the package starts (AppxManifest.xml), not the runtime's helpers such as RestartAgent.exe
            $am = $zip.GetEntry("AppxManifest.xml")
            if (-not $am) { throw "no AppxManifest.xml in $full" }
            $reader = New-Object IO.StreamReader($am.Open())
            try { [xml]$pkg = $reader.ReadToEnd() } finally { $reader.Dispose() }
            $starts = @($pkg.SelectNodes("//*[local-name()='Application']") | ForEach-Object { $_.GetAttribute("Executable") } | Where-Object { $_ } | Sort-Object -Unique)
            if ($starts.Count -eq 0) { throw "no Application Executable in $full" }
            foreach ($s in $starts) {
                $e = $zip.GetEntry($s.Replace('\', '/'))
                if (-not $e) { throw "$s, named by the manifest, is not in $full" }
                $out = Join-Path $dir $e.Name
                [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $out, $true)
                $exes += [pscustomobject]@{ Label = "$full!$s"; Path = $out }
            }
        } finally { $zip.Dispose() }
    } else {
        $exes += [pscustomobject]@{ Label = $full; Path = $full }
    }
}

$failed = @()
$i = 0
foreach ($x in $exes) {
    $i++
    $out = Join-Path $work "manifest-$i.xml"
    & $mt.FullName -nologo "-inputresource:$($x.Path);#1" "-out:$out" | Out-Host
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $out)) { $failed += "$($x.Label): no embedded manifest"; continue }
    [xml]$m = Get-Content -Raw $out
    $awareness = @($m.SelectNodes("//*[local-name()='dpiAwareness']") | ForEach-Object { $_.InnerText.Trim() })
    $aware = @($m.SelectNodes("//*[local-name()='dpiAware']") | ForEach-Object { $_.InnerText.Trim() })
    $first = if ($awareness.Count -gt 0) { ($awareness[0] -split ',')[0].Trim() } else { "" }
    if ($first -ne "PerMonitorV2") {
        $failed += "$($x.Label): dpiAwareness is '$($awareness -join ';')', not PerMonitorV2 first"
    } elseif (-not ($aware | Where-Object { $_ -ieq "true/pm" })) {
        $failed += "$($x.Label): dpiAware is '$($aware -join ';')', not true/pm (the Windows 8.1 fallback)"
    } else {
        Write-Output "$($x.Label): dpiAwareness $($awareness[0]), dpiAware $($aware[0])"
    }
}
Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
if ($failed.Count -gt 0) {
    $failed | ForEach-Object { Write-Output "::error::$_" }
    throw "not per-monitor DPI aware: text is blurry at 125%/150% scaling (app.manifest, docs/RELEASE.md)"
}

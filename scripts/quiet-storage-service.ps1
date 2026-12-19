# Keeps the Storage Service (StorSvc) from running on a CI runner while the timed scenes run.
# On a freshly booted windows-latest VM, StorSvc keeps a core busy for 40 to 60 seconds, 6 to 10 minutes after the job
# starts. While it does, the session's first Media Foundation use blocks: creating the MediaPlayer, Play() and
# releasing a source each held the viewer's UI thread for 11 to 80 seconds, and a video scene that started then saw no
# playback. The scenes use no storage settings and no external storage, which is all StorSvc provides, so the
# ephemeral runner goes without it.
$ErrorActionPreference = "Stop"
Set-Service StorSvc -StartupType Disabled
Stop-Service StorSvc -Force
Get-Service StorSvc | ForEach-Object { "StorSvc $($_.Status) $($_.StartType)" }

# Enumerate the same scenarios for the runner and the aggregate job.
param([switch]$List)
$ErrorActionPreference = "Stop"
$shardIndex = [int]$env:SHARD_INDEX
$shardTotal = if ($env:SHARD_TOTAL) { [int]$env:SHARD_TOTAL } else { 1 }
if (-not $List -and ($shardIndex -lt 0 -or $shardTotal -lt 1 -or $shardIndex -ge $shardTotal)) {
  throw "Invalid Studio scene shard: $shardIndex of $shardTotal"
}
$sceneIndex = 0
$out = Join-Path $PWD artifacts/studio
$watch = Join-Path $PWD watched
$source = Join-Path $PWD source.mp4
$editor = Join-Path $PWD editor
$stage = Join-Path $PWD staged
$parity = Join-Path $PWD staged-parity
$real = Join-Path $PWD real
$exe = Join-Path $PWD "src/AlUmmahNow.Studio.Windows/bin/x64/Release/net9.0-windows10.0.22621.0/win-x64/AlUmmahNowStudio.exe"

if (-not $List) {
  ./scripts/set-resolution.ps1 1920 1080
  New-Item -ItemType Directory -Force artifacts/studio/media | Out-Null
  New-Item -ItemType Directory -Force watched | Out-Null
  [IO.File]::WriteAllBytes("$watch/reminder-one.mp4", (New-Object byte[] 2000000))
  ffmpeg -hide_banner -loglevel error -y -f lavfi -i testsrc=duration=5:size=640x360:rate=30 -f lavfi -i sine=frequency=440:duration=5 -c:v libx264 -pix_fmt yuv420p -c:a aac source.mp4
  # Editor sources: an English and an Arabic file name, so clip labels are checked in both directions.
  New-Item -ItemType Directory -Force editor | Out-Null
  Copy-Item source.mp4 "$editor/opening.mp4"
  ffmpeg -hide_banner -loglevel error -y -f lavfi -i testsrc2=duration=3:size=640x360:rate=30 -f lavfi -i sine=frequency=660:duration=3 -c:v libx264 -pix_fmt yuv420p -c:a aac "$editor/سوق دمشق.mp4"
  $env:AUN_EDITOR_FILES = "$editor/opening.mp4|$editor/سوق دمشق.mp4"
  New-Item -ItemType Directory -Force staged | Out-Null
  foreach ($n in "مرئي 1.mp4","مرئي 2.mp4","video 10.mp4") { [IO.File]::WriteAllBytes("$stage/$n", (New-Object byte[] 1500000)) }
  # Upload parity (§15): real, decodable files, so the thumbnail frames are read from them.
  New-Item -ItemType Directory -Force staged-parity | Out-Null
  ffmpeg -hide_banner -loglevel error -y -f lavfi -i testsrc2=duration=6:size=1280x720:rate=30 -f lavfi -i sine=frequency=440:duration=6 -c:v libx264 -pix_fmt yuv420p -c:a aac "$parity/Friday khutbah, gratitude.mp4"
  Copy-Item "$parity/Friday khutbah, gratitude.mp4" "$parity/خطبة الجمعة، الشكر.mp4"
  New-Item -ItemType Directory -Force real | Out-Null
  # Big enough (about 15 MB) that the simulated upload is still running when the pre-encode starts.
  ffmpeg -hide_banner -loglevel error -y -f lavfi -i testsrc2=duration=20:size=1280x720:rate=30 -f lavfi -i sine=frequency=440:duration=20 -c:v libx264 -b:v 6M -pix_fmt yuv420p -c:a aac "$real/talk.mp4"
}

function Invoke-StudioScene {
  $name = $args[4]
  if ($List) {
    $name
    return
  }
  $shard = $script:sceneIndex % $shardTotal
  $script:sceneIndex++
  if ($shard -ne $shardIndex) { return }

  ./scripts/windows-studio-scenario.ps1 @args
  # Carry the media used by the aggregate job's existing ffmpeg checks.
  if ($name -eq "encode-en" -and (Test-Path "$source.out.mp4")) {
    Copy-Item "$source.out.mp4" "$out/media"
  }
  if ($name -eq "editor-export-en" -and (Test-Path edited.mp4)) {
    Copy-Item edited.mp4 "$out/media"
  }
  if ($name -eq "editor-titles-export-ar" -and (Test-Path "$out/$name.txt.titles.txt")) {
    Get-Content "$out/$name.txt.titles.txt"
  }
}

Invoke-StudioScene $exe ar uploads "" uploads-ar $out $watch
Invoke-StudioScene $exe ar timeline "" signin-ar $out "" "" 0
Invoke-StudioScene $exe en timeline "" signin-en $out "" "" 0
Invoke-StudioScene $exe ar uploads shell shell-ar $out
Invoke-StudioScene $exe en uploads shell shell-en $out
Invoke-StudioScene $exe en uploads shell accounts-en $out "" accounts
Invoke-StudioScene $exe en uploads shell channels-en $out "" channels
Invoke-StudioScene $exe ar uploads shell channels-ar $out "" channels
Invoke-StudioScene $exe ar uploads shell signout-ar $out "" signout
Invoke-StudioScene $exe en uploads shell addpasskey-en $out "" addpasskey
Invoke-StudioScene $exe ar uploads shell addpasskey-ar $out "" addpasskey
$env:AUN_STAGE_DIR = $stage
Invoke-StudioScene $exe ar uploads shell upload-staged-ar $out
Invoke-StudioScene $exe en uploads shell upload-staged-en $out
Invoke-StudioScene $exe ar uploads shell schedulepick-ar $out "" schedulepick
Invoke-StudioScene $exe en uploads shell schedulepick-en $out "" schedulepick
$env:AUN_STAGE_DIR = ""
Invoke-StudioScene $exe ar videos shell videos-ar $out
Invoke-StudioScene $exe en videos shell videos-en $out
Invoke-StudioScene $exe ar videos shell search-ar $out "" search
Invoke-StudioScene $exe en videos shell edit-en $out "" edit
Invoke-StudioScene $exe ar videos shell bulk-ar $out "" bulk
Invoke-StudioScene $exe en videos shell delete-en $out "" delete
Invoke-StudioScene $exe ar analytics shell analytics-ar $out
Invoke-StudioScene $exe en analytics shell analytics-en $out
Invoke-StudioScene $exe ar timeline "" timeline-ar $out
Invoke-StudioScene $exe en encode "encode:$source" encode-en $out
# Hidden when off (owner rule 2026-11-16): no upload in the tier and analytics/live/duplicates feature_off leave no tab.
$env:AUN_DEMO_FEATURES_OFF = "upload,analytics,bulkSchedule,live,liveChat,livePremieres,studioDuplicates"
Invoke-StudioScene $exe en uploads shell features-off-en $out
Invoke-StudioScene $exe ar uploads shell features-off-ar $out
$env:AUN_DEMO_FEATURES_OFF = ""
# Clicking Upload closed Studio 0.1.7 (a page went back into a new scroll host while its old one still held it).
# On the owner's shape (super admin, Unlimited, 73 videos): away from Upload to every page and back, twice.
$env:AUN_DEMO_CHANNEL = "owner"
Invoke-StudioScene $exe en uploads shell pageswitch-en $out "" pageswitch
Invoke-StudioScene $exe ar uploads shell pageswitch-ar $out "" pageswitch
$env:AUN_DEMO_CHANNEL = ""
# The owner's Videos page showed 30 of 73 videos in 0.1.7 and had no status filters. As web Studio: a pill per
# status with its count, and every page of the list as you scroll (64 published, 2 failed in the owner's shape).
$env:AUN_DEMO_CHANNEL = "owner"
foreach ($lang in "en","ar") { foreach ($act in "allvideos","failed") {
  Invoke-StudioScene $exe $lang videos shell "$act-$lang" $out "" $act
} }
$env:AUN_DEMO_CHANNEL = ""
# The owner saw Analytics and other pages under Settings (0.1.7). Settings pinned at the bottom of the sidebar, every
# page above it and reachable, on the owner's laptops (1366x768 and 1440x900 at 125% and 150%, less the taskbar,
# in effective pixels) and at the minimum window.
# The features arrive late, as on production (the sidebar is rebuilt then; 0.1.7 lost every page after the selected one).
$env:AUN_DEMO_FEATURES_DELAY = "2500"
foreach ($area in "1093x576","911x480","1152x682","960x568","") { foreach ($lang in "en","ar") {
  $env:AUN_WORK_AREA = $area
  $tag = if ($area) { $area } else { "min" }
  Invoke-StudioScene $exe $lang analytics shell "sidebar-$lang-$tag" $out "" sidebar
} }
$env:AUN_WORK_AREA = ""
$env:AUN_DEMO_FEATURES_DELAY = ""
# The header at every width from the smallest window (a 1280 px display at 200%: 640) up: the search box covered the end of
# the app's name (#265). The app measures where each part is; none may lie over another or be cut.
$env:AUN_WORK_AREA = "640x480"
foreach ($lang in "en","ar") { Invoke-StudioScene $exe $lang dashboard shell "header-$lang" $out "" header-sweep }
$env:AUN_WORK_AREA = ""
# Studio screens (E19): live control room, captions, reports, comments, playlists, Social, Site, brand kit and pre-encode in both languages, dark and light.
foreach ($theme in "dark","light") {
  $env:AUN_THEME = $theme
  foreach ($lang in "ar","en") {
    $runs = @(@("live","live",""), @("live-onair","live","live-onair"), @("live-team","live","live-team"), @("captions","captions",""), @("captions-editor","captions","captions-editor"), @("captions-all","captions","captions-all"), @("captions-menu","captions","captions-menu"), @("captions-translate","captions","captions-translate"), @("captions-publish","captions","captions-publish"), @("captions-delete","captions","captions-delete"), @("captions-runs","captions","captions-runs"), @("captions-old","captions","captions-old"), @("reports","reports",""), @("reports-video","reports","reports-video"), @("comments","comments",""), @("comments-held","comments","comments-held"), @("comments-changed","comments","comments-changed"), @("comments-blocks","comments","comments-blocks"), @("comments-menu-own","comments","comments-menu-own"), @("comments-menu-other","comments","comments-menu-other"), @("playlists","playlists",""), @("playlists-edit","playlists","playlists-edit"), @("brand","brand",""), @("brand-team","brand","brand-team"), @("preencode","uploads","preencode"), @("general","general",""), @("permissions","permissions",""), @("social","social",""), @("social-telegram","social","social-telegram"), @("social-browser","social","social-browser"), @("social-templates","social","social-templates"), @("social-deliveries","social","social-deliveries"), @("social-webhooks","social","social-webhooks"), @("site","site",""), @("site-menu","site","site-menu"), @("site-seo","site","site-seo"), @("site-pages","site","site-pages"), @("site-domains","site","site-domains"), @("site-page","site","site-page"), @("live-plan","live","live-plan"), @("live-premiere","live","live-premiere"), @("live-premiere-manage","live","live-premiere-manage"), @("posts","posts",""), @("posts-scheduled","posts","posts-scheduled"), @("posts-new","posts","posts-new"), @("posts-poll","posts","posts-poll"), @("posts-image","posts","posts-image"), @("posts-edit","posts","posts-edit"), @("posts-locked","posts","posts-locked"), @("posts-deleted","posts","posts-deleted"), @("posts-share","posts","posts-share"), @("posts-sources","posts","posts-sources"), @("profile","customization",""), @("profile-edit","customization","profile-edit"), @("profile-errors","customization","profile-errors"), @("profile-saved","customization","profile-saved"), @("profile-crop","customization","profile-crop"), @("profile-cover","customization","profile-cover"), @("layout-sections","customization","layout-sections"), @("layout-moved","customization","layout-moved"), @("layout-tabs","customization","layout-tabs"), @("layout-add","customization","layout-add"), @("layout-form","customization","layout-form"), @("layout-errors","customization","layout-errors"), @("layout-edit","customization","layout-edit"), @("design","customization","design"), @("design-block","customization","design-block"), @("design-colour","customization","design-colour"), @("design-published","customization","design-published"), @("design-restore","customization","design-restore"), @("design-conflict","customization","design-conflict"), @("design-upsell","customization","design-upsell"), @("upload-details","uploads","upload-details"), @("upload-template","uploads","upload-template"), @("upload-template-applied","uploads","upload-template-applied"), @("upload-options","uploads","upload-options"), @("upload-sidecars","uploads","upload-sidecars"), @("upload-already","uploads","upload-already"), @("upload-transcribe","uploads","upload-transcribe"), @("upload-transcribing","uploads","upload-transcribing"), @("upload-queue-running","uploads","upload-queue-running"), @("upload-paused-new","uploads","upload-paused-new"), @("upload-paused-all","uploads","upload-paused-all"), @("upload-line-good","uploads","upload-line-good"), @("upload-line-slow","uploads","upload-line-slow"), @("upload-line-offline","uploads","upload-line-offline"), @("upload-line-needs-you","uploads","upload-line-needs-you"), @("upload-line-stopped","uploads","upload-line-stopped"), @("upload-line-ends","uploads","upload-line-ends"), @("upload-line-processed","uploads","upload-line-processed"))
    # Settings scenes (§14), dark only: Move channel filled in and sent, a template in the editor, Delete channel half
    # typed, the team's activity and the invite suggestions.
    if ($theme -eq "dark") { $runs += @(@("general-move","general","general-move"), @("general-offer","general","general-offer"), @("general-template","general","general-template"), @("general-delete","general","general-delete"), @("permissions-activity","permissions","permissions-activity"), @("permissions-invite","permissions","permissions-invite"), @("encode-active","encode","active"), @("social-cover","social","social-cover"), @("social-cover-reply","social","social-cover-reply"), @("social-cover-bluesky","social","social-cover-bluesky"), @("social-cover-mastodon","social","social-cover-mastodon")) }
    foreach ($r in $runs) {
      $n = "$($r[0])-$lang-$theme"
      if ($r[2] -eq "preencode") { $env:AUN_STAGE_DIR = $stage }
      if ($r[2] -like "upload-*") { $env:AUN_STAGE_DIR = $parity }
      # Customization → Profile (§11): the banner and picture, and the crops, from the title cards
      if ($r[1] -eq "customization") { $env:AUN_DEMO_THUMBS = (Resolve-Path tests/fixtures/studio-thumbs).Path }
      # Social → Post text (#2590): the newest video's cover and its page's card are the demo's title cards
      if ($r[2] -like "social-cover*") { $env:AUN_DEMO_THUMBS = (Resolve-Path tests/fixtures/studio-thumbs).Path }
      Invoke-StudioScene $exe $lang $r[1] shell $n $out "" $r[2]
      $env:AUN_STAGE_DIR = ""
      $env:AUN_DEMO_THUMBS = ""
    }
  }
}
# Save ends the page: the end of every page and tab that has one.
$env:AUN_THEME = "dark"
$env:AUN_PAGE_END = "1"
$env:AUN_DEMO_THUMBS = (Resolve-Path tests/fixtures/studio-thumbs).Path
foreach ($lang in "ar","en") {
  foreach ($r in @("site",""), @("site","site-page"), @("brand",""), @("playlists","playlists-edit"), @("general","general-template"), @("customization","profile-edit"), @("customization","layout-sections"), @("customization","layout-tabs"), @("videos","edit"), @("posts","posts-edit"), @("social",""), @("live",""), @("captions","captions-editor")) {
    $n = if ($r[1]) { $r[1] } else { $r[0] }
    Invoke-StudioScene $exe $lang $r[0] shell "end-$n-$lang" $out "" $r[1]
  }
}
$env:AUN_PAGE_END = ""
$env:AUN_DEMO_THUMBS = ""
# Move from YouTube (AUN-YT-IMPORT): every step of the wizard, the browser wait, the Terms pause and the finished
# import, from the demo import API and a real demo Takeout (two zip parts, one broken).
$env:AUN_THEME = "dark"
foreach ($lang in "ar","en") {
  foreach ($scene in "youtube","youtube-browser","youtube-listing","youtube-pick","youtube-files","youtube-review","youtube-import","youtube-terms","youtube-done","youtube-csv-failed","youtube-cancel") {
    $n = "$scene-$lang"
    Invoke-StudioScene $exe $lang youtube shell $n $out "" $(if ($scene -eq "youtube") { "" } else { $scene })
  }
}
# Duplicates (AUN-DUPLICATES): list, side-by-side compare (wide and narrow), bulk exact confirm (and zero-match),
# Trash with restore, running/failed jobs with Retry, empty, error, and Studio playlist editor › Find duplicates.
$env:AUN_THEME = "dark"
$env:AUN_DEMO_THUMBS = (Resolve-Path tests/fixtures/studio-thumbs).Path
foreach ($lang in "ar","en") {
  foreach ($scene in "duplicates","duplicates-compare","duplicates-bulk","duplicates-bulk-empty","duplicates-trash","duplicates-job","duplicates-empty","duplicates-error") {
    $n = "$scene-$lang"
    Invoke-StudioScene $exe $lang duplicates shell $n $out "" $(if ($scene -eq "duplicates") { "" } else { $scene })
  }
  $env:AUN_WINDOW_SIZE = "1024x820"
  Invoke-StudioScene $exe $lang duplicates shell "duplicates-compare-narrow-$lang" $out "" duplicates-compare
  $env:AUN_WINDOW_SIZE = ""
  Invoke-StudioScene $exe $lang playlists shell "playlists-duplicates-$lang" $out "" playlists-duplicates
  # Suggested playlists (AUN-PLAYLIST-SUGGEST): list, review (wide and narrow), created, Not now, scan, empty, error, picker rows.
  foreach ($scene in "playlists-suggested","playlists-suggested-review","playlists-suggested-created","playlists-suggested-notnow","playlists-suggested-scan","playlists-suggested-empty","playlists-suggested-error","playlists-picker-suggested") {
    Invoke-StudioScene $exe $lang playlists shell "$scene-$lang" $out "" $scene
  }
  $env:AUN_WINDOW_SIZE = "1024x820"
  Invoke-StudioScene $exe $lang playlists shell "playlists-suggested-review-narrow-$lang" $out "" playlists-suggested-review
  $env:AUN_WINDOW_SIZE = ""
}
$env:AUN_DEMO_THUMBS = ""
# Editor (19.5): the cut timeline in both languages and themes.
foreach ($theme in "dark","light") {
  $env:AUN_THEME = $theme
  foreach ($lang in "ar","en") {
    $n = "editor-$lang-$theme"
    Invoke-StudioScene $exe $lang timeline "" $n $out "" editor
    # Titles (19.5 + 19.9): a bilingual lower third in the demo brand kit's look and a centred title.
    $n = "editor-titles-$lang-$theme"
    Invoke-StudioScene $exe $lang timeline "" $n $out "" editor-titles
    # Server Studio Projects (§4b): loaded channel video with caption review notice and ready server export.
    $n = "editor-server-$lang-$theme"
    Invoke-StudioScene $exe $lang timeline "" $n $out "" editor-server
  }
}
$env:AUN_THEME = ""
# A real MediaComposition export of the cut, and a real pre-encode (Media Foundation per rung, Core packaging).
$env:AUN_EXIT_AFTER_SECS = "70"
$env:AUN_EXPORT_TO = Join-Path (Get-Location) "edited.mp4"
Invoke-StudioScene $exe en timeline export editor-export-en $out "" editor
# A titled export: the app checks the lower third's box colour in the exported picture.
$env:AUN_EXIT_AFTER_SECS = "80"
$env:AUN_EXPORT_TO = Join-Path (Get-Location) "titled.mp4"
Invoke-StudioScene $exe ar timeline export editor-titles-export-ar $out "" editor-titles
$env:AUN_EXPORT_TO = ""
$env:AUN_EXIT_AFTER_SECS = "150"
$env:AUN_REAL_MEDIA = "1"; $env:AUN_STAGE_DIR = $real
Invoke-StudioScene $exe en uploads preencode preencode-real-en $out "" preencode
$env:AUN_REAL_MEDIA = ""; $env:AUN_STAGE_DIR = ""; $env:AUN_EXIT_AFTER_SECS = ""

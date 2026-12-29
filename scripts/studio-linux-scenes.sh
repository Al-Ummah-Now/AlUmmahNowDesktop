#!/usr/bin/env bash
set -euo pipefail
source scripts/studio-scene-shard.sh
studio_shard_init "$@"

if [[ $studio_list == false ]]; then
  mkdir -p artifacts/studio/media watched
  truncate -s 2000000 watched/reminder-one.mp4 watched/reminder-two.mov
  gst-launch-1.0 -e videotestsrc num-buffers=150 ! video/x-raw,width=640,height=360,framerate=30/1 ! x264enc ! mp4mux name=m ! filesink location=$PWD/source.mp4 \
    audiotestsrc num-buffers=220 ! audioconvert ! avenc_aac ! m.
  # Editor sources: an English and an Arabic file name, so clip labels are checked in both directions.
  mkdir -p editor
  cp source.mp4 editor/opening.mp4
  gst-launch-1.0 -e videotestsrc pattern=ball num-buffers=90 ! video/x-raw,width=640,height=360,framerate=30/1 ! x264enc ! mp4mux name=m ! filesink location="$PWD/editor/سوق دمشق.mp4" \
    audiotestsrc wave=ticks num-buffers=140 ! audioconvert ! avenc_aac ! m.
  export AUN_EDITOR_FILES="$PWD/editor/opening.mp4|$PWD/editor/سوق دمشق.mp4"
  mkdir -p staged && truncate -s 1500000 "staged/مرئي 1.mp4" "staged/مرئي 2.mp4" "staged/video 10.mp4"
  mkdir -p staged-real && cp source.mp4 "staged-real/Friday khutbah, gratitude.mp4" && cp source.mp4 "staged-real/خطبة الجمعة، الشكر.mp4"
  mkdir -p real && cp source.mp4 real/talk.mp4
fi

shot_timeout=${STUDIO_SHOT_TIMEOUT:-180}

run() {
  studio_scene_selected "$4" || return 0

  # Each scene gets an accessibility bus and an X server with its requested screen size.
  local size=${AUN_WINDOW_SIZE:-1280x800}
  local rc=0
  timeout --signal=TERM --kill-after=15 "$shot_timeout" \
    dbus-run-session -- xvfb-run -a -s "-screen 0 ${size}x24" \
    scripts/studio-scenario.sh "$@" > "artifacts/studio/$4.log" 2>&1 || rc=$?
  cat "artifacts/studio/$4.log"
  if [[ $rc -eq 124 || $rc -eq 137 ]]; then
    echo "ERROR: Studio scene '$4' timed out after ${shot_timeout}s" | tee -a "artifacts/studio/$4.log" >&2
    echo "TIMEOUT after ${shot_timeout}s" > "artifacts/studio/$4.log.hang.txt"
    return 1
  fi

  # Carry the media used by the aggregate job's existing discoverer checks.
  case $4 in
    encode-en) cp source.mp4.out.mp4 artifacts/studio/media/ || true ;;
    editor-export-en) cp edited.mp4 artifacts/studio/media/ || true ;;
    editor-titles-export-ar)
      cp titled.mp4 artifacts/studio/media/ || true
      cp titled.frame.png artifacts/studio/editor-titles-export-frame.png || true
      cp titled.before.png artifacts/studio/editor-titles-export-before.png || true
      ;;
  esac
}

run ar uploads "" uploads-ar artifacts/studio $PWD/watched
run ar timeline "" signin-ar artifacts/studio "" "" 0
run en timeline "" signin-en artifacts/studio "" "" 0
# The other language, chosen on the sign-in screen: Studio starts again in it, from the saved choice.
AUN_EXIT_AFTER=45 AUN_ATSPI_PRESS=العربية AUN_PRESS_RESTARTS=1 run en timeline language signin-switch-en artifacts/studio "" "" 0
AUN_EXIT_AFTER=45 AUN_ATSPI_PRESS=English AUN_PRESS_RESTARTS=1 run ar timeline language signin-switch-ar artifacts/studio "" "" 0
run ar uploads shell shell-ar artifacts/studio
run en uploads shell shell-en artifacts/studio
run en uploads shell accounts-en artifacts/studio "" accounts
run ar uploads shell signout-ar artifacts/studio "" signout
AUN_STAGE_DIR=$PWD/staged run ar uploads shell upload-staged-ar artifacts/studio
AUN_STAGE_DIR=$PWD/staged run en uploads shell upload-staged-en artifacts/studio
# Upload parity with web Studio (§15): a file's details with a frame of it as its thumbnail, a template's inputs
# and then its values, and the options (the AI's category, Upload as Short, Save as draft, comments held).
# Real, decodable files, so the frames are read from them.
for lang in en ar; do for scene in upload-details upload-template upload-template-applied upload-options upload-transcribe upload-transcribing; do
  AUN_STAGE_DIR=$PWD/staged-real run $lang uploads shell $scene-$lang artifacts/studio "" $scene
done; done
# The Tools importer's bulk features: captions, chapters, a thumbnail and metadata beside the files, a caption
# language to choose, and a file uploaded before. The scenes stage their own folder.
for lang in en ar; do for theme in light dark; do for scene in upload-sidecars upload-already; do
  AUN_THEME=$theme run $lang uploads shell $scene-$lang-$theme artifacts/studio "" $scene
done; done; done
run ar videos shell videos-ar artifacts/studio
run en videos shell videos-en artifacts/studio
run ar videos shell search-ar artifacts/studio "" search
for lang in en ar; do run "$lang" videos shell "subtitle-upload-$lang" artifacts/studio "" subtitle-upload; done
# The editor's captions: a language's own track beside a machine one, each with its origin, and an import waiting.
for lang in en ar; do run "$lang" videos shell "subtitle-tracks-$lang" artifacts/studio "" subtitle-tracks; done
run en videos shell edit-en artifacts/studio "" edit
run ar videos shell bulk-ar artifacts/studio "" bulk
run en videos shell delete-en artifacts/studio "" delete
AUN_EXIT_AFTER=32 AUN_ATSPI_PRESS="عرض كجدول" run ar analytics shell analytics-ar artifacts/studio
AUN_EXIT_AFTER=32 AUN_ATSPI_PRESS="Show as table" run en analytics shell analytics-en artifacts/studio
AUN_EXIT_AFTER=32 AUN_ATSPI_PRESS="الحالة: المحذوفة مؤخرًا" run ar videos shell deleted-ar artifacts/studio "" deleted
AUN_EXIT_AFTER=32 AUN_ATSPI_PRESS="Status: Recently deleted" run en videos shell deleted-en artifacts/studio "" deleted
# The owner's Videos page showed 30 of 73 videos in 0.1.7 and had no status filters. As web Studio: a pill per
# status with its count, and every page of the list as you scroll (64 published).
AUN_DEMO_CHANNEL=owner AUN_EXIT_AFTER=40 run en videos shell allvideos-en artifacts/studio "" allvideos
AUN_DEMO_CHANNEL=owner AUN_EXIT_AFTER=40 run ar videos shell allvideos-ar artifacts/studio "" allvideos
# Settings pinned at the bottom of the sidebar, every page above it and reachable by scrolling, on screens the size
# of the owner's laptops (1366x768 and 1440x900 at 125% and 150%, less the taskbar) and at the minimum window.
for size in 1093x576 911x480 1152x682 960x568 1024x700; do for lang in en ar; do
  AUN_DEMO_FEATURES_DELAY=2500 AUN_WINDOW_SIZE=$size run "$lang" analytics shell "sidebar-$lang-$size" artifacts/studio "" sidebar
done; done
run en timeline "" timeline-en artifacts/studio
run ar timeline "" timeline-ar artifacts/studio
run ar encode encode:$PWD/source.mp4 encode-ar artifacts/studio
run en encode encode:$PWD/source.mp4 encode-en artifacts/studio
# Hidden when off (owner rule 2026-11-16): no upload in the tier and analytics/live/duplicates feature_off leave no tab.
AUN_DEMO_FEATURES_OFF=upload,analytics,bulkSchedule,live,liveChat,livePremieres,studioDuplicates run en uploads shell features-off-en artifacts/studio
AUN_DEMO_FEATURES_OFF=upload,analytics,bulkSchedule,live,liveChat,livePremieres,studioDuplicates run ar uploads shell features-off-ar artifacts/studio
# Studio screens (E19): live control room, captions and the cue editor, reports, channels and brand kit, pre-encode; dark and light.
for theme in dark light; do
  for lang in ar en; do
    AUN_THEME=$theme run $lang live shell live-$lang-$theme artifacts/studio
    AUN_THEME=$theme run $lang live shell live-onair-$lang-$theme artifacts/studio "" live-onair
    AUN_THEME=$theme run $lang live shell live-team-$lang-$theme artifacts/studio "" live-team
    AUN_THEME=$theme run $lang captions shell captions-$lang-$theme artifacts/studio
    # A list, the editor, every version, a version's menu, the translation form, publishing, deleting, runs and failures, and an older server.
    for scene in editor all menu translate publish delete runs old; do
      AUN_THEME=$theme run $lang captions shell captions-$scene-$lang-$theme artifacts/studio "" captions-$scene
    done
    AUN_THEME=$theme run $lang reports shell reports-$lang-$theme artifacts/studio
    AUN_THEME=$theme run $lang reports shell reports-video-$lang-$theme artifacts/studio "" reports-video
    AUN_THEME=$theme run $lang comments shell comments-$lang-$theme artifacts/studio
    AUN_THEME=$theme run $lang comments shell comments-held-$lang-$theme artifacts/studio "" comments-held
    AUN_THEME=$theme run $lang comments shell comments-changed-$lang-$theme artifacts/studio "" comments-changed
    AUN_THEME=$theme run $lang comments shell comments-blocks-$lang-$theme artifacts/studio "" comments-blocks
    AUN_THEME=$theme run $lang comments shell comments-menu-own-$lang-$theme artifacts/studio "" comments-menu-own
    AUN_THEME=$theme run $lang comments shell comments-menu-other-$lang-$theme artifacts/studio "" comments-menu-other
    AUN_THEME=$theme run $lang playlists shell playlists-$lang-$theme artifacts/studio
    AUN_THEME=$theme run $lang playlists shell playlists-edit-$lang-$theme artifacts/studio "" playlists-edit
    AUN_THEME=$theme run $lang brand shell brand-$lang-$theme artifacts/studio
    AUN_THEME=$theme run $lang brand shell brand-team-$lang-$theme artifacts/studio "" brand-team
    # Settings (§14): General (ownership, limits, upload defaults, danger zone) and Permissions (team, invites).
    AUN_THEME=$theme run $lang general shell general-$lang-$theme artifacts/studio
    AUN_THEME=$theme run $lang permissions shell permissions-$lang-$theme artifacts/studio
    AUN_THEME=$theme AUN_STAGE_DIR=$PWD/staged run $lang uploads shell preencode-$lang-$theme artifacts/studio "" preencode
    # Content → Posts (web PostsTab, PostForm): the list, Scheduled, New post (type tiles, a poll, two images),
    # an article's Edit, a poll's locked Edit (caption and settings only) and Delete with Undo.
    AUN_THEME=$theme run $lang posts shell posts-$lang-$theme artifacts/studio
    AUN_THEME=$theme run $lang posts shell posts-scheduled-$lang-$theme artifacts/studio "" posts-scheduled
    AUN_THEME=$theme run $lang posts shell posts-new-$lang-$theme artifacts/studio "" posts-new
    AUN_THEME=$theme run $lang posts shell posts-poll-$lang-$theme artifacts/studio "" posts-poll
    AUN_THEME=$theme run $lang posts shell posts-image-$lang-$theme artifacts/studio "" posts-image
    AUN_THEME=$theme run $lang posts shell posts-edit-$lang-$theme artifacts/studio "" posts-edit
    AUN_THEME=$theme run $lang posts shell posts-locked-$lang-$theme artifacts/studio "" posts-locked
    AUN_THEME=$theme run $lang posts shell posts-deleted-$lang-$theme artifacts/studio "" posts-deleted
    AUN_THEME=$theme run $lang posts shell posts-share-$lang-$theme artifacts/studio "" posts-share
    # Find a source (Qaf): the passages found for a text draft, the first with its context.
    AUN_THEME=$theme run $lang posts shell posts-sources-$lang-$theme artifacts/studio "" posts-sources
  done
done
# Customization → Profile (web parity §11): the profile as saved, edited (handle available, a link added), with
# problems (handle taken, email and link invalid), saved in the other language, and the picture and banner crops.
for theme in dark light; do
  for lang in ar en; do
    AUN_THEME=$theme AUN_DEMO_THUMBS=$PWD/tests/fixtures/studio-thumbs run $lang customization shell profile-$lang-$theme artifacts/studio
    for scene in profile-edit profile-errors profile-saved profile-crop profile-cover; do
      AUN_THEME=$theme AUN_DEMO_THUMBS=$PWD/tests/fixtures/studio-thumbs run $lang customization shell $scene-$lang-$theme artifacts/studio "" $scene
    done
    # Customization → Layout (§11b): the sections, an order not yet published, the tabs, the section types, a
    # featured channels form, a form's problems, and an edit of picked videos.
    for scene in layout-sections layout-moved layout-tabs layout-add layout-form layout-errors layout-edit; do
      AUN_THEME=$theme AUN_DEMO_THUMBS=$PWD/tests/fixtures/studio-thumbs run $lang customization shell $scene-$lang-$theme artifacts/studio "" $scene
    done
    # Customization → Design (§11c): the draft and its preview, a block's fields, a colour adjusted for
    # readability, Undo publish, Restore's question, a stale draft, and the offer without the entitlement.
    for scene in design design-block design-colour design-published design-restore design-conflict design-upsell; do
      AUN_THEME=$theme AUN_DEMO_THUMBS=$PWD/tests/fixtures/studio-thumbs run $lang customization shell $scene-$lang-$theme artifacts/studio "" $scene
    done
  done
done
# Move from YouTube (AUN-YT-IMPORT): every step of the wizard, the browser wait, the Terms pause and the
# finished import, from the demo import API and a real demo Takeout (two zip parts, one broken).
for lang in ar en; do
  for scene in youtube youtube-browser youtube-listing youtube-pick youtube-files youtube-review youtube-import youtube-terms youtube-done youtube-csv-failed youtube-cancel; do
    s=$scene; [[ $scene == youtube ]] && s=""
    AUN_THEME=dark run $lang youtube shell $scene-$lang artifacts/studio "" "$s"
  done
done
# Live planning (wiki E17): a stream with a start, an event tag and chat options; a premiere being scheduled; a
# premiere's own page with its reminders, swap, cancel and settings.
for lang in ar en; do
  for scene in live-plan live-premiere live-premiere-manage; do
    AUN_THEME=dark run $lang live shell $scene-$lang artifacts/studio "" $scene
  done
done
# Social (E19 §12): accounts, a Telegram code, a browser connection, the Post text cut for X, recent posts and a new webhook.
for lang in ar en; do
  run $lang social shell social-$lang artifacts/studio
  for scene in social-telegram social-browser social-templates social-deliveries social-webhooks; do
    run $lang social shell $scene-$lang artifacts/studio "" $scene
  done
  # The cover each network gets in the Post text preview (#2590), from the demo's title cards
  for scene in social-cover social-cover-reply social-cover-bluesky social-cover-mastodon; do
    AUN_THEME=dark AUN_DEMO_THUMBS="$PWD/tests/fixtures/studio-thumbs" run $lang social shell $scene-$lang artifacts/studio "" $scene
  done
done
# Site (E19 §13): the settings with the menu, search engines with a new redirect, a new page being named,
# own domains with a domain waiting for DNS, and a page in the block editor.
for lang in ar en; do
  run $lang site shell site-$lang artifacts/studio
  for scene in site-menu site-seo site-pages site-domains site-page; do
    run $lang site shell $scene-$lang artifacts/studio "" $scene
  done
done
# Save ends the page: the end of every page and tab that has one.
for lang in ar en; do
  for frame in "site " "site site-page" "brand " "playlists playlists-edit" "general general-template" "customization profile-edit" \
      "customization layout-sections" "customization layout-tabs" "videos edit" "posts posts-edit" "social " "live " "captions captions-editor"; do
    tab=${frame%% *} scene=${frame#* }
    AUN_PAGE_END=1 AUN_THEME=dark AUN_DEMO_THUMBS=$PWD/tests/fixtures/studio-thumbs run $lang "$tab" shell end-${scene:-$tab}-$lang artifacts/studio "" "$scene"
  done
done
# Editor (19.5): the cut timeline in both languages and themes, a real GES export, and a real pre-encode
# (GStreamer per rung, Core packaging) against the demo server.
for theme in dark light; do
  for lang in ar en; do
    AUN_THEME=$theme run $lang timeline "" editor-$lang-$theme artifacts/studio "" editor
    # Titles (19.5 + 19.9): a bilingual lower third in the demo brand kit's look and a centred title.
    AUN_THEME=$theme run $lang timeline "" editor-titles-$lang-$theme artifacts/studio "" editor-titles
    # Server Studio Projects (§4b): loaded channel video with caption review notice and ready server export.
    AUN_THEME=$theme run $lang timeline "" editor-server-$lang-$theme artifacts/studio "" editor-server
  done
done
# Settings scenes (§14): Move channel filled in and sent, a template open in the editor, Delete channel half typed,
# the team's activity and the invite suggestions.
for lang in ar en; do
  for scene in general-move general-offer general-template general-delete; do run $lang general shell $scene-$lang artifacts/studio "" $scene; done
  for scene in permissions-activity permissions-invite; do run $lang permissions shell $scene-$lang artifacts/studio "" $scene; done
done
# Duplicates (AUN-DUPLICATES): list, side-by-side compare (wide and narrow), bulk exact confirm (and zero-match),
# Trash with restore, running/failed jobs with Retry, empty, error, and Studio playlist editor › Find duplicates.
for lang in ar en; do
  for scene in duplicates duplicates-compare duplicates-bulk duplicates-bulk-empty duplicates-trash duplicates-job duplicates-empty duplicates-error; do
    s=$scene; [[ $scene == duplicates ]] && s=""
    AUN_THEME=dark AUN_DEMO_THUMBS="$PWD/tests/fixtures/studio-thumbs" run $lang duplicates shell $scene-$lang artifacts/studio "" "$s"
  done
  AUN_THEME=dark AUN_WINDOW_SIZE=1024x820 AUN_DEMO_THUMBS="$PWD/tests/fixtures/studio-thumbs" run $lang duplicates shell duplicates-compare-narrow-$lang artifacts/studio "" duplicates-compare
  AUN_THEME=dark AUN_DEMO_THUMBS="$PWD/tests/fixtures/studio-thumbs" run $lang playlists shell playlists-duplicates-$lang artifacts/studio "" playlists-duplicates
done
# Suggested playlists (AUN-PLAYLIST-SUGGEST): the list, a review, created, Not now, a running scan, empty, error, and the
# Suggested rows in the playlist editor's picker.
for lang in ar en; do
  for scene in playlists-suggested playlists-suggested-review playlists-suggested-created playlists-suggested-notnow playlists-suggested-scan playlists-suggested-empty playlists-suggested-error playlists-picker-suggested; do
    AUN_THEME=dark AUN_DEMO_THUMBS="$PWD/tests/fixtures/studio-thumbs" run $lang playlists shell $scene-$lang artifacts/studio "" $scene
  done
  AUN_THEME=dark AUN_WINDOW_SIZE=1024x820 AUN_DEMO_THUMBS="$PWD/tests/fixtures/studio-thumbs" run $lang playlists shell playlists-suggested-review-narrow-$lang artifacts/studio "" playlists-suggested-review
done
AUN_EXIT_AFTER=60 AUN_EXPORT_TO=$PWD/edited.mp4 run en timeline export editor-export-en artifacts/studio "" editor
# A titled export: the app checks the lower third's box colour in the exported picture, and that the same
# place shows the video before the lower third comes in. The checked pictures go in the artifact, pass or fail.
AUN_EXIT_AFTER=70 AUN_EXPORT_TO=$PWD/titled.mp4 run ar timeline export editor-titles-export-ar artifacts/studio "" editor-titles
AUN_EXIT_AFTER=60 AUN_REAL_MEDIA=1 AUN_STAGE_DIR=$PWD/real run en uploads preencode preencode-real-en artifacts/studio "" preencode

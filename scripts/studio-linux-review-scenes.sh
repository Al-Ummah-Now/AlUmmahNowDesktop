#!/usr/bin/env bash
set -euo pipefail
source scripts/studio-scene-shard.sh
dub_only=false
if [[ ${1:-} == --dubs ]]; then
  dub_only=true
  shift
fi
studio_shard_init "$@"

lang=${LANG_SHOTS:?Set LANG_SHOTS to en or ar}
case $lang in
  en|ar) ;;
  *) echo "Unsupported Studio review language: $lang" >&2; exit 2 ;;
esac

if [[ $studio_list == false && $dub_only == false ]]; then
  mkdir -p artifacts/review
  # Upload with three staged files and two watched ones uploading (simulated), so every card shows.
  # Staged files are Noor Channel's own new short clips (title cards with the Noor badge, scripts/title-cards.py
  # STAGED), named in the frame's language: each staged row shows its own first frame, an Arabic frame shows Arabic
  # names, and both languages sort to the same order. A clip runs its real length (one frame a second); a still card
  # compresses to almost nothing, so each file is then padded to the size a 720p clip of that length has, the same
  # in both languages.
  video() { # <card.jpg> <seconds> <bytes> <out.webm>
    gst-launch-1.0 -q multifilesrc location="$1" loop=true num-buffers="$2" caps="image/jpeg,framerate=1/1" ! jpegdec ! videoconvert \
      ! vp8enc deadline=1 target-bitrate=2000000 keyframe-max-dist=8 ! webmmux ! filesink location="$4"
    test "$(stat -c %s "$4")" -lt "$3"
    truncate -s "$3" "$4"
  }
  cards=tests/fixtures/staged-cards
  mkdir -p staged-en staged-ar watched
  video $cards/card-1.jpg 60 14632817 "staged-en/Hadith of the week, kindness in one minute.webm"
  video $cards/card-2.jpg 90 21407253 "staged-en/Khutbah highlights, gratitude.webm"
  video $cards/card-3.jpg 45 10894402 "staged-en/Surah Al-Kahf part two, preview.webm"
  video $cards/card-1.ar.jpg 60 14632817 "staged-ar/حديث الأسبوع، الرفق في دقيقة.webm"
  video $cards/card-2.ar.jpg 90 21407253 "staged-ar/خطبة الجمعة، مقتطفات عن الشكر.webm"
  video $cards/card-3.ar.jpg 45 10894402 "staged-ar/سورة الكهف الجزء الثاني، مقدمة.webm"
  ls -la staged-en staged-ar
  truncate -s 2000000 watched/friday-khutbah.mp4 watched/seerah-part-4.mov
  export AUN_WATCH_DIR=$PWD/watched
  # Title-card thumbnails in the frame's language (tests/fixtures/studio-thumbs, scripts/title-cards.py).
  export AUN_DEMO_THUMBS=$PWD/tests/fixtures/studio-thumbs
  # Editor (19.5) sources: Noor Channel's own title cards as short clips, an English and an Arabic file name,
  # each with a speech-like sound so the Audio lane shows a real waveform.
  mkdir -p editor
  clip() { # <card.jpg> <seconds> <out.mp4> <seed>
    python3 scripts/speech-audio.py "$2" "editor/speech-$4.wav" "$4"
    gst-launch-1.0 -q -e multifilesrc location="$1" loop=true num-buffers="$2" caps="image/jpeg,framerate=1/1" ! jpegdec ! videoconvert \
      ! videorate ! video/x-raw,framerate=30/1 ! x264enc ! mp4mux name=m ! filesink location="$3" \
      filesrc location="editor/speech-$4.wav" ! wavparse ! audioconvert ! audioresample ! avenc_aac ! m.
  }
  clip $cards/card-2.jpg 12 "editor/Khutbah highlights, gratitude.mp4" 7
  clip $cards/card-1.ar.jpg 8 "editor/حديث الأسبوع، الرفق في دقيقة.mp4" 11
  export AUN_EDITOR_FILES="$PWD/editor/Khutbah highlights, gratitude.mp4|$PWD/editor/حديث الأسبوع، الرفق في دقيقة.mp4"
fi

shot_timeout=${STUDIO_SHOT_TIMEOUT:-180}
out=${AUN_REVIEW_SHOTS_DIR:-artifacts/review}
if [[ $studio_list == false ]]; then mkdir -p "$out"; fi

shot() { # <tab> <scene> <lang> <theme> <WIDTHxHEIGHT> [the WIDTHxHEIGHT the desktop then resizes it to]
  local name="linux-$1-${2:-closed}-$3-$4-$5${6:+-to-$6}"
  studio_scene_selected "$name" || return 0
  local rc=0
  AUN_WINDOW_SIZE=$5 AUN_RESIZE=${6:-} AUN_THEME=$4 timeout --signal=TERM --kill-after=15 "$shot_timeout" \
    dbus-run-session -- xvfb-run -a -s "-screen 0 ${5}x24" \
    scripts/studio-scenario.sh $3 $1 shell "$name" "$out" "" "$2" > "$out/$name.log" 2>&1 || rc=$?
  if [[ $rc -eq 124 || $rc -eq 137 ]]; then
    echo "ERROR: Studio review scene '$name' timed out after ${shot_timeout}s" | tee -a "$out/$name.log" >&2
    echo "TIMEOUT after ${shot_timeout}s" > "$out/$name.log.hang.txt"
    return 1
  fi
}

dub_shots() {
  local theme=$1
  if [[ $theme == dark ]]; then
    for scene in upload-dubs-progress upload-dubs-failure upload-dubs-notes upload-dubs-existing; do
      shot uploads "$scene" "$lang" "$theme" 1440x900
    done
    shot uploads upload-dubs-progress "$lang" "$theme" 1024x820
  elif [[ $lang == en ]]; then
    shot uploads upload-dubs-notes "$lang" "$theme" 1440x900
  fi
}

if [[ $dub_only == true ]]; then
  unset AUN_STAGE_DIR
  if [[ ${AUN_DUB_THEME:-dark} == dark ]]; then dub_shots dark; fi
  if [[ ${AUN_DUB_THEME:-light} == light ]]; then dub_shots light; fi
  exit
fi

for theme in dark light; do
  for size in 1440x900 1024x820; do
    shot dashboard notifications-badge "$lang" "$theme" "$size"
    shot dashboard notifications-open "$lang" "$theme" "$size"
  done
  export AUN_STAGE_DIR=$PWD/staged-$lang
  # Studio screens (E19): captions and the cue editor, reports, channels and brand kit; Upload with the
  # pre-encode option (files staged) and pre-encoding (uploads running).
  shot live "" $lang $theme 1440x900; shot live live-onair $lang $theme 1440x900; shot live live-team $lang $theme 1440x900; shot live "" $lang $theme 1024x820
  shot captions "" $lang $theme 1440x900; shot captions captions-editor $lang $theme 1440x900
  # The video editor's captions (AUN-CAPTION-ORIGINS): two English tracks with their origins and an Arabic import waiting.
  if [[ $theme == dark ]]; then shot videos subtitle-tracks $lang $theme 1440x900; fi
  # Long titles: the list, the quick edit dialog, and a title over the 1,000-character cap there and in the full editor.
  if [[ $theme == dark ]]; then
    for scene in title-long title-edit title-edit-over title-editor-over; do shot videos $scene $lang $theme 1440x900; done
  fi
  # The tag box: the editor's tags with what the video has, a pasted list with a tag that is too long, typing, quick and bulk edit.
  for scene in tags-editor tags-long tags-typing tags-edit tags-bulk; do shot videos $scene $lang $theme 1440x900; done
  shot dashboard "" $lang $theme 1440x900; shot dashboard dashboard-welcome $lang $theme 1440x900; shot dashboard dashboard-invite $lang $theme 1440x900
  shot reports "" $lang $theme 1440x900; shot reports reports-video $lang $theme 1440x900; shot reports reports-save-failed $lang $theme 1440x900
  shot analytics analytics-video $lang $theme 1440x900
  shot brand "" $lang $theme 1440x900; shot brand brand-team $lang $theme 1440x900; shot brand brand-save-failed $lang $theme 1440x900
  # Comments: Inbox, Held for review, Removed, a reply, two selected, one video's comments, Blocked people.
  shot comments "" $lang $theme 1440x900; shot comments comments-held $lang $theme 1440x900; shot comments comments-changed $lang $theme 1440x900; shot comments comments-removed $lang $theme 1440x900
  shot comments comments-reply $lang $theme 1440x900; shot comments comments-too-often $lang $theme 1440x900; shot comments comments-bulk $lang $theme 1440x900; shot comments comments-filtered $lang $theme 1440x900
  shot comments comments-blocks $lang $theme 1440x900; shot comments "" $lang $theme 1024x820
  # A comment's menu: the channel's own comment (no Report or Block) and someone else's (Report and Block).
  shot comments comments-menu-own $lang $theme 1440x900; shot comments comments-menu-other $lang $theme 1440x900
  # Playlists: the list, one playlist, a new one with picked videos, the picker, a queued add that failed (Retry), and Find duplicates.
  shot playlists "" $lang $theme 1440x900; shot playlists playlists-edit $lang $theme 1440x900; shot playlists playlists-new $lang $theme 1440x900
  shot playlists playlists-picker $lang $theme 1440x900; shot playlists playlists-job $lang $theme 1440x900; shot playlists playlists-duplicates $lang $theme 1440x900; shot playlists "" $lang $theme 1024x820
  # Suggested playlists (AUN-PLAYLIST-SUGGEST): the banner, the list, a review (wide, tall and narrow) and the picker's
  # Suggested rows in both themes; created, Not now, a running scan, empty and error in dark.
  shot playlists playlists-suggested $lang $theme 1440x900; shot playlists playlists-suggested-review $lang $theme 1440x900
  shot playlists playlists-suggested-review $lang $theme 1440x1600; shot playlists playlists-suggested-review $lang $theme 1024x820
  shot playlists playlists-picker-suggested $lang $theme 1440x900
  if [[ $theme == dark ]]; then
    shot playlists playlists-suggested-created $lang $theme 1440x900; shot playlists playlists-suggested-notnow $lang $theme 1440x900
    shot playlists playlists-suggested-scan $lang $theme 1440x900; shot playlists playlists-suggested-empty $lang $theme 1440x900
    shot playlists playlists-suggested-error $lang $theme 1440x900; shot playlists playlists-suggested $lang $theme 1024x820
  fi
  # Duplicates (AUN-DUPLICATES): list, compare (wide & narrow), bulk confirm, Trash, active/failed jobs, empty, error.
  shot duplicates "" $lang $theme 1440x900; shot duplicates duplicates-compare $lang $theme 1440x900; shot duplicates duplicates-compare $lang $theme 1024x820
  shot duplicates duplicates-bulk $lang $theme 1440x900; shot duplicates duplicates-trash $lang $theme 1440x900
  shot duplicates duplicates-job $lang $theme 1440x900; shot duplicates duplicates-empty $lang $theme 1440x900; shot duplicates duplicates-error $lang $theme 1440x900
  # Channel actions (web switcher): Create channel, Leave this channel, and the first channel when there is none.
  shot brand channel-create $lang $theme 1440x900; shot brand channel-leave $lang $theme 1440x900; shot brand nochannel $lang $theme 1440x900
  # Social: accounts, a Telegram code, a browser connection, the Post text cut for X, recent posts, a new webhook.
  shot social "" $lang $theme 1440x900; shot social social-telegram $lang $theme 1440x900; shot social social-browser $lang $theme 1440x900
  shot social social-templates $lang $theme 1440x900; shot social social-deliveries $lang $theme 1440x900; shot social social-webhooks $lang $theme 1440x900
  # Post text, the cover each network gets (#2590), dark: Telegram's photo with its caption, the photo then the text as
  # a reply (a post longer than a caption), Bluesky's uploaded card and Mastodon's card from the page's link preview.
  if [[ $theme == dark ]]; then
    shot social social-cover $lang $theme 1440x900; shot social social-cover-reply $lang $theme 1440x900
    shot social social-cover-bluesky $lang $theme 1440x900; shot social social-cover-mastodon $lang $theme 1440x900
    shot social social-cover-reply $lang $theme 1024x820
  fi
  shot social "" $lang $theme 1024x820
  # Site: the settings, the menu, search engines with a new redirect, a new page, own domains, the page editor.
  shot site "" $lang $theme 1440x900; shot site site-menu $lang $theme 1440x900; shot site site-seo $lang $theme 1440x900
  shot site site-pages $lang $theme 1440x900; shot site site-domains $lang $theme 1440x900; shot site site-page $lang $theme 1440x900
  shot site "" $lang $theme 1024x820
  dub_shots "$theme"
  # Pause new uploads: three files sending, three queued and a pre-encode running (off), then the same queue after
  # Pause new uploads (what runs finishes, nothing new starts) and after Pause everything now; wide and narrow.
  for scene in upload-queue-running upload-paused-new upload-paused-all; do
    shot uploads $scene $lang $theme 1440x900; shot uploads $scene $lang $theme 1024x820
  done
  # Slow and broken internet: what each upload's row says and its buttons; wide and narrow.
  for scene in upload-line-good upload-line-slow upload-line-offline upload-line-needs-you upload-line-ends upload-line-processed; do
    shot uploads $scene $lang $theme 1440x900
  done
  shot uploads upload-line-needs-you $lang $theme 1024x820; shot uploads upload-line-processed $lang $theme 1024x820
  shot uploads preencode $lang $theme 1440x900
  # Upload parity (§15): a file's details and thumbnail, a template's inputs and its values, and the options.
  shot uploads upload-tags $lang $theme 1440x900
  shot uploads upload-details $lang $theme 1440x900; shot uploads upload-template $lang $theme 1440x900
  shot uploads upload-template-applied $lang $theme 1440x900; shot uploads upload-options $lang $theme 1440x900
  # Content → Posts: the list, Scheduled, New post, a poll, two images, an article's Edit, a locked Edit, Delete with Undo.
  shot posts "" $lang $theme 1440x900; shot posts posts-scheduled $lang $theme 1440x900; shot posts posts-new $lang $theme 1440x900; shot posts posts-poll $lang $theme 1440x900; shot posts posts-image $lang $theme 1440x900; shot posts posts-edit $lang $theme 1440x900; shot posts posts-locked $lang $theme 1440x900; shot posts posts-deleted $lang $theme 1440x900; shot posts posts-share $lang $theme 1440x900
  shot posts "" $lang $theme 1024x820; shot posts posts-new $lang $theme 1024x820
  shot posts posts-sources $lang $theme 1440x900
  shot captions captions-editor $lang $theme 1024x820; shot reports "" $lang $theme 1024x820; shot brand "" $lang $theme 1024x820
  # The editor (19.5): a cut timeline of two clips.
  shot timeline editor $lang $theme 1440x900; shot timeline editor $lang $theme 1024x700; shot timeline editor-save-failed $lang $theme 1440x900
  # Titles (19.5 + 19.9): a bilingual lower third in the brand kit's look and a centred title.
  shot timeline editor-titles $lang $theme 1440x900; shot timeline editor-titles $lang $theme 1024x700
  # Server Studio Projects (§4b): loaded channel video with caption timing review banner and completed export.
  shot timeline editor-server $lang $theme 1440x900
  # Customization → Profile (§11): as saved, edited, with problems, saved, and the picture and banner crops.
  shot customization "" $lang $theme 1440x900; shot customization profile-edit $lang $theme 1440x900
  shot customization profile-errors $lang $theme 1440x900; shot customization profile-saved $lang $theme 1440x900
  shot customization profile-crop $lang $theme 1440x900; shot customization profile-cover $lang $theme 1440x900
  shot customization "" $lang $theme 1024x820
  # Customization → Layout (§11b): the sections, moved, the tabs, the types, a form, its problems, an edit.
  shot customization layout-sections $lang $theme 1440x900; shot customization layout-moved $lang $theme 1440x900
  shot customization layout-tabs $lang $theme 1440x900; shot customization layout-add $lang $theme 1440x900
  shot customization layout-form $lang $theme 1440x900; shot customization layout-errors $lang $theme 1440x900
  shot customization layout-edit $lang $theme 1440x900; shot customization layout-sections $lang $theme 1024x820
  # Customization → Design (§11c): the draft, a block, an adjusted colour, Undo publish, Restore, a stale draft, the offer.
  shot customization design $lang $theme 1440x900; shot customization design-block $lang $theme 1440x900
  shot customization design-colour $lang $theme 1440x900; shot customization design-published $lang $theme 1440x900
  shot customization design-restore $lang $theme 1440x900; shot customization design-conflict $lang $theme 1440x900
  shot customization design-upsell $lang $theme 1440x900; shot customization design $lang $theme 1024x820
  # Move from YouTube (AUN-YT-IMPORT): every step, the browser wait, the Terms pause, the finished import and
  # the cancel question; the pick list and the review in the narrow window too.
  shot youtube "" $lang $theme 1440x900
  for scene in youtube-browser youtube-listing youtube-pick youtube-files youtube-review youtube-import youtube-terms youtube-done youtube-csv-failed youtube-cancel; do
    shot youtube $scene $lang $theme 1440x900
  done
  shot youtube youtube-pick $lang $theme 1024x820; shot youtube youtube-review $lang $theme 1024x820
  if [[ $theme == dark ]]; then
    for state in setup onair weak poor reconnecting end ended ready access obs retry camera mic busy missing refused elsewhere silent muted camera-lost mic-busy; do
      shot live live-device-$state "$lang" dark 1440x900
      # The smallest window, and the window of a 1366x768 laptop at 150%
      shot live live-device-$state "$lang" dark 1024x700
      shot live live-device-$state "$lang" dark 911x512
    done
    # Snapped to half the screen in one step: the sidebar becomes the rail and the whole page stays inside
    shot live live-device-ready "$lang" dark 1440x900 1024x700
  fi
  # A new person's way to go live in order, and each message beside what caused it, in the smallest window too
  if [[ $theme == dark ]]; then
    for scene in $(python3 scripts/live-way-scenes.py); do
      if [[ $scene == live-way-* ]]; then shot live "$scene" "$lang" dark 1440x900; fi
      shot live "$scene" "$lang" dark 1024x700
    done
  fi
  # Live planning (wiki E17): a planned stream, the premiere form and a premiere's own page.
  shot live live-plan $lang $theme 1440x900; shot live live-premiere $lang $theme 1440x900; shot live live-premiere-manage $lang $theme 1440x900; shot live live-tags $lang $theme 1440x900
  # Settings (§14): General with Move channel (filled in, then sent), an upload default in the editor and Delete
  # channel; Permissions with the team, the activity log and the invite suggestions.
  shot general "" $lang $theme 1440x900; shot general general-move $lang $theme 1440x900; shot general general-offer $lang $theme 1440x900
  shot general general-template $lang $theme 1440x900; shot general general-delete $lang $theme 1440x900; shot general "" $lang $theme 1024x820
  shot permissions "" $lang $theme 1440x900; shot permissions permissions-activity $lang $theme 1440x900; shot permissions permissions-invite $lang $theme 1440x900
done

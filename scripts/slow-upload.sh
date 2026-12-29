#!/usr/bin/env bash
# A real file to QA over a slow line that breaks, in real time (slow-upload.yml, by hand): SlowUploadTests on Linux and
# Windows. The process ends in the middle as in a crash; later there is no internet at all for two minutes.
# Usage: slow-upload.sh broken|fast <built checkout> <name>
# CUT=5-20: a connection lives that many seconds. PAUSE_S: the person pauses it that long. LIMIT_PERCENT: sent per file.
set -euo pipefail
: "${SLOW_LINE:?}" "${QA_SEED_PASSWORD:?}" "${FILE_MB:?}"
kind=$1 checkout=$2 name=$3
LINE=${LINE:-slow-broken} CUT_MODE=${CUT_MODE:-reset} LIMIT_PERCENT=${LIMIT_PERCENT:-115}
CONTROL=http://127.0.0.1:9401
out=$PWD/slow-upload
work=$PWD/slow-work/$name
mkdir -p "$out" "$work"
native() { if command -v cygpath > /dev/null; then cygpath -m "$1"; else echo "$1"; fi; }
say() { echo "$(date -u +%H:%M:%S) $*" | tee -a "$out/$name.txt"; }

line() {
  curl -s -X POST "$CONTROL/quit" > /dev/null || true
  sleep 1
  node "$SLOW_LINE" --port 9400 --control 9401 "$@" >> "$work/line.txt" 2>&1 &
  curl --retry 20 --retry-connrefused --retry-delay 1 -sf "$CONTROL/stats" > /dev/null
  say "line: $*"
}

part() { # start|go-on|whole, then the line for it ("" keeps the one there is)
  local ready="$work/ready-$1"
  rm -f "$ready" "$ready.signed-in"
  AUN_SLOW_UPLOAD=$1 AUN_SLOW_READY=$(native "$ready") AUN_SLOW_STORE=$(native "$work/store") AUN_SLOW_FILE=$(native "$work/clip.mp4") \
    AUN_SLOW_STORY=$(native "$out/$name.txt") AUN_SLOW_PAUSE_S=${PAUSE_S:-} HTTPS_PROXY=http://127.0.0.1:9400 \
    dotnet test "$checkout/tests/AlUmmahNow.CoreBridge.Native.Tests" -c Release --no-build --filter "FullyQualifiedName~SlowUploadTests" \
    > "$work/$1.txt" 2>&1 &
  test=$!
  while [ ! -e "$ready.signed-in" ]; do
    kill -0 "$test" 2> /dev/null || { say "FAILED: not signed in"; tail -30 "$work/$1.txt"; return 1; }
    sleep 1
  done
  shift
  if [ -n "${1:-}" ]; then line "$@"; fi
  : > "$ready"
}

number() { curl -s "$CONTROL/stats" | jq "$1"; }

seconds=12
kbps=$((FILE_MB * 8000 / seconds - 64))
ffmpeg -loglevel error -y -f lavfi -i "smptehdbars=size=1280x720:rate=30" -f lavfi -i "sine=frequency=440:sample_rate=44100" \
  -vf "noise=alls=12:allf=t" -t $seconds -c:v libx264 -pix_fmt yuv420p -b:v "${kbps}k" -minrate "${kbps}k" -maxrate "${kbps}k" \
  -bufsize "${kbps}k" -x264-params nal-hrd=cbr -c:a aac -b:a 64k "$(native "$work/clip.mp4")"
bytes=$(wc -c < "$work/clip.mp4" | tr -d ' ')
say "file: $bytes bytes"

line --line good
if [ "$kind" = fast ]; then
  part whole
  wait "$test" || { say "FAILED"; tail -30 "$work/whole.txt"; exit 1; }
  exit 0
fi

began=$SECONDS
part start --line "$LINE" --cut-mode "$CUT_MODE" ${CUT:+--cut "$CUT"}
wait "$test" || true # it ends itself
grep -q "as in a crash" "$out/$name.txt" || { say "FAILED before the crash"; tail -30 "$work/start.txt"; exit 1; }
sent=$(number .up) cuts=$(number .cuts)
say "ended after $((SECONDS - began)) s: $sent bytes sent, $cuts breaks"

line --line good
part go-on --line "$LINE" --cut-mode "$CUT_MODE" ${CUT:+--cut "$CUT"} --seed 2
sleep 180
curl -s -X POST "$CONTROL/offline" > /dev/null
say "no internet"
sleep 120
curl -s -X POST "$CONTROL/online" > /dev/null
say "internet is back"
rc=0
wait "$test" || { rc=1; say "FAILED"; tail -30 "$work/go-on.txt"; }
sent=$((sent + $(number .up))) cuts=$((cuts + $(number .cuts)))
say "after $((SECONDS - began)) s: $sent bytes sent for $bytes, $cuts breaks"
curl -s -X POST "$CONTROL/quit" > /dev/null || true
[ "$sent" -le $((bytes * LIMIT_PERCENT / 100)) ] || { say "FAILED: more than $LIMIT_PERCENT % of the file"; rc=1; }
exit $rc

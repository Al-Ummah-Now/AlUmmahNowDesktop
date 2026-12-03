#!/usr/bin/env bash
set -euo pipefail

exe=$1
out=$2
app_id=${3:-}
profile=$(mktemp -d)
trap 'rm -rf "$profile"' EXIT

launch() {
  local name=$1
  shift
  dbus-run-session -- xvfb-run -a -s "-screen 0 1280x800x24" bash -s -- "$out/$name" "$app_id" "$@" <<'SMOKE' 2>&1 | tee "$out/$name.log"
frame=$1
app_id=$2
shift 2
openbox &
sleep 2
"$@" & pid=$!
trap 'kill "$pid" 2>/dev/null || true' EXIT
sleep 20
import -window root "$frame.png"
if ! kill -0 "$pid" 2>/dev/null; then
  echo "RESULT FAIL (the app exited)"
  exit 1
fi
if [[ -n "$app_id" ]]; then
  # A sandbox's window PID is in a different namespace. Openbox does not own any client window.
  xdotool search --onlyvisible --name 'Al Ummah Now|الأمة الآن'
else
  xdotool search --onlyvisible --pid "$pid"
fi || { echo "RESULT FAIL (running, no window)"; exit 1; }
echo "RESULT PASS (a window after 20 s)"
SMOKE
}

if [[ $exe == */* ]]; then
  binary=$exe
  exe=${exe##*/}
else
  binary=$exe
fi
if [[ -z "$app_id" ]]; then
  "$(dirname "$(readlink -f "$(command -v "$binary")")")/AlUmmahNowCrashReporter" --version
  export XDG_CONFIG_HOME="$profile/clean/config" XDG_STATE_HOME="$profile/clean/state"
  launch installed "$binary"
  export XDG_CONFIG_HOME="$profile/seeded/config" XDG_STATE_HOME="$profile/seeded/state"
else
  flatpak run --command="/app/lib/$exe/AlUmmahNowCrashReporter" "$app_id" --version
  launch installed flatpak run "$app_id"
  # shellcheck disable=SC2016
  mapfile -t xdg < <(flatpak run --command=sh "$app_id" -c 'printf "%s\n" "$XDG_CONFIG_HOME" "${XDG_STATE_HOME:-$HOME/.local/state}"')
  export XDG_CONFIG_HOME="${xdg[0]}" XDG_STATE_HOME="${xdg[1]}"
fi
config="$XDG_CONFIG_HOME/$exe"
state="$config"
if [[ "$exe" == alummahnow-studio ]]; then
  state="$XDG_STATE_HOME/$exe"
fi
mkdir -p "$config" "$state"
echo '{"Language":"ar"}' > "$config/settings.json"
echo '{"Enabled":true,"LastChecked":"2026-01-15T12:00:00Z"}' > "$state/updates.json"
if [[ -z "$app_id" ]]; then
  TZ=America/New_York launch installed-ar-eastern "$binary"
else
  launch installed-ar-eastern flatpak run --env=TZ=America/New_York "$app_id"
fi
if grep -q 'Could not format the last update check' "$out/installed-ar-eastern.log"; then
  echo "The saved update check required fallback text"
  exit 1
fi

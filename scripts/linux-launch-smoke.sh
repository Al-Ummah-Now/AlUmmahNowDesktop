#!/usr/bin/env bash
set -euo pipefail

exe=$1
out=$2
profile=$(mktemp -d)
trap 'rm -rf "$profile"' EXIT

launch() {
  local name=$1
  dbus-run-session -- xvfb-run -a -s "-screen 0 1280x800x24" bash -s -- "$exe" "$out/$name" <<'SMOKE' 2>&1 | tee "$out/$name.log"
openbox &
sleep 2
"$1" & pid=$!
trap 'kill "$pid" 2>/dev/null || true' EXIT
sleep 20
import -window root "$2.png"
if ! kill -0 "$pid" 2>/dev/null; then
  echo "RESULT FAIL (the app exited)"
  exit 1
fi
if ! xdotool search --onlyvisible --pid "$pid" >/dev/null; then
  echo "RESULT FAIL (running, no window)"
  exit 1
fi
echo "RESULT PASS (a window after 20 s)"
SMOKE
}

export XDG_CONFIG_HOME="$profile/clean/config" XDG_STATE_HOME="$profile/clean/state"
launch installed
export XDG_CONFIG_HOME="$profile/seeded/config" XDG_STATE_HOME="$profile/seeded/state"
config="$XDG_CONFIG_HOME/$exe"
state="$config"
if [[ "$exe" == alummahnow-studio ]]; then
  state="$XDG_STATE_HOME/$exe"
fi
mkdir -p "$config" "$state"
echo '{"Language":"ar"}' > "$config/settings.json"
echo '{"Enabled":true,"LastChecked":"2026-01-15T12:00:00Z"}' > "$state/updates.json"
TZ=America/New_York launch installed-ar-eastern
if grep -q 'Could not format the last update check' "$out/installed-ar-eastern.log"; then
  echo "The saved update check required fallback text"
  exit 1
fi

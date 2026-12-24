#!/usr/bin/env bash
# Run inside a dedicated dbus-run-session and Xvfb display, after scripts/go-live-devices.sh.
set -euo pipefail
export LC_ALL=C.UTF-8 GDK_BACKEND=x11 GSK_RENDERER=cairo LIBGL_ALWAYS_SOFTWARE=1 GTK_A11Y=atspi
# Studio keeps its sign-in in the desktop's keyring
printf trial | gnome-keyring-daemon --unlock --components=secrets >/dev/null
openbox &
wm=$!
trap 'kill "$wm" 2>/dev/null || true' EXIT
sleep 2
/usr/bin/python3 -u "${@:-scripts/try-go-live.py}"

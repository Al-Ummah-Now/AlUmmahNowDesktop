#!/usr/bin/env bash
# Run inside a dedicated dbus-run-session and Xvfb display.
set -euo pipefail
export LC_ALL=C.UTF-8 GDK_BACKEND=x11 GSK_RENDERER=cairo LIBGL_ALWAYS_SOFTWARE=1 GTK_A11Y=atspi
XDG_CONFIG_HOME="$(mktemp -d)"
export XDG_CONFIG_HOME
openbox &
wm=$!
xcompmgr -n &
compositor=$!
trap 'kill "$compositor" "$wm" 2>/dev/null || true' EXIT
sleep 2
/usr/bin/python3 -u scripts/try-pip.py

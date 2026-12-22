#!/usr/bin/env bash
# Run inside a dedicated dbus-run-session and Xvfb display.
set -euo pipefail
export LC_ALL=C.UTF-8 GDK_BACKEND=x11 GSK_RENDERER=cairo LIBGL_ALWAYS_SOFTWARE=1 GTK_A11Y=atspi
XDG_CONFIG_HOME="$(mktemp -d)"
export XDG_CONFIG_HOME
# Xfce's window manager composites, and knows the shadow GTK draws around its windows: the edges that resize them are in it.
xfwm4 --compositor=on --vblank=off &
wm=$!
trap 'kill "$wm" 2>/dev/null || true' EXIT
# An app that starts first gets a window with no shadow and no edges.
timeout 30 bash -c 'until xprop -root _NET_SUPPORTED | grep -q _GTK_FRAME_EXTENTS; do sleep .2; done'
sleep 1
/usr/bin/python3 -u scripts/try-pip.py

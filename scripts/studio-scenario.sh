#!/usr/bin/env bash
# Runs one Studio scenario under Xvfb and captures the screen.
# Usage: studio-scenario.sh <lang> <tab> <automation> <name> <output-dir> [watch-dir] [scene] [demo: 1|0]
# demo=1 (default) shows canned accounts and channels; demo=0 starts signed out.
export AUN_LANG=$1 AUN_TAB=$2 AUN_AUTOMATION=$3 AUN_EXIT_AFTER=${AUN_EXIT_AFTER:-22} AUN_WATCH_DIR=${6:-} AUN_SCENE=${7:-} AUN_DEMO=${8:-1}
name=$4 out=$5
export XDG_CONFIG_HOME=$(mktemp -d) XDG_STATE_HOME=$(mktemp -d) AUN_SIMULATE_UPLOADS=1
# GTK's cairo renderer repaints only the damaged part of each frame, and a glyph's antialiased edge can fall just
# outside it: replaced text left specks of the old text in the frames (ticks between the words of a switched
# channel's name). Paint every frame whole.
export GSK_DEBUG=${GSK_DEBUG:-full-redraw}
openbox &
# Notification popovers and the account menu have round corners and a glow on composited desktops, as people have.
if [[ $AUN_SCENE == notifications-* || $AUN_SCENE == channels* ]] && command -v xcompmgr >/dev/null; then
  xcompmgr -n &
fi
sleep 2
# Xvfb starts the pointer at the screen's centre, over whatever control the layout puts there, and GTK then shows that
# control's tooltip in the frame. Park it in the bottom corner (the window's edge) before the window opens.
command -v xdotool >/dev/null && xdotool mousemove 100000 100000
# Review shots: a compositor, so translucent menus show the window behind them, blurred.
if [ -n "${AUN_COMPOSITOR:-}" ] && command -v picom >/dev/null; then
  picom --backend xrender --blur-method kernel --blur-kern 15x15gaussian --blur-background >/dev/null 2>&1 &
  sleep 1
fi
dotnet src/AlUmmahNow.Studio.Linux/bin/Release/net9.0/alummahnow-studio.dll &
app=$!
sleep 12
# AUN_RESIZE (WIDTHxHEIGHT): the desktop resizes the open window in one step, as when it snaps to half the screen.
if [ -n "${AUN_RESIZE:-}" ]; then
  window=$(xdotool search --onlyvisible --pid "$app" | tail -1)
  xdotool windowsize --sync "$window" "${AUN_RESIZE%x*}" "${AUN_RESIZE#*x}"
  xdotool getwindowgeometry "$window"
fi
sleep 3
if command -v python3 >/dev/null && python3 -c "import pyatspi" 2>/dev/null; then
  python3 scripts/atspi-dump.py alummahnow-studio "$out/$name.atspi.txt" || true
fi
sleep 2
import -window root ${AUN_RESIZE:+-crop "$AUN_RESIZE+0+0" +repage} "$out/$name.png"
# AUN_ATSPI_PRESS: press this control and read the app again ($name.pressed.atspi.txt), after the frame.
if [ -n "${AUN_ATSPI_PRESS:-}" ]; then
  python3 scripts/atspi-dump.py alummahnow-studio /dev/null "$AUN_ATSPI_PRESS" || true
  # AUN_PRESS_RESTARTS=1: the control starts Studio again; what is read then is the new one, once it is up.
  sleep "$([ -n "${AUN_PRESS_RESTARTS:-}" ] && echo 15 || echo 1)"
  python3 scripts/atspi-dump.py alummahnow-studio "$out/$name.pressed.atspi.txt" || true
  [ -z "${AUN_PRESS_RESTARTS:-}" ] || import -window root "$out/$name.pressed.png"
fi
wait $app
while [ -n "${AUN_PRESS_RESTARTS:-}" ] && pgrep -f alummahnow-studio.dll >/dev/null; do sleep 1; done

"""Openbox, xdotool and GTK accessibility for try-go-live.py."""
import json
import os
from pathlib import Path
import re
import subprocess as sp
import tempfile
from time import sleep

import pyatspi

NAME = json.loads(Path("brands/default/desktop.json").read_text(encoding="utf-8"))["linux"]["studio"]["name"]
private = Path(tempfile.mkdtemp())  # Never uploaded
exe = ["dotnet", f"src/AlUmmahNow.Studio.Linux/bin/Release/net9.0/{NAME}.dll"]
capture = ["-f", "x11grab", "-draw_mouse", "1", "-framerate", "15", "-video_size", "1600x900", "-i", os.environ.get("DISPLAY", ""),
           "-f", "pulse", "-i", "trial_speaker.monitor"]
browser_args = []
url_file = private / "url"
log_file = private / "state" / NAME / "logs/studio.log"
NET = Path("/sys/fs/cgroup/studio-trial")
app_pid = 0


def run(*args):
    return sp.check_output(list(map(str, args)), text=True).strip()


def prepare(language):
    """Settings a person would have chosen, and a browser launcher that hands Studio's address to the trial's Chrome."""
    settings = private / "config" / NAME / "settings.json"
    settings.parent.mkdir(parents=True)
    settings.write_text(json.dumps({"Language": language, "SendCrashReports": False}))
    tools = private / "bin"
    tools.mkdir()
    opener = tools / "xdg-open"
    opener.write_text(f'#!/bin/sh\numask 077\nprintf %s "$1" > "{url_file}"\n')
    opener.chmod(0o755)
    os.environ.update(XDG_CONFIG_HOME=str(private / "config"), XDG_STATE_HOME=str(private / "state"),
                      PATH=f"{tools}:{os.environ['PATH']}")
    sp.check_call(["sudo", "mkdir", "-p", NET])


def launch(environment):
    global app_pid
    # Studio alone is in this group, so that only its network is cut
    app = sp.Popen(["sh", "-c", f'echo $$ | sudo tee {NET}/cgroup.procs >/dev/null; exec "$@"', "studio", *exe],
                   env=environment, stderr=sp.DEVNULL)
    app_pid = app.pid
    return app


def in_use():
    """The devices Studio holds: its open camera files and its recordings at the sound server."""
    held = set()
    for file in Path(f"/proc/{app_pid}/fd").iterdir():
        try:
            if os.readlink(file).startswith("/dev/video"):
                held.add("webcam")
        except OSError:  # Closed meanwhile
            pass
    if f'application.process.id = "{app_pid}"' in run("pactl", "list", "source-outputs"):
        held.add("microphone")
    return held


def network(on):
    for tables in ("iptables", "ip6tables"):
        sp.check_call(["sudo", tables, "-D" if on else "-I", "OUTPUT", "!", "-o", "lo", "-m", "cgroup", "--path", NET.name, "-j", "DROP"])


def key(chord):
    run("xdotool", "key", "--delay", "60", chord)


def write(text):
    sp.run(["xclip", "-selection", "clipboard"], input=text, text=True, check=True)
    key("ctrl+a")
    key("ctrl+v")


def mouse(action, x=0, y=0):
    if action == "move":
        run("xdotool", "mousemove", x, y)
    elif action in ("down", "up"):
        run("xdotool", "mousedown" if action == "down" else "mouseup", 1)
    else:
        run("xdotool", "click", 5 if action == "wheel" else 4)


def pointer():
    return tuple(map(int, re.findall(r"\d+", run("xdotool", "getmouselocation"))[:2]))


def bounds(window):
    details = run("xwininfo", "-id", window)
    return tuple(int(re.search(field + r":\s+(-?\d+)", details)[1])
                 for field in ("Absolute upper-left X", "Absolute upper-left Y", "Width", "Height"))


def windows(pid):
    found = [int(x, 16) for x in re.findall("0x[0-9a-fA-F]+", run("xprop", "-root", "_NET_CLIENT_LIST_STACKING"))]
    return [w for w in found if run("xprop", "-id", w, "_NET_WM_PID").split()[-1] == str(pid)]


def place(window, x, y, width, height):
    run("xdotool", "windowsize", "--sync", window, width, height, "windowmove", window, x, y, "windowactivate", window)


def walk(node):
    if node is None:
        return
    yield node
    for child in node:
        yield from walk(child)


def focused(node):
    node.clear_cache_single()
    return node.getState().contains(pyatspi.STATE_FOCUSED) or any(focused(child) for child in node if child)


def rests(nodes):
    """Whether one of them has the focus and keeps it: Studio may still be working through the last keys."""
    if not any(map(focused, nodes)):
        return False
    sleep(.4)
    return any(map(focused, nodes))


def reach(window, role, text, contains):
    """Moves the keyboard's focus to a control, as Tab does for a person. The mouse cannot be aimed: GTK 4 leaves the
    padding of every parent out of the rectangles it reports, so a deep button is drawn some 50 pixels away from them."""
    run("xdotool", "windowactivate", "--sync", window)
    wanted = [n[5] for n in controls(window) if n[0] == role and n[4] and (n[1] == text or contains and text in n[1])]
    if not wanted:
        return False
    chord = "Tab"
    for _ in range(90):
        seen = any(map(focused, wanted))
        if seen and rests(wanted):
            return True
        if seen:  # Went past it
            chord = "shift+Tab"
        key(chord)
        sleep(.12)
    return False


def open_page(window, name):
    """Opens a page from the side list with the arrow keys and the space bar."""
    run("xdotool", "windowactivate", "--sync", window)
    rows = [n[5] for n in controls(window) if n[0] == "list item"]
    target = next(row for row in rows if any((node.name or "") == name for node in walk(row)))
    for _ in range(120):
        at = next((i for i, row in enumerate(rows) if focused(row)), None)
        if at is not None and rests([target]):
            key("space")
            return
        key("Tab" if at is None else "Down" if at < rows.index(target) else "Up")
        sleep(.3)
    raise RuntimeError(f"The keyboard does not reach the page {name}")


def controls(window):
    """(role, name, rectangle, value, enabled, node) of what shows. The rectangles are only near, see reach()."""
    left, top, _, _ = bounds(window)
    for app in pyatspi.Registry.getDesktop(0):
        if app is None or app.get_process_id() != app_pid:
            continue
        for node in walk(app):
            role = node.getRoleName()
            state = node.getState()
            if not state.contains(pyatspi.STATE_SHOWING):
                continue
            if "button" in role:
                role = "button"
            elif role in ("entry", "text") and state.contains(pyatspi.STATE_EDITABLE):
                role = "edit"
            elif role in ("progress bar", "level bar"):
                role = "meter"
            elif role in ("combo box",):
                role = "choice"
            elif role in ("image", "icon", "picture"):
                role = "image"
            elif role not in ("label", "list item"):
                continue
            r = node.queryComponent().getExtents(pyatspi.WINDOW_COORDS)
            if r.width <= 0 or r.height <= 0:
                continue
            value = ""
            if role == "edit":
                value = node.queryText().getText(0, -1)
            elif role == "meter":
                value = node.queryValue().currentValue
            yield role, node.name or "", (left + r.x, top + r.y, r.width, r.height), value, state.contains(pyatspi.STATE_SENSITIVE), node

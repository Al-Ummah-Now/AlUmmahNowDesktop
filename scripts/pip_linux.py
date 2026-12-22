"""Client geometry under xfwm4, xdotool input and GTK accessibility for try-pip.py."""
import os
import re
import subprocess as sp
import pyatspi

exe = ["dotnet", "src/AlUmmahNow.Linux/bin/Release/net9.0/alummahnow.dll"]
capture = ["-f", "x11grab", "-draw_mouse", "1", "-framerate", "15", "-video_size", "1600x900", "-i", os.environ["DISPLAY"]]
other = ["xmessage", "-title", "Notes", "-geometry", "680x460", "Notes"]


def run(*args):
    return sp.check_output(list(map(str, args)), text=True).strip()


def key(chord):
    run("xdotool", "key", "--delay", "60", chord)


def mouse(action, x=0, y=0):
    if action == "move":
        run("xdotool", "mousemove", x, y)
    else:
        run("xdotool", "mousedown" if action == "down" else "mouseup", 1)


def pointer():
    return tuple(map(int, re.findall(r"\d+", run("xdotool", "getmouselocation"))[:2]))


def stack():
    # xfwm4 says the order once windows are restacked, and always which there are.
    order, known = ([int(x, 16) for x in re.findall("0x[0-9a-fA-F]+", run("xprop", "-root", name))]
                    for name in ("_NET_CLIENT_LIST_STACKING", "_NET_CLIENT_LIST"))
    return [h for h in order if h in known] + [h for h in known if h not in order]


def bounds(hwnd):
    details = run("xwininfo", "-id", hwnd)
    return tuple(int(re.search(field + r":\s+(-?\d+)", details)[1])
                 for field in ["Absolute upper-left X", "Absolute upper-left Y", "Width", "Height"])


def visible(hwnd):
    # GTK draws its own shadow inside the X window and says how wide it is.
    x, y, w, h = bounds(hwnd)
    extents = re.findall(r"\d+", run("xprop", "-id", hwnd, "_GTK_FRAME_EXTENTS").partition("=")[2])
    left, right, top, bottom = map(int, extents) if len(extents) == 4 else (0, 0, 0, 0)
    return x + left, y + top, w - left - right, h - top - bottom


def windows(pid):
    # xmessage (Xt) may have no _NET_WM_PID. Match its explicit title in this private display.
    return [h for h in stack() if str(pid) == run("xprop", "-id", h, "_NET_WM_PID").split()[-1]
            or (pid != viewer_pid and run("xdotool", "getwindowname", h) == "Notes")]


def focus():
    return int(run("xdotool", "getactivewindow"))


def overlap(hwnd, x, y):
    run("xdotool", "windowmove", hwnd, x, y, "windowactivate", "--sync", hwnd)


def maximized(hwnd):
    states = run("xprop", "-id", hwnd, "_NET_WM_STATE")
    return all("_NET_WM_STATE_MAXIMIZED_" + axis in states for axis in ("VERT", "HORZ"))


def walk(node):
    if node is None:
        return
    yield node
    for child in node:
        yield from walk(child)


def focused():
    for app in pyatspi.Registry.getDesktop(0):
        if app is None or app.get_process_id() != viewer_pid:
            continue
        for window in app:
            if window is None or not window.getState().contains(pyatspi.STATE_ACTIVE):
                continue
            for node in walk(window):
                if "button" in node.getRoleName() and node.getState().contains(pyatspi.STATE_FOCUSED):
                    return node.name
    return None


def controls(hwnd):
    title = run("xdotool", "getwindowname", hwnd)
    left, top, _, _ = visible(hwnd)
    for app in pyatspi.Registry.getDesktop(0):
        if app is None or app.get_process_id() != viewer_pid:
            continue
        for window in app:
            if window is None or window.name != title:
                continue
            for node in walk(window):
                role = node.getRoleName()
                if "button" in role:
                    role = "button"
                elif role in ("entry", "text") and node.getState().contains(pyatspi.STATE_EDITABLE):
                    role = "edit"
                elif role != "label":
                    continue
                # GTK4 implements window-relative coordinates even when screen coordinates are unavailable.
                r = node.queryComponent().getExtents(pyatspi.WINDOW_COORDS)
                if r.width <= 0 or r.height <= 0:
                    continue
                value = node.queryText().getText(0, -1) if role == "edit" else ""
                yield role, node.name or "", (left + r.x, top + r.y, r.width, r.height), value

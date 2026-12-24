"""Win32 input and UI Automation for try-go-live.py."""
import ctypes as c
from ctypes import wintypes as w
import json
import os
from pathlib import Path
import subprocess as sp
import sys
import tempfile
from time import sleep
import winreg

import comtypes.client

NAMES = json.loads(Path("brands/default/desktop.json").read_text(encoding="utf-8"))["windows"]["studio"]
user = c.windll.user32
user.SetProcessDPIAware()
uia = comtypes.client.GetModule("UIAutomationCore.dll")
automation = comtypes.client.CreateObject(uia.CUIAutomation, interface=uia.IUIAutomation)
private = Path(tempfile.mkdtemp())  # Never uploaded
exe = [str(Path("src/AlUmmahNow.Studio.Windows/bin/x64/Release/net9.0-windows10.0.22621.0/win-x64", NAMES["exe"] + ".exe").resolve())]
capture = ["-f", "gdigrab", "-draw_mouse", "1", "-framerate", "15", "-i", "desktop"]
# The only speaker is the cable whose other end is the microphone: the page must not play into it
browser_args = ["--mute-audio"]
url_file = private / "url"
data = Path(os.environ["LOCALAPPDATA"]) / NAMES["dataFolder"]
log_file = data / "logs/studio.log"
RULE = "Studio trial"


class Mouse(c.Structure):
    _fields_ = [("x", w.LONG), ("y", w.LONG), ("data", w.DWORD), ("flags", w.DWORD), ("time", w.DWORD), ("extra", c.c_size_t)]


class Keyboard(c.Structure):
    _fields_ = [("vk", w.WORD), ("scan", w.WORD), ("flags", w.DWORD), ("time", w.DWORD), ("extra", c.c_size_t)]


class InputData(c.Union):
    _fields_ = [("mouse", Mouse), ("key", Keyboard)]


class Input(c.Structure):
    _fields_ = [("kind", w.DWORD), ("data", InputData)]


def send(event):
    if user.SendInput(1, c.byref(event), c.sizeof(event)) != 1:
        raise c.WinError()


def prepare(language):
    (data / "settings.json").parent.mkdir(parents=True, exist_ok=True)
    (data / "settings.json").write_text(json.dumps({"Language": language, "SendCrashReports": False}))
    # Studio opens the default browser. On this machine that hands the address over instead of opening a window
    opener = private / "open.py"
    opener.write_text(f"import sys\nopen({str(url_file)!r}, 'w').write(sys.argv[1])\n")
    for scheme in ("http", "https"):
        chosen = rf"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\{scheme}\UserChoice"
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, chosen) as choice:
            browser = winreg.QueryValueEx(choice, "ProgId")[0]
        for root in (winreg.HKEY_CURRENT_USER, winreg.HKEY_LOCAL_MACHINE):
            with winreg.CreateKey(root, rf"Software\Classes\{browser}\shell\open\command") as command:
                winreg.SetValueEx(command, "", 0, winreg.REG_SZ, f'"{sys.executable}" "{opener}" "%1"')
    sp.run(["netsh", "advfirewall", "set", "allprofiles", "state", "on"], check=True, stdout=sp.DEVNULL)
    for window in stack():  # The runner's own log stays out of the recording
        name = c.create_unicode_buffer(128)
        user.GetClassNameW(window, name, len(name))
        if name.value in ("ConsoleWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS"):
            user.ShowWindow(window, 6)


def launch(environment):
    return sp.Popen(exe, env=environment)


def in_use():
    """The devices Studio holds, as Windows' own list behind the camera light tells it."""
    held = set()
    for device in ("webcam", "microphone"):
        place = rf"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\{device}\NonPackaged\{exe[0].replace(chr(92), '#')}"
        try:
            with winreg.OpenKey(winreg.HKEY_CURRENT_USER, place) as key:
                if winreg.QueryValueEx(key, "LastUsedTimeStart")[0] and not winreg.QueryValueEx(key, "LastUsedTimeStop")[0]:
                    held.add(device)
        except FileNotFoundError:
            pass
    return held


def network(on):
    if on:
        sp.check_call(["netsh", "advfirewall", "firewall", "delete", "rule", f"name={RULE}"], stdout=sp.DEVNULL)
    else:
        sp.check_call(["netsh", "advfirewall", "firewall", "add", "rule", f"name={RULE}", "dir=out", "action=block",
                       f"program={exe[0]}"], stdout=sp.DEVNULL)


def key(chord):
    codes = [{"ctrl": 17, "alt": 18, "F4": 115, "a": 65, "Escape": 27, "Enter": 13}[k] for k in chord.split("+")]
    for flags, order in [(0, codes), (2, reversed(codes))]:
        for code in order:
            send(Input(1, InputData(key=Keyboard(code, 0, flags))))
            sleep(.04)


def write(text):
    key("ctrl+a")
    for letter in text:
        for flags in (4, 6):
            send(Input(1, InputData(key=Keyboard(0, ord(letter), flags))))
        sleep(.02)


def mouse(action, x=0, y=0):
    if action in ("wheel", "wheel up"):
        send(Input(0, InputData(mouse=Mouse(0, 0, (-240 if action == "wheel" else 240) & 0xffffffff, 0x800))))
        return
    flags = {"move": 0x8001, "down": 2, "up": 4}[action]
    send(Input(0, InputData(mouse=Mouse(round(x * 65535 / (user.GetSystemMetrics(0) - 1)),
                                        round(y * 65535 / (user.GetSystemMetrics(1) - 1)), 0, flags))))


def pointer():
    p = w.POINT()
    user.GetCursorPos(c.byref(p))
    return p.x, p.y


def stack():
    handles = []

    @c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
    def visit(window, _):
        if user.IsWindowVisible(window):
            handles.append(window)
        return True

    user.EnumWindows(visit, 0)
    return handles[::-1]


def bounds(window):
    r = w.RECT()
    if not user.GetWindowRect(window, c.byref(r)):
        raise c.WinError()
    return r.left, r.top, r.right - r.left, r.bottom - r.top


def windows(pid):
    result = []
    for window in stack():
        owner = w.DWORD()
        user.GetWindowThreadProcessId(window, c.byref(owner))
        if owner.value == pid and min(bounds(window)[2:]) > 160:
            result.append(window)
    return result


def place(window, x, y, width, height):
    user.ShowWindow(window, 9)
    user.MoveWindow(window, x, y, width, height, True)
    user.SetForegroundWindow(window)


ROLES = {uia.UIA_ButtonControlTypeId: "button", uia.UIA_HyperlinkControlTypeId: "button", uia.UIA_EditControlTypeId: "edit",
         uia.UIA_TextControlTypeId: "label", uia.UIA_ComboBoxControlTypeId: "choice", uia.UIA_ImageControlTypeId: "image",
         uia.UIA_ProgressBarControlTypeId: "meter", uia.UIA_ListItemControlTypeId: "list item"}
cache = automation.CreateCacheRequest()
for wanted in (uia.UIA_ControlTypePropertyId, uia.UIA_NamePropertyId, uia.UIA_BoundingRectanglePropertyId, uia.UIA_IsOffscreenPropertyId,
               uia.UIA_IsEnabledPropertyId, uia.UIA_ValueValuePropertyId, uia.UIA_RangeValueValuePropertyId):
    cache.AddProperty(wanted)


def controls(window):
    """(role, name, rectangle, value, enabled) of what shows."""
    nodes = automation.ElementFromHandle(window).FindAllBuildCache(uia.TreeScope_Descendants, automation.CreateTrueCondition(), cache)
    for i in range(nodes.Length):
        node = nodes.GetElement(i)
        role = ROLES.get(node.CachedControlType)
        r = node.CachedBoundingRectangle
        if role is None or r.right <= r.left or r.bottom <= r.top or node.CachedIsOffscreen:
            continue
        value = ""
        if role == "edit":
            value = node.GetCachedPropertyValue(uia.UIA_ValueValuePropertyId)
        elif role == "meter":
            value = node.GetCachedPropertyValue(uia.UIA_RangeValueValuePropertyId)
        yield role, node.CachedName, (r.left, r.top, r.right - r.left, r.bottom - r.top), value, bool(node.CachedIsEnabled)

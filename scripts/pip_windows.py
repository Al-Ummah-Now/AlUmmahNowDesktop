"""Win32 desktop input, stacking and UI Automation observations for try-pip.py."""
import ctypes as c
from ctypes import wintypes as w
from time import sleep

import comtypes.client

user = c.windll.user32
user.SetProcessDPIAware()
uia = comtypes.client.GetModule("UIAutomationCore.dll")
automation = comtypes.client.CreateObject(uia.CUIAutomation, interface=uia.IUIAutomation)
exe = ["src/AlUmmahNow.Windows/bin/x64/Release/net9.0-windows10.0.22621.0/win-x64/AlUmmahNow.exe"]
capture = ["-f", "gdigrab", "-draw_mouse", "1", "-framerate", "15", "-i", "desktop"]
other = ["notepad.exe"]


class Mouse(c.Structure):
    _fields_ = [("x", w.LONG), ("y", w.LONG), ("data", w.DWORD),
                ("flags", w.DWORD), ("time", w.DWORD), ("extra", c.c_size_t)]


class Keyboard(c.Structure):
    _fields_ = [("vk", w.WORD), ("scan", w.WORD), ("flags", w.DWORD),
                ("time", w.DWORD), ("extra", c.c_size_t)]


class InputData(c.Union):
    _fields_ = [("mouse", Mouse), ("key", Keyboard)]


class Input(c.Structure):
    _fields_ = [("kind", w.DWORD), ("data", InputData)]


def send(event):
    if user.SendInput(1, c.byref(event), c.sizeof(event)) != 1:
        raise c.WinError()


def key(chord):
    codes = [{"alt": 18, "Left": 37, "F4": 115, "p": 80, "Escape": 27, "Tab": 9, "space": 32}[k] for k in chord.split("+")]
    for flags, order in [(0, codes), (2, reversed(codes))]:
        for code in order:
            send(Input(1, InputData(key=Keyboard(code, 0, flags))))
            sleep(.04)


def mouse(action, x=0, y=0):
    flags = {"move": 0x8001, "down": 2, "up": 4}[action]
    send(Input(0, InputData(mouse=Mouse(round(x * 65535 / (user.GetSystemMetrics(0) - 1)),
                                        round(y * 65535 / (user.GetSystemMetrics(1) - 1)), 0, flags))))


def pointer():
    p = w.POINT()
    user.GetCursorPos(c.byref(p))
    return p.x, p.y


def stack():
    # EnumWindows walks top to bottom. Return bottom to top, as in EWMH.
    handles = []

    @c.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
    def visit(hwnd, _):
        if user.IsWindowVisible(hwnd):
            handles.append(hwnd)
        return True

    user.EnumWindows(visit, 0)
    return handles[::-1]


def minimize_consoles():
    # Keep the runner's own log out of the recording on this dedicated desktop.
    for hwnd in stack():
        name = c.create_unicode_buffer(128)
        user.GetClassNameW(hwnd, name, len(name))
        if name.value in ("ConsoleWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS"):
            user.ShowWindow(hwnd, 6)
    sleep(.5)


def bounds(hwnd):
    r = w.RECT()
    if not user.GetWindowRect(hwnd, c.byref(r)):
        raise c.WinError()
    return r.left, r.top, r.right - r.left, r.bottom - r.top


def visible(hwnd):
    # The window's rectangle has the invisible borders that resize it: DWM knows what is drawn.
    r = w.RECT()
    if c.windll.dwmapi.DwmGetWindowAttribute(w.HWND(hwnd), 9, c.byref(r), c.sizeof(r)):
        raise c.WinError()
    return r.left, r.top, r.right - r.left, r.bottom - r.top


def windows(pid):
    result = []
    for hwnd in stack():
        owner = w.DWORD()
        user.GetWindowThreadProcessId(hwnd, c.byref(owner))
        if owner.value == pid and min(bounds(hwnd)[2:]) > 160:
            result.append(hwnd)
    return result


def focus():
    return user.GetForegroundWindow()


def overlap(hwnd, x, y):
    user.ShowWindow(hwnd, 9)
    user.MoveWindow(hwnd, x, y, 680, 460, True)
    user.SetForegroundWindow(hwnd)


def maximized(hwnd):
    return bool(user.IsZoomed(hwnd))


def focused():
    return automation.GetFocusedElement().CurrentName


def controls(hwnd):
    root = automation.ElementFromHandle(hwnd)
    nodes = root.FindAll(uia.TreeScope_Descendants, automation.CreateTrueCondition())
    for i in range(nodes.Length):
        node = nodes.GetElement(i)
        kind = node.CurrentControlType
        if kind not in (uia.UIA_ButtonControlTypeId, uia.UIA_TextControlTypeId, uia.UIA_EditControlTypeId):
            continue
        r = node.CurrentBoundingRectangle
        if r.right <= r.left or r.bottom <= r.top or node.CurrentIsOffscreen:
            continue
        role = {uia.UIA_ButtonControlTypeId: "button", uia.UIA_EditControlTypeId: "edit"}.get(kind, "label")
        value = node.GetCurrentPropertyValue(uia.UIA_ValueValuePropertyId) if role == "edit" else ""
        yield role, node.CurrentName, (r.left, r.top, r.right - r.left, r.bottom - r.top), value

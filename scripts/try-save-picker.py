"""Saves the OBS service file through Windows' real save window, from Studio with demo data (.github/workflows/obs-live.yml).

What is in each file is compared, never printed. `--find-cause` tells what happened instead of failing.
"""
import ctypes as c
import json
import os
from pathlib import Path
import subprocess as sp
import sys
from time import monotonic, sleep

import go_live_windows as desktop
from go_live_windows import automation, uia, user

words = json.loads(Path("src/AlUmmahNow.App/I18n/en.json").read_text(encoding="utf-8-sig"))
find_cause = "--find-cause" in sys.argv
MINE = {"mine": True}
failures = []


def until(probe, timeout=15):
    end = monotonic() + timeout
    while monotonic() < end:
        try:
            if found := probe():
                return found
        except Exception:  # A window can go halfway through a read
            pass
        sleep(.25)
    return None


def button(root, name):
    named = automation.CreateAndCondition(automation.CreatePropertyCondition(uia.UIA_NamePropertyId, name),
                                          automation.CreatePropertyCondition(uia.UIA_ControlTypePropertyId, uia.UIA_ButtonControlTypeId))
    return root.FindFirst(uia.TreeScope_Descendants, named) or None


def press(node):
    node.GetCurrentPattern(uia.UIA_InvokePatternId).QueryInterface(uia.IUIAutomationInvokePattern).Invoke()


def dialogs():
    """Every plain Windows dialog, also one that belongs to another window or to the picker's own process."""
    found = []
    for window in desktop.stack():
        name = c.create_unicode_buffer(128)
        user.GetClassNameW(window, name, len(name))
        if name.value == "#32770":
            found.append(window)
    return [automation.ElementFromHandle(window) for window in reversed(found)]


def by_id(root, automation_id, kind):
    both = automation.CreateAndCondition(automation.CreatePropertyCondition(uia.UIA_AutomationIdPropertyId, automation_id),
                                         automation.CreatePropertyCondition(uia.UIA_ControlTypePropertyId, kind))
    return root.FindFirst(uia.TreeScope_Descendants, both) or None


def save_window():
    """The save window's name field and its Save button. The runner has dialogs of its own on the desktop."""
    for dialog in dialogs():
        field, accept = by_id(dialog, "1001", uia.UIA_EditControlTypeId), by_id(dialog, "1", uia.UIA_ButtonControlTypeId)
        if field and accept:
            return field, accept
    return None


def told(path):
    if not path.exists():
        return "no file"
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        if data == MINE:
            return "unchanged"
        return "whole" if data.get("type") == "rtmp_custom" and data["settings"]["server"] and data["settings"]["key"] else "incomplete"
    except ValueError:
        return f"{path.stat().st_size} bytes, not JSON"


def picture(name):
    """Demo data only."""
    from PIL import ImageGrab
    Path("artifacts/obs").mkdir(parents=True, exist_ok=True)
    ImageGrab.grab().save(f"artifacts/obs/{name.replace(' ', '-')}.png")


def save(name, path, answer="ok", wanted="whole"):
    app = sp.Popen(desktop.exe, env={**os.environ, "AUN_DEMO": "1", "AUN_LANG": "en", "AUN_TAB": "live", "AUN_AUTOMATION": "shell", "AUN_WINDOW_SIZE": "1440x900"})
    questions = []
    try:
        window = until(lambda: next(iter(desktop.windows(app.pid)), None), 60)
        root = automation.ElementFromHandle(window)
        key = until(lambda: button(root, words["studio.live.obs.saveService"]), 40)
        user.SetForegroundWindow(window)
        press(key)
        picker = until(save_window, 20)
        if not picker:
            raise RuntimeError("Windows' save window did not open")
        field, accept = picker
        sleep(1)
        # Typed: the window takes no notice of a text that is only put in the field
        value = field.GetCurrentPattern(uia.UIA_ValuePatternId).QueryInterface(uia.IUIAutomationValuePattern)
        for _ in range(3):
            field.SetFocus()
            sleep(.3)
            desktop.write(str(path))
            sleep(.3)
            if value.CurrentValue == str(path):
                break
        else:
            raise RuntimeError("the save window did not take the typed name")
        press(accept)
        for _ in range(24):
            sleep(.25)
            for dialog in dialogs():
                if yes := button(dialog, "Yes"):
                    questions.append("Windows asks to replace")
                    press(yes)
                    sleep(.5)
            if ours := button(root, "Replace file"):
                questions.append(f"Studio asks to replace, a file of {path.stat().st_size if path.exists() else 'no'} bytes is there, answered {answer}")
                press(ours if answer == "ok" else button(root, words["common.cancel"]))
                sleep(1)
        said = [node[1].replace(str(path.parent), "FOLDER") for node in desktop.controls(window) if node[0] == "label" and ("OBS" in node[1] and str(path) in node[1] or "Could" in node[1])]
        result = told(path)
        good = result == wanted and not [q for q in questions if q.startswith("Studio")] and len(questions) < 2
        print(f"{'PASS' if good else 'FAIL'} {name}: {result}; {questions}; Studio says {said}", flush=True)
        if not good:
            failures.append(name)
            picture(name)
    except Exception as error:
        failures.append(name)
        print(f"FAIL {name}: {type(error).__name__}: {error}", flush=True)
        picture(name)
    finally:
        app.kill()
        app.wait()
        sleep(1)


home, drive = Path.home() / "aun-save", Path("C:/aun-save")
for folder in (home, drive):
    folder.mkdir(exist_ok=True)
save("a new file in the home folder", home / "one.json")
save("a new file in a folder on the drive", drive / "two.json")
if find_cause:
    save("a new file, the question answered with no", home / "three.json", "cancel")
(home / "four.json").write_text(json.dumps(MINE))
save("a file with content that is replaced", home / "four.json")
if failures and not find_cause:
    sys.exit("Failed: " + ", ".join(failures))

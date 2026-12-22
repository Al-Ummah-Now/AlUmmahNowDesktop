"""Drive the viewer with real desktop input. Run via .github/workflows/try-pip.yml."""
import json
import os
from pathlib import Path
import re
import shutil
import subprocess as sp
import sys
import tempfile
from time import monotonic, sleep

from PIL import ImageGrab

windows = sys.platform == "win32"
if windows:
    import pip_windows as desktop
else:
    import pip_linux as desktop

lang = os.environ["AUN_LANG"]
strings = json.loads(Path(f"src/AlUmmahNow.App/I18n/{lang}.json").read_text(encoding="utf-8-sig"))
out = Path("artifacts/trial")
out.mkdir(parents=True, exist_ok=True)
movie = out / (("windows-" if windows else "linux-") + lang + ".mp4")
log = (out / "trial.txt").open("w", encoding="utf-8")
children = []


def report(message):
    print(message)
    print(message, file=log, flush=True)


def check(step, ok, values):
    if not ok:
        raise AssertionError(f"{step}: {values}")
    report(f"PASS {step}: {values}")


def wait(description, probe, timeout=6):
    end = monotonic() + timeout
    last = None
    while monotonic() < end:
        if viewer.poll() is not None:
            raise RuntimeError(f"viewer exited {viewer.returncode} waiting for {description}")
        try:
            last = probe()
            if last:
                return last
        except Exception as error:  # A UI tree can disappear halfway through a read.
            last = repr(error)
        sleep(.15)
    raise TimeoutError(f"{description}, last observation {last}")


def shot(name):
    frame = ImageGrab.grab()
    frame.save(out / f"{name}.png")
    if name in ("watch", "above", "moved", "returned", "portrait"):
        # Both fixture title cards have a blue gradient. A clock can keep ticking
        # when a native surface has gone black or is behind another window.
        x, y, w, h = desktop.bounds(current)
        center = (x+w//4, y+h//4, x+3*w//4, y+h//2)
        pixels = frame.crop(center).convert("RGB").resize((48, 32))
        blue = sum(b > 60 and b > r + 32 and b > g for r, g, b in pixels.getdata())
        check(f"{name} picture", blue > 48*32//3, f"{blue}/1536 blue samples in {center}")


def move(x, y, steps=12):
    left, top = desktop.pointer()
    for i in range(1, steps + 1):
        desktop.mouse("move", round(left + (x-left)*i/steps), round(top + (y-top)*i/steps))
        sleep(.023)


def click(x, y, twice=False):
    move(x, y)
    sleep(.18)
    for _ in range(2 if twice else 1):
        desktop.mouse("down")
        sleep(.08)
        desktop.mouse("up")
        sleep(.07)
    sleep(.35)


def find(role, name=None):
    return next((node for node in desktop.controls(current) if node[0] == role
                 and (name is None or node[1] == strings[name])), None)


def press(name=None):
    _, _, (x, y, w, h), _ = wait(name or "search entry", lambda: find("button" if name else "edit", name))
    report(f"click {name or 'search'} at {x+w//2},{y+h//2}")
    click(x+w//2, y+h//2)


def fixtures(folder):
    # The compact player has no clock. Split the real VTT into quarter-second cues,
    # preserving the text and adding the media time. Read that label via UIA/AT-SPI.
    source = Path("tests/fixtures/watch")
    for path in source.glob("*.mp4"):
        shutil.copy(path, folder)
    for path in source.glob("*.vtt"):
        lines = ["WEBVTT", ""]
        for block in path.read_text(encoding="utf-8-sig").strip().split("\n\n")[1:]:
            timing, caption = block.split("\n", 1)
            start, end = map(int, re.findall(r"00:00:(\d+)\.", timing))
            for tick in range(start * 4, end * 4):
                t = tick / 4
                lines += [f"00:00:{t:06.3f} --> 00:00:{t+.25:06.3f}", f"{caption} [{t:.2f}]", ""]
        (folder / path.name).write_text("\n".join(lines), encoding="utf-8")


def cue():
    for role, name, rect, _ in desktop.controls(current):
        match = re.search(r"\[(\d+\.\d\d)\]", name)
        if role == "label" and match and ("بسم" in name or "نتأمل" in name if lang == "ar" else
                                          "In the name" in name or "Today we" in name):
            return float(match[1]), monotonic()
    return None


def sample():
    return wait("visible timestamped caption", cue)


def advancing(step, before, delay=1.15):
    sleep(delay)
    after = sample()
    delta, elapsed = (b-a for a, b in zip(before, after))
    check(step, delta >= .75 and abs(delta-elapsed) < 1,
          f"{before[0]} -> {after[0]}s in {elapsed:.2f}s")
    return after


def clock():
    for role, name, _, _ in desktop.controls(current):
        if role == "label" and "/" in name:
            digits = re.findall(r"(\d+):(\d+)", name)
            if len(digits) == 2:
                return tuple(int(m)*60 + int(s) for m, s in digits)
    return None


def compact():
    global current

    def small():
        for hwnd in desktop.windows(viewer.pid):
            if (windows or hwnd != main) and max(desktop.bounds(hwnd)[2:]) < 620:
                return hwnd
    current = wait("compact window", small)
    wait("compact return button", lambda: find("button", "player.pipReturn"))
    return desktop.bounds(current)


def restored(expected):
    global current
    current = main

    def original():
        handles = desktop.windows(viewer.pid)
        return handles == [main] and all(abs(a-b) <= 2 for a, b in zip(desktop.bounds(main), expected))
    wait(f"single viewer at {expected}", original)
    return desktop.bounds(main)


def back(normal, maximized=False):
    before = sample()
    press("player.pipReturn")
    bounds = restored(normal)
    check("back", desktop.maximized(main) == maximized, f"{bounds} maximized={desktop.maximized(main)}")
    advancing("back with captions", before)


def overlap(bounds):
    x, y, w, h = bounds
    notes = sp.Popen(desktop.other)
    children.append(notes)
    hwnd = wait("other app", lambda: next(iter(desktop.windows(notes.pid)), None))
    desktop.overlap(hwnd, max(0, x-15), max(0, y-15))
    sleep(.5)
    # Click an exposed part of the other app to give it keyboard focus.
    a, b, width, height = desktop.bounds(hwnd)
    click(a+width-55, b+height-75)
    order = desktop.stack()
    focused = desktop.focus()
    x, y, w, h = desktop.bounds(current)
    area = max(0, min(a+width, x+w)-max(a, x)) * max(0, min(b+height, y+h)-max(b, y))
    shot("above")
    check("above", focused == hwnd and area > w*h*.7 and order.index(current) > order.index(hwnd),
          f"overlap={area}px² focus={focused} other={hwnd} pip={current} stack(bottom first)={order}")
    sleep(.8)
    desktop.key("alt+F4")
    wait("other app closed", lambda: hwnd not in desktop.stack())


def drag():
    old = desktop.bounds(current)
    x, y, w, h = old
    dx, dy = (260 if x < 750 else -260), (155 if y < 450 else -155)
    move(x+w//2, y+h//3)
    before = sample()
    desktop.mouse("down")
    try:
        sleep(.15)
        move(x+w//2+dx, y+h//3+dy, 30)
    finally:
        desktop.mouse("up")
    sleep(.35)
    new = desktop.bounds(current)
    check("drag video", abs(new[0]-x-dx) < 35 and abs(new[1]-y-dy) < 35, f"{old} -> {new}")
    advancing("playing through drag", before)
    shot("moved")


def start(short=False):
    global viewer, current, main
    os.environ["AUN_AUTOMATION"] = "watch:fixture-short" if short else "watch:fixture"
    viewer = sp.Popen(desktop.exe)
    children.append(viewer)
    desktop.viewer_pid = viewer.pid
    main = current = wait("watch window", lambda: next((h for h in desktop.windows(viewer.pid)
                                                        if desktop.bounds(h)[2] >= 1000), None), 30)
    wait("first caption", cue, 40)
    advancing("watch", sample(), 2)
    return desktop.bounds(main)


def trial():
    normal = start()
    shot("watch")
    before = sample()
    press("player.pip")
    small = compact()
    check("PiP button", small[2] > small[3], f"{normal} -> {small}")
    advancing("same video", before)
    overlap(small)
    drag()
    press("player.pause")
    wait("paused", lambda: find("button", "player.play"))
    paused = sample()
    sleep(1.65)
    still = sample()
    check("pause", paused[0] == still[0], f"{paused[0]} -> {still[0]}s in {still[1]-paused[1]:.2f}s")
    press("player.play")
    advancing("play", sample())
    back(normal)
    shot("returned")
    if windows:
        x, y, w, _ = normal
        click(x+w//2, y+18, twice=True)
    else:
        # The GTK header contains account and theme buttons on opposite sides in RTL.
        # The GTK window buttons use the runner locale, independently of AUN_LANG.
        _, _, (x, y, w, h), _ = wait("maximize button", lambda: next(
            (node for node in desktop.controls(main) if node[:2] == ("button", "Maximize")), None))
        click(x+w//2, y+h//2)
    wait("maximized watch", lambda: desktop.maximized(main))
    sleep(.4)
    full = desktop.bounds(main)
    press("player.pip")
    compact()
    back(full, True)
    desktop.key("p")
    small = compact()
    sleep(.85)
    desktop.key("p")
    check("P twice", restored(full) == full and desktop.maximized(main),
          f"{full} -> {small} -> {desktop.bounds(main)}")
    press()
    desktop.key("p")
    sleep(.6)
    search = find("edit")
    check("search", search and search[3] == "p" and desktop.bounds(main) == full
          and find("button", "player.pip") and not find("button", "player.pipReturn"),
          f"{search} viewer={desktop.bounds(main)}")
    shot("search")
    desktop.key("Escape")
    restored(full)
    press("player.pip")
    x, y, w, h = compact()
    advancing("before close", sample())
    if windows:
        click(x+(25 if lang == "ar" else w-25), y+18)
    else:
        press("common.close")
    restored(full)
    wait("watch page Play", lambda: find("button", "player.play"))
    stopped = clock()
    sleep(1.35)
    later = clock()
    check("close", stopped == later == (0, 40) and not cue() and viewer.poll() is None
          and find("button", "player.pip") and desktop.maximized(main),
          f"watch pid={viewer.pid} clock={stopped} -> {later}")
    shot("stopped")
    press("player.play")
    advancing("replay", sample())
    press("player.pip")
    compact()
    desktop.key("alt+Left")
    restored(full)
    sleep(.7)
    check("navigate back", find("edit") and not find("button", "player.pip") and not cue() and not clock(),
          f"windows={desktop.windows(viewer.pid)}, watch clock={clock()}")
    shot("home")
    desktop.key("alt+F4")
    viewer.wait(timeout=12)
    normal = start(short=True)
    press("player.pip")
    portrait = compact()
    check("upright", portrait[3] > portrait[2], f"{portrait}")
    advancing("Short", sample())
    shot("portrait")
    wait("Short near end", lambda: (cue() or (0,))[0] >= 14, 16)
    sleep(2.3)
    restored(normal)
    ended = clock()
    check("end", ended and ended[1] == 16 and ended[0] >= 15 and find("button", "player.play"),
          f"clock={ended} windows={desktop.windows(viewer.pid)}")
    shot("ended")
    sleep(1.2)  # Leave the restored watch page visible in the recording.


def run():
    with tempfile.TemporaryDirectory() as tmp:
        fixtures(Path(tmp))
        os.environ.update(AUN_DEMO="1", AUN_DEMO_AUTH="in", AUN_DEMO_LIVE="off", AUN_THEME="light",
                          AUN_FIXTURE_MEDIA=tmp, AUN_DEMO_THUMBS=str(Path("tests/fixtures/viewer-thumbs").resolve()),
                          AUN_WINDOW_SIZE="1280x800", AUN_EXIT_AFTER="0")
        if windows:
            desktop.minimize_consoles()
        recorder = sp.Popen(["ffmpeg", "-y", "-loglevel", "error", *desktop.capture,
                             "-an", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "18",
                             "-pix_fmt", "yuv420p", "-movflags", "+faststart", str(movie)], stdin=sp.PIPE)
        try:
            trial()
        except Exception as error:
            report(f"FAIL {error}")
            shot("failure")
            for hwnd in desktop.windows(viewer.pid):
                report(f"window {hwnd} {desktop.bounds(hwnd)}")
                for node in desktop.controls(hwnd):
                    report(str(node))
            raise
        finally:
            recorder.communicate(b"q", timeout=20)
            for child in children:
                if child.poll() is None:
                    child.terminate()
                    child.wait(timeout=8)
        seconds = float(sp.check_output(["ffprobe", "-v", "error", "-show_entries", "format=duration",
                                         "-of", "csv=p=0", str(movie)]))
        check("recording", recorder.returncode == 0 and 30 <= seconds <= 90, f"{movie} {seconds}s")


if __name__ == "__main__":
    run()

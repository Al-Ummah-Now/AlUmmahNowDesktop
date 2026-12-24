"""Goes live from the real Studio with a virtual camera and microphone, and watches as a viewer on the QA site.

Run by .github/workflows/try-go-live.yml after scripts/go-live-devices.*. Real mouse and keyboard input, a Studio
build without test hooks. The recording starts after the sign-in. The stream is always ended and deleted.
"""
import json
import os
from pathlib import Path
import re
import shutil
from statistics import median
import subprocess as sp
import sys
import tempfile
from threading import Event, Thread
from time import monotonic, sleep, time
import urllib.request

from PIL import ImageGrab
from playwright.sync_api import sync_playwright

import go_live_qa
from go_live_qa import AUTH, EMAIL, WEB, Qa

on_windows = sys.platform == "win32"
if on_windows:
    import go_live_windows as desktop
else:
    import go_live_linux as desktop

lang = os.environ["AUN_LANG"]
words = json.loads(Path(f"src/AlUmmahNow.App/I18n/{lang}.json").read_text(encoding="utf-8-sig"))
out = Path(tempfile.mkdtemp())  # Private: publish() copies what may be seen
name = ("windows-" if on_windows else "linux-") + lang
movie = out / f"{name}.mp4"
log = (out / "trial.txt").open("w", encoding="utf-8")
began = monotonic()
results, failures = {}, []
password = os.environ.pop("QA_SEED_PASSWORD")
os.environ["AUN_ENV"] = "qa"
SCREEN = (1600, 900)
SIDE = 576  # The viewer's window, beside Studio at its smallest width


def secret(text):
    return password in text or re.search(r"eyJ[\w-]{8}|ingest/[0-9a-f-]{36}/", text)


def report(message):
    line = f"{monotonic() - began:6.1f} {message}"
    if secret(line):
        line = f"{monotonic() - began:6.1f} a line that held a secret"
    print(line, flush=True)
    print(line, file=log, flush=True)


def publish():
    """This repository's artifacts are public: nothing leaves the private folder unless its text was read first.
    A run that is stopped before this publishes nothing."""
    log.close()
    public = Path("artifacts/trial")
    public.mkdir(parents=True, exist_ok=True)
    for path in out.iterdir():
        if path.suffix not in (".png", ".mp4", ".m4s") and secret(path.read_text(encoding="utf-8")):
            failures.append(f"a secret in {path.name}, which is not published")
        else:
            shutil.copy(path, public)


def check(step, ok, values):
    """A failed measurement is kept and the trial goes on: a run on QA is worth more than its first fault."""
    results[step] = {"pass": bool(ok), "values": values}
    if not ok:
        failures.append(step)
    report(f"{'PASS' if ok else 'FAIL'} {step}: {values}")


def wait(description, probe, timeout=15, pause=.25):
    end = monotonic() + timeout
    last = None
    while monotonic() < end:
        if studio.poll() is not None:
            raise RuntimeError(f"Studio exited {studio.returncode} waiting for {description}")
        try:
            last = probe()
            if last:
                return last
        except Exception as error:  # A UI tree can disappear halfway through a read
            last = repr(error)
        sleep(pause)
    raise TimeoutError(f"{description}, last observation {str(last)[:300]}")


def word(key):
    return words[key].replace("_", "")


def find(role, text=None, contains=False):
    for node in desktop.controls(window):
        if node[0] == role and (text is None or node[1] == text or contains and text in node[1]):
            return node
    return None


def move(x, y, steps=10):
    left, top = desktop.pointer()
    for i in range(1, steps + 1):
        desktop.mouse("move", round(left + (x - left) * i / steps), round(top + (y - top) * i / steps))
        sleep(.02)


def click(x, y):
    move(x, y)
    sleep(.15)
    desktop.mouse("down")
    sleep(.07)
    desktop.mouse("up")
    sleep(.3)


def reach(role, text, contains=False, timeout=15):
    """Finds an enabled control, scrolling the page to it as a person would."""
    lost = 0

    def probe():
        nonlocal lost
        node = find(role, text, contains)
        if node and node[4]:
            x, y, w, h = node[2]
            a, b, width, height = desktop.bounds(window)
            if b + 60 < y + h / 2 < b + height - 20:
                return node
            move(a + width // 3, b + height // 2, 3)
            desktop.mouse("wheel" if y > b + height // 2 else "wheel up")
            sleep(.4)
        elif node is None and on_windows:  # What is scrolled away is not in the list
            a, b, width, height = desktop.bounds(window)
            move(a + width // 3, b + height // 2, 3)
            desktop.mouse("wheel" if lost // 8 % 2 == 0 else "wheel up")
            lost += 1
            sleep(.4)
    return wait(f"{role} {text}", probe, timeout)


def choose(role, text, contains=False, timeout=15):
    """Puts the mouse on a control, or on Linux the keyboard's focus, and uses it."""
    if on_windows:
        _, _, (x, y, w, h), _, _ = reach(role, text, contains, timeout)
        click(x + w // 2, y + h - 14 if role == "edit" else y + h // 2)
    else:
        wait(f"{role} {text}", lambda: desktop.reach(window, role, text, contains), timeout + 15)
        if role == "button":
            desktop.key("space")


def press(text, contains=False, timeout=15):
    report(f"press \"{text}\"")
    choose("button", text, contains, timeout)


def shot(label):
    frame = ImageGrab.grab()
    frame.save(out / f"{label}.png")
    return frame


def labels():
    return [node[1] for node in desktop.controls(window) if node[0] == "label" and node[1]]


def shows(key):
    return word(key) in labels()


def decode(cells, now):
    code = 0
    for light in cells:
        code = code << 1 | light
    value = code >> 8
    if (value ^ value >> 8 ^ value >> 16 ^ value >> 24 ^ 0xa5) & 255 != code & 255:
        return None
    turn = 2 ** 32 * 10
    return value * 10 + round((now - value * 10) / turn) * turn


def preview():
    """The camera's clock in Studio's own preview, read from the screen: (clock, delay in seconds)."""
    picture = find("image", word("studio.device.camera"))
    if picture is None:
        return None
    x, y, w, h = picture[2]
    screen = ImageGrab.grab()
    now = time() * 1000
    frame = screen.convert("L").load()
    width, height = min(w, h * 16 / 9), min(h, w * 9 / 16)
    left, top = x + (w - width) / 2, y + (h - height) / 2 + height * 624 / 720
    # Linux reports the picture's place without the padding around it: the clock is where its check value and the time agree
    for down in range(0, 1 if on_windows else 120, 6):
        for right in range(0, 1 if on_windows else 90, 4):
            across = [round(left + right + width * (172 + 24 * i) / 1280) for i in range(40)]
            if across[-1] < SCREEN[0] and top + down < SCREEN[1]:
                clock = decode([frame[at, round(top + down)] > 128 for at in across], now)
                if clock and -1 < (now - clock) / 1000 < 60:
                    return clock, (now - clock) / 1000
    return None


def sign_in(browser):
    if on_windows and find("button", word("passkey.otherWay")):
        press(word("passkey.otherWay"))
    else:
        press(word("auth.signIn"))
    address = wait("Studio's sign-in address", lambda: desktop.url_file.exists() and desktop.url_file.read_text(), 20)
    if not address.startswith(AUTH + "/"):
        raise RuntimeError("Studio opened a page that is not QA's sign-in")
    page = browser.new_page()
    try:
        page.goto(address)
        page.locator('input[name="email"]').fill(EMAIL, timeout=30000)
        page.locator('input[name="password"]').fill(password)
        page.locator('input[name="password"]').press("Enter", no_wait_after=True)
        page.wait_for_url("http://127.0.0.1:*/**", timeout=45000)
    except Exception as error:  # Playwright repeats what it typed in its message
        raise RuntimeError(f"The browser sign-in failed: {type(error).__name__}") from None
    page.close()
    wait("Studio signed in", lambda: find("button", word("studio.tab.live")) or find("list item", word("studio.tab.live")), 45)
    check("sign in", True, "Studio's own browser sign-in, QA creator")


def open_live():
    if not on_windows:
        return desktop.open_page(window, word("studio.tab.live"))
    node = find("button", word("studio.tab.live")) or find("list item", word("studio.tab.live")) or find("label", word("studio.tab.live"))
    x, y, w, h = node[2]
    click(x + w // 2, y + h // 2)


def check_level(step):
    if on_windows:  # Below the picture, the level may need a scroll to be seen
        reach("meter", word("studio.device.level"))
    levels = []
    for _ in range(12):
        meter = find("meter")
        levels.append(float(meter[3]) if meter and meter[3] != "" else 0)
        sleep(.15)
    check(step, max(levels) > .1, f"highest {max(levels):.2f}")
    if on_windows:
        for _ in range(4):
            desktop.mouse("wheel up")
            sleep(.1)


def prepare_stream():
    open_live()
    title = go_live_qa.TITLE + f" {name} {os.environ.get('GITHUB_RUN_NUMBER', '0')}"
    turn_on = word("studio.device.turnOn")
    wait("this device, chosen from the start", lambda: find("button", turn_on), 30)
    shot("start")
    check("the camera is off until asked", preview() is None and not desktop.in_use(), f"in use: {sorted(desktop.in_use())}")
    choose("edit", word("studio.live.title"))
    desktop.write(title)
    wait("the title", lambda: find("edit", word("studio.live.title"))[3] == title, 5)
    press(turn_on)
    wait("the camera's picture", preview, 25)
    opened = desktop.in_use()

    # To OBS and back, as a person who only looks at the other choice
    changed = monotonic()
    press(word("studio.device.encoder"), contains=True)
    wait("the encoder's form", lambda: find("button", word("studio.live.create")) and preview() is None, 5)
    changed = monotonic() - changed
    kept = find("edit", word("studio.live.title"))
    shot("encoder")
    try:
        wait("the camera is let go", lambda: not desktop.in_use(), 10)
    except TimeoutError as error:
        report(str(error))
    left = desktop.in_use()
    press(word("studio.device.this"), contains=True)
    press(turn_on)
    wait("the camera's picture after OBS", preview, 25)
    again = find("edit", word("studio.live.title"))
    check("to OBS and back", kept and kept[3] == title and (again is None or again[3] == title) and opened and not left,
          f"the encoder's form after {changed:.1f} s, title kept; in use with the camera on {sorted(opened)}, at OBS {sorted(left)}")
    first = preview()
    sleep(3)
    second = wait("the camera's picture again", preview, 5)
    seconds = (second[0] - first[0]) / 1000
    choices = [n[1] for n in desktop.controls(window) if n[0] in ("choice", "label", "list item") and "rial" in n[1]]
    check("camera preview", 2 < seconds < 5, f"the clock moved {seconds:.1f} s between two looks, {second[1]:.2f} s behind the camera; devices {sorted(set(choices))}")
    check_level("microphone level")
    shot("setup")
    return title


def start(qa, title):
    pressed = monotonic()
    press(word("studio.live.goLive"))
    wait("on air", lambda: shows("studio.device.connection") and find("button", word("studio.device.mute")), 45)
    check("start", True, f"on air {monotonic() - pressed:.1f} s after Go live")
    check_level("microphone level on air")
    stream = wait("the stream on QA", lambda: next((s for s in qa.streams() if s["title"] == title), None), 20)
    state = qa.state(stream["id"])
    check("QA has the stream", state["status"] == "live" and state["provider"] == "selfhosted",
          {k: state.get(k) for k in ("status", "sessionStatus", "receiving", "provider")})
    return stream["id"], pressed


def sample():
    seen = viewer.evaluate(watcher)
    seen["t"] = monotonic()
    samples.append(seen)
    return seen


def watch_until(description, probe, timeout):
    end = monotonic() + timeout
    while monotonic() < end:
        seen = sample()
        if probe(seen):
            return seen
        sleep(.5)
    report(f"viewer at the end of \"{description}\": {samples[-1]}")
    return None


def tap(button):
    """Presses one of the player's buttons with the page's mouse. They show when it is over the picture."""
    try:
        box = viewer.locator(".video-js").first.bounding_box()
        for step in (0, 9):
            viewer.mouse.move(box["x"] + box["width"] / 2 + step, box["y"] + box["height"] / 3)
        viewer.locator(button).first.click(timeout=5000)
    except Exception as error:
        report(f"the player's {button} was not pressed: {type(error).__name__}")


def watch(seconds):
    """Watches for a while; what the viewer got in that time."""
    seen = []
    end = monotonic() + seconds
    while monotonic() < end:
        seen.append(sample())
        sleep(max(0, 1 - (monotonic() - seen[-1]["t"])))
    read = [s for s in seen if "clock" in s]
    if len(read) < 2:
        return {"samples": len(seen), "clock read": len(read), "last": seen[-1]}
    moved = (read[-1]["clock"] - read[0]["clock"]) / 1000
    still = sum(b["clock"] == a["clock"] for a, b in zip(read, read[1:]))
    delays = [s["delay"] for s in read]
    return {"seconds": round(read[-1]["t"] - read[0]["t"], 1), "clock moved": round(moved, 1), "samples": len(seen),
            "clock read": len(read), "still": still, "delay median": round(median(delays), 2), "delay min": round(min(delays), 2),
            "delay max": round(max(delays), 2), "level": round(median(s.get("level", 0) for s in seen), 3),
            "tone": round(median(s.get("tone", 0) for s in seen)), "frames dropped": seen[-1]["dropped"], "frames": seen[-1]["frames"]}


def good(seen):
    return (seen.get("clock read", 0) >= .8 * seen["samples"] and seen["still"] <= 2
            and abs(seen["clock moved"] - seen["seconds"]) < 4)


def fetch(url):
    if ".qa." not in url:
        raise RuntimeError("Not a QA address")
    with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "studio-trial"}), timeout=15) as r:
        return r.read()


def segments(address, keep=False):
    """[(number, seconds, init file)] of a playlist, and whether it is finished."""
    top = fetch(address).decode()
    variant = urllib.request.urljoin(address, next(line for line in top.splitlines() if line and not line.startswith("#")))
    text = fetch(variant).decode()
    if keep:  # What the viewer was given, to look into a picture that stops
        name = f"live-{round(time() * 1000)}.m3u8"
        (out / name).write_text(re.sub(r"(?m)^https?://\S*/", "", text), encoding="utf-8")
        for file in re.findall(r"[^\s\"]+\.(?:mp4|m4s)", text):
            place = out / file.rsplit("/", 1)[-1]
            if not place.exists():
                place.write_bytes(fetch(urllib.request.urljoin(variant, file)))
    found, length, init = [], 0, None
    for line in text.splitlines():
        if line.startswith("#EXT-X-MAP"):
            init = re.search(r"(init[^/\"?]*\.mp4)", line)[1]
        elif line.startswith("#EXTINF:"):
            length = float(line[8:].split(",")[0])
        elif number := re.search(r"seg_(\d+)\.", line):
            found.append((int(number[1]), length, init))
    return found, "#EXT-X-ENDLIST" in text


def kept_for(address):
    """How many seconds a browser may keep the live playlist, from the answers to two viewers in the same second."""
    variant = urllib.request.urljoin(address, next(line for line in fetch(address).decode().splitlines() if line and not line.startswith("#")))
    answers = []
    for _ in range(12):
        with urllib.request.urlopen(urllib.request.Request(variant, headers={"User-Agent": "studio-trial"}), timeout=15) as r:
            answers.append((r.headers.get("x-live-cache"), int(re.search(r"max-age=(\d+)", r.headers.get("cache-control") or "max-age=0")[1])))
        sleep(.3)
    report(f"playlist answers (cache, max-age): {sorted(set(answers))}")
    return max(age for _, age in answers)


def follow(address, inits, stop):
    """Which init file each segment had while live. The recording's playlist no longer tells: a new one is a restarted
    encoder, which skips a number on purpose, and a skip without one is a lost segment."""
    while not stop.wait(2):
        try:
            inits.update((number, init) for number, _, init in segments(address, keep=True)[0])
        except Exception as error:
            report(f"live playlist: {type(error).__name__}")


def uploads():
    """Studio's own log of the sends that failed: status -> count. The key is not in it."""
    text = desktop.log_file.read_text(encoding="utf-8", errors="replace") if desktop.log_file.exists() else ""
    return [line for line in text.splitlines() if "PUT [ingest]" in line], text


def trial(playwright):
    global studio, window, viewer, watcher, samples
    samples, window = [], None
    stream = None
    desktop.prepare(lang)
    qa = Qa(password)
    chrome = playwright.chromium.launch(channel="chrome", headless=False, args=[
        "--autoplay-policy=no-user-gesture-required", "--no-first-run", "--no-default-browser-check", "--disable-infobars",
        f"--lang={lang}",  # Or it offers to translate the Arabic page
        f"--window-size={SIDE},{SCREEN[1]}", f"--window-position={SCREEN[0] - SIDE},0", *desktop.browser_args])
    studio = desktop.launch(dict(os.environ))
    recorder = None
    try:
        window = wait("Studio's window", lambda: next((h for h in desktop.windows(studio.pid) if desktop.bounds(h)[2] >= 1000), None), 60)
        wait("the sign-in screen", lambda: find("button", word("auth.signIn")) or on_windows and find("button", word("passkey.otherWay")), 60)
        sign_in(chrome.new_context())
        desktop.place(window, 0, 0, *SCREEN)
        sleep(1)
        recorder = sp.Popen(["ffmpeg", "-y", "-loglevel", "error", *desktop.capture, "-c:v", "libx264", "-preset", "ultrafast",
                             "-crf", "26", "-maxrate", "650k", "-bufsize", "1300k", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "64k",
                             "-movflags", "+faststart", str(movie)], stdin=sp.PIPE)
        title = prepare_stream()
        stream, pressed = start(qa, title)

        desktop.place(window, 0, 0, SCREEN[0] - SIDE, SCREEN[1])
        inits, over = {}, Event()
        address = qa.state(stream)["playbackUrl"]
        age = kept_for(address)
        check("the site's live playlist stays fresh", age <= 2, f"a browser may keep it for {age} s")
        Thread(target=follow, args=(address, inits, over), daemon=True).start()
        person = chrome.new_context(no_viewport=True)
        person.add_cookies([{"name": "aun_consent", "value": f"v1.a0.e0.p0.{int(time() * 1000)}", "url": WEB, "sameSite": "Lax"}])
        viewer = person.new_page()
        devtools = person.new_cdp_session(viewer)
        devtools.send("Browser.setWindowBounds", {"windowId": devtools.send("Browser.getWindowForTarget")["windowId"], "bounds": {
            "left": SCREEN[0] - SIDE, "top": 0, "width": SIDE, "height": SCREEN[1]}})
        if age > 2:  # Its picture would stop when a second viewer comes. The rest of the trial is about Studio
            devtools.send("Network.enable")  # Without it Chrome accepts the next line and ignores it
            devtools.send("Network.setCacheDisabled", {"cacheDisabled": True})
            report("the viewer's browser cache is off for the rest of this run")
        viewer.goto(f"{WEB}/{lang}/live/{stream}")
        watcher = Path("scripts/go_live_viewer.js").read_text(encoding="utf-8").split("\n", 2)[2]
        opened = monotonic()
        playing = watch_until("first picture", lambda s: "clock" in s, 60)
        check("viewer sees the camera", playing, f"{monotonic() - opened:.1f} s after opening the page: {playing and {k: playing[k] for k in ('mode', 'width', 'height', 'camera', 'blob')}}")
        tap(".vjs-mute-control")  # Every live page starts without sound
        seen = watch(35)
        shot("live")
        check("picture and clock", good(seen), seen)
        heard = seen.get("level", 0) > .05
        check("sound", seen.get("level", 0) > .05 and 420 < seen.get("tone", 0) < 460, {k: seen.get(k) for k in ("level", "tone")})

        press(word("studio.device.mute"))
        muted = monotonic()
        silent = watch_until("silence", lambda s: s.get("level", 1) < .002, 40)
        check("mute", heard and silent and "clock" in silent, f"silent for the viewer {monotonic() - muted:.1f} s later, picture still moving" if silent else samples[-1])
        shot("muted")
        press(word("studio.device.unmute"))
        muted = monotonic()
        loud = watch_until("sound again", lambda s: s.get("level", 0) > .05, 40)
        check("unmute", loud, f"heard {monotonic() - muted:.1f} s later" if loud else samples[-1])

        used = next(s["camera"] for s in reversed(samples) if "clock" in s)
        press(word("studio.device.switch"))
        muted = monotonic()
        other = watch_until("the other camera", lambda s: "clock" in s and s["camera"] != used, 45)
        check("switch camera", other, f"camera {other['camera']} instead of {used} reached the viewer {monotonic() - muted:.1f} s later" if other else samples[-1])
        shot("other-camera")
        after = watch(10)
        check("picture after the switch", good(after), after)

        before = len(uploads()[0])
        desktop.network(False)
        cut = monotonic()
        try:
            told = wait("Studio says it reconnects", lambda: shows("studio.device.Reconnecting"), 12)
        except TimeoutError as error:
            told = None
            report(str(error))
        told_after = monotonic() - cut
        shot("network-cut")
        while monotonic() - cut < 10:
            sample()
            sleep(.5)
        desktop.network(True)
        back = monotonic()
        report(f"network cut for {back - cut:.1f} s")
        wait("Studio is connected again", lambda: shows("studio.device.Good") or shows("studio.device.Reduced"), 60)
        studio_back = monotonic() - back
        resumed = watch_until("the picture after the cut", lambda s: s.get("clock", 0) > (time() - 25) * 1000 and s["t"] > back + 5, 60)
        after = watch(15)
        check("network cut", told and resumed and good(after),
              f"{back - cut:.1f} s without network; Studio said so after {told_after:.1f} s, was connected again {studio_back:.1f} s after it came back; "
              f"{len(uploads()[0]) - before} sends failed; then the viewer got {after}")
        shot("recovered")
        on_air = monotonic() - pressed
        check("on air for a minute", on_air >= 60, f"{on_air:.0f} s")

        press(word("studio.live.endStream"))
        sleep(1)
        shot("confirm")
        if on_windows:
            buttons = [n for n in desktop.controls(window) if n[0] == "button" and n[1] == word("studio.live.endStream") and n[4]]
            x, y, w, h = buttons[-1][2]
            click(x + w // 2, y + h // 2)
        else:  # Tab stays inside the question
            press(word("studio.live.endStream"))
        ended = monotonic()
        wait("Studio says it ended", lambda: shows("studio.device.ended"), 40)
        try:
            wait("the camera is let go", lambda: not desktop.in_use(), 15)
        except TimeoutError as error:
            report(str(error))
        check("camera and microphone off after the end", not desktop.in_use(), f"in use: {sorted(desktop.in_use())}")
        check("end stream", True, f"Studio showed the end after {monotonic() - ended:.1f} s")
        state = qa.state(stream)
        page = watch_until("the page says it ended", lambda s: s["mode"] in ("ended", "recording"), 75)  # It asks once a minute
        check("the site shows the end", page and state["status"] == "ended", f"API {state['status']}, page {page and page['mode']} {monotonic() - ended:.1f} s after the end")
        shot("ended")
        wait("the recording", lambda: qa.state(stream).get("vodUrl"), 60, 3)
        over.set()
        wait("the whole recording", lambda: segments(qa.state(stream)["vodUrl"])[1], 60, 3)
        report(f"the recording was whole {monotonic() - ended:.0f} s after the end")
        kept, whole = segments(qa.state(stream)["vodUrl"])
        numbers = [number for number, _, _ in kept]
        skipped = sum(b - a - 1 for a, b in zip(numbers, numbers[1:]))
        restarts = len(set(inits.values())) - 1
        failed, _ = uploads()
        longest = max(length for _, length, _ in kept)
        check("segments", whole and skipped == restarts and longest < 3,
              {"kept": len(kept), "seconds": round(sum(length for _, length, _ in kept), 1), "longest": longest, "numbers skipped": skipped,
               "encoder restarts": restarts, "lost": skipped - restarts, "failed sends": len(failed)})
        viewer.reload()
        watch_until("the recording is there", lambda s: s["mode"] == "recording" and s.get("ready", 0) > 1, 30)
        tap(".vjs-big-play-button")
        replay = watch_until("the recording plays", lambda s: s["mode"] == "recording" and s.get("at", 0) > 2 and "clock" in s, 40)
        check("the recording plays", replay, replay and {k: replay[k] for k in ("mode", "at", "width")})
        sleep(2)
        shot("recording")
    except Exception as error:
        failures.append(f"stopped: {error}")
        report(f"FAIL stopped: {type(error).__name__}: {str(error)[:600]}")
        shot("failure")
        for node in desktop.controls(window) if window else ():
            report(str(node[:5]))
        raise
    finally:
        if recorder:
            recorder.communicate(b"q", timeout=30)
        failed, text = uploads()
        for line in text.splitlines():
            if "[live]" in line:
                print(line, file=log)
        if studio.poll() is None:
            studio.terminate()
        left = qa.clean()
        check("cleanup", left == 0, f"{left} trial streams left on QA")
        chrome.close()
    return failures


if __name__ == "__main__":
    with sync_playwright() as playwright:
        try:
            trial(playwright)
        finally:
            (out / "results.json").write_text(json.dumps(results, ensure_ascii=False, indent=1), encoding="utf-8")
            (out / "samples.json").write_text(json.dumps(samples if "samples" in globals() else []), encoding="utf-8")
            publish()
    if failures:
        sys.exit("Failed: " + ", ".join(failures))

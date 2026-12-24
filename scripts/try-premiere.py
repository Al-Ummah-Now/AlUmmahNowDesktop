"""A premiere of a file on this computer, from the real Studio for Linux to the watch page of the QA site.

`ready`: the file is uploaded, Studio is closed, and the premiere starts without it. `late`: Studio's connection is slow
until just before the start, so the server still processes the video when its time comes. The owner and a viewer who is
not signed in have the watch page open the whole time. The premiere and its video are always deleted.
"""
import importlib.util
import json
import os
from pathlib import Path
import subprocess as sp
import sys
from datetime import datetime, timedelta, timezone
from time import monotonic, sleep, time
import urllib.error
import urllib.request

from playwright.sync_api import sync_playwright

import go_live_linux as desktop
import go_live_qa
from go_live_qa import API, WEB, Qa

spec = importlib.util.spec_from_file_location("trial", Path(__file__).with_name("try-go-live.py"))
t = importlib.util.module_from_spec(spec)
spec.loader.exec_module(t)
word, check, report, wait, press, choose, find, shot = t.word, t.check, t.report, t.wait, t.press, t.choose, t.find, t.shot

late = sys.argv[1] == "late"
SECONDS = 180
TITLE = f"{go_live_qa.TITLE} premiere {sys.argv[1]}"
SLOW = ["-m", "cgroup", "--path", desktop.NET.name, "-m", "hashlimit", "--hashlimit-name", "studio",
        "--hashlimit-above", "300kb/s", "--hashlimit-burst", "1500kb", "-j", "DROP"]
SEEN = """() => {
  const page = document.querySelector('[data-testid="live-watch"]');
  const video = page?.querySelector('video');
  const has = id => !!page?.querySelector(`[data-testid="${id}"]`);
  return { mode: page?.dataset.mode ?? null, missing: !!document.querySelector('[data-testid="live-watch-missing"]'),
    countdown: has('premiere-countdown'), starting: has('premiere-starting'), loading: has('premiere-loading'), link: has('premiere-video-link'),
    ...(video ? { at: video.currentTime, paused: video.paused, width: video.videoWidth, length: video.duration, error: video.error?.code ?? null } : {}) };
}"""


def slow(on):
    for tables in ("iptables", "ip6tables"):
        sp.check_call(["sudo", tables, "-I" if on else "-D", "OUTPUT", "!", "-o", "lo", *SLOW])


def make_file(path):
    rate = "12M" if late else "2M"
    size = "1920x1080" if late else "1280x720"
    sp.check_call(["ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi", "-i", f"testsrc2=size={size}:rate=30",
                   "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-t", str(SECONDS),
                   *(["-vf", "noise=alls=24:allf=t"] if late else []),
                   # Another file each run, or Studio finds it was uploaded before
                   "-metadata", f"comment={time()}", "-c:v", "libx264", "-preset", "ultrafast", "-b:v", rate, "-minrate", rate, "-maxrate", rate,
                   "-bufsize", rate, "-g", "60", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "96k", "-movflags", "+faststart", str(path)])
    return path.stat().st_size


def anonymous(path):
    try:
        with urllib.request.urlopen(urllib.request.Request(API + path, headers={"User-Agent": "studio-trial"}), timeout=20) as r:
            r.read()
            return r.status
    except urllib.error.HTTPError as error:
        return error.code


def pick(name, index):
    """One of the picker's lists, as with the keyboard."""
    choose("choice", word(name), contains=True)
    desktop.key("space")
    sleep(.4)
    desktop.key("Home")
    for _ in range(index):
        desktop.key("Down")
    desktop.key("Return")
    sleep(.4)


def open_studio():
    t.studio = desktop.launch(dict(os.environ))
    t.window = None
    t.window = wait("Studio's window", lambda: next((h for h in desktop.windows(t.studio.pid) if desktop.bounds(h)[2] >= 1000), None), 60)


def plan(file, title, start):
    t.open_live()
    press(word("studio.live.newPremiere"), contains=True, timeout=30)
    press(word("studio.live.file.choose"))
    dialog = wait("the file window", lambda: next((w for w in desktop.windows(t.studio.pid) if w != t.window), None), 20)
    sp.check_call(["xdotool", "windowactivate", "--sync", str(dialog)])
    sleep(1)
    desktop.key("ctrl+l")
    sleep(.5)
    desktop.write(str(file))
    sleep(.5)
    shot("file-window")
    desktop.key("Return")
    try:
        wait("the file window closes", lambda: len(desktop.windows(t.studio.pid)) == 1, 5)
    except TimeoutError:  # The first Return only took a suggestion
        desktop.key("Return")
        wait("the file window closes", lambda: len(desktop.windows(t.studio.pid)) == 1, 10)
    wait("the file in the form", lambda: find("button", word("studio.live.file.schedule")), 30)
    choose("edit", word("studio.live.title"))
    desktop.write(title)
    press(word("studio.live.startsOn"), contains=True)
    sleep(.8)
    day = t.find("button", f"{start:%A}, {start:%B} {start.day}, {start.year}")
    if day is None:
        raise RuntimeError("the day is not in the picker")
    press(day[1])
    pick("studio.upload.scheduleHour", start.hour % 12)
    pick("studio.upload.scheduleMinute", start.minute // 5)
    pick("studio.upload.scheduleHalf", start.hour // 12)
    shot("start-picked")
    press(word("studio.upload.scheduleDone"))
    sleep(.5)
    shot("form")
    press(word("studio.live.file.schedule"))


def video_of(qa, stream):
    return qa.state(stream)["premiereVideoId"]


def status(qa, video):
    code, answer = qa.call("GET", f"/api/videos/{video}")
    result = answer.get("result", answer)
    result = result.get("video", result)
    return {k: result.get(k) for k in ("uploadStatus", "processingStatus", "status", "isPublic", "duration") if k in result} | {"http": code}


def look(pages):
    return {who: page.evaluate(SEEN) for who, page in pages.items()}


def picture(pages, label):
    for who, page in pages.items():
        page.screenshot(path=str(t.out / f"{label}-{who}.png"))


def until(description, probe, timeout, pause=2):
    end = monotonic() + timeout
    while monotonic() < end:
        if found := probe():
            return found
        sleep(pause)
    report(f"not seen: {description}")
    return None


def trial(playwright):
    file = Path("/tmp/aun-premiere") / f"premiere-{int(time())}.mp4"
    file.parent.mkdir(exist_ok=True)
    report(f"file: {make_file(file) / 1e6:.0f} MB, {SECONDS} s")
    desktop.prepare(t.lang)
    qa = Qa(t.password)
    report(f"left by earlier runs: {qa.clean(TITLE)}")
    chrome = playwright.chromium.launch(channel="chrome", headless=False, args=["--autoplay-policy=no-user-gesture-required", "--no-first-run", "--disable-infobars"])
    owner = chrome.new_context(viewport={"width": 1280, "height": 900})
    viewer = chrome.new_context(viewport={"width": 1280, "height": 900})
    for person in (owner, viewer):
        person.add_cookies([{"name": "aun_consent", "value": f"v1.a0.e0.p0.{int(time() * 1000)}", "url": WEB, "sameSite": "Lax"}])
    slowed = False
    open_studio()
    try:
        wait("the sign-in screen", lambda: find("button", word("auth.signIn")), 60)
        t.sign_in(owner)
        desktop.place(t.window, 0, 0, *t.SCREEN)
        sleep(1)
        # The site looks for premieres every five minutes on QA: a start on such a minute is acted on at once
        now = datetime.now(timezone.utc)
        start = now + timedelta(minutes=9)
        start = (start + timedelta(minutes=-start.minute % 5)).replace(second=0, microsecond=0)
        if late:
            slow(True)
            slowed = True
        title = f"{TITLE} {os.environ.get('GITHUB_RUN_NUMBER', '0')}"
        plan(file, title, start)
        stream = wait("the premiere on QA", lambda: next((s for s in qa.streams() if s["title"] == title), None), 90, 1)
        kind = {k: stream.get(k) for k in ("kind", "status", "scheduledStartTime")}
        stream = stream["id"]
        planned = datetime.fromisoformat(kind["scheduledStartTime"].replace("Z", "+00:00"))
        check("scheduled from the file", kind["kind"] == "premiere" and kind["status"] == "scheduled" and planned == start, f"{kind}, chosen {start:%H:%M} UTC")
        sleep(2)
        shot("scheduled")
        video = video_of(qa, stream)
        report(f"video just after scheduling: {status(qa, video)}")

        pages = {"owner": owner.new_page(), "viewer": viewer.new_page()}
        pages["owner"].goto(f"{WEB}/{t.lang}")
        signed = until("the site knows the owner", lambda: pages["owner"].evaluate(
            "async () => { const r = await fetch('/api/auth/token', { cache: 'no-store' }); return r.ok && !!(await r.json()).accessToken; }"), 40)
        check("the owner is signed in on the site", signed, bool(signed))
        for page in pages.values():
            page.goto(f"{WEB}/{t.lang}/live/{stream}")
        before = until("both pages count down", lambda: (s := look(pages)) and all(p["countdown"] for p in s.values()) and s, 40)
        check("both pages count down", before, before or look(pages))
        picture(pages, "before")
        check("the video is closed until then", anonymous(f"/api/videos/{video}") in (401, 403, 404), f"HTTP {anonymous(f'/api/videos/{video}')} without a sign-in")

        if late:
            sleep(max(0, (start - datetime.now(timezone.utc)).total_seconds() - 40))
            shot("still-uploading")
            report(f"40 s before the start: {status(qa, video)}")
            slow(False)
            slowed = False
        uploaded = word("studio.live.file.processing"), word("studio.live.file.ready")
        wait("Studio says it is uploaded", lambda: any(text in label for label in t.labels() for text in uploaded), 420, 1)
        report(f"uploaded {(start - datetime.now(timezone.utc)).total_seconds():.0f} s before the start: {status(qa, video)}")
        shot("uploaded")
        t.studio.terminate()
        t.studio.wait(20)
        report("Studio is closed")

        sleep(max(0, (start - datetime.now(timezone.utc)).total_seconds() + 2))
        at_start = status(qa, video)
        state = qa.state(stream)
        if late:
            check("still processing at the start", at_start.get("uploadStatus") != "ready" and state["status"] == "scheduled", f"{at_start}, premiere {state['status']}")
            waiting = until("both pages say it starts soon", lambda: (s := look(pages)) and all(p["starting"] for p in s.values()) and s, 20)
            check("both pages wait for it", waiting, waiting or look(pages))
            picture(pages, "waiting")
        else:
            report(f"at the start: {at_start}, premiere {state['status']}")
        live = until("the premiere starts", lambda: (s := qa.state(stream))["status"] == "live" and s, 1500 if late else 420, 3)
        if not live:
            check("the premiere starts", False, f"{qa.state(stream)}, {status(qa, video)}")
            picture(pages, "not-started")
            return
        started = datetime.fromisoformat(live["startedAt"].replace("Z", "+00:00"))
        check("the premiere starts without Studio", True, f"{(started - start).total_seconds():.0f} s after its time, {status(qa, video)}")

        playing = until("both pages play", lambda: (s := look(pages)) and all(p["mode"] == "live" and p.get("at", 0) > 0 and p.get("width") for p in s.values()) and s, 60, 1)
        check("both pages play it", playing, f"{(datetime.now(timezone.utc) - started).total_seconds():.0f} s after it began: {playing or look(pages)}")
        sleep(10)
        first, clock = look(pages), monotonic()
        true = (datetime.now(timezone.utc) - started).total_seconds()
        picture(pages, "playing")
        sleep(12)
        second, passed = look(pages), monotonic() - clock
        for who in pages:
            moved = second[who].get("at", 0) - first[who].get("at", 0)
            off = first[who].get("at", -99) - true
            check(f"{who}'s page is at everyone's moment", abs(moved - passed) < 3 and abs(off) < 6 and not second[who]["error"],
                  f"{off:+.1f} s from the premiere's clock, moved {moved:.1f} s in {passed:.1f} s, {second[who]['width']} wide")
        check("the video is public", anonymous(f"/api/videos/{video}") == 200, f"HTTP {anonymous(f'/api/videos/{video}')} without a sign-in")

        # Studio, opened again while it is on
        open_studio()
        desktop.place(t.window, 0, 0, *t.SCREEN)
        wait("Studio is still signed in", lambda: find("list item", word("studio.tab.live")) or word("studio.tab.live") in t.labels(), 60)
        t.open_live()
        wait("the premiere in Studio's list", lambda: any(title in label for label in t.labels()), 40)
        sleep(2)
        shot("studio-after")

        over = until("the premiere ends", lambda: qa.state(stream)["status"] == "ended", 660, 5)
        check("the premiere ends", over, f"{(datetime.now(timezone.utc) - started).total_seconds():.0f} s after it began, {SECONDS} s long")
        after = until("both pages offer the video", lambda: (s := look(pages)) and all(p["mode"] == "recording" and p["link"] for p in s.values()) and s, 75)
        check("both pages offer the video afterwards", after, after or look(pages))
        picture(pages, "after")
    except Exception as error:
        t.failures.append(f"stopped: {error}")
        report(f"FAIL stopped: {type(error).__name__}: {str(error)[:600]}")
        shot("failure")
        for node in desktop.controls(t.window) if t.studio.poll() is None else ():
            report(str(node[:5]))
        raise
    finally:
        if slowed:
            slow(False)
        if t.studio.poll() is None:
            t.studio.terminate()
        left = qa.clean(TITLE)
        check("cleanup", left == 0, f"{left} left on QA")
        chrome.close()


if __name__ == "__main__":
    with sync_playwright() as playwright:
        try:
            trial(playwright)
        finally:
            (t.out / "results.json").write_text(json.dumps(t.results, ensure_ascii=False, indent=1), encoding="utf-8")
            t.publish()
    if t.failures:
        sys.exit("Failed: " + ", ".join(t.failures))

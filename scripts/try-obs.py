"""A real OBS and ffmpeg with what Studio's Live page gives them, on Windows (.github/workflows/obs-live.yml).

`local` streams to a stand-in for the live server on this computer, `rtmp` the same with Start Streaming, `qa` to two private streams on the QA site, which are
ended and deleted: one with the profile Studio exports, one with the profile it exported before MPEG-TS pieces. `shells` pastes the copied ffmpeg command into
PowerShell and cmd. The stream key is in no output, nor is a signed address of a private stream.
"""
import json
import os
from pathlib import Path
import re
import shutil
import socket
import subprocess as sp
import sys
import tempfile
from threading import Thread
from time import monotonic, sleep
import urllib.parse
import urllib.request

from live_edge_stand_in import KEY, Edge

OBS = Path(r"C:\Program Files\obs-studio\bin\64bit\obs64.exe")
DATA = Path(os.environ["APPDATA"]) / "obs-studio"
work = Path(tempfile.mkdtemp())  # Never uploaded
failures = []


SIGNED = re.compile(r"[mr]\.\d{10}\.[0-9a-f]{40}")  # What opens a private stream, in its address


class Without:
    """An output that never writes a secret, whatever a message, an error or a traceback holds."""
    secrets = set()

    def __init__(self, output):
        self.output = output

    def write(self, text):
        for secret in self.secrets:
            text = text.replace(secret, "KEY")
        return self.output.write(SIGNED.sub("SIGNED", text))

    def __getattr__(self, name):
        return getattr(self.output, name)


class Stopped(Exception):
    """OBS ended the recording without being asked."""


def check(step, ok, values):
    print(f"{'PASS' if ok else 'FAIL'} {step}: {values}", flush=True)
    if not ok:
        failures.append(step)


def until(probe, timeout, pause=1):
    end = monotonic() + timeout
    while monotonic() < end:
        if found := probe():
            return found
        sleep(pause)
    return None


def example(base):
    """selfHostedFfmpeg() of AlUmmahNow's apps/api-videos/src/lib/live/providers.ts."""
    options = ":".join(option.replace(":", r"\:") for option in [
        "hls_time=2", "hls_list_size=6", "hls_segment_type=fmp4", "hls_flags=independent_segments+program_date_time",
        "hls_start_number_source=epoch", "method=PUT", "ignore_io_errors=1", "master_pl_publish_rate=3", "hls_fmp4_init_resend=1",
        "master_pl_name=master.m3u8", "var_stream_map=v:0,a:0,name:720 v:1,a:1,name:480 v:2,a:2,name:360",
        "hls_fmp4_init_filename=init.mp4", f"hls_segment_filename={base}/%v/seg_%d.m4s"])
    return " \\\n  ".join([
        "ffmpeg -re -i INPUT",
        '-filter_complex "[0:v]split=3[a][b][c];[a]scale=-2:720[v720];[b]scale=-2:480[v480];[c]scale=-2:360[v360]"',
        '-map "[v720]" -map "[v480]" -map "[v360]" -map 0:a -map 0:a -map 0:a',
        "-c:v libx264 -preset veryfast -tune zerolatency -profile:v main -r 30 -g 60 -keyint_min 60 -sc_threshold 0",
        "-b:v:0 2800k -maxrate:v:0 3000k -bufsize:v:0 3000k -b:v:1 1200k -maxrate:v:1 1300k -bufsize:v:1 1300k -b:v:2 700k -maxrate:v:2 750k -bufsize:v:2 750k",
        "-c:a aac -b:a 128k -ac 2 -ar 48000 -flags +global_header",
        "-f fifo -fifo_format hls -queue_size 6000 -drop_pkts_on_overflow 1 -attempt_recovery 1 -recover_any_error 1 -recovery_wait_time 1 -restart_with_keyframe 1",
        f'-format_opts "{options}" "{base}/%v/index.m3u8"'])


def take(ingest, name):
    """Studio's own code writes the profile into OBS and gives the command: (profile name, command)."""
    file = work / f"{name}.json"
    file.write_text(json.dumps(ingest), encoding="utf-8")
    done = sp.run(["dotnet", "test", "tests/AlUmmahNow.Studio.Tests", "-c", "Release", "--no-build", "--nologo", "--filter",
                   "FullyQualifiedName~WhatAPersonTakesToObsAndFfmpeg"], env={**os.environ, "AUN_TRIAL_INGEST": str(file)}, capture_output=True, text=True)
    if done.returncode:
        raise RuntimeError("Studio's export failed: " + (done.stdout + done.stderr)[-1500:].replace(ingest["streamKey"], "KEY"))
    return tuple(Path(f"{file}.{part}").read_text(encoding="utf-8") for part in ("profile", "command"))


def clip(seconds, picture="testsrc2=size=1280x720:rate=30"):
    file = work / "clip.mp4"
    sp.run(["ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi", "-i", picture, "-f", "lavfi", "-i",
            "sine=440:sample_rate=48000", "-t", str(seconds), "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
            "-c:a", "aac", str(file)], check=True)
    return file


def looks(address):
    """What a player finds in a playlist, and how many seconds of it decode."""
    found = sp.run(["ffprobe", "-v", "error", "-show_entries", "stream=codec_name,width,height,channels", "-of", "compact=p=0", address],
                   capture_output=True, text=True, timeout=90)
    streams = sorted(set(found.stdout.split()))
    return streams, "h264" in found.stdout and "aac" in found.stdout


class Tunnel:
    """OBS's own way out: ffmpeg takes `http_proxy` for HTTPS too and only asks it for a connection, so OBS still speaks TLS with
    the real server. `cut` closes the address while the next piece goes out: that piece arrives, and what OBS sends after it finds
    nobody. Nothing else on the computer loses its network."""
    PIECE = 60_000  # Bytes; the lists are a few hundred

    def __init__(self):
        self.port, self.cut, self.pieces, self.calls = 0, False, 0, 0
        self.open()
        self.address = f"http://127.0.0.1:{self.port}"

    def open(self):
        self.server = socket.create_server(("127.0.0.1", self.port))
        self.port = self.server.getsockname()[1]
        Thread(target=self.serve, args=(self.server,), daemon=True).start()

    def close(self):
        self.server.close()

    def serve(self, server):
        while True:
            try:
                obs, _ = server.accept()
            except OSError:
                return
            Thread(target=self.carry, args=(obs,), daemon=True).start()

    def carry(self, obs):
        head = b""
        while b"\r\n\r\n" not in head:
            if not (more := obs.recv(4096)):
                return obs.close()
            head += more
        host, port = head.split()[1].decode().rsplit(":", 1)
        if ".qa." not in host:  # OBS itself asks for updates and services
            obs.sendall(b"HTTP/1.1 403 Forbidden\r\n\r\n")
            return obs.close()
        self.calls += 1
        try:
            site = socket.create_connection((host, int(port)), 20)
        except OSError:
            return obs.close()
        obs.sendall(b"HTTP/1.1 200 Connection established\r\n\r\n")
        Thread(target=self.copy, args=(site, obs), daemon=True).start()
        self.copy(obs, site, sent=True)

    def copy(self, source, target, sent=False):
        size = 0
        try:
            while data := source.recv(65536):
                size += len(data)
                if sent and size - len(data) < self.PIECE <= size:
                    self.pieces += 1
                    if self.cut:
                        self.close()  # This piece still goes out
                        self.cut = False
                target.sendall(data)
        except OSError:
            pass
        try:
            target.shutdown(socket.SHUT_WR)
        except OSError:
            pass


class Obs:
    def __init__(self, profile, video, proxy=None):
        import obsws_python
        shutil.rmtree(DATA / "logs", ignore_errors=True)
        settings = DATA / "plugin_config/obs-websocket"
        settings.mkdir(parents=True, exist_ok=True)
        (settings / "config.json").write_text(json.dumps({"alerts_enabled": False, "auth_required": True, "first_load": False,
                                                          "server_enabled": True, "server_password": "trialtrial", "server_port": 4455}))
        for file in ("global.ini", "user.ini"):  # No first-run questions
            (DATA / file).write_text("[General]\nFirstRun=true\nPre31Migrated=true\nLastVersion=553648131\nEnableAutoUpdates=false\n\n"
                                     "[Basic]\nConfigOnNewProfile=false\n", encoding="utf-8-sig")
        self.app = sp.Popen([str(OBS), "--multi", "--disable-shutdown-check", "--disable-updater"], cwd=OBS.parent, stdout=sp.DEVNULL, stderr=sp.DEVNULL,
                            env={**os.environ, "http_proxy": proxy} if proxy else None)

        def connect():
            try:
                client = obsws_python.ReqClient(host="127.0.0.1", port=4455, password="trialtrial", timeout=10)
                client.get_scene_list()
                return client
            except Exception:
                return None
        self.ws = until(connect, 60)
        if not self.ws:
            raise RuntimeError("OBS did not open")
        listed = self.ws.get_profile_list().profiles
        check("OBS lists the profile", profile in listed, f"OBS {self.ws.get_version().obs_version}, {len(listed)} profiles")
        self.ws.set_current_profile(profile)
        until(lambda: self.ws.get_profile_list().current_profile_name == profile, 15)
        sleep(2)
        # Runners have no graphics card: drawing a 1080p canvas took four busy cores 22 to 96 ms a frame, 33 being all there is, and
        # up to half of the frames came late. At 720p it takes 6 to 15 ms. The picture that is sent keeps the profile's size
        self.sizes = self.ws.get_video_settings()
        if self.sizes.base_width > 1280:
            self.ws.set_video_settings(self.sizes.fps_numerator, self.sizes.fps_denominator, 1280, 720, 1280, 720)
            sleep(1)
        scene = self.ws.get_scene_list().current_program_scene_name
        for old in self.ws.get_input_list("ffmpeg_source").inputs:  # OBS keeps the clip of the trial before, and would play both
            self.ws.remove_input(old["inputName"])
        self.ws.create_input(scene, f"clip for {profile}", "ffmpeg_source", {"local_file": str(video), "looping": True, "is_local_file": True}, True)
        sleep(3)

    recording = property(lambda self: self.ws.get_record_status().output_active)

    def goes_on(self):
        """OBS is still recording; else why it says it stopped."""
        if self.recording:
            return True
        log = max((DATA / "logs").glob("*.txt"), key=lambda file: file.stat().st_mtime).read_text(encoding="utf-8", errors="replace")
        said = re.findall(r"^[\d:.]+: (.*(?:error|fail).*)$", log.rpartition("==== Recording Start")[2], re.I | re.M)
        reason = said[0] if said else "OBS's log gives no reason"
        number = re.search(r"Error number -(\d+)", reason)
        raise Stopped(reason + {"107": " (connection refused)", "108": " (connection reset)", "138": " (connection timed out)"}.get(number and number[1], ""))

    def stop(self):
        self.goes_on()
        self.ws.stop_record()

    def close(self, secret):
        self.app.terminate()
        sleep(2)
        for log in (DATA / "logs").glob("*.txt"):
            text = log.read_text(encoding="utf-8", errors="replace").replace(secret, "KEY")
            print("\n".join(line for line in text.splitlines() if re.search(r"ffmpeg|record|output|error|fail", line, re.I))[-3500:])


def local():
    edge = Edge()
    edge.lose = {"master.m3u8"}  # ffmpeg sends it only once unless told otherwise
    ingest = {"url": edge.url, "streamKey": KEY, "ffmpegExample": example(f"{edge.url}/{KEY}")}
    profile, _ = take(ingest, "local")
    obs = Obs(profile, clip(20))
    try:
        size = obs.sizes
        check("OBS takes the profile's sizes", (size.base_width, size.base_height, size.output_width, size.output_height, size.fps_numerator / size.fps_denominator) == (1920, 1080, 1280, 720, 30),
              f"canvas {size.base_width}x{size.base_height}, sent {size.output_width}x{size.output_height}")
        obs.ws.start_record()  # What "Start Recording" does
        until(lambda: "master.m3u8" in edge.files and sum("seg_" in name for name in edge.files) >= 4, 30)
        refused = [seen for seen in edge.seen if not isinstance(seen[3], int) and "lost" not in seen[3]]
        check("the server takes every file, and gets a lost one again", not refused and not edge.lose and "master.m3u8" in edge.files, edge.summary())
        streams, plays = looks(edge.play)
        check("it plays", plays and any("width=1280|height=720" in s for s in streams), streams)
        # ffmpeg waits 5 s for a connection. After a piece it sends up to three lists or files: 16 s has room for each to fail
        for fault, seconds in (("drop", 10), (503, 10), ("refused", 10), ("cut", 16)):
            if fault == "refused":
                edge.close()
            elif fault == "cut":
                edge.cut = True
                if not until(lambda: not edge.cut, 15, .1):
                    obs.goes_on()
                    raise RuntimeError("OBS sent no piece in 15 s")
            else:
                edge.fault = fault
            sleep(seconds)
            if fault in ("refused", "cut"):
                edge.open()
            edge.fault, back = None, len(edge.seen)
            taken = until(lambda: any(s[3] == 201 and "seg_" in s[2] for s in edge.seen[back:]) and any(s[3] == 201 and s[2].endswith(".m3u8") for s in edge.seen[back:]), 20)
            obs.goes_on()
            step = "after the network went just behind a piece" if fault == "cut" else f"after {seconds} s of {fault}"
            check(step, taken and looks(edge.play)[1], f"recording, sending again {bool(taken)}")
        obs.stop()
        ended = until(lambda: b"#EXT-X-ENDLIST" in edge.files.get("720/index.m3u8", b""), 20)
        numbers = sorted(int(re.search(r"seg_(\d+)", name)[1]) for name in edge.files if "seg_" in name)
        check("Stop Recording ends it", ended, f"{len(numbers)} pieces, first {numbers[0]}, last {numbers[-1]}")
    finally:
        obs.close(KEY)


def rtmp():
    """Start Streaming with the exported profile: how far apart the key frames are that a server receives."""
    ingest = {"url": "rtmp://127.0.0.1:19350/live", "streamKey": KEY, "ffmpegExample": f"ffmpeg -re -i INPUT -f flv rtmp://127.0.0.1:19350/live/{KEY}"}
    profile, _ = take(ingest, "rtmp")
    received = work / "received.flv"
    server = sp.Popen(["ffmpeg", "-y", "-loglevel", "error", "-listen", "1", "-i", f"{ingest['url']}/{KEY}", "-c", "copy", str(received)])
    # The picture changes at once every 0.7 s: an encoder left to itself puts key frames there
    obs = Obs(profile, clip(20, "testsrc2=size=1280x720:rate=30,negate=enable='lt(mod(t,1.4),0.7)'"))
    try:
        obs.ws.start_stream()  # What "Start Streaming" does
        sending = until(lambda: obs.ws.get_stream_status().output_active, 20)
        sleep(20)
        obs.ws.stop_stream()
        server.wait(30)
        packets = sp.run(["ffprobe", "-v", "error", "-select_streams", "v", "-show_entries", "packet=pts_time,flags", "-of", "csv=p=0", str(received)],
                         capture_output=True, text=True, check=True).stdout.splitlines()
        keys = [float(line.split(",")[0]) for line in packets if ",K" in line]
        gaps = [round(b - a, 2) for a, b in zip(keys, keys[1:])]
        check("a key frame every 2 seconds", sending and len(gaps) >= 5 and all(abs(gap - 2) < 0.1 for gap in gaps), f"{len(packets)} frames, seconds between key frames {gaps}")
    finally:
        server.kill()
        obs.close(KEY)


def fetch(url):
    if ".qa." not in urllib.parse.urlsplit(url).hostname:
        raise RuntimeError("Not a QA address")
    with urllib.request.urlopen(urllib.request.Request(url, headers={"User-Agent": "studio-trial"}), timeout=20) as answer:
        return answer.read().decode()


def pieces(address):
    """(numbers, seconds, whether it is finished) of a stream's first size."""
    size = next(line for line in fetch(address).splitlines() if line and not line.startswith("#"))
    text = fetch(urllib.parse.urljoin(address, size))
    return ([int(n) for n in re.findall(r"seg_(\d+)\.", text)], sum(float(n) for n in re.findall(r"#EXTINF:([\d.]+)", text)), "#EXT-X-ENDLIST" in text)


def try_pieces(address):
    try:
        return pieces(address)
    except Exception as error:
        sizes = []
        for name in ("master.m3u8", "720/index.m3u8"):
            try:
                with urllib.request.urlopen(urllib.request.Request(urllib.parse.urljoin(address, name), headers={"User-Agent": "studio-trial"}), timeout=20) as answer:
                    sizes.append(f"{name} {answer.status}")
            except Exception as other:
                sizes.append(f"{name} {getattr(other, 'code', type(other).__name__)}")
        print(f"playlist: {type(error).__name__} {getattr(error, 'code', '')}; {', '.join(sizes)}", flush=True)
        return None


def status_of(address):
    try:
        fetch(address)
        return 200
    except Exception as error:
        return getattr(error, "code", type(error).__name__)


def kind(address):
    """The content type a file of the stream is answered with."""
    size = next(line for line in fetch(address).splitlines() if line and not line.startswith("#"))
    playlist = urllib.parse.urljoin(address, size)
    name = [line for line in fetch(playlist).splitlines() if line and not line.startswith("#")][-1]
    with urllib.request.urlopen(urllib.request.Request(urllib.parse.urljoin(playlist, name), headers={"User-Agent": "studio-trial"}), timeout=20) as answer:
        return Path(name).suffix, answer.headers["content-type"], len(answer.read()) > 0


def as_before(profile):
    """The profile as Studio wrote it before MPEG-TS pieces (ObsProfileExport.cs of v2026.12.54)."""
    file = DATA / "basic/profiles" / profile / "basic.ini"
    text = file.read_text(encoding="utf-8")
    for new, old in ((" hls_segment_type=mpegts ", " hls_segment_type=fmp4 "), (" master_pl_publish_rate=3 ", " master_pl_publish_rate=3 hls_fmp4_init_resend=1 "),
                     (" hls_segment_filename=", " hls_fmp4_init_filename=init.mp4 hls_segment_filename="), ("/seg_%d.ts", "/seg_%d.m4s")):
        if text.count(new) != 1:
            raise RuntimeError(f"The profile has no{new}")
        text = text.replace(new, old)
    file.write_text(text, encoding="utf-8")


class Site:
    """The creator's Chrome on the QA site. No picture, no trace: its pages may hold what opens the stream."""

    def __init__(self, playwright, password):
        from go_live_qa import AUTH, EMAIL, WEB
        self.web = WEB
        self.chrome = playwright.chromium.launch(channel="chrome", args=["--autoplay-policy=no-user-gesture-required"])
        context = self.chrome.new_context(viewport={"width": 1280, "height": 900})
        context.add_cookies([{"name": "aun_consent", "value": "v1.a0.e0.p0.1", "url": WEB}])
        self.page = context.new_page()
        self.page.goto(f"{WEB}/api/auth/login?locale=en&return=%2Fen%2Fabout")
        try:
            self.page.locator('input[name="email"]').fill(EMAIL, timeout=30000)
            self.page.locator('input[name="password"]').fill(password)
            self.page.locator('input[name="password"]').press("Enter", no_wait_after=True)
            self.page.wait_for_url(lambda url: url.startswith(WEB + "/en"), timeout=60000)
        except Exception as error:  # Its text may hold what was typed
            raise RuntimeError(f"The sign-in on the site failed: {type(error).__name__}") from None

    def time(self, frame):
        return self.page.evaluate("id => { const v = document.querySelector(`[data-testid=${id}] video`); return v ? v.currentTime : null }", frame)

    def plays(self, frame, seconds=8):
        """Whether the player in `frame` starts by itself and goes on for `seconds`."""
        first = until(lambda: self.time(frame) or None, 40)
        return bool(first and until(lambda: (self.time(frame) or 0) > first + seconds, seconds + 20))

    def studio(self, channel, stream):
        self.page.goto(f"{self.web}/en/studio/{channel}/content/live/{stream}")
        self.page.locator('[data-testid="studio-golive"][data-phase="live"]').wait_for(timeout=60000)

    def told(self):
        """The line that asks to set OBS up again."""
        line = self.page.locator('[data-testid="studio-golive-old-obs"]')
        return line.inner_text() if line.count() else None

    def watch(self, stream):
        self.page.goto(f"{self.web}/en/live/{stream}")

    def to_the_end(self, frame="live-watch-recording"):
        """Plays a recording's first seconds, then its last ones: (length, where it ended)."""
        self.page.locator(f'[data-testid="{frame}"] .vjs-big-play-button').click(timeout=60000)
        if not self.plays(frame, 5):
            return None
        self.page.evaluate("id => { const v = document.querySelector(`[data-testid=${id}] video`); v.currentTime = v.duration - 12 }", frame)
        return until(lambda: self.page.evaluate("id => { const v = document.querySelector(`[data-testid=${id}] video`); return v.ended ? [v.duration, v.currentTime] : null }", frame), 60)


def decoded(address):
    """Reads a whole recording: (seconds that decoded, what ffmpeg complained about)."""
    done = sp.run(["ffmpeg", "-hide_banner", "-nostats", "-loglevel", "error", "-progress", "pipe:1", "-i", address, "-f", "null", "-"], capture_output=True, text=True, timeout=300)
    at = re.findall(r"out_time_us=(\d+)", done.stdout)
    said = [line for line in done.stderr.splitlines() if line.strip()]
    return int(at[-1]) / 1e6 if at else 0, len(said), sorted({SIGNED.sub("SIGNED", re.sub(r"0x[0-9a-f]+|https?://\S+", "", line))[:120] for line in said})[:4]


def on_qa():
    import go_live_qa
    from playwright.sync_api import sync_playwright
    password = os.environ.pop("QA_SEED_PASSWORD")
    sys.stdout, sys.stderr = Without(sys.stdout), Without(sys.stderr)
    Without.secrets.add(password)
    qa = go_live_qa.Qa(password)
    gone = []
    try:
        with sync_playwright() as playwright:
            site = Site(playwright, password)
            status, answer = qa.call("GET", "/api/channels/access")
            rows = answer.get("data") or answer.get("result", {}).get("data") or []
            channel = next((row["id"] for row in rows if row.get("role") in (None, "owner")), None)
            check("the creator has a channel", channel, f"HTTP {status}, {len(rows)} channels")
            qa_stream(qa, site, channel, gone, old=False)
            qa_stream(qa, site, channel, gone, old=True)
            site.chrome.close()
    finally:
        check("cleanup", qa.clean() == 0, "trial streams on QA are gone")
    for address in filter(None, gone):
        closed = until(lambda: status_of(address) == 404, 30, 3)  # The edge reads a stream's state every 5 s
        check("a deleted stream's recording is closed", closed, f"HTTP {status_of(address)}")


def qa_stream(qa, site, channel, gone, old):
    import go_live_qa
    print(f"\n== {'The profile exported before' if old else 'The profile Studio exports'}", flush=True)
    obs, tunnel, secret = None, Tunnel(), "no key yet"
    try:
        status, answer = qa.call("POST", "/api/live-streams", {"title": f"{go_live_qa.TITLE} OBS {os.environ.get('GITHUB_RUN_NUMBER', '0')}", "isPrivate": True}, channel)
        if status not in (200, 201):
            raise RuntimeError(f"create: HTTP {status} {answer.get('code')}")
        made = answer["result"]
        made = made.get("stream") or made.get("liveStream") or made
        stream = made["id"]
        status, answer = qa.call("GET", f"/api/live-streams/{stream}/ingest")
        if status != 200:  # An answer without "result" has no key in it
            print(f"asked for any encoder: HTTP {status} {answer.get('code')}", flush=True)
            status, answer = qa.call("GET", f"/api/live-streams/{stream}/ingest?protocol=https-hls")
        if status != 200:
            raise RuntimeError(f"settings: HTTP {status} {answer.get('code')}")
        given = answer["result"].get("ingest") or answer["result"]
        secret = given["streamKey"]
        Without.secrets.add(secret)
        check("QA gives an address", given["protocol"] == "https-hls", f"HTTP {status}, {given.get('protocol')}, private {made.get('isPrivate')}")
        profile, _ = take(given, "old" if old else "qa")
        if old:
            as_before(profile)
        obs = Obs(profile, clip(20), tunnel.address)
        obs.ws.start_record()
        heard = until(lambda: qa.state(stream).get("receiving"), 40, 2)
        check("QA receives OBS before Go live", heard and tunnel.pieces, f"receiving {heard}, {tunnel.calls} connections and {tunnel.pieces} pieces through the tunnel")
        status, _ = qa.call("POST", f"/api/live-streams/{stream}/start", {})
        began = monotonic()
        address = until(lambda: qa.state(stream).get("playbackUrl"), 20)
        first = until(lambda: (try_pieces(address) or [None])[0], 40, 2)
        check("on air", status == 200 and first, f"start HTTP {status}, pieces for viewers {monotonic() - began:.0f} s later")
        alone = status_of(SIGNED.sub("", address).replace("//master", "/master"))
        check("private: nobody else can open it", SIGNED.search(address) and alone == 404, f"HTTP {alone} without the owner's signature")
        streams, plays = looks(address)
        check("it plays", plays, streams)
        wanted = (".m4s", "video/mp4", True) if old else (".ts", "video/mp2t", True)
        check("the pieces' type", kind(address) == wanted, kind(address))
        site.watch(stream)
        check("the watch page plays it in Chrome", site.plays("live-watch-player"), f"at {site.time('live-watch-player')} s")
        site.studio(channel, stream)
        check("Studio's Go live page plays it", site.plays("studio-golive-preview"), f"at {site.time('studio-golive-preview')} s")
        if old:
            line = until(site.told, 40)
            check("the Go live page asks to set OBS up again", line and "OBS settings are out of date" in line, line)
            check("and the server says so", qa.state(stream).get("oldObsSettings") is True, f"oldObsSettings {qa.state(stream).get('oldObsSettings')}")
        else:
            for turn in (1, 2):
                last, tunnel.cut = until(lambda: try_pieces(address), 15), True
                if not until(lambda: not tunnel.cut, 20, .05):
                    obs.goes_on()
                    raise RuntimeError("OBS sent no piece in 20 s")
                sleep(16)  # ffmpeg waits up to 5 s for each of the three lists it sends after a piece
                tunnel.open()
                obs.goes_on()
                back = monotonic()
                resumed = until(lambda: (now := try_pieces(address)) and now[0][-1] > last[0][-1] + 6, 60, 1)
                obs.goes_on()
                check(f"after the network went just behind a piece for 16 s, time {turn}", resumed, f"OBS still sends, new pieces for viewers {monotonic() - back:.0f} s after it came back")
            rule = ["netsh", "advfirewall", "firewall"]
            tunnel_app = sys.executable  # The tunnel still answers OBS, and finds no site behind it
            sp.run([*rule, "add", "rule", "name=OBS trial", "dir=out", "action=block", f"program={tunnel_app}"], check=True, stdout=sp.DEVNULL)
            sleep(15)
            sp.run([*rule, "delete", "rule", "name=OBS trial"], check=True, stdout=sp.DEVNULL)
            obs.goes_on()
            last = try_pieces(address)
            resumed = until(lambda: (now := try_pieces(address)) and last and now[0][-1] > last[0][-1] + 2, 60, 2)
            obs.goes_on()
            check("after 15 s with no site behind the connection", resumed, f"OBS still sends, new pieces for viewers: {bool(resumed)}")
            check("Chrome plays on after the outages", site.plays("studio-golive-preview"), f"at {site.time('studio-golive-preview')} s")
            check("the Go live page asks for nothing", site.told() is None and not qa.state(stream).get("oldObsSettings"), f"line {site.told()}, oldObsSettings {qa.state(stream).get('oldObsSettings')}")
        sleep(6)
        status, _ = qa.call("POST", f"/api/live-streams/{stream}/end", {})
        if obs.recording:
            obs.ws.stop_record()
        vod = until(lambda: qa.state(stream).get("vodUrl"), 90, 3)
        whole = vod and until(lambda: (now := try_pieces(vod)) and now[2] and now, 90, 3)
        check("the recording", whole and whole[1] > 20 and looks(vod)[1], whole and f"{len(whole[0])} pieces, {whole[1]:.0f} s")
        gone.append(vod)
        seconds, faults, said = decoded(vod)
        check("the recording decodes to its end", seconds > whole[1] - 3, f"{seconds:.0f} s of {whole[1]:.0f} s, {faults} complaints {said}")
        check("the recording's type", kind(vod) == wanted, kind(vod))
        site.watch(stream)
        ended = site.to_the_end()
        check("the watch page plays the recording to its end", ended and ended[0] - ended[1] < 1, ended and f"{ended[1]:.0f} of {ended[0]:.0f} s")
    except Stopped as stopped:
        check("OBS goes on", False, f"OBS stopped the recording by itself: {stopped}")
    except Exception as error:  # The other stream still has its trial
        check("the trial of this stream", False, f"{type(error).__name__}: {str(error)[:300]}")
    finally:
        if obs:
            obs.close(secret)
        tunnel.close()
        qa.clean()


def shells():
    """The copied text goes to each shell as its typed input, the way a paste does."""
    video = clip(16)
    runs = []
    for name, shell in (("PowerShell", ["powershell", "-NoLogo", "-NoProfile", "-Command", "-"]), ("cmd", ["cmd"]), ("PowerShell 7", ["pwsh", "-NoLogo", "-NoProfile", "-Command", "-"])):
        edge = Edge()
        folder = work / name
        folder.mkdir()
        shutil.copy(video, folder / "video.mp4")
        _, command = take({"url": edge.url, "streamKey": KEY, "ffmpegExample": example(f"{edge.url}/{KEY}")}, name.replace(" ", ""))
        said = (folder / "said.txt").open("w+", encoding="utf-8", errors="replace")
        app = sp.Popen(shell, cwd=folder, stdin=sp.PIPE, stdout=said, stderr=sp.STDOUT, text=True)
        app.stdin.write(command + "\n")
        app.stdin.close()
        runs.append((name, edge, app, said, command))
    for name, edge, app, said, command in runs:
        app.wait(120)
        sizes = {file.split("/")[0] for file in edge.files if "/" in file}
        good = "\n" not in command and "master.m3u8" in edge.files and sizes == {"720", "480", "360"} and not [s for s in edge.seen if not isinstance(s[3], int)]
        streams, plays = looks(edge.play)
        check(f"pasted into {name}", good and plays, f"sizes {sorted(sizes)}, {streams}")
        if not (good and plays):
            said.seek(0)
            print(said.read()[-2500:].replace(KEY, "KEY"))


try:
    {"local": local, "rtmp": rtmp, "qa": on_qa, "shells": shells}[sys.argv[1]]()
except Stopped as stopped:
    check("OBS goes on", False, f"OBS stopped the recording by itself: {stopped}")
if failures:
    sys.exit("Failed: " + ", ".join(failures))

"""A stand-in for the live server (AlUmmahNow apps/api-videos/src/lib/live/edge.ts) on this computer.

It takes and refuses the same names, playlists and sizes, keeps what it gets in memory and serves it to a player.
Every request is kept in `seen`; `fault` makes it fail for a while, as a bad connection does. `cut` closes the address
while the next piece comes in: that piece is taken, and whatever the encoder sends after it finds nobody.
"""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import re
from threading import Thread
from time import sleep, time

SESSION, KEY = "0f7e4a52-1c1b-4d3e-9a55-2d1f6f0c9b11", "standinkey"
RENDITION = re.compile(r"[a-z0-9_]{1,16}")
SEGMENT = re.compile(r"seg_\d{1,20}\.(m4s|ts|mp4)")
INIT = re.compile(r"init(_\d{1,3})?\.mp4")


def local(playlist, master):
    """isLocalLivePlaylist: only files of the same session may be named."""
    def accepts(uri):
        if not master:
            return bool(INIT.fullmatch(uri) or SEGMENT.fullmatch(uri))
        parts = uri.split("/")
        return len(parts) == 2 and bool(RENDITION.fullmatch(parts[0])) and parts[1] == "index.m3u8"
    lines = playlist.rstrip().splitlines()
    if not lines or lines[0] != "#EXTM3U":
        return False
    for line in map(str.strip, lines[1:]):
        if line and not line.startswith("#"):
            if not accepts(line):
                return False
        elif line.startswith("#EXT"):
            for value in re.findall(r"[:,][ \t]*(?:[A-Z-]+-)?URI[ \t]*=[ \t]*(\"[^\"]*\"|[^,]*)", line, re.I):
                if not (value.startswith('"') and value.endswith('"') and accepts(value[1:-1])):
                    return False
    return True


class Edge:
    def __init__(self):
        self.seen, self.files, self.fault, self.lose, self.cut = [], {}, None, set(), False
        edge = self

        class Handler(BaseHTTPRequestHandler):
            protocol_version = "HTTP/1.1"

            def log_message(self, *_):
                pass

            def answer(self, status, body=b"", kind="text/plain"):
                self.send_response(status)
                self.send_header("content-type", kind)
                self.send_header("content-length", str(len(body)))
                self.end_headers()
                if self.command != "HEAD":
                    self.wfile.write(body)

            def body(self):
                if "chunked" not in (self.headers.get("transfer-encoding") or ""):
                    return self.rfile.read(int(self.headers.get("content-length") or 0))
                parts = []
                while size := int(self.rfile.readline().split(b";")[0], 16):
                    parts.append(self.rfile.read(size))
                    self.rfile.readline()
                self.rfile.readline()
                return b"".join(parts)

            def take(self):
                if edge.fault == "silent":  # Takes the call and says nothing, as when packets are lost
                    edge.seen.append((time(), self.command, self.path.split("/", 4)[-1], "unanswered"))
                    while edge.fault == "silent":
                        sleep(.2)
                    self.close_connection = True
                    self.connection.close()
                    return
                if edge.fault == "drop":
                    edge.seen.append((time(), self.command, self.path.split("/", 4)[-1], "dropped"))
                    self.close_connection = True
                    self.connection.close()
                    return
                if edge.cut and SEGMENT.fullmatch(self.path.split("/")[-1]):
                    edge.close()  # Before the piece is read, so the encoder is still busy with it
                    edge.cut = False
                data = self.body()
                status, words = (edge.fault, "fault") if edge.fault else edge.put(self.command, self.path, data)
                edge.seen.append((time(), self.command, self.path.split("/", 4)[-1], status if status < 400 else f"{status} {words}"))
                self.answer(status, words.encode())

            do_PUT = do_POST = do_DELETE = take

            def do_GET(self):
                name = self.path.removeprefix(f"/hls/{SESSION}/")
                data = edge.files.get(name)
                if data is None:
                    return self.answer(404, b"Not found")
                self.answer(200, data, "application/vnd.apple.mpegurl" if name.endswith(".m3u8") else "video/mp4")

            do_HEAD = do_GET

        self.handler, self.port = Handler, 0
        self.open()
        self.origin = f"http://127.0.0.1:{self.server.server_port}"
        self.url, self.play = f"{self.origin}/ingest/{SESSION}", f"{self.origin}/hls/{SESSION}/master.m3u8"

    def open(self):
        self.server = ThreadingHTTPServer(("127.0.0.1", self.port), self.handler)
        self.server.daemon_threads = True
        self.server.handle_error = lambda *_: None  # A player or encoder that hangs up is no news
        self.port = self.server.server_port
        Thread(target=self.server.serve_forever, args=(.05,), daemon=True).start()

    def close(self):
        """Nobody answers at the address: every new connection is refused, as without a network."""
        self.server.shutdown()
        self.server.server_close()

    def put(self, method, path, data):
        parts = [p for p in path.split("?")[0].split("/") if p]
        if len(parts) < 4 or parts[0] != "ingest" or parts[1] != SESSION:
            return 404, "Not found"
        if parts[2] != KEY:
            return 403, "Bad stream key"
        if method == "DELETE":
            return 204, ""
        rest = parts[3:]
        if "/".join(rest) in self.lose:  # Once each
            self.lose.remove("/".join(rest))
            return 503, "lost"
        if len(rest) == 1 and rest[0] == "master.m3u8":
            kind = "master"
        elif len(rest) == 1 and INIT.fullmatch(rest[0]):
            kind = "init"
        elif len(rest) == 2 and RENDITION.fullmatch(rest[0]):
            kind = "media" if rest[1] == "index.m3u8" else "init" if INIT.fullmatch(rest[1]) else "segment" if SEGMENT.fullmatch(rest[1]) else None
            if kind is None:
                return 400, "Unexpected file name"
        else:
            return 400, "Unexpected path"
        if len(data) > (25 * 1024 * 1024 if kind in ("init", "segment") else 256 * 1024):
            return 413, "Too large"
        if kind in ("master", "media") and not local(data.decode(errors="replace"), kind == "master"):
            return 400, "Unexpected playlist reference"
        self.files["/".join(rest)] = data
        return 201, ""

    def summary(self):
        """status -> file kinds and counts, with numbers folded together."""
        found = {}
        for _, method, path, status in self.seen:
            name = re.sub(r"seg_\d+", "seg_N", path)
            found[(method, name, status)] = found.get((method, name, status), 0) + 1
        return found

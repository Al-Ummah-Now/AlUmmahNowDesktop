"""The QA site's API for the go-live trial (scripts/try-go-live.py): its own sign-in, the stream's state and the cleanup.

Only QA hosts, and nothing here prints the password, a token, a cookie or a stream key.
`python scripts/go_live_qa.py check` says whether the seeded creator may go live; `clean` ends and deletes every
stream a trial left behind.
"""
import base64
import hashlib
import http.cookiejar
import json
import os
import secrets
import sys
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

HOSTS = json.loads((Path(__file__).parent.parent / "brands/brands.json").read_text(encoding="utf-8")
                   )["brands"][0]["environments"]["qa"]["hosts"]
AUTH, API, WEB = ("https://" + HOSTS[name] for name in ("auth", "api", "web"))
assert all(".qa." in host for host in (AUTH, API, WEB)), "QA only"
STUDIO = "29b4792a-caad-4814-a83f-4337bc6a1aeb"  # Studio's public client on QA (BrandTests)
EMAIL = "qa-creator@delivered.resend.dev"
TITLE = "Studio camera trial"  # Every trial stream's title starts with it: clean() deletes nothing else
CALLBACK = "http://127.0.0.1:49152/auth/callback"  # Never opened: the code is read from the redirect


class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *_):
        return None


class Qa:
    def __init__(self, password):
        self.browser = urllib.request.build_opener(NoRedirect, urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
        self.password = password
        self.token = self.sign_in(password)

    def step(self, url, form=None):
        """One request without following its redirect: (status, where it leads)."""
        data = None if form is None else urllib.parse.urlencode(form).encode()
        try:
            with self.browser.open(urllib.request.Request(url, data, {"User-Agent": "studio-trial"}), timeout=30) as r:
                return r.status, None
        except urllib.error.HTTPError as error:
            place = error.headers.get("Location")
            return error.code, urllib.parse.urljoin(url, place) if place else None

    def follow(self, url):
        status = 0
        for _ in range(10):
            if not url or url.startswith(CALLBACK):
                break
            status, url = self.step(url)
        return status, url

    def sign_in(self, password):
        verifier = secrets.token_urlsafe(32)
        challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).rstrip(b"=").decode()
        state = secrets.token_hex(16)
        self.follow(AUTH + "/authorize?" + urllib.parse.urlencode({
            "client_id": STUDIO, "redirect_uri": CALLBACK, "response_type": "code", "state": state,
            "code_challenge": challenge, "code_challenge_method": "S256"}))
        status, place = self.step(AUTH + "/password/authorize", {"email": EMAIL, "password": password})
        status, place = self.follow(place) if place else (status, place)
        if not place or not place.startswith(CALLBACK):
            raise RuntimeError(f"The QA sign-in did not finish: HTTP {status}")
        answer = dict(urllib.parse.parse_qsl(urllib.parse.urlsplit(place).query))
        if answer.get("state") != state or "code" not in answer:
            raise RuntimeError(f"The QA sign-in was refused: {answer.get('error')}")
        form = urllib.parse.urlencode({"grant_type": "authorization_code", "code": answer["code"], "redirect_uri": CALLBACK,
                                       "client_id": STUDIO, "code_verifier": verifier}).encode()
        with urllib.request.urlopen(urllib.request.Request(AUTH + "/token", form, {"User-Agent": "studio-trial"}), timeout=30) as r:
            return json.load(r)["access_token"]

    def call(self, method, path, body=None, channel=None):
        """(status, answer). A refusal is an answer too."""
        status, answer = self.ask(method, path, body, channel)
        if status == 401:  # A long trial outlives its sign-in
            self.browser = urllib.request.build_opener(NoRedirect, urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
            self.token = self.sign_in(self.password)
            status, answer = self.ask(method, path, body, channel)
        return status, answer

    def ask(self, method, path, body, channel):
        request = urllib.request.Request(API + path, None if body is None else json.dumps(body).encode(), method=method, headers={
            "Authorization": "Bearer " + self.token, "User-Agent": "studio-trial", "Content-Type": "application/json",
            **({"channelId": channel, "Idempotency-Key": secrets.token_hex(16)} if channel else {})})
        try:
            with urllib.request.urlopen(request, timeout=30) as r:
                body, status = r.read(), r.status
        except urllib.error.HTTPError as error:
            body, status = error.read(), error.code
        try:
            return status, json.loads(body or b"{}")
        except ValueError:
            return status, {"body": body[:300].decode("utf-8", "replace")}

    def streams(self):
        status, answer = self.call("GET", "/api/live-streams?limit=50")
        if status != 200:
            raise RuntimeError(f"GET /api/live-streams: HTTP {status}")
        return [s for s in answer["result"]["data"] if s.get("title", "").startswith(TITLE)]

    def state(self, stream):
        status, answer = self.call("GET", f"/api/live-streams/{stream}/state")
        if status != 200:
            raise RuntimeError(f"GET state: HTTP {status}")
        return answer["result"]

    def videos(self, title):
        """The videos the premiere trial uploaded, by their title: {id: channel}."""
        channels = {s["channelId"] for s in self.call("GET", "/api/live-streams?limit=50")[1]["result"]["data"] if s.get("channelId")}
        found = {}
        for channel in channels:
            status, answer = self.call("GET", f"/api/channels/{channel}/content?q={urllib.parse.quote(title)}&limit=50")
            items = answer.get("result", answer).get("items", []) if status == 200 else []
            found |= {v["id"]: channel for v in items if v.get("title", "").startswith(title)}
        return found

    def clean(self, title=TITLE):
        left = 0
        videos = self.videos(title)
        for stream in (s for s in self.streams() if s["title"].startswith(title)):
            if video := self.state(stream["id"]).get("premiereVideoId"):
                videos[video] = stream["channelId"]
            ended = self.call("POST", f"/api/live-streams/{stream['id']}/end")[0] if stream["status"] == "live" else "not live"
            deleted = self.call("DELETE", f"/api/live-streams/{stream['id']}")[0]
            print(f"cleanup {stream['id']}: end {ended}, delete {deleted}")
            left += deleted not in (200, 204, 404)
        for video, channel in videos.items():
            gone = [self.call("POST", f"/api/videos/bulk-{step}", {"videoIds": [video]}, channel) for step in ("delete", "purge")]
            print(f"cleanup video {video}: " + ", ".join(f"HTTP {status} {json.dumps(answer.get('results'))[:200]}" for status, answer in gone))
            left += gone[0][0] != 200
        return left


if __name__ == "__main__":
    qa = Qa(os.environ["QA_SEED_PASSWORD"])
    if sys.argv[1] == "check":
        status, creator = qa.call("GET", "/api/me/creator")
        print("GET /api/me/creator", status, json.dumps(creator.get("result", creator).get("live")))
        print("trial streams left on QA:", len(qa.streams()))
    elif sys.argv[1] == "clean":
        sys.exit(qa.clean(*sys.argv[2:]))

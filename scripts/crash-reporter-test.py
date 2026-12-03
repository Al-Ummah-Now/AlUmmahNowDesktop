"""Launch demo Studio twice and verify the separate reporter's HTTP behavior."""
import http.server
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import threading
import time


def until(predicate, timeout=20):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if predicate():
            return
        time.sleep(0.1)
    raise AssertionError("timed out waiting for the crash reporter")


def main():
    app = pathlib.Path(sys.argv[1]).resolve()
    accept = threading.Event()
    requests = []

    class Mock(http.server.BaseHTTPRequestHandler):
        def do_POST(self):
            assert self.path == "/api/v1/telemetry/batches"
            assert not self.headers.get("Authorization")
            payload = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            requests.append(payload)
            self.send_response(202 if accept.is_set() else 503)
            self.end_headers()

    with tempfile.TemporaryDirectory() as temp, http.server.ThreadingHTTPServer(("127.0.0.1", 0), Mock) as server:
        thread = threading.Thread(target=server.serve_forever, daemon=True)
        thread.start()
        env = dict(os.environ, AUN_DEMO="1", AUN_TEST_CRASH="1",
                   AUN_TEST_CRASH_PROFILE=temp, AUN_TEST_CRASH_ENDPOINT=f"http://127.0.0.1:{server.server_port}/api/v1/telemetry/batches",
                   XDG_CONFIG_HOME=f"{temp}/config", XDG_STATE_HOME=f"{temp}/state")
        pending = pathlib.Path(temp)
        if sys.platform != "win32":
            pending = pending / "state" / "alummahnow-studio"
        pending = pending / "logs" / "pending-crashes"
        with tempfile.TemporaryFile() as output:
            first = subprocess.run([str(app)], cwd=app.parent, env=env, stdout=output, stderr=output, timeout=40)
            output.seek(0)
            first_log = output.read().decode(errors="replace")
            assert first.returncode != 0, first_log
        until(lambda: len(requests) >= 2)
        assert len(list(pending.glob("*.json"))) == 1
        first_id = requests[0]["events"][0]["id"]
        assert requests[1]["events"][0]["id"] == first_id

        # The original app is already dead. A second crashing launch still forwards its pending report.
        accept.set()
        with tempfile.TemporaryFile() as output:
            try:
                second = subprocess.run([str(app)], cwd=app.parent, env=env, stdout=output, stderr=output, timeout=40)
                assert second.returncode != 0
                until(lambda: len({r["events"][0]["id"] for r in requests}) == 2)
                until(lambda: not list(pending.glob("*.json")))
                assert len({r["events"][0]["properties"]["fingerprint"] for r in requests}) == 1
                for request in requests:
                    assert set(request) == {"batch_id", "sent_at_ms", "app", "events"}
                    assert set(request["app"]) == {"platform", "app_version", "os_version", "locale"}
                    event = request["events"][0]
                    assert set(event) == {"id", "kind", "name", "timestamp_ms", "session_id", "properties"}
                    assert event["id"] == event["session_id"] == request["batch_id"]
                    assert set(event["properties"]) == {"kind", "message", "stack", "desktopApp", "fingerprint"}
                    assert request["events"][0]["properties"]["desktopApp"] == "Al Ummah Now Studio"
                    assert request["events"][0]["properties"]["message"] == "Crash reporter launch test"
            except Exception:
                output.seek(0)
                print(output.read().decode(errors="replace"), file=sys.stderr)
                raise
        # Seed another unsent report and start with crash reporting disabled. It must go away
        # without an HTTP request, even though the app crashes again before its window opens.
        report = requests[-1]["events"][0]
        app_info = requests[-1]["app"]
        pending.joinpath("a" * 32 + ".json").write_text(json.dumps({
            "App": report["properties"]["desktopApp"], "Platform": app_info["platform"],
            "Version": app_info["app_version"], "OsVersion": app_info["os_version"],
            "Locale": app_info["locale"], "Kind": report["properties"]["kind"],
            "Message": "User usr_private in C:\\Users\\Private User\\clip.mp4",
            "Stack": "/home/private/Program.cs", "Timestamp": report["timestamp_ms"],
        }), encoding="utf-8")
        settings = pathlib.Path(temp) / "settings.json" if sys.platform == "win32" else pathlib.Path(temp) / "config" / "alummahnow-studio" / "settings.json"
        settings.parent.mkdir(parents=True, exist_ok=True)
        settings.write_text('{"SendCrashReports":false,"TelemetryEnabled":true}', encoding="utf-8")
        before = len(requests)
        with tempfile.TemporaryFile() as output:
            off = subprocess.run([str(app)], cwd=app.parent, env=env, stdout=output, stderr=output, timeout=40)
            assert off.returncode != 0
        until(lambda: not list(pending.glob("*.json")))
        assert len(requests) == before, "the disabled reporter sent a pending report"
        server.shutdown()
    print("Detached crash delivery passed")


if __name__ == "__main__":
    main()

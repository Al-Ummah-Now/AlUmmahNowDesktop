"""Offline tests for the release-note workflow."""
import importlib
import itertools
import json
import pathlib
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

notes = importlib.import_module("whats-new")

TWO = """Text

Release note: The time left for an upload is right on slow connections.
Release note (ar): الوقت المتبقي للرفع صار صحيحًا حتى مع الاتصال البطيء.
Release note apps: studio

Release note: When you sign in again, you stay signed in.
Release note (ar): عند تسجيل الدخول من جديد، تبقى مسجّل الدخول.
Release note apps: %s
"""


def pull(title="fix(viewer): playback", path="src/AlUmmahNow.Linux/Player.cs", extra="",
         en="Faster playback.", ar="تشغيل أسرع."):
    paths = [path] if isinstance(path, str) else path
    return {"title": title, "files": [{"path": p} for p in paths], "number": 1,
            "body": f"Release note: {en}\nRelease note (ar): {ar}\n{extra}"}


class Notes(unittest.TestCase):
    def test_check(self):
        for body in (pull()["body"], "Release note: none", "<!-- Release note: -->\r\nRelease note: None."):
            self.assertEqual(notes.problems(body), [])
        for body in ("", "<!-- Release note: none -->", "Release note: New", pull(en="none")["body"],
                     pull(extra="Release note apps: windows")["body"], pull(en="😀" * 751)["body"],
                     *(pull(ar=ar)["body"] for ar in ("", "بx", "ب1", "ب·"))):
            self.assertTrue(notes.problems(body), body)

    def test_routing(self):
        projects = {app: notes.closure(app) for app in notes.PROJECTS}
        for change, expected in [
            (pull(extra="Release note apps: studio, TV"), ["studio", "tv"]),
            (pull("fix(studio): upload"), ["studio"]),
            (pull("fix(linux): playback"), ["viewer"]),
            (pull("fix(windows): upload", "src/AlUmmahNow.Studio.Windows/Sub/File.cs"), ["studio"]),
            (pull("fix: upload", "src/AlUmmahNow.Studio/File.cs"), ["studio"]),
            (pull("fix: shared", "src/AlUmmahNow.CoreBridge.Native/File.cs"), ["studio", "viewer"]),
            (pull("fix: shared", "src/Shared/Gtk/AccessibleName.cs"), ["studio", "viewer"]),
            (pull("fix: shared", "src/AlUmmahNow.App/I18n/ar.json"), ["studio", "viewer", "tv"]),
            (pull("Studio: videos", ["src/AlUmmahNow.App/I18n/ar.json", "src/AlUmmahNow.App/I18n/en.json",
                                     "src/AlUmmahNow.Studio/Videos/VideosViewModel.cs"]), ["studio"]),
            (pull("fix: texts", ["src/AlUmmahNow.App/I18n/en.json", "src/AlUmmahNow.App/File.cs"]),
             ["studio", "viewer", "tv"]),
            (pull("fix: texts", ["src/AlUmmahNow.App/I18n/en.json", "docs/RELEASE.md"]), ["studio", "viewer", "tv"]),
            (pull("fix: TV", "src/AlUmmahNow.Tizen/File.cs"), ["tv"]),
            (pull("fix: admin", "src/AlUmmahNow.Admin/File.cs"), []),
            (pull("test: only", "tests/AlUmmahNow.App.Tests/File.cs"), []),
        ]:
            self.assertEqual(notes.concerns(change, projects), expected, change)

    def test_whole_pairs_and_utf16(self):
        entries = [({"en": en, "ar": ar}, ["viewer"]) for en, ar in
                   [("😀", "أ"), ("😀", "أ"), ("second", "ب" * 9), ("x", "ج")]]
        self.assertEqual(notes.compose(entries, ("viewer",), limit=8), {"en": "• 😀\n• x", "ar": "• أ\n• ج"})
        self.assertEqual(notes.compose(entries, ("viewer",), limit=7), {"en": "😀", "ar": "أ"})

    def test_destinations(self):
        files = notes.generate([pull(), pull("fix(studio,viewer): both", en="Both."),
                                pull("fix(tv): TV", en="Remote.", ar="جهاز التحكم.")])
        manifest = files["packaging/release-notes/en.txt"]
        self.assertEqual(manifest, "• Viewer: Faster playback.\n• Studio, Viewer: Both.\n")
        self.assertNotRegex(files["packaging/release-notes/ar.txt"], "[A-Za-z0-9·]")
        self.assertEqual(files["store/microsoft/studio/en-us/release-notes.txt"], "Both.\n")
        self.assertIn("Faster playback.", files["store/microsoft/viewer/en-us/release-notes.txt"])
        with tempfile.TemporaryDirectory(dir=notes.ROOT) as tmp:
            pathlib.Path(tmp, "whats-new.md").write_text(files["whats-new.md"], encoding="utf-8")
            body = subprocess.check_output([sys.executable, notes.ROOT / "scripts/release-notes.py",
                                            "1.0.0-preview.1", "true"], cwd=tmp, text=True)
            for text in ["(pre-release)", "Remote.", "جهاز التحكم."]:
                self.assertLess(body.index(text), body.index("[!WARNING]"))

    def test_the_check_takes_one_note_or_more(self):
        two = TWO % "studio, viewer"
        self.assertEqual(notes.problems(two), [])
        self.assertEqual(notes.split("No note"), [""])
        # One note, whatever the order of its lines, stays one note
        lines = ["Release note: Faster.", "Release note (ar): أسرع.", "Release note apps: viewer"]
        for order in itertools.permutations(lines):
            self.assertEqual(len(notes.split("\n".join(order))), 1)
            self.assertEqual(notes.problems("\n".join(order)), [])
        for wrong, told in ((two.replace("Release note (ar): عند", "عند"), "Note 2: Add `Release note (ar)"),
                            (two.replace("بطيء", "بطيء 3"), "Note 1: The Arabic note has"),
                            (two.replace("apps: studio, viewer", "apps: phone"), "Note 2: `Release note apps:` takes"),
                            ("Release note: none\n" + two, "stands alone"),
                            (two + "Release note: none\n", "stands alone")):
            self.assertTrue(any(told in e for e in notes.problems(wrong)), (told, notes.problems(wrong)))

    def test_two_notes_go_to_their_own_apps(self):
        files = notes.generate([{**pull("build: core", "Directory.Packages.props"), "body": TWO % "studio, viewer"}])
        self.assertEqual(files["packaging/release-notes/en.txt"],
                         "• Studio: The time left for an upload is right on slow connections.\n"
                         "• Studio, Viewer: When you sign in again, you stay signed in.\n")
        self.assertEqual(files["packaging/release-notes/ar.txt"],
                         "• الاستوديو: الوقت المتبقي للرفع صار صحيحًا حتى مع الاتصال البطيء.\n"
                         "• الاستوديو، المشاهدة: عند تسجيل الدخول من جديد، تبقى مسجّل الدخول.\n")
        self.assertEqual(len(files["store/microsoft/studio/en-us/release-notes.txt"].splitlines()), 2)
        self.assertEqual(files["store/microsoft/viewer/en-us/release-notes.txt"],
                         "When you sign in again, you stay signed in.\n")
        self.assertIn("**TV**\n\nFixes and improvements.", files["whats-new.md"])

    def test_an_app_without_a_change_gets_the_neutral_line(self):
        files = notes.generate([pull("Studio: videos", ["src/AlUmmahNow.App/I18n/ar.json",
                                                        "src/AlUmmahNow.Studio/Videos/VideosViewModel.cs"],
                                     en="Videos stay current.", ar="المرئيات محدثة دائمًا.")])
        # The apps' own update screen
        self.assertEqual(files["packaging/release-notes/en.txt"],
                         "• Studio: Videos stay current.\n• Viewer: Fixes and improvements.\n")
        self.assertEqual(files["packaging/release-notes/ar.txt"],
                         "• الاستوديو: المرئيات محدثة دائمًا.\n• المشاهدة: إصلاحات وتحسينات.\n")
        # The release page
        self.assertEqual(files["whats-new.md"].count("Videos stay current."), 1)
        for text in ("**Viewer**\n\nFixes and improvements.", "**TV**\n\nFixes and improvements.",
                     "**المشاهدة**\n\nإصلاحات وتحسينات.", "**التلفاز**\n\nإصلاحات وتحسينات."):
            self.assertIn(text, files["whats-new.md"])
        self.assertEqual(files["store/microsoft/viewer/en-us/release-notes.txt"], "Fixes and improvements.\n")

    def test_the_longest_allowed_note_fits_with_the_neutral_line(self):
        allowed = max(n for n in range(1300, 1500) if not notes.problems(pull(en="a" * n, ar="ب" * 9)["body"]))
        for title in ("fix(studio): x", "fix(viewer): x", "fix(studio,viewer): x"):
            text = notes.generate([pull(title, en="a" * allowed)])["packaging/release-notes/en.txt"]
            self.assertIn("a" * allowed, text)
            self.assertLessEqual(notes.length(text.strip()), notes.LIMIT)

    def test_write_artifact(self):
        with tempfile.TemporaryDirectory(dir=notes.ROOT) as tmp, patch.object(notes, "merged", return_value=[pull()]), \
                patch.object(sys, "argv", ["whats-new.py", "write", "--since", "base", "--until", "head", "--out", tmp]), \
                patch("builtins.print"):
            self.assertEqual(notes.main(), 0)
            files = {p.relative_to(tmp).as_posix(): p.read_text(encoding="utf-8")
                     for p in pathlib.Path(tmp).rglob("*") if p.is_file()}
            self.assertEqual(files, notes.generate([pull()]))
            self.assertEqual(len(files), 7)
            self.assertEqual(files["store/microsoft/studio/ar-sa/release-notes.txt"], "إصلاحات وتحسينات.\n")

    def test_fallback(self):
        files = notes.generate([{"body": "Release note: none"}, {"number": 2, "body": ""}])
        for path, value in files.items():
            if path.endswith(".txt"):
                self.assertEqual(value.strip(), "إصلاحات وتحسينات." if "/ar" in path else "Fixes and improvements.")

    @patch.object(notes, "run")
    def test_previews_do_not_reset_range(self, run):
        run.side_effect = ["v1.2.3-preview.1\nv1.2.2\nv1.2.3x", "v1.2.2\n"]
        self.assertEqual(notes.previous("v1.2.3-preview.2"), "v1.2.2")
        self.assertEqual(run.call_args.args[4:], ("--match=v1.2.2", "v1.2.3-preview.2^"))

    @patch.object(notes, "run")
    def test_range_order(self, run):
        run.side_effect = ["new old", "2026-12-21", json.dumps(
            [{"mergeCommit": {"oid": sha}} for sha in ("old", "outside", "new")])]
        result = notes.merged("v1.2.2", "v1.2.3")
        self.assertEqual([p["mergeCommit"]["oid"] for p in result], ["new", "old"])
        self.assertEqual(run.call_args_list[0].args[-1], "v1.2.2..v1.2.3")


if __name__ == "__main__":
    unittest.main()

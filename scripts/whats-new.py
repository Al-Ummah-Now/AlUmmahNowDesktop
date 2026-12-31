#!/usr/bin/env python3
"""Collect bilingual notes once for the updater, Microsoft Store and GitHub. See docs/RELEASE.md."""
import argparse
import json
import os
import pathlib
import re
import subprocess
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
PROJECTS = {"studio": ("Studio.Windows", "Studio.Linux"), "viewer": ("Windows", "Linux"), "tv": ("Tizen",)}
LABELS = {"en": {"studio": "Studio", "viewer": "Viewer", "tv": "TV"},
          "ar": {"studio": "الاستوديو", "viewer": "المشاهدة", "tv": "التلفاز"}}
NEUTRAL = {lang: (ROOT / f"packaging/release-notes/{lang}.txt").read_text(encoding="utf-8").strip() for lang in LABELS}
# Every app's texts are in these files, so a change here says nothing about which app it is for.
TEXTS = re.compile(r"^src/AlUmmahNow\.App/I18n/[^/]+\.json$")
LIMIT = 1500
LINE = re.compile(r"^\s*Release note(?P<kind> \(ar\)| apps)?:\s*(?P<text>.*?)\s*$", re.IGNORECASE)


def length(text: str) -> int:
    # Both app-release.mjs and StoreListingTests count UTF-16 code units.
    return len(text.encode("utf-16-le")) // 2


def parse(body: str) -> dict:
    """The note lines of a description: {en, ar, apps}, each absent when there is no such line."""
    found = {}
    for line in re.sub(r"<!--.*?-->", "", body or "", flags=re.DOTALL).splitlines():
        if m := LINE.match(line):
            kind = (m["kind"] or "").strip().lower()
            found.setdefault({"": "en", "(ar)": "ar", "apps": "apps"}[kind], m["text"])
    return found


def split(body: str) -> list[str]:
    """One description per note. A line of a kind the note already has starts the next note."""
    parts, seen = [[]], set()
    for line in re.sub(r"<!--.*?-->", "", body or "", flags=re.DOTALL).splitlines():
        if m := LINE.match(line):
            kind = (m["kind"] or "").strip().lower()
            if kind in seen:
                parts.append([])
                seen = set()
            seen.add(kind)
            parts[-1].append(line)
    return ["\n".join(part) for part in parts]


def problems(body: str) -> list[str]:
    parts = split(body)
    if len(parts) == 1:
        return note_problems(body)
    errors = [f"Note {i}: {error}" for i, part in enumerate(parts, 1) for error in note_problems(part)]
    if any(parse(part).get("en", "").lower().rstrip(".") == "none" for part in parts):
        errors.append("`Release note: none` stands alone.")
    return errors


def note_problems(body: str) -> list[str]:
    note = parse(body)
    en, ar = note.get("en"), note.get("ar")
    if not en:
        return ["Add `Release note: …` and `Release note (ar): …`, or `Release note: none` when nobody will notice."]
    if en.lower().rstrip(".") == "none":
        return ["`Release note: none` takes no Arabic note."] if ar else []
    errors = []
    if not ar:
        errors.append("Add `Release note (ar): …`, the same note in Arabic.")
    elif re.search(r"[A-Za-z0-9·]", ar):
        errors.append("The Arabic note has Latin letters, ASCII digits or a middle dot.")
    for lang, name, text in (("en", "English", en), ("ar", "Arabic", ar or "")):
        # Leave room for the app's name and the other app's neutral line, whichever app the files point to.
        around = max(length(render([f"{LABELS[lang][a]}: ", neutral(lang, b)]))
                     for a, b in (("studio", "viewer"), ("viewer", "studio")))
        maximum = LIMIT if apps_line(note) == ["tv"] else LIMIT - around
        if length(text) > maximum:
            errors.append(f"The {name} note is {length(text)} characters; the limit including room for app labels is {maximum}.")
    unknown = [a for a in apps_line(note) if a not in PROJECTS]
    if "apps" in note and not apps_line(note):
        errors.append("Name at least one app or omit the apps line.")
    if unknown:
        errors.append(f"`Release note apps:` takes {', '.join(PROJECTS)}; not {', '.join(unknown)}.")
    return errors


def apps_line(note: dict) -> list[str]:
    return [a.strip().lower() for a in note.get("apps", "").split(",") if a.strip()]


def closure(app: str, root: pathlib.Path = ROOT) -> set[str]:
    """Project directories and linked source files, relative to the checkout."""
    queue = [root / f"src/AlUmmahNow.{name}/AlUmmahNow.{name}.csproj" for name in PROJECTS[app]]
    paths = set()
    while queue:
        project = queue.pop()
        folder = project.parent.relative_to(root).as_posix() + "/"
        if folder in paths:
            continue
        paths.add(folder)
        tree = ET.parse(project)
        for ref in tree.iter("ProjectReference"):
            queue.append((project.parent / ref.attrib["Include"].replace("\\", "/")).resolve())
        for item in tree.iter("Compile"):
            pattern = item.get("Include", "").replace("\\", "/")
            if pattern.startswith("../Shared/"):
                paths.update(p.resolve().relative_to(root).as_posix() for p in project.parent.glob(pattern))
    return paths


def concerns(pull: dict, projects: dict) -> list[str]:
    named = apps_line(parse(pull["body"]))
    if not named and (scope := re.match(r"^\w+\(([^)]*)\)", pull["title"])):
        named = [s.strip().lower() for s in scope[1].split(",")]
    if scoped := [app for app in projects if app in named]:
        return scoped

    def matching(paths):
        changed = {p for path in paths for p in (path, "/".join(path.split("/")[:2]) + "/")}
        return [app for app, own in projects.items() if own & changed]

    paths = [file["path"] for file in pull["files"]]
    return matching(p for p in paths if not TEXTS.match(p)) or matching(paths)


def render(lines: list[str]) -> str:
    return "\n".join(f"• {line}" for line in lines) if len(lines) > 1 else "".join(lines)


def neutral(lang: str, app: str) -> str:
    return f"{LABELS[lang][app]}: {NEUTRAL[lang]}"


def compose(entries: list, apps: tuple, labelled=False, limit=LIMIT) -> dict:
    """Keep whole pairs newest first. A shared update appears once with both app names.

    With labels, the text is one for all the apps: an app without a change of its own gets the neutral line."""
    chosen = {lang: [] for lang in LABELS}
    named = set()

    def complete(lines, lang, covered):
        rest = [neutral(lang, app) for app in apps if app not in covered] if labelled and lines else []
        return render(lines + rest)

    for note, targets in entries:
        affected = [app for app in apps if app in targets]
        if not affected:
            continue
        candidate = {}
        for lang, labels in LABELS.items():
            names = (", " if lang == "en" else "، ").join(labels[a] for a in affected)
            line = f"{names}: {note[lang]}" if labelled else note[lang]
            candidate[lang] = chosen[lang] + [line]
        if candidate["en"][-1] not in chosen["en"] and all(
                length(complete(v, lang, named | set(affected))) <= limit for lang, v in candidate.items()):
            chosen = candidate
            named |= set(affected)
    return {lang: complete(lines, lang, named) for lang, lines in chosen.items()}


def run(*args: str) -> str:
    return subprocess.run(args, cwd=ROOT, check=True, stdout=subprocess.PIPE, text=True).stdout


def previous(until: str) -> str:
    """Only full releases count, even for previews."""
    tags = run("git", "tag", "--merged", f"{until}^", "--list", "v*").split()
    full = [tag for tag in tags if re.fullmatch(r"v[0-9]+\.[0-9]+\.[0-9]+", tag)]
    if not full:
        raise ValueError("No previous full release in this checkout. Fetch tags and history or use --since.")
    return run("git", "describe", "--tags", "--abbrev=0", *(f"--match={tag}" for tag in full), f"{until}^").strip()


def merged(since: str, until: str) -> list[dict]:
    order = {sha: i for i, sha in enumerate(run("git", "rev-list", f"{since}..{until}").split())}
    if not order:
        return []
    start = run("git", "log", "-1", "--format=%cs", since).strip()
    pulls = json.loads(run("gh", "pr", "list", "--state", "merged", "--base", "main", "--limit", "1000",
                           "--search", f"merged:>={start}", "--json", "number,title,body,files,mergeCommit"))
    if len(pulls) == 1000:
        raise ValueError("GitHub search reached its result limit. Refusing to publish incomplete notes.")
    pulls = [p for p in pulls if (p["mergeCommit"] or {}).get("oid") in order]
    return sorted(pulls, key=lambda p: order[p["mergeCommit"]["oid"]])


def generate(pulls: list[dict]) -> dict:
    projects = {app: closure(app) for app in PROJECTS}
    entries = []
    for pull in pulls:
        if problems(pull["body"]):
            print(f"#{pull['number']} without a usable note", file=sys.stderr)
            continue
        for part in split(pull["body"]):
            note = parse(part)
            if note["en"].lower().rstrip(".") == "none":
                continue
            targets = concerns({**pull, "body": part}, projects)
            if not targets:
                print(f"#{pull['number']} matches no app", file=sys.stderr)
                continue
            entries.append((note, targets))

    files = {}

    def add(path, text):
        files[path] = (text or (ROOT / path).read_text(encoding="utf-8").strip()) + "\n"

    for lang, text in compose(entries, ("studio", "viewer"), labelled=True).items():
        add(f"packaging/release-notes/{lang}.txt", text)
    per_app = {app: compose(entries, (app,)) for app in PROJECTS}
    for app in ("studio", "viewer"):
        for lang, locale in (("en", "en-us"), ("ar", "ar-sa")):
            add(f"store/microsoft/{app}/{locale}/release-notes.txt", per_app[app][lang])
    sections = []
    for lang, title in (("en", "What's new"), ("ar", "ما الجديد")):
        sections.append(f"### {title}")
        for app, label in LABELS[lang].items():
            text = per_app[app][lang] or NEUTRAL[lang]
            sections.append(f"**{label}**\n\n" + text.replace("\n", "  \n"))
    files["whats-new.md"] = "\n\n".join(sections) + "\n"
    return files


def main() -> int:
    parser = argparse.ArgumentParser()
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("check")
    writer = commands.add_parser("write")
    writer.add_argument("--since")
    writer.add_argument("--until", required=True)
    writer.add_argument("--out", type=pathlib.Path, help="omit to preview without writing")
    args = parser.parse_args()
    if args.command == "check":
        errors = problems(os.environ.get("PR_BODY", ""))
        for error in errors:
            print(f"::error title=Release note::{error}")
        return int(bool(errors))
    since = args.since or previous(args.until)
    pulls = merged(since, args.until)
    print(f"{since}..{args.until}: {len(pulls)} merged pull requests", file=sys.stderr)
    for name, text in generate(pulls).items():
        print(f"{name}\n{text}")
        if args.out:
            path = args.out / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text, encoding="utf-8")
    return 0


if __name__ == "__main__":
    sys.exit(main())

"""Prints the Live page's step and message scenes, from the one list the app has."""
import pathlib
import re

source = pathlib.Path(__file__).parent.parent / "src/AlUmmahNow.Studio/Demo/LiveWayScenes.cs"
names = source.read_text(encoding="utf-8").split("WayScenes =", 1)[1].split("];", 1)[0]
print("\n".join(re.findall(r'"(live-[a-z0-9-]+)"', names)))

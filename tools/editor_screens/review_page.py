"""Write a file://-friendly review index with per-screen inline data."""
import json
from pathlib import Path
import re

ASSETS = set("assets art gumps animations hues textures multis maps cliloc sounds bulk art_set parity".split())
DOCKS = set("inspector shard logs layers regions static_studio art_dock sprite_motion ai run_bar".split())


def group(screen):
    name = screen["name"]
    if name in ASSETS:
        return "Assets panels"
    if any(region["role"] == "dialog" for region in screen["regions"]):
        return "Dialogs"
    if name == "world" or name.startswith("world_"):
        return "World modes"
    if name in DOCKS or name.startswith(("ai_", "logs_")):
        return "Docks"
    return "Other tabs"


def inline_json(value):
    # Script data blocks still recognise an HTML closing tag. Escape '<' and
    # keep any web addresses in captured text as JSON escapes, never HTML URLs.
    encoded = json.dumps(value, ensure_ascii=True, separators=(",", ":")).replace("<", r"\u003c")
    return re.sub(r"(https?):(?=//)", r"\1\\u003a", encoded, flags=re.IGNORECASE)


def write_page(folder, screens, skipped):
    groups = {title: [] for title in ("Assets panels", "World modes", "Other tabs", "Docks", "Dialogs")}
    for screen in screens:
        groups[group(screen)].append(screen["name"])

    template = Path(__file__).with_name("review.html").read_text(encoding="utf-8")
    head, tail = template.split("<!-- SCREEN_DATA -->")
    with (folder / "index.html").open("w", encoding="utf-8") as output:
        output.write(head)
        output.write('<script type="application/json" id="inventory">')
        output.write(inline_json({"groups": groups, "skipped": skipped}))
        output.write("</script>\n")
        for screen in screens:
            output.write(f'<script type="application/json" id="data-{screen["name"]}">')
            output.write(inline_json(screen))
            output.write("</script>\n")
        output.write(tail)

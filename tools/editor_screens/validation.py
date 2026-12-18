"""Validate measured captures and merge authored screen notes."""
import json
import os
from pathlib import Path
import re
import struct

MEASURED = "guo/editor-screen-measured@1"
MERGED = "guo/editor-screen@1"
REQUIRED = set("""art gumps animations hues multis cliloc sounds textures maps
world world_off world_height world_walkability world_reachability world_types world_ids
world_land_mesh world_problems world_project_diff world_paint world_tool_select
world_tool_stamp world_tool_erase world_tool_raise world_tool_lower world_tool_hue
world_tool_place_item world_tool_place_spawner world_tool_move_object world_tool_delete_object
world_tool_measure world_tool_route world_tool_pin world_tool_area world_tool_regions
world_tool_audio_zones mapgen store
admin ai logs search settings run_bar server_manager inspector shard layers regions
static_studio multi_editor gumps_view""".split())
SCREEN_ID = re.compile(r"[a-z][a-z0-9]*(?:_[a-z0-9]+)*")
PRIVATE_SETTING = re.compile(r"(?im)\b(UO_EDITOR_NAME|UO_\w*ACCOUNT\w*)=([^\"\r\n]*)")
LOCAL_PATH = re.compile(r"[a-z]:[/\\]|\\\\|(?:^|[\s\"'])(?:/home/|/Users/)", re.I)
INTERACTIVE_CLASSES = set("""AssetField Button CheckBox CheckButton ColorPickerButton
GumpCanvas HScrollBar HSlider ItemList LineEdit MenuButton MiniMap MultiCanvas
MultiPalette OptionButton PathField RadarView SegmentedChoice SpinBox TabBar
TextEdit Tree VScrollBar WaterPreview WorldViewOverlay""".split())
PROBLEM_SEPARATOR = " — "


def require(condition, message):
    if not condition:
        raise ValueError(message)


def fields(value, label, **expected):
    require(isinstance(value, dict), f"{label} must be an object")
    for key, kind in expected.items():
        require(key in value and isinstance(value[key], kind), f"{label}.{key} is missing or invalid")


def strings(value):
    if isinstance(value, str):
        yield value
    elif isinstance(value, list):
        for item in value:
            yield from strings(item)
    elif isinstance(value, dict):
        yield from value.keys()
        for item in value.values():
            yield from strings(item)


def private_names(root):
    values = [Path.home().name, os.environ.get("USERNAME", ""), os.environ.get("USER", "")]
    values.extend(value for key, value in os.environ.items() if PRIVATE_SETTING.match(key + "="))
    for name in ("config.local.bat", "config.local.sh", "config.bat"):
        path = root / "launchers" / "_shared" / name
        if path.is_file():
            values.extend(value.strip("'\"") for _, value in PRIVATE_SETTING.findall(path.read_text(encoding="utf-8-sig")))
    return {name.strip().casefold() for value in values for name in value.split(",")
            if name.strip() and "%" not in name and "$" not in name}


def check_private(document, label, forbidden):
    for value in strings(document):
        require(not LOCAL_PATH.search(value), f"{label} contains a local path")
        require(not any(term in value.casefold() for term in forbidden),
                f"{label} contains a user profile or configured account name")


def read_json(path):
    def unique_object(pairs):
        result = {}
        for key, value in pairs:
            require(key not in result, f"{path.name} has a duplicate JSON key")
            result[key] = value
        return result

    def invalid_constant(_value):
        raise ValueError(f"{path.name} has a non-finite number")

    return json.loads(path.read_text(encoding="utf-8-sig"), object_pairs_hook=unique_object,
                      parse_constant=invalid_constant)


def png_size(path):
    with path.open("rb") as png:
        header = png.read(24)
    require(len(header) == 24 and header[:16] == b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR",
            f"{path.name} is missing a PNG header")
    return list(struct.unpack(">II", header[16:24]))


def check_rect(rect, label, width, height):
    fields(rect, label, x=int, y=int, w=int, h=int)
    x, y, w, h = (rect[key] for key in "xywh")
    require(all(type(value) is int for value in (x, y, w, h))
            and w > 0 and h > 0 and 0 <= x < x + w <= width and 0 <= y < y + h <= height,
            f"{label} has a rectangle outside the PNG")


def check_screen(screen, name, size, skipped, forbidden):
    fields(screen, name, schema=str, name=str, window_size=list, captured_utc=str, godot_version=str,
           regions=list, controls=list, layout=list, colours=list, fonts=list, not_captured=list,
           reach=(str, type(None)), known_problems=list, states_shown=list)
    require(screen["schema"] == MERGED and screen["name"] == name, f"{name} has an incorrect schema or ID")
    require(screen["window_size"] == size and all(type(n) is int and n > 0 for n in screen["window_size"]),
            f"{name} has inconsistent PNG dimensions")
    require(screen["not_captured"] == skipped, f"{name} has an inconsistent skip list")
    require(screen["regions"] and screen["controls"], f"{name} has no visible GUO UI")
    check_private(screen, name, forbidden)
    regions = set()
    for region in screen["regions"]:
        fields(region, f"{name} region", name=str, rect=dict, role=str)
        require(region["name"] not in regions, f"{name} has duplicate regions")
        regions.add(region["name"])
        check_rect(region["rect"], f"{name} region", *size)
    refs = {}
    keys = set()
    for control in screen["controls"]:
        fields(control, f"{name} control", region=str, path=str, key=str,
               **{"class": str}, text=str, tooltip=str, rect=dict, state=dict,
               purpose=(str, type(None)), origin=str)
        require(control["origin"] in {"godot", "guo"}, f"{name} has an invalid control origin")
        region, path, key = (control[field] for field in ("region", "path", "key"))
        require(region in regions and path and not path.startswith("/"), f"{name} has an invalid control path")
        require(key.startswith(region + "/") and all(part and not part.startswith("@") for part in key.split("/")),
                f"{name} has an invalid stable control key")
        require((region, path) not in refs and key not in keys, f"{name} has duplicate control paths or keys")
        require(all(type(value) is bool for value in control["state"].values()), f"{name} has invalid control state")
        refs[region, path] = key
        keys.add(key)
        check_rect(control["rect"], f"{name} control", *size)
    for problem in screen["known_problems"]:
        key, separator, observation = problem.partition(PROBLEM_SEPARATOR)
        require(separator and key in keys and observation.strip(),
                f"{name} problem must identify a measured control key and an observation: {key}")
    layout_refs = set()
    for item in screen["layout"]:
        fields(item, f"{name} layout", region=str, path=str, key=str, type=str, margins=dict,
               separation=(int, type(None)), alignment=(str, type(None)), size_flags=dict, custom_minimum_size=list)
        ref = (item["region"], item["path"])
        require(refs.get(ref) == item["key"] and ref not in layout_refs,
                f"{name} layout has an invalid or duplicate control reference")
        layout_refs.add(ref)
    for colour in screen["colours"]:
        fields(colour, f"{name} colour", hex=str, role=str, controls=list)
        require(re.fullmatch(r"#[0-9a-fA-F]{8}", colour["hex"]), f"{name} has an invalid RGBA colour")
    for font in screen["fonts"]:
        fields(font, f"{name} font", family=str, size=int, controls=list)
    for style in screen["colours"] + screen["fonts"]:
        for ref in style["controls"]:
            fields(ref, f"{name} theme reference", region=str, path=str)
            require((ref["region"], ref["path"]) in refs, f"{name} has an invalid theme control reference")


def check_notes(notes, manifest, forbidden):
    fields(notes, manifest.name)
    check_private(notes, manifest.name, forbidden)
    for name, entry in notes.items():
        if name == "shared":
            continue
        require(SCREEN_ID.fullmatch(name), "invalid authored screen ID")
        fields(entry, f"authored {name}", reach=(str, type(None)), purpose=dict,
               known_problems=list, states_shown=list)
        require(all(isinstance(value, str) and value.strip() for value in entry["purpose"].values()),
                f"authored {name} purposes must be nonempty strings")
        for key in ("known_problems", "states_shown"):
            require(all(isinstance(value, str) and value.strip() for value in entry[key]),
                    f"authored {name}.{key} must contain nonempty strings")


def shared_purposes(entries):
    require(isinstance(entries, list), "authored shared must be an array")
    purposes = {}
    for entry in entries:
        fields(entry, "shared control", **{"class": str}, text=str, purpose=str, origin=str)
        tooltip = entry.get("tooltip")
        require("tooltip" not in entry or isinstance(tooltip, str),
                "shared control tooltip must be a string")
        require(entry["text"].strip() or tooltip is not None,
                "shared control with empty text must specify its tooltip")
        require(entry["purpose"].strip() and entry["origin"] in {"godot", "guo"},
                "shared control needs a purpose and an origin of godot or guo")
        identity = (entry["class"], entry["text"])
        variants = purposes.setdefault(identity, {})
        require(tooltip not in variants and (not variants or tooltip is not None and None not in variants),
                f"ambiguous shared control match for {identity}; use distinct tooltips")
        variants[tooltip] = entry
    return purposes


def merge_capture(folder, manifest, root, required=REQUIRED):
    forbidden = private_names(root)
    index = read_json(folder / "screens.measured.index.json")
    fields(index, "capture index", schema=str, screens=list, not_captured=list)
    require(index["schema"] == MEASURED, "capture index has an incorrect schema")
    check_private(index, "capture index", forbidden)
    skipped = index["not_captured"]
    for item in skipped:
        fields(item, "skipped screen", name=str, reason=str)
        require(item["reason"].strip(), "skipped screen needs a reason")
    for entry in index["screens"]:
        fields(entry, "capture index entry", name=str, png=str, measured=str)
    names = [item["name"] for item in index["screens"] + skipped]
    require(all(SCREEN_ID.fullmatch(name) for name in names), "invalid screen ID")
    require(len(names) == len(set(names)), "duplicate screen names")
    require(required <= set(names), f"missing required screens: {sorted(required - set(names))}")
    captured = {entry["name"] for entry in index["screens"]}
    require(captured, "capture index has no screens")
    missing = required - captured - {"ai"}
    require(not missing, f"required offline screens skipped: {sorted(missing)}")

    notes = read_json(manifest)
    check_notes(notes, manifest, forbidden)
    shared = shared_purposes(notes.get("shared", []))
    screens = []
    for entry in index["screens"]:
        name = entry["name"]
        require(entry["png"] == name + ".png", f"{name} has an incorrect PNG filename")
        require(entry["measured"] == name + ".measured.json", f"{name} has an incorrect JSON filename")
        size = png_size(folder / entry["png"])
        screen = read_json(folder / entry["measured"])
        fields(screen, name, schema=str, controls=list)
        require(screen["schema"] == MEASURED, f"{name} has an incorrect measured schema")
        authored = notes.get(name, {})
        overrides = authored.get("purpose", {})
        for control in screen["controls"]:
            fields(control, f"{name} control", key=str, **{"class": str}, text=str, tooltip=str)
            variants = shared.get((control["class"], control["text"]), {})
            match = variants.get(control["tooltip"], variants.get(None, {}))
            control["purpose"] = overrides.get(control["key"], match.get("purpose"))
            control["origin"] = match.get("origin", "guo")
        screen.update(schema=MERGED, reach=authored.get("reach"),
                      known_problems=authored.get("known_problems", []),
                      states_shown=authored.get("states_shown", []))
        check_screen(screen, name, size, skipped, forbidden)
        screens.append(screen)
    return screens, skipped

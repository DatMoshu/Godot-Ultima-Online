"""The automated half of a review: what a picture and its surface dump can prove by themselves.

These checks never approve a look. They catch what a machine can be trusted with: no picture,
a blank picture, the wrong size, art that did not load, a window off the screen, a control
outside its window, two labels on top of each other, nothing placed in the world.
"""

from __future__ import annotations

from pathlib import Path

from PIL import Image, ImageStat

MARGIN = 10
SLACK = 8  # stock gumps let a control run a few pixels past the frame art
WORLD_CROP = (640, 480)
# Controls that are allowed to sit outside their gump: scroll content is clipped by its area.
_SCROLLED = {"ScrollArea", "DataBox", "ScissorControl"}


def _check(name: str, ok: bool, detail: str = "") -> dict:
    return {"name": name, "ok": bool(ok), "detail": detail}


def blank(image: Image.Image) -> bool:
    return max(ImageStat.Stat(image.convert("L")).stddev) < 2.0


def opened_gumps(surfaces: dict) -> list[dict]:
    return [g for g in surfaces.get("gumps", []) if g.get("opened") and g["w"] > 0 and g["h"] > 0]


def surface_checks(case: dict, surfaces: dict, size: tuple[int, int]) -> list[dict]:
    out = []
    gumps = opened_gumps(surfaces)
    if case["kind"] == "gump":
        shown = (bool(gumps) or bool(surfaces.get("modern")) or bool(surfaces.get("window_menu")) or bool(surfaces.get("godot"))
                 or bool(surfaces.get("postfx_menu")) or case.get("always_shown"))
        out.append(_check("opened", shown, "" if shown else "nothing opened after the fixture's steps"))
        off = [f"{g['type']} at {g['x']},{g['y']} {g['w']}x{g['h']}" for g in gumps
               if g["x"] < 0 or g["y"] < 0 or g["x"] + g["w"] > size[0] or g["y"] + g["h"] > size[1]]
        out.append(_check("fits_viewport", not off, "; ".join(off)))
        if case["id"].startswith("gump.shard."):
            shard = [g for g in gumps if g.get("server")]
            out.append(_check("opened", bool(shard) or not gumps, "" if shard else "the double-click opened "
                              + ", ".join(sorted({g["type"] for g in gumps})) + ", not a shard gump: this one opens from speech, a context menu or game state"))
        bars = [g for g in surfaces.get("gumps", []) if g["type"] == "TopBarGump"]
        under = [f"{g['type']} at {g['x']},{g['y']}" for g in gumps for b in bars
                 if g["x"] < b["x"] + b["w"] and b["x"] < g["x"] + g["w"] and g["y"] < b["y"] + b["h"] and b["y"] < g["y"] + g["h"]]
        out.append(_check("clear_of_top_bar", not under, "; ".join(under)))
        missing, outside, labels = [], [], []
        for g in gumps:
            scrolled_depth = None
            for c in g["controls"]:
                if scrolled_depth is not None and c["depth"] <= scrolled_depth:
                    scrolled_depth = None
                if c["type"] in _SCROLLED and scrolled_depth is None:
                    scrolled_depth = c["depth"]
                    continue
                if not c["loaded"]:
                    missing.append(f"{g['type']}: gump art 0x{c['graphic']:04X} ({c['type']})")
                if scrolled_depth is not None or c["w"] <= 0 or c["h"] <= 0:
                    continue
                if (c["x"] < g["x"] - SLACK or c["y"] < g["y"] - SLACK or c["x"] + c["w"] > g["x"] + g["w"] + SLACK
                        or c["y"] + c["h"] > g["y"] + g["h"] + SLACK):
                    outside.append(f"{g['type']}: {c['type']} {c.get('text') or ''} at {c['x'] - g['x']},{c['y'] - g['y']} "
                                   f"{c['w']}x{c['h']} in {g['w']}x{g['h']}".replace("  ", " "))
                if c["type"] == "Label" and c.get("text"):
                    labels.append((g["type"], c))
            if g.get("truncated"):
                out.append(_check("walked_all_controls", False, f"{g['type']}: over 600 controls, the rest were not checked"))
        out.append(_check("art_loaded", not missing, "; ".join(sorted(set(missing))[:8])))
        out.append(_check("controls_inside", not outside, "; ".join(outside[:8])))
        overlaps = []
        for i, (owner, a) in enumerate(labels):
            for other, b in labels[i + 1:]:
                if owner != other or a["page"] != b["page"] or a["depth"] != b["depth"]:
                    continue
                w = min(a["x"] + a["w"], b["x"] + b["w"]) - max(a["x"], b["x"])
                h = min(a["y"] + a["h"], b["y"] + b["h"]) - max(a["y"], b["y"])
                if w > 3 and h * 2 >= min(a["h"], b["h"]):
                    overlaps.append(f"{owner}: '{a['text'][:24]}' over '{b['text'][:24]}' by {w}x{h}")
        out.append(_check("labels_apart", not overlaps, "; ".join(overlaps[:8])))
    else:
        objects = surfaces.get("objects", [])
        if any(s.startswith("place:") for s in case.get("steps", [])):
            out.append(_check("placed", bool(objects), "" if objects else "the shard made nothing: not constructible, or refused"))
    return out


def crop_box(case: dict, surfaces: dict | None, size: tuple[int, int]) -> tuple[int, int, int, int] | None:
    if surfaces is None:
        return None
    if case["kind"] == "gump":
        gumps = opened_gumps(surfaces)
        if not gumps:
            return None
        box = (min(g["x"] for g in gumps) - MARGIN, min(g["y"] for g in gumps) - MARGIN,
               max(g["x"] + g["w"] for g in gumps) + MARGIN, max(g["y"] + g["h"] for g in gumps) + MARGIN)
    else:
        w, h = min(WORLD_CROP[0], size[0]), min(WORLD_CROP[1], size[1])
        box = (size[0] // 2 - w // 2, size[1] // 2 - h // 2, size[0] // 2 + w // 2, size[1] // 2 + h // 2)
    return (max(0, box[0]), max(0, box[1]), min(size[0], box[2]), min(size[1], box[3]))


def file_case(case: dict, viewport: str, size: tuple[int, int], result: dict, out: Path) -> dict:
    """Check one captured case and file its pictures: a 1x crop (PNG) and the whole frame (JPEG)."""
    name = "".join(ch if ch.isalnum() else "_" for ch in case["id"]).strip("_")
    row = {"id": case["id"], "kind": case["kind"], "viewport": viewport, "title": case.get("title", case["id"]),
           "adapter": case["adapter"], "checks": [], "log": result.get("log", [])}
    failed_steps = [line for line in result.get("log", []) if "FAIL" in line or " failed: " in line]
    if result.get("shot") is None:
        row.update(status="blocked", reason=result.get("blocked") or "no picture")
        return row
    if failed_steps:
        row.update(status="blocked", reason="; ".join(failed_steps))
        return row
    image = Image.open(result["shot"]).convert("RGB")
    row["checks"].append(_check("not_blank", not blank(image), "the frame is one flat colour" if blank(image) else ""))
    row["checks"].append(_check("viewport_size", image.size == tuple(size), f"{image.size[0]}x{image.size[1]}, wanted {size[0]}x{size[1]}"
                                if image.size != tuple(size) else ""))
    surfaces = result.get("surfaces")
    if surfaces is not None:
        row["checks"] += surface_checks(case, surfaces, image.size)
        row["objects"] = surfaces.get("objects", [])
        row["gumps"] = [{k: g[k] for k in ("type", "x", "y", "w", "h")} for g in opened_gumps(surfaces)]
        row["texts"] = [c["text"] for g in opened_gumps(surfaces) for c in g["controls"] if c.get("text")][:60]
    (out / "shots").mkdir(parents=True, exist_ok=True)
    (out / "crops").mkdir(parents=True, exist_ok=True)
    box = crop_box(case, surfaces, image.size)
    if not (case.get("auto") and case["kind"] != "gump" and box is not None):
        # Generated world cases keep only their 1x crop: the rest of the frame is the review pad's grass.
        shot = out / "shots" / f"{name}__{viewport}.jpg"
        image.save(shot, quality=88)
        row["shot"] = shot.relative_to(out).as_posix()
    if box is not None and box[2] - box[0] > 4 and box[3] - box[1] > 4:
        crop = out / "crops" / f"{name}__{viewport}.png"
        image.crop(box).save(crop, optimize=True)
        row["crop"] = crop.relative_to(out).as_posix()
    opened = next((k for k in row["checks"] if k["name"] in ("opened", "placed") and not k["ok"]), None)
    if opened is not None:
        row.update(status="blocked", reason=opened["detail"])
    else:
        row["status"] = "captured"
    return row

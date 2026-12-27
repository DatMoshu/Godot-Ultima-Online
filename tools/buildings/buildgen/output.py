"""A built result as files: a fixed map piece (docs/data_formats.md, "Town buildings") and, where the building
fits one, a multi in tools/multi's built-multi format."""
from __future__ import annotations

import json
from pathlib import Path

from .build import roof_door_problems
from .kit import validate               # tools/multi's validator
from .stock import client_data, tiledata

import fort                             # noqa: E402  tools/multi (on the path once kit is imported)
from multifile import MAX_COMPONENTS, Component   # noqa: E402

PIECE_FORMAT = "guo.buildings.piece/1"
STOREY_HEIGHT = 20


def _hex(i: int) -> str:
    return f"0x{i:04X}"


def piece(res: dict) -> dict:
    """The building in its own frame: x, y as the spec's box has them (steps and signs may be outside it), z above
    the ground it stands on."""
    cells = [(s[0], s[1]) for s in res["statics"]] + [(d["x"], d["y"]) for d in res["doors"]] + list(res["land"])
    xs, ys = [c[0] for c in cells], [c[1] for c in cells]
    spec = res["spec"]
    return {
        "format": PIECE_FORMAT, "name": spec.get("name"), "kind": spec.get("kind"), "seed": spec.get("seed", 1),
        "facing": res["facing"], "size": list(res["size"]), "bounds": [min(xs), min(ys), max(xs), max(ys)],
        "front": {"door": list(res["front"]["door"]), "side": res["front"]["side"]},
        "statics": [{"id": _hex(i), "x": x, "y": y, "z": z, "hue": "0x0000"}
                    for x, y, z, i in sorted((tuple(s[:4]) for s in res["statics"]), key=lambda s: (s[1], s[0], s[2], s[3]))],
        "ground": [{"id": _hex(t), "x": x, "y": y} for (x, y), t in sorted(res["land"].items(), key=lambda kv: (kv[0][1], kv[0][0]))],
        "doors": [{"type": d["type"], "item": _hex(d["item"]), "facing": d["facing"], "x": d["x"], "y": d["y"], "z": d["z"]}
                  for d in sorted(res["doors"], key=lambda d: (d["y"], d["x"], d["z"]))],
    }


def doors_cfg(doors: list[dict], path: Path, ox: int = 0, oy: int = 0, oz: int = 0, note: str = "") -> None:
    """A ModernUO decoration file: one header per type, art and facing, then one 'x y z' line per door."""
    groups: dict = {}
    for d in doors:
        item = d["item"] if isinstance(d["item"], int) else int(d["item"], 16)
        groups.setdefault((d["type"], item, d["facing"]), []).append((d["x"] + ox, d["y"] + oy, d["z"] + oz))
    lines = [f"# doors of a building from tools/buildings{note}"]
    for (name, item, facing), cells in sorted(groups.items()):
        lines.append(f"{name} 0x{item:04X} (Facing={facing})")
        lines += [f"{x} {y} {z}" for x, y, z in sorted(cells)]
        lines.append("")
    Path(path).write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")


def multi(res: dict, name: str, data_dir: Path | None = None) -> tuple[list[Component] | None, dict | None, list[str]]:
    """(components, sidecar, []) for tools/multi, or (None, None, why it is no multi). Doors are hidden components
    that the shard fills; the ground tiles of an apron or a path are land, which a multi cannot carry."""
    if res.get("local") is None:
        return None, None, ["no floor plan to check a multi against"]
    xs = [s[0] for s in res["statics"]] + [d["x"] for d in res["doors"]]      # the middle of everything, so it reaches least
    ys = [s[1] for s in res["statics"]] + [d["y"] for d in res["doors"]]
    cx, cy = (min(xs) + max(xs)) // 2, (min(ys) + max(ys)) // 2
    marker = 0x0001
    comps = [Component(i, x - cx, y - cy, z) for x, y, z, i, _k in res["statics"]]
    comps += [Component(d["item"], d["x"] - cx, d["y"] - cy, d["z"], False) for d in res["doors"]]
    comps.append(Component(marker, 0, 0, 0, False))
    why = []
    reach = max(max(abs(c.x), abs(c.y)) for c in comps)
    if reach > fort.REACH:
        why.append(f"it reaches {reach} cells from its centre; a shard shows a multi whole only up to {fort.REACH}")
    if len(comps) > MAX_COMPONENTS:
        why.append(f"{len(comps)} components; the shard reads at most {MAX_COMPONENTS} per multi")
    z0 = res["floor_z"]
    doors = [{"x": d["x"] - cx, "y": d["y"] - cy, "z": d["z"], "storey": max(0, (d["z"] - z0) // STOREY_HEIGHT),
              "facing": d["facing"], "type": d["type"]} for d in res["doors"]]
    side = {"format": 1, "name": name, "size": [max(xs) - min(xs), max(ys) - min(ys)], "centre": [cx, cy],
            "storeys": [s["z"] for s in res["local"]], "roof_z": res["roof_z"], "doors": doors,
            "components": len(comps), "notes": [], "stops": [],
            "local": {"storeys": res["local"], "yard": None, "stairs": res["stairs"]}}
    if not why:
        why = validate.validate(comps, side, data_dir or client_data())
        if res.get("desc"):                            # a door onto a flat roof is real; the validator knows no roofs
            why = roof_door_problems(res["desc"], why)
    if why:
        return None, None, why
    side["valid"], side["problems"] = True, []
    return comps, side, []


def write_building(res: dict, folder: Path, name: str, picture: bool = True) -> dict:
    """piece.json, doors.cfg, picture.png and, when it fits, multi/ into `folder`. Returns what was written."""
    folder.mkdir(parents=True, exist_ok=True)
    doc = piece(res)
    comps, side, why = multi(res, name)
    doc["multi"] = {"fits": comps is not None, "why": why}
    (folder / "piece.json").write_text(json.dumps(doc, separators=(",", ":")) + "\n", encoding="utf-8", newline="\n")
    doors_cfg(doc["doors"], folder / "doors.cfg", note="; cells are the piece's own")
    if comps is not None:
        out = folder / "multi"
        out.mkdir(exist_ok=True)
        (out / "components.json").write_text(json.dumps([c.as_list() for c in comps]), encoding="utf-8", newline="\n")
        (out / "multi.json").write_text(json.dumps(side, indent=1), encoding="utf-8", newline="\n")
    elif (folder / "multi").is_dir():
        for f in ("components.json", "multi.json"):
            (folder / "multi" / f).unlink(missing_ok=True)
    if picture:
        from . import pictures
        pictures.framed(res, 1100, 900).save(folder / "picture.png")
    return doc

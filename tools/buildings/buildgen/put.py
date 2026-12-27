"""Stand one built piece on a World project (docs/data_formats.md section 9), as ordinary map edits:
`tools/world/run.py export` turns the project into the map files a client and a shard read.

Only the blocks the building touches are written. Under it, the map's own statics are removed and the ground
must be level (or `level` sets it to the height at the front door)."""
from __future__ import annotations

import json
import sys
from pathlib import Path

from .output import doors_cfg
from .stock import client_data

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "world"))
from guo.uomap import FACET_SIZE, open_facet                       # noqa: E402
from town_import import block_text, new_project_json               # noqa: E402  tools/world


class Refused(Exception):
    pass


def put(piece: dict, project: Path, at: tuple[int, int], facet: int = 0, level: bool = False,
        client_version: str = "") -> dict:
    """The piece's north-west corner (its `bounds`) on map cell `at`. Returns a summary."""
    data = client_data()
    if project.resolve() == data.resolve() or data.resolve() in project.resolve().parents:
        raise Refused(f"{project} is inside the UO install, which is never written")
    if facet not in FACET_SIZE:
        raise Refused(f"there is no map {facet}; maps are {', '.join(map(str, sorted(FACET_SIZE)))}")
    x0, y0, x1, y1 = piece["bounds"]
    dx, dy = at[0] - x0, at[1] - y0
    w, h = FACET_SIZE[facet]
    if at[0] < 0 or at[1] < 0 or x1 + dx >= w or y1 + dy >= h:
        raise Refused(f"{piece['name']} is {x1 - x0 + 1}x{y1 - y0 + 1} cells and does not fit at {at[0]},{at[1]} on a {w}x{h} map")
    block_dir = project / "blocks" / str(facet)
    blocks: dict = {}
    with open_facet(data, facet) as install:
        def block(cx: int, cy: int) -> dict:
            key = (cx // 8, cy // 8)
            if key not in blocks:
                path = block_dir / f"{key[0]}_{key[1]}.json"
                if path.exists():
                    doc = json.loads(path.read_text(encoding="utf-8"))
                    land = [cell.split(":") for row in doc["land"] for cell in row.split()]
                    blocks[key] = {"land": [[int(i, 16), int(z)] for i, z in land], "statics": doc["statics"]}
                else:
                    b = install.read(*key)
                    blocks[key] = {"land": [[i, z] for i, z in zip(b.land_id, b.land_z)],
                                   "statics": [{"id": f"0x{i:04X}", "x": x, "y": y, "z": z, "hue": f"0x{hue:04X}"}
                                               for i, x, y, z, hue in b.statics]}
            return blocks[key]

        def land(cx: int, cy: int) -> list:
            return block(cx, cy)["land"][cy % 8 * 8 + cx % 8]

        door = piece["front"]["door"]
        base = land(door[0] + dx, door[1] + dy)[1]
        under = {(s["x"] + dx, s["y"] + dy) for s in piece["statics"]} | {(d["x"] + dx, d["y"] + dy) for d in piece["doors"]}
        under |= {(t["x"] + dx, t["y"] + dy) for t in piece["ground"]}
        rough = sorted(c for c in under if land(*c)[1] != base)
        if rough and not level:
            raise Refused(f"the ground under {piece['name']} is not level: {len(rough)} of {len(under)} cells are not at z {base} "
                          f"(the first at {rough[0][0]},{rough[0][1]}); pick level ground or pass --level")
        removed = 0
        for cx, cy in sorted(under):
            land(cx, cy)[1] = base
            b = block(cx, cy)
            keep = [s for s in b["statics"] if (s["x"], s["y"]) != (cx % 8, cy % 8)]
            removed += len(b["statics"]) - len(keep)
            b["statics"] = keep
        for t in piece["ground"]:
            land(t["x"] + dx, t["y"] + dy)[0] = int(t["id"], 16)
        for s in piece["statics"]:
            cx, cy, z = s["x"] + dx, s["y"] + dy, base + s["z"]
            if not -128 <= z <= 127:
                raise Refused(f"the ground at z {base} is too high or low for {piece['name']}")
            block(cx, cy)["statics"].append({"id": s["id"], "x": cx % 8, "y": cy % 8, "z": z, "hue": s["hue"]})

    block_dir.mkdir(parents=True, exist_ok=True)
    if not (project / "project.json").exists():
        (project / "project.json").write_text(new_project_json(project, {}, data, client_version), encoding="utf-8", newline="\n")
    for (bx, by), b in sorted(blocks.items()):
        rows = [" ".join(f"{i:04X}:{z}" for i, z in b["land"][y * 8:y * 8 + 8]) for y in range(8)]
        (block_dir / f"{bx}_{by}.json").write_text(block_text(facet, bx, by, rows, b["statics"]), encoding="utf-8", newline="\n")
    (project / "doors").mkdir(exist_ok=True)
    cfg = project / "doors" / f"{piece['name']}_{facet}_{at[0]}_{at[1]}.cfg"
    doors_cfg(piece["doors"], cfg, dx, dy, base, note=f"; map {facet}")
    return {"name": piece["name"], "facet": facet, "at": list(at), "ground_z": base, "blocks": len(blocks),
            "statics": len(piece["statics"]), "doors": len(piece["doors"]), "map_statics_removed": removed, "doors_cfg": str(cfg)}

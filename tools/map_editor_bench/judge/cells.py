"""Which cells are in view, worked out from the map files alone (rules 3a and 10a).

For a camera target the middle of the view shows that map point at height 0. A cell belongs to the view when its ground point,
at the height of its own tile, lies inside the view, edges included: with dx = x - target x and dy = y - target y, the point lies
22*(dx-dy)*zoom pixels across and (22*(dx+dy) - 4*z)*zoom pixels down from the middle. zoom is a scale: 0.5 shows twice as much.

The hash is SHA-256 of the cells sorted by x, then y, written as "x,y" and joined with "\n" (none at the end).
no_draw_land counts the cells in view whose land id is 0, 1 or 2 (void, drawn by neither program), in the map file with the
course's earlier edits applied.

  python cells.py --data UO_DIR --course course-deck-2.json --zoom 1.0 --out cells-z10.json   every jump and edit of a course
  python cells.py --data UO_DIR --facet 0 --target 1324 532 --zoom 0.5                         one target, to the screen
  python cells.py --data UO_DIR --course ... --zoom 1.0 --hashes                               the same as --out, without cells

The guo package is taken from GUO_TOOLS (a checkout's tools folder), else from the checkout this file lies in.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import struct
import sys
from pathlib import Path

SCHEMA = "guo-map-editor-cells/1"
NO_DRAW_LAND = (0, 1, 2)


def zoom_tenths(zoom: float) -> int:
    tenths = round(zoom * 10)
    if tenths < 1 or abs(zoom * 10 - tenths) > 1e-9:
        raise ValueError(f"zoom {zoom} is not a whole number of tenths")
    return tenths


def view_cells(height, size, target, zoom: float, view=(1216, 624), raised=()) -> list[tuple[int, int]]:
    """The sorted cells in view. height(x, y) is the stored land height, size the facet's (width, height) in cells,
    raised a list of (x, y, w, h, delta) rectangles whose heights an edit has moved (clamped to -128..127)."""
    tx, ty = target
    wide, tall = view
    z10 = zoom_tenths(zoom)
    # No cell further than this can be in view, whatever its height.
    radius = math.ceil(((wide + tall) * 5 / z10 + 4 * 128) / 44) + 2
    found = []
    for x in range(max(0, math.floor(tx) - radius), min(size[0], math.ceil(tx) + radius + 1)):
        for y in range(max(0, math.floor(ty) - radius), min(size[1], math.ceil(ty) + radius + 1)):
            dx, dy = x - tx, y - ty
            # Whole numbers where the target is whole, so a point on an edge counts on every machine.
            if abs(22 * (dx - dy) * z10) > wide * 5:
                continue
            z = height(x, y)
            for rx, ry, rw, rh, delta in raised:
                if rx <= x < rx + rw and ry <= y < ry + rh:
                    z = max(-128, min(127, z + delta))
            if abs((22 * (dx + dy) - 4 * z) * z10) <= tall * 5:
                found.append((x, y))
    return found


def digest(cells) -> str:
    return hashlib.sha256("\n".join(f"{x},{y}" for x, y in sorted(cells)).encode()).hexdigest()


def edit_cells(edit: dict) -> list[tuple[int, int]]:
    """The cells an edit of the course changes."""
    if "rect" in edit:
        x, y, w, h = edit["rect"]
        return [(x + i, y + j) for j in range(h) for i in range(w)]
    if "line" in edit:
        (x0, y0), (x1, y1) = edit["line"]["from"], edit["line"]["to"]
        steps = max(abs(x1 - x0), abs(y1 - y0))
        return [(x0 + round((x1 - x0) * i / steps), y0 + round((y1 - y0) * i / steps)) for i in range(steps + 1)]
    return [tuple(c) for c in edit["cells"]]


def edit_target(edit: dict) -> tuple[int, int]:
    """Where the camera stands for an edit: the middle of its cells' bounds, rounded down."""
    xs, ys = zip(*edit_cells(edit))
    return (min(xs) + max(xs)) // 2, (min(ys) + max(ys)) // 2


def void_cells(land_id, cells, painted):
    """The exact exceptions, including their ids after the preceding edits."""
    for x, y in cells:
        tile = land_id(x, y)
        for px, py, pw, ph, new in painted:
            if px <= x < px + pw and py <= y < py + ph:
                tile = new
        if tile in NO_DRAW_LAND:
            yield [x, y, tile]


def course_cells(height, size, course: dict, zoom: float, land_id=None) -> dict:
    """Every jump and every do, undo and redo of a course. Edits run in order and each one's result stays. land_id(x, y)
    is the stored land id; a height reader that has one (MapHeights) needs no other."""
    view = (course["view"]["width"], course["view"]["height"])
    land_id = land_id or height.land_id

    # Counts include objects hidden by the renderer. A missing static cannot excuse its own absence.
    stored = getattr(height, "static_count", lambda x, y: 0)
    changed = {}

    def entry(extra: dict, target, raised, painted, overrides=None) -> dict:
        cells = view_cells(height, size, target, zoom, view, raised)
        if not cells:
            raise ValueError(f"no cell in view at {target}")
        void = list(void_cells(land_id, cells, painted))
        counts = changed if overrides is None else overrides
        statics = [counts[at] if at in counts else stored(*at) for at in cells]
        return {**extra, "target": list(target), "count": len(cells), "cells_sha256": digest(cells),
                "no_draw_land": len(void), "void_cells": void, "static_counts": statics, "cells": [list(c) for c in cells]}

    jumps = [entry({}, tuple(to), (), ()) for to in course["jumps"]["cells"]]
    edits, raised, painted = [], [], []
    for edit in course["edits"]:
        target = edit_target(edit)
        own = []
        if edit["op"] == "land_z":
            if "rect" not in edit:
                raise ValueError(f"{edit['name']}: only a rectangle can be raised")
            own = [(*edit["rect"], edit["delta"])]
        paint = []
        if edit["op"] == "land_id":
            if "rect" not in edit:
                raise ValueError(f"{edit['name']}: only a rectangle can be painted")
            paint = [(*edit["rect"], edit["id"])]
        after = changed.copy()
        if edit["op"] in ("add_static", "delete_statics"):
            for at in edit_cells(edit):
                after[at] = 0 if edit["op"] == "delete_statics" else changed.get(at, stored(*at)) + 1
        for op in ("do", "undo", "redo"):
            undone = op == "undo"
            edits.append(entry({"name": edit["name"], "op": op}, target, raised + ([] if undone else own),
                               painted + ([] if undone else paint), changed if undone else after))
        changed = after
        raised += own
        painted += paint
    return {"schema": SCHEMA, "zoom": zoom, "view": list(view), "jumps": jumps, "edits": edits}


def tools_folder() -> Path:
    if os.environ.get("GUO_TOOLS"):
        return Path(os.environ["GUO_TOOLS"])
    return Path(__file__).resolve().parents[2]


class MapHeights:
    """A facet's stored land heights, read from the map file."""

    def __init__(self, data: Path, facet: int):
        sys.path.insert(0, str(tools_folder()))
        from guo import uomap

        self.facet = uomap.open_facet(Path(data), facet)
        self.size = (self.facet.width_blocks * 8, self.facet.height_blocks * 8)

        self._counts = {}

    def static_count(self, x, y):
        block = x >> 3, y >> 3
        if block not in self._counts:
            counts = [0] * 64
            for _, dx, dy, _, _ in self.facet.read(*block).statics:
                counts[dy * 8 + dx] += 1
            self._counts[block] = counts
        return self._counts[block][(y & 7) * 8 + (x & 7)]

    def _cell(self, x: int, y: int) -> int:
        """Where a cell's three bytes (land id, height) start."""
        f = self.facet
        return f.map_offset(f.number(x >> 3, y >> 3)) + 4 + ((y & 7) * 8 + (x & 7)) * 3

    def __call__(self, x: int, y: int) -> int:
        return struct.unpack_from("<b", self.facet.map, self._cell(x, y) + 2)[0]

    def land_id(self, x: int, y: int) -> int:
        return struct.unpack_from("<H", self.facet.map, self._cell(x, y))[0]

    def close(self) -> None:
        self.facet.close()


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--data", required=True, type=Path, help="the UO install, read only")
    parser.add_argument("--course", type=Path)
    parser.add_argument("--facet", type=int, default=0)
    parser.add_argument("--target", type=float, nargs=2)
    parser.add_argument("--zoom", type=float, default=1.0)
    parser.add_argument("--view", type=int, nargs=2, default=(1216, 624))
    parser.add_argument("--out", type=Path, help="write the JSON to this new file instead of the screen")
    parser.add_argument("--hashes", action="store_true", help="leave the cell lists out")
    args = parser.parse_args(argv)
    if (args.course is None) == (args.target is None):
        parser.error("give --course or --target")

    course = json.loads(args.course.read_text(encoding="utf-8")) if args.course else None
    heights = MapHeights(args.data, course["facet"] if course else args.facet)
    try:
        if course:
            result = course_cells(heights, heights.size, course, args.zoom)
            if args.hashes:
                for e in result["jumps"] + result["edits"]:
                    del e["cells"], e["void_cells"], e["static_counts"]
        else:
            cells = view_cells(heights, heights.size, tuple(args.target), args.zoom, tuple(args.view))
            result = {"schema": SCHEMA, "zoom": args.zoom, "view": list(args.view), "target": args.target, "count": len(cells),
                      "cells_sha256": digest(cells)}
            if not args.hashes:
                result["cells"] = [list(c) for c in cells]
    finally:
        heights.close()

    text = json.dumps(result, separators=(",", ":"))
    if args.out:
        with open(args.out, "x", encoding="utf-8") as out:
            out.write(text)
    else:
        print(text)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())

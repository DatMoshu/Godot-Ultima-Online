"""Parameterized multi-shape footprint builder for buildgen.

Supports 8 architectural footprint shapes with clean roof ridge/gable alignment and zero roof/wall clipping:
- `square`:    even W x W compact house (1 or 2 storeys)
- `rect`:      even W x H rectangular house (1 or 2 storeys)
- `L`:         2-storey main block + 1-storey front wing + inner yard (or 1-storey L)
- `U`:         2-storey back block + two 1-storey front wings + forecourt (or 1-storey U)
- `T`:         2-storey (or 1-storey) back crossbar + centered 1-storey front stem wing
- `H`:         2-storey (or 1-storey) central crossbar hall + two 1-storey flanking N-S wings
- `courtyard`: four 1-storey ranges around a closed central courtyard with carriage arch
- `terrace`:   multi-unit street terrace (delegated to `terrace.build`)
"""
from __future__ import annotations

from typing import Any

from . import parts, programs

SHAPES = ("square", "rect", "L", "U", "T", "H", "courtyard", "terrace")

SHAPE_ALIASES = {
    "square": "square",
    "house_square": "square",
    "rect": "rect",
    "rectangle": "rect",
    "house_rect": "rect",
    "l": "L",
    "house_l": "L",
    "u": "U",
    "house_u": "U",
    "t": "T",
    "house_t": "T",
    "h": "H",
    "house_h": "H",
    "courtyard": "courtyard",
    "house_courtyard": "courtyard",
    "terrace": "terrace",
}


def canonical_shape(name: str) -> str:
    key = (name or "").strip().lower()
    if key not in SHAPE_ALIASES:
        raise programs.LayoutError(f"unknown shape '{name}' (available: {', '.join(SHAPES)})")
    return SHAPE_ALIASES[key]


def _roof_material(spec: dict[str, Any]) -> str:
    mat = (spec.get("roof") or {}).get("material", "tile")
    return parts.ROOFS.get(mat) or parts.ROOFS["tile"]


def _safe_roof(spec: dict[str, Any], W: int, H: int, *, force_ridge: str | None = None,
               allow_flat_access: bool = False) -> dict[str, Any]:
    """Compute a roof dict with guaranteed even-axis ridge alignment and safe flat-roof parapet handling."""
    r = dict(spec.get("roof") or {})
    style = r.get("style", "gable")
    if style == "flat":
        mats = programs.materials(spec)
        m = r.get("material", "sandstone" if spec.get("walls") == "sandstone" else "flagstone")
        roof = {
            "style": "flat",
            "material": parts.FLOORS.get(m) or parts.ROOFS.get(m) or parts.FLOORS["flagstone"],
            "parapet": mats["wall"],
            "parapet_height": 6,
            "access": allow_flat_access,
        }
        return roof
    if style == "hip":
        return {"style": "hip", "material": _roof_material(spec)}
    # gable
    ridge = force_ridge or r.get("ridge")
    if ridge not in ("x", "y"):
        ridge = "x" if W >= H else "y"
    if ridge == "x" and H % 2:
        ridge = "y" if W % 2 == 0 else ridge
    elif ridge == "y" and W % 2:
        ridge = "x" if H % 2 == 0 else ridge
    if (ridge == "x" and H % 2) or (ridge == "y" and W % 2):
        raise programs.LayoutError(f"gable roof over {W}x{H} needs an even perpendicular span")
    return {"style": "gable", "ridge": ridge, "material": _roof_material(spec)}


def _wing_roof(spec: dict[str, Any], W: int, H: int, ridge: str) -> dict[str, Any]:
    r = dict(spec.get("roof") or {})
    style = r.get("style", "gable")
    if style == "hip":
        return {"style": "hip", "material": _roof_material(spec)}
    if style == "flat":
        return _safe_roof(spec, W, H, allow_flat_access=False)
    return _safe_roof({**spec, "roof": {**r, "style": "gable"}}, W, H, force_ridge=ridge)


def _box_house(spec: dict[str, Any], default_size: tuple[int, int], label: str) -> dict[str, Any]:
    """Parameterized 1- or 2-storey square/rectangular house."""
    W, H = spec.get("size", list(default_size))
    n_st = int(spec.get("storeys", 2))
    if W < 10 or H < 8 or W % 2 or H % 2 or n_st not in (1, 2):
        raise programs.LayoutError(
            f"{label} needs even size >= 10x8 and 1 or 2 storeys (got {W}x{H}, {n_st})"
        )
    facing = spec.get("facing", "S")
    hearth_side, bay_side, rise = programs.SIDE_PLAN[facing]
    mats = programs.materials(spec)
    hx = 1 if hearth_side == "W" else W - 1
    hearth_rows = (2, 3)
    door = (W // 2, H)

    if n_st == 1:
        g_walls = programs.wall_line((0, 0, W, H))
        g_parts: list[dict[str, Any]] = []
        g_open: list[dict[str, Any]] = [{"kind": "door", "at": list(door)}]
        rooms: list[dict[str, Any]] = []
        if H >= 10:
            split_y = H // 2
            g_parts.append({"y": split_y, "from": 0, "to": W})
            g_open.append({"kind": "door", "at": [W // 2, split_y]})
            rooms.append({"name": "parlour", "type": "parlour", "storey": 0, "box": [1, split_y + 1, W - 1, H - 1]})
            if W >= 14:
                split_x = W // 2
                g_parts.append({"x": split_x, "from": 0, "to": split_y})
                # kitchen gets the hearth side
                if hearth_side == "W":
                    rooms.append({"name": "kitchen", "type": "kitchen", "storey": 0, "box": [1, 1, split_x - 1, split_y - 1]})
                    rooms.append({"name": "bedroom_1", "type": "bedroom", "storey": 0, "box": [split_x + 1, 1, W - 1, split_y - 1]})
                    g_open[-1] = {"kind": "door", "at": [split_x // 2, split_y]}
                    g_open.append({"kind": "door", "at": [(split_x + W) // 2, split_y]})
                else:
                    rooms.append({"name": "bedroom_1", "type": "bedroom", "storey": 0, "box": [1, 1, split_x - 1, split_y - 1]})
                    rooms.append({"name": "kitchen", "type": "kitchen", "storey": 0, "box": [split_x + 1, 1, W - 1, split_y - 1]})
                    g_open[-1] = {"kind": "door", "at": [split_x // 2, split_y]}
                    g_open.append({"kind": "door", "at": [(split_x + W) // 2, split_y]})
            else:
                rooms.append({"name": "kitchen", "type": "kitchen", "storey": 0, "box": [1, 1, W - 1, split_y - 1]})
        else:
            rooms.append({"name": "kitchen", "type": "kitchen", "storey": 0, "box": [1, 1, W - 1, H - 1]})

        for q in g_parts:
            g_walls |= programs.part_cells(q)
        taken = {tuple(o["at"]) for o in g_open}
        g_win = (
            [(x, H) for x in range(2, W - 1, 3) if abs(x - door[0]) > 1]
            + [(x, 0) for x in range(2, W - 1, 3)]
            + [(0 if hearth_side != "W" else W, y) for y in range(2, H - 1, 3)]
        )
        g_open += [
            {"kind": "window", "at": list(c), "set": "large"}
            for c in g_win
            if programs.straight(g_walls, c) and c not in taken
        ]
        storeys = [{
            "openings": g_open,
            "partitions": g_parts,
            "stairs": [],
            "floor": parts.FLOORS[spec.get("ground_floor", spec.get("floor", "boards"))],
        }]
    else:
        bay_x = W - 1 if bay_side == "E" else 1
        part_x = bay_x - 1 if bay_side == "E" else bay_x + 1
        if H == 8:
            if rise == "N":
                cy, stair, foot = 1, {"at": [bay_x, 6], "rise": "N"}, (bay_x, 7)
                part_y, band = 2, (3, H - 1)
                bay_part = {"x": part_x, "from": part_y, "to": H}
            else:
                cy, stair, foot = H - 1, {"at": [bay_x, 2], "rise": "S"}, (bay_x, 1)
                part_y, band = H - 2, (1, H - 3)
                bay_part = {"x": part_x, "from": 0, "to": part_y}
        else:
            if rise == "N":
                cy = H - 7
                stair = {"at": [bay_x, cy + 5], "rise": "N"}
                foot = (bay_x, cy + 6)
                part_y, band = cy + 1, (cy + 2, H - 1)
                bay_part = {"x": part_x, "from": part_y, "to": H}
            else:
                cy = 7
                stair = {"at": [bay_x, cy - 5], "rise": "S"}
                foot = (bay_x, cy - 6)
                part_y, band = cy - 1, (1, cy - 2)
                bay_part = {"x": part_x, "from": 0, "to": part_y}

        g_walls = programs.wall_line((0, 0, W, H))
        g_open = [{"kind": "door", "at": list(door)}]
        g_win = (
            [(x, H) for x in range(2, W - 1, 3) if abs(x - door[0]) > 1]
            + [(x, 0) for x in range(2, W - 1, 3)]
        )
        for side, x in (("W", 0), ("E", W)):
            if side != hearth_side and side != bay_side:
                g_win += [(x, y) for y in range(2, H - 1, 3)]
        g_open += [
            {"kind": "window", "at": list(c), "set": "large"}
            for c in g_win
            if programs.straight(g_walls, c) and c != door
        ]
        ground = {
            "openings": g_open,
            "stairs": [stair],
            "floor": parts.FLOORS[spec.get("ground_floor", spec.get("floor", "boards"))],
        }

        parts_up = [{"y": part_y, "from": 0, "to": W}, bay_part]
        rx0, rx1 = (1, part_x - 1) if bay_side == "E" else (part_x + 1, W - 1)
        rooms = [
            {"name": "kitchen", "type": "kitchen", "storey": 0, "box": [1, 1, W - 1, H - 1]},
            {"name": "landing", "type": "hall", "storey": 1, "box": [1, cy, W - 1, cy]},
        ]
        u_open: list[dict[str, Any]] = []
        if rx1 - rx0 >= 8:
            mid = (rx0 + rx1 + 1) // 2
            parts_up.append({"x": mid, "from": part_y, "to": H} if rise == "N" else {"x": mid, "from": 0, "to": part_y})
            for k, (a, b) in enumerate(((rx0, mid - 1), (mid + 1, rx1))):
                rooms.append({"name": f"bedroom_{k + 1}", "type": "bedroom", "storey": 1, "box": [a, band[0], b, band[1]]})
                u_open.append({"kind": "door", "at": [(a + b) // 2, part_y]})
        else:
            rooms.append({"name": "bedroom_1", "type": "bedroom", "storey": 1, "box": [rx0, band[0], rx1, band[1]]})
            u_open.append({"kind": "door", "at": [(rx0 + rx1) // 2, part_y]})

        # Extra back band when H >= 10 and rise == "N" (or front band when rise == "S")
        if H >= 10:
            other_band = (1, cy - 2) if rise == "N" else (cy + 2, H - 1)
            other_py = cy - 1 if rise == "N" else cy + 1
            if other_band[1] - other_band[0] >= 2:
                parts_up.append({"y": other_py, "from": 0, "to": W})
                rooms.append({"name": "study", "type": "office", "storey": 1, "box": [1, other_band[0], W - 1, other_band[1]]})
                u_open.append({"kind": "door", "at": [W // 2, other_py]})

        u_walls = programs.wall_line((0, 0, W, H))
        for q in parts_up:
            u_walls |= programs.part_cells(q)
        taken_u = {tuple(o["at"]) for o in u_open}
        u_win = [(x, y) for x in range(2, W - 1, 3) for y in (0, H)]
        for side, x in (("W", 0), ("E", W)):
            if side != hearth_side and side != bay_side:
                u_win += [(x, band[0] + 1)]
        u_open += [
            {"kind": "window", "at": list(c)}
            for c in u_win
            if programs.straight(u_walls, c) and c not in taken_u
        ]
        upper = {
            "openings": u_open,
            "partitions": parts_up,
            "floor": mats["floor"],
            "floor_holes": [list(foot)],
        }
        storeys = [ground, upper]

    roof = _safe_roof(spec, W, H)
    desc = {
        "format": 1,
        "name": spec.get("name", label),
        "rects": [{"box": [0, 0, W, H], "storeys": n_st, "roof": roof}],
        "materials": mats,
        "storeys": storeys,
        "floor_z": 7,
        "storey_height": 20,
        "wall_height": 19,
    }
    marks: dict[str, Any] = {
        "front": {"door": list(door), "doors": [list(door)], "side": "S"},
        "hearth": {"room": "kitchen", "side": hearth_side, "cells": [[hx, hearth_rows[0]], [hx, hearth_rows[1]]]},
        "gable_windows": roof.get("style") == "gable" and n_st >= 2,
        "battlements": bool(spec.get("battlements")) and roof.get("style") == "flat",
    }
    return {"W": W, "H": H, "desc": desc, "rooms": rooms, "marks": marks}


def house_square(spec: dict[str, Any]) -> dict[str, Any]:
    size = spec.get("size")
    if size:
        s = min(int(size[0]), int(size[1]))
        s = max(10, s - s % 2)
        spec = {**spec, "size": [s, s]}
    return _box_house(spec, (12, 12), "house_square")


def house_rect(spec: dict[str, Any]) -> dict[str, Any]:
    return _box_house(spec, (16, 10), "house_rect")


def house_t(spec: dict[str, Any]) -> dict[str, Any]:
    """T-shaped house: wide 2-storey (or 1-storey) back crossbar + centered 1-storey front stem wing."""
    W, H = spec.get("size", [20, 8])
    ww = int(spec.get("wing_width", 6))
    D = int(spec.get("wing_depth", 6))
    n_st = int(spec.get("storeys", 2))
    H = 8
    if W < 16 or W % 2 or ww % 2 or D % 2 or not 4 <= ww <= 10 or not 4 <= D <= 8 or n_st not in (1, 2):
        raise programs.LayoutError(
            f"house_t needs even W>=16, even wing_width 4..10, even wing_depth 4..8, 1-2 storeys (got {W}, {ww}x{D}, {n_st})"
        )
    facing = spec.get("facing", "S")
    hearth_side, bay_side, rise = programs.SIDE_PLAN[facing]
    mats = programs.materials(spec)
    wx0 = (W - ww) // 2
    wx1 = wx0 + ww
    mid = wx0 + ww // 2
    door = (mid, H + D)
    inner = (mid, H)
    hx = 1 if hearth_side == "W" else W - 1
    hearth_rows = (3, 4)

    g_walls = programs.wall_line((0, 0, W, H)) | programs.wall_line((wx0, H, wx1, H + D))
    g_open: list[dict[str, Any]] = [
        {"kind": "door", "at": list(door)},
        {"kind": "door", "at": list(inner)},
    ]
    g_win = (
        [(x, 0) for x in range(2, W - 1, 3)]
        + [(x, H) for x in range(2, wx0 - 1, 3)]
        + [(x, H) for x in range(wx1 + 2, W - 1, 3)]
        + [(wx0, H + D // 2), (wx1, H + D // 2)]
    )
    for side, x in (("W", 0), ("E", W)):
        if side != hearth_side and (n_st == 1 or side != bay_side):
            g_win += [(x, 2), (x, 5)]
    taken_g = {tuple(o["at"]) for o in g_open}
    g_open += [
        {"kind": "window", "at": list(c), "set": "large"}
        for c in g_win
        if programs.straight(g_walls, c) and c not in taken_g
    ]

    rooms: list[dict[str, Any]] = [
        {"name": "kitchen", "type": "kitchen", "storey": 0, "box": [1, 1, W - 1, H - 1]},
        {"name": "entry", "type": "parlour", "storey": 0, "box": [wx0 + 1, H + 1, wx1 - 1, H + D - 1]},
    ]
    g_parts = [{"y": H, "from": wx0, "to": wx1}]

    if n_st == 1:
        storeys = [{
            "openings": g_open,
            "partitions": g_parts,
            "stairs": [],
            "floor": parts.FLOORS[spec.get("ground_floor", spec.get("floor", "boards"))],
        }]
    else:
        bay_x = W - 1 if bay_side == "E" else 1
        part_x = bay_x - 1 if bay_side == "E" else bay_x + 1
        if rise == "N":
            cy, stair, foot = 1, {"at": [bay_x, 6], "rise": "N"}, (bay_x, 7)
            part_y, band = 2, (3, H - 1)
            bay_part = {"x": part_x, "from": part_y, "to": H}
        else:
            cy, stair, foot = H - 1, {"at": [bay_x, 2], "rise": "S"}, (bay_x, 1)
            part_y, band = H - 2, (1, H - 3)
            bay_part = {"x": part_x, "from": 0, "to": part_y}
        ground = {
            "openings": g_open,
            "stairs": [stair],
            "partitions": g_parts,
            "floor": parts.FLOORS[spec.get("ground_floor", spec.get("floor", "boards"))],
        }
        parts_up = [{"y": part_y, "from": 0, "to": W}, bay_part]
        rx0, rx1 = (1, part_x - 1) if bay_side == "E" else (part_x + 1, W - 1)
        nbed = 3 if rx1 - rx0 >= 15 else 2
        cuts = [rx0 + (rx1 - rx0 + 1) * k // nbed for k in range(nbed + 1)]
        rooms.append({"name": "landing", "type": "hall", "storey": 1, "box": [1, cy, W - 1, cy]})
        u_open: list[dict[str, Any]] = []
        for k in range(nbed):
            a, b = cuts[k] + (1 if k else 0), cuts[k + 1] - 1
            if k:
                parts_up.append({"x": cuts[k], "from": part_y, "to": H} if rise == "N" else {"x": cuts[k], "from": 0, "to": part_y})
            rooms.append({"name": f"bedroom_{k + 1}", "type": "bedroom", "storey": 1, "box": [a, band[0], b, band[1]]})
            u_open.append({"kind": "door", "at": [(a + b) // 2, part_y]})
        u_walls = programs.wall_line((0, 0, W, H))
        for q in parts_up:
            u_walls |= programs.part_cells(q)
        taken_u = {tuple(o["at"]) for o in u_open}
        u_win = [(x, y) for x in range(2, W - 1, 3) for y in (0, H) if not (y == H and wx0 - 1 <= x <= wx1 + 1)]
        for side, x in (("W", 0), ("E", W)):
            if side != hearth_side and side != bay_side:
                u_win += [(x, band[0] + 1)]
        u_open += [
            {"kind": "window", "at": list(c)}
            for c in u_win
            if programs.straight(u_walls, c) and c not in taken_u
        ]
        upper = {
            "openings": u_open,
            "partitions": parts_up,
            "floor": mats["floor"],
            "floor_holes": [list(foot)],
        }
        storeys = [ground, upper]

    main_roof = _safe_roof(spec, W, H, force_ridge="x" if (spec.get("roof") or {}).get("style", "gable") == "gable" else None)
    stem_roof = _wing_roof(spec, ww, D, ridge="y")
    if n_st == 1 and main_roof["style"] == "gable":
        # Same-height T junction reads cleanest with hip roofs
        main_roof = {"style": "hip", "material": _roof_material(spec)}
        stem_roof = {"style": "hip", "material": _roof_material(spec)}
    rects = [
        {"box": [0, 0, W, H], "storeys": n_st, "roof": main_roof},
        {"box": [wx0, H, wx1, H + D], "storeys": 1, "roof": stem_roof},
    ]
    desc = {
        "format": 1,
        "name": spec.get("name", "house_t"),
        "rects": rects,
        "materials": mats,
        "storeys": storeys,
        "floor_z": 7,
        "storey_height": 20,
        "wall_height": 19,
    }
    marks: dict[str, Any] = {
        "front": {"door": list(door), "doors": [list(door)], "side": "S"},
        "hearth": {"room": "kitchen", "side": hearth_side, "cells": [[hx, hearth_rows[0]], [hx, hearth_rows[1]]]},
        "gable_windows": main_roof.get("style") == "gable" and n_st >= 2,
        "battlements": bool(spec.get("battlements")) and main_roof.get("style") == "flat",
    }
    return {"W": W, "H": H + D, "desc": desc, "rooms": rooms, "marks": marks}


def house_h(spec: dict[str, Any]) -> dict[str, Any]:
    """H-shaped manor: central 2-storey (or 1-storey) crossbar hall flanked by two 1-storey N-S wings."""
    W, H = spec.get("size", [24, 16])
    ww = int(spec.get("wing_width", 6))
    n_st = int(spec.get("storeys", 2))
    if W < 22 or H < 14 or W % 2 or H % 2 or ww % 2 or not 6 <= ww <= 8 or n_st not in (1, 2):
        raise programs.LayoutError(
            f"house_h needs even W>=22, H>=14, even wing_width 6..8, 1-2 storeys (got {W}x{H}, ww={ww}, {n_st})"
        )
    cy0 = (H - 8) // 2
    cy0 -= cy0 % 2
    cy1 = cy0 + 8
    facing = spec.get("facing", "S")
    hearth_side, bay_side, rise = programs.SIDE_PLAN[facing]
    mats = programs.materials(spec)

    west_box = [0, 0, ww, H]
    east_box = [W - ww, 0, W, H]
    mid_box = [ww, cy0, W - ww, cy1]

    front_door = (W // 2, cy1)
    # Place wing doors clear of the central stair flight
    if n_st == 2:
        bay_x = W - ww - 1 if bay_side == "E" else ww + 1
        part_x = bay_x - 1 if bay_side == "E" else bay_x + 1
        if rise == "N":
            cy, stair, foot = cy0 + 1, {"at": [bay_x, cy0 + 6], "rise": "N"}, (bay_x, cy0 + 7)
            part_y, band = cy0 + 2, (cy0 + 3, cy1 - 1)
            bay_part = {"x": part_x, "from": part_y, "to": cy1}
            bay_door_y = cy0 + 1
        else:
            cy, stair, foot = cy1 - 1, {"at": [bay_x, cy0 + 2], "rise": "S"}, (bay_x, cy0 + 1)
            part_y, band = cy1 - 2, (cy0 + 1, cy1 - 3)
            bay_part = {"x": part_x, "from": cy0, "to": part_y}
            bay_door_y = cy1 - 1
        west_door = (ww, bay_door_y if bay_side == "W" else cy0 + 4)
        east_door = (W - ww, bay_door_y if bay_side == "E" else cy0 + 4)
    else:
        west_door = (ww, cy0 + 4)
        east_door = (W - ww, cy0 + 4)

    g_walls = programs.wall_line(tuple(west_box)) | programs.wall_line(tuple(east_box)) | programs.wall_line(tuple(mid_box))
    g_parts = [
        {"x": ww, "from": cy0, "to": cy1},
        {"x": W - ww, "from": cy0, "to": cy1},
    ]
    g_open: list[dict[str, Any]] = [
        {"kind": "door", "at": list(front_door)},
        {"kind": "door", "at": list(west_door)},
        {"kind": "door", "at": list(east_door)},
    ]

    # Hearth sits on the outer wall of the wing matching hearth_side (always valid N/W wall after turning)
    hearth_room = "wing_w" if hearth_side == "W" else "wing_e"
    hx = 1 if hearth_side == "W" else W - 1
    hearth_rows = (2, 3)

    g_win = (
        [(x, cy0) for x in range(ww + 2, W - ww - 1, 3)]
        + [(x, cy1) for x in range(ww + 2, W - ww - 1, 3) if abs(x - front_door[0]) > 1]
        + [(ww // 2, 0), (ww // 2, H), (W - ww // 2, 0), (W - ww // 2, H)]
    )
    for y in range(2, H - 1, 3):
        if not (hearth_side == "W" and y <= 4):
            g_win.append((0, y))
        if not (hearth_side == "E" and y <= 4):
            g_win.append((W, y))
    taken_g = {tuple(o["at"]) for o in g_open}
    g_open += [
        {"kind": "window", "at": list(c), "set": "large"}
        for c in g_win
        if programs.straight(g_walls, c) and c not in taken_g
    ]

    rooms: list[dict[str, Any]] = [
        {"name": "hall", "type": "parlour", "storey": 0, "box": [ww + 1, cy0 + 1, W - ww - 1, cy1 - 1]},
        {"name": "wing_w", "type": "kitchen" if hearth_room == "wing_w" else "store", "storey": 0, "box": [1, 1, ww - 1, H - 1]},
        {"name": "wing_e", "type": "kitchen" if hearth_room == "wing_e" else "workshop", "storey": 0, "box": [W - ww + 1, 1, W - 1, H - 1]},
    ]

    if n_st == 1:
        storeys = [{
            "openings": g_open,
            "partitions": g_parts,
            "stairs": [],
            "floor": parts.FLOORS[spec.get("ground_floor", spec.get("floor", "boards"))],
        }]
    else:
        ground = {
            "openings": g_open,
            "stairs": [stair],
            "partitions": g_parts,
            "floor": parts.FLOORS[spec.get("ground_floor", spec.get("floor", "boards"))],
        }
        parts_up = [{"y": part_y, "from": ww, "to": W - ww}, bay_part]
        rx0, rx1 = (ww + 1, part_x - 1) if bay_side == "E" else (part_x + 1, W - ww - 1)
        rooms.append({"name": "landing", "type": "hall", "storey": 1, "box": [ww + 1, cy, W - ww - 1, cy]})
        u_open: list[dict[str, Any]] = []
        if rx1 - rx0 >= 8:
            mid = (rx0 + rx1 + 1) // 2
            parts_up.append({"x": mid, "from": part_y, "to": cy1} if rise == "N" else {"x": mid, "from": cy0, "to": part_y})
            for k, (a, b) in enumerate(((rx0, mid - 1), (mid + 1, rx1))):
                rooms.append({"name": f"bedroom_{k + 1}", "type": "bedroom", "storey": 1, "box": [a, band[0], b, band[1]]})
                u_open.append({"kind": "door", "at": [(a + b) // 2, part_y]})
        else:
            rooms.append({"name": "bedroom_1", "type": "bedroom", "storey": 1, "box": [rx0, band[0], rx1, band[1]]})
            u_open.append({"kind": "door", "at": [(rx0 + rx1) // 2, part_y]})

        u_walls = programs.wall_line(tuple(mid_box))
        for q in parts_up:
            u_walls |= programs.part_cells(q)
        taken_u = {tuple(o["at"]) for o in u_open}
        u_win = [(x, y) for x in range(ww + 2, W - ww - 1, 3) for y in (cy0, cy1)]
        u_open += [
            {"kind": "window", "at": list(c)}
            for c in u_win
            if programs.straight(u_walls, c) and c not in taken_u
        ]
        upper = {
            "openings": u_open,
            "partitions": parts_up,
            "floor": mats["floor"],
            "floor_holes": [list(foot)],
        }
        storeys = [ground, upper]

    mid_roof = _safe_roof(spec, W - 2 * ww, 8, force_ridge="x" if (spec.get("roof") or {}).get("style", "gable") == "gable" else None)
    wing_roof = _wing_roof(spec, ww, H, ridge="y")
    if n_st == 1 and mid_roof["style"] == "gable":
        mid_roof = {"style": "hip", "material": _roof_material(spec)}
        wing_roof = {"style": "hip", "material": _roof_material(spec)}
    rects = [
        {"box": mid_box, "storeys": n_st, "roof": mid_roof},
        {"box": west_box, "storeys": 1, "roof": dict(wing_roof)},
        {"box": east_box, "storeys": 1, "roof": dict(wing_roof)},
    ]
    desc = {
        "format": 1,
        "name": spec.get("name", "house_h"),
        "rects": rects,
        "materials": mats,
        "storeys": storeys,
        "floor_z": 7,
        "storey_height": 20,
        "wall_height": 19,
    }
    marks: dict[str, Any] = {
        "front": {"door": list(front_door), "doors": [list(front_door)], "side": "S"},
        "hearth": {"room": hearth_room, "side": hearth_side, "cells": [[hx, hearth_rows[0]], [hx, hearth_rows[1]]]},
        "gable_windows": mid_roof.get("style") == "gable" and n_st >= 2,
        "battlements": bool(spec.get("battlements")) and mid_roof.get("style") == "flat",
    }
    return {"W": W, "H": H, "desc": desc, "rooms": rooms, "marks": marks}


def _safe_house_l(spec: dict[str, Any]) -> dict[str, Any]:
    """Delegate L-shape to programs.house_l with safe roof material fallback."""
    clean = dict(spec)
    roof = dict(clean.get("roof") or {})
    if roof.get("style") == "flat":
        # house_l uses pitched wing roofs; keep gable/hip on L wings
        roof["style"] = "hip"
    if roof.get("material") not in parts.ROOFS:
        roof["material"] = "tile"
    clean["roof"] = roof
    return programs.house_l(clean)


def _safe_house_u(spec: dict[str, Any]) -> dict[str, Any]:
    """Delegate U-shape to programs.house_u with safe roof material fallback."""
    clean = dict(spec)
    roof = dict(clean.get("roof") or {})
    if roof.get("style") == "flat":
        roof["style"] = "hip"
    if roof.get("material") not in parts.ROOFS:
        roof["material"] = "tile"
    clean["roof"] = roof
    return programs.house_u(clean)


def _safe_courtyard(spec: dict[str, Any]) -> dict[str, Any]:
    """Delegate courtyard to programs.courtyard with safe roof material fallback."""
    clean = dict(spec)
    roof = dict(clean.get("roof") or {})
    if roof.get("material") not in parts.ROOFS:
        roof["material"] = "tile"
    clean["roof"] = roof
    return programs.courtyard(clean)


SHAPE_PROGRAMS = {
    "square": house_square,
    "house_square": house_square,
    "rect": house_rect,
    "house_rect": house_rect,
    "L": _safe_house_l,
    "house_l": _safe_house_l,
    "U": _safe_house_u,
    "house_u": _safe_house_u,
    "T": house_t,
    "house_t": house_t,
    "H": house_h,
    "house_h": house_h,
    "courtyard": _safe_courtyard,
    "house_courtyard": _safe_courtyard,
}


def layout_shape(spec: dict[str, Any]) -> dict[str, Any]:
    """Build a south-facing layout for any shape spec (`shape` or `kind`)."""
    shape = canonical_shape(spec.get("shape") or spec.get("kind") or "")
    if shape == "terrace":
        raise programs.LayoutError("terrace is a multi-unit builder; call build.build(spec) directly")
    return SHAPE_PROGRAMS[shape](spec)

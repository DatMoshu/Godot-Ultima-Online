"""Layout programs: a building spec -> its layout, written facing south (front door in the south wall).

A layout is {W, H, desc, rooms, marks}: `desc` is a GUO section-16 description (rects form), `rooms` lists every
room as {name, type, storey, box}, box = the room's floor cells [x0, y0, x1, y1] inclusive; `marks` holds what the
furnisher and the exterior need (front door, hearth room, open sides). build.py turns it to the spec's facing.
"""
from . import parts

SIDES = ("N", "E", "S", "W")


class LayoutError(ValueError):
    pass


def wall_line(box):
    """The wall cells of a box [x0, y0, x1, y1] given as wall lines."""
    x0, y0, x1, y1 = box
    return {(x, y) for x in range(x0, x1 + 1) for y in (y0, y1)} | {(x, y) for y in range(y0, y1 + 1) for x in (x0, x1)}


def part_cells(p):
    if "x" in p:
        return {(p["x"], y) for y in range(p["from"], p["to"] + 1)}
    return {(x, p["y"]) for x in range(p["from"], p["to"] + 1)}


def straight(walls, c):
    """'EW' or 'NS' when the wall cell runs straight through (a window or door may go there), else None."""
    x, y = c
    ew = (x - 1, y) in walls and (x + 1, y) in walls and (x, y - 1) not in walls and (x, y + 1) not in walls
    ns = (x, y - 1) in walls and (x, y + 1) in walls and (x - 1, y) not in walls and (x + 1, y) not in walls
    return "EW" if ew else "NS" if ns else None


def windows_on(walls, run, avoid, every=3, phase=None):
    """Windows along a straight run of outer wall cells: every `every` cells, centred on the run, never next to
    a door or on a junction."""
    if not run:
        return []
    n = len(run)
    start = (n % every) // 2 + every // 2 if phase is None else phase
    out = []
    for i in range(start, n, every):
        c = run[i]
        if straight(walls, c) and not any(abs(c[0] - a[0]) + abs(c[1] - a[1]) <= 1 for a in avoid):
            out.append(c)
    return out


def outer_runs(W, H):
    """Outer wall cells by side, corners excluded, in order along the side."""
    return {"S": [(x, H) for x in range(1, W)], "N": [(x, 0) for x in range(1, W)],
            "W": [(0, y) for y in range(1, H)], "E": [(W, y) for y in range(1, H)]}


def materials(spec):
    wall = parts.WALLS[spec.get("walls", "plaster")]
    roof = spec.get("roof", {})
    found = parts.FOUNDATIONS[spec.get("foundation", "stone")]
    mats = {"wall": wall, "floor": parts.FLOORS[spec.get("floor", "boards")],
            "roof": parts.ROOFS.get(roof.get("material", "tile")) or parts.FLOORS[roof["material"]], "stairs": parts.STAIRS[spec.get("stairs", "wood")],
            "steps": found or wall, "door": spec.get("door", "wood")}
    if found:
        mats["foundation"] = found
    if mats["door"] not in parts.DOOR_KINDS[wall]:
        mats["door"] = parts.DOOR_KINDS[wall][0]
    return mats


def roof_of(spec, W, H):
    r = spec.get("roof", {})
    style = r.get("style", "gable")
    if style == "gable":
        ridge = "x" if W >= H else "y"
        if (ridge == "x" and H % 2) or (ridge == "y" and W % 2):
            raise LayoutError(f"a gable roof over {W}x{H} needs an even {'depth' if ridge == 'x' else 'width'}")
        return {"style": "gable", "ridge": ridge, "material": parts.ROOFS[r.get("material", "tile")]}
    if style == "flat":
        # a flat roof is a floor laid over the top storey, inside a parapet
        m = r.get("material", "flagstone")
        return {"style": "flat", "material": parts.FLOORS.get(m) or parts.ROOFS[m]}
    return {"style": style, "material": parts.ROOFS[r.get("material", "tile")]}


# --------------------------------------------------------------------------------------------------- tavern
# UO art draws pieces for north and west walls and stairs whose risers face south or east, so where a hearth and
# a stair go in the south-facing layout depends on the facing it will be turned to:
#   facing  hearth wall  stairwell wall  stair rises     (all south-frame sides)
SIDE_PLAN = {"S": ("W", "E", "N"), "W": ("W", "E", "S"), "N": ("E", "W", "S"), "E": ("E", "W", "N")}


def tavern(spec):
    """Two storeys. Ground: one common room with a double front door, the hearth on a gable (side) wall at the
    back, the bar in a back corner, tables over the floor. A straight stair in a walled stairwell bay along the
    other side wall. Upper: one straight corridor from the stair arrival with four rooms, two either side.

    Default 18 x 12 facing south (stair rising north in a bay along the east wall):
        upper: rooms y1..3 north (x1..8, x10..17), corridor y5, rooms y7..11 south (x1..7, x9..15),
               stairwell x17 y6..11 walled off by a partition at x16
        ground: common room x1..17 y1..11; stair x17 from y10 rising north, arriving at y5 upstairs
    """
    W, H = spec.get("size", [18, 12])
    if spec.get("storeys", 2) != 2:
        raise LayoutError("the tavern program builds two storeys")
    if W < 14 or H < 12 or H % 2:
        raise LayoutError(f"a tavern needs at least 14 x 12 with an even depth (got {W}x{H})")
    facing = spec.get("facing", "S")
    hearth_side, bay_side, rise = SIDE_PLAN[facing]
    mats = materials(spec)
    bay_x = W - 1 if bay_side == "E" else 1
    part_x = bay_x - 1 if bay_side == "E" else bay_x + 1      # upstairs partition walling the stairwell
    if rise == "N":
        cy = H - 7                                             # corridor row = arrival row
        holes = list(range(cy + 1, cy + 6))
        foot = (bay_x, cy + 6)
        stair = {"at": [bay_x, cy + 5], "rise": "N"}
        n_lo, n_hi, s_lo, s_hi = 1, cy - 2, cy + 2, H - 1       # room bands
        part_n, part_s = cy - 1, cy + 1
        bay_rows = (cy + 1, H)
    else:
        cy = 7
        holes = list(range(cy - 5, cy))
        foot = (bay_x, cy - 6)
        stair = {"at": [bay_x, cy - 5], "rise": "S"}
        n_lo, n_hi, s_lo, s_hi = 1, cy - 2, cy + 2, H - 1
        part_n, part_s = cy - 1, cy + 1
        bay_rows = (0, cy - 1)
    porch = spec.get("entrance", "gable") == "gable"
    D = 3 if porch else 0                                      # depth of the gabled entrance wing
    wx0, wx1 = W // 2 - 3, W // 2 + 3                          # its walls (an even width: the ridge runs north-south)
    door_cells = [(W // 2 - 1, H + D), (W // 2, H + D)]         # a double front door
    # windows: one set of x positions for the front and back walls, used on both storeys
    left = list(range(2, W // 2 - 2, 3))
    xs = sorted(set(left + [W - x for x in left]))
    g_walls = wall_line((0, 0, W, H))
    g_open = [{"kind": "door", "at": list(c)} for c in door_cells]
    hearth_rows = (2, 3)
    hx = 1 if hearth_side == "W" else W - 1
    g_win = [(x, H) for x in xs if all(abs(x - d[0]) > 1 for d in door_cells) and not (porch and wx0 - 1 <= x <= wx1 + 1)]
    if porch:
        g_walls = wall_line((0, 0, W, H)) | wall_line((wx0, H, wx1, H + D))
        g_walls -= {(x, H) for x in range(wx0 + 1, wx1)}
    g_win += [(x, 0) for x in xs]
    side_x = {"W": 0, "E": W}
    for side in ("W", "E"):
        x = side_x[side]
        for y in range(2, H - 1, 3):
            if side == hearth_side and y <= hearth_rows[1] + 1:
                continue
            if side == bay_side and min(holes + [foot[1]]) - 1 <= y <= max(holes + [foot[1]]) + 1:
                continue
            g_win.append((x, y))
    g_win = [c for c in g_win if straight(g_walls, c)]
    g_open += [{"kind": "window", "at": list(c), "set": "large"} for c in g_win]
    ground = {"openings": g_open, "stairs": [stair],
              "floor": parts.FLOORS[spec.get("ground_floor", spec.get("floor", "boards"))]}
    # upper storey
    ux0, ux1 = (1, W - 1)
    parts_up = [{"y": part_n, "from": 0, "to": W}, {"y": part_s, "from": 0, "to": W},
                {"x": part_x, "from": bay_rows[0] if rise == "N" else 0, "to": bay_rows[1] if rise == "N" else part_n}]
    if rise == "N":
        parts_up[2] = {"x": part_x, "from": part_s, "to": H}
    else:
        parts_up[2] = {"x": part_x, "from": 0, "to": part_n}
    rooms = [{"name": "common", "type": "common", "storey": 0, "box": [1, 1, W - 1, H - 1]}]
    u_open = []
    # the band beside the stairwell is narrower; split each band into two rooms
    bands = [("n", n_lo, n_hi, part_n), ("s", s_lo, s_hi, part_s)]
    for tag, y0, y1, py in bands:
        stair_band = (rise == "N" and tag == "s") or (rise == "S" and tag == "n")
        if stair_band:
            bx0, bx1 = (1, part_x - 1) if bay_side == "E" else (part_x + 1, W - 1)
        else:
            bx0, bx1 = 1, W - 1
        mid = (bx0 + bx1 + 1) // 2
        parts_up.append({"x": mid, "from": min(py, y0 - 1 if tag == "s" else y1 + 1),
                         "to": max(py, y0 - 1 if tag == "s" else y1 + 1)})
        parts_up[-1] = {"x": mid, "from": 0, "to": py} if tag == "n" else {"x": mid, "from": py, "to": H}
        for k, (rx0, rx1) in enumerate(((bx0, mid - 1), (mid + 1, bx1))):
            rooms.append({"name": f"room_{tag}{k + 1}", "type": "bedroom", "storey": 1, "box": [rx0, y0, rx1, y1]})
            u_open.append({"kind": "door", "at": [(rx0 + rx1) // 2 + (1 if k == 0 else 0), py]})
    rooms.append({"name": "corridor", "type": "hall", "storey": 1, "box": [1, cy, W - 1, cy]})
    u_walls = wall_line((0, 0, W, H))
    for p in parts_up:
        u_walls |= part_cells(p)
    u_win = [(x, y) for x in xs for y in (0, H) if not (porch and y == H and wx0 - 1 <= x <= wx1 + 1)]
    for side in ("W", "E"):
        x = side_x[side]
        for y in list(range(n_lo, n_hi + 1)) + list(range(s_lo, s_hi + 1)):
            if y in (2, H - 2) and not (side == hearth_side and y in hearth_rows):
                u_win.append((x, y))
    u_win = [c for c in u_win if straight(u_walls, c) and list(c) not in [o["at"] for o in u_open]]
    u_open += [{"kind": "window", "at": list(c)} for c in u_win]
    upper = {"openings": u_open, "partitions": parts_up, "floor": mats["floor"], "floor_holes": [list(foot)]}
    rects = [{"box": [0, 0, W, H], "storeys": 2, "roof": roof_of(spec, W, H)}]
    if porch:
        rects.append({"box": [wx0, H, wx1, H + D], "storeys": 1,
                      "roof": {"style": "gable", "ridge": "y", "material": parts.ROOFS[spec.get("roof", {}).get("material", "tile")]}})
        rooms.append({"name": "entrance", "type": "hall", "storey": 0, "box": [wx0 + 1, H, wx1 - 1, H + D - 1]})
    desc = {"format": 1, "name": spec.get("name", "tavern"),
            "rects": rects,
            "materials": mats, "storeys": [ground, upper], "floor_z": 7, "storey_height": 20, "wall_height": 19}
    marks = {"front": {"door": list(door_cells[0]), "doors": [list(c) for c in door_cells], "side": "S"},
             "hearth": {"room": "common", "side": hearth_side, "cells": [[hx, hearth_rows[0]], [hx, hearth_rows[1]]]},
             "bar_room": "common", "bar_corners": ["N" + bay_side, "S" + bay_side, "N" + hearth_side],
             "gable_windows": True}
    return {"W": W, "H": H + D, "desc": desc, "rooms": rooms, "marks": marks}


# --------------------------------------------------------------------------------------------------- L house
def house_l(spec):
    """Two-storey main block with a one-storey wing on the front corner (lower, so the roofs do not seam), and a
    fenced yard in the L's inner corner in front of the door, where the camera sees it.

    Default 14 x 8 main block facing south, wing x8..14 y8..14:
        ground: kitchen x1..13 y1..7 (hearth on a side wall, stair along the other), store room in the wing
                through a door in the partition at y8
        upper:  landing along the stair's arrival row, two bedrooms beside it
        yard:   x0..8 y8..14 fenced on the south and west lines, a gate in line with the front door, a vegetable
                patch, a woodpile and a water barrel against the wing
    """
    W, H = spec.get("size", [14, 8])
    D = spec.get("wing_depth", 6)
    if W < 12 or H != 8 or W % 2:
        raise LayoutError(f"the L house needs an even width of at least 12 and a depth of 8 (got {W}x{H})")
    facing = spec.get("facing", "S")
    hearth_side, bay_side, rise = SIDE_PLAN[facing]
    mats = materials(spec)
    ww = 6                                                     # wing width (even: its ridge runs north-south)
    wx0 = W - ww
    bay_x = W - 1 if bay_side == "E" else 1
    part_x = bay_x - 1 if bay_side == "E" else bay_x + 1
    if rise == "N":
        cy = 1
        stair = {"at": [bay_x, 6], "rise": "N"}
        foot = (bay_x, 7)
        part_y, band = 2, (3, H - 1)
        bay_part = {"x": part_x, "from": part_y, "to": H}
    else:
        cy = H - 1
        stair = {"at": [bay_x, 2], "rise": "S"}
        foot = (bay_x, 1)
        part_y, band = H - 2, (1, H - 3)
        bay_part = {"x": part_x, "from": 0, "to": part_y}
    door = (3, H)
    inner = (wx0 + 2, H)                                       # kitchen -> store room
    hearth_rows = (3, 4)
    hx = 1 if hearth_side == "W" else W - 1
    # ground
    g_walls = wall_line((0, 0, W, H)) | wall_line((wx0, H, W, H + D))
    g_open = [{"kind": "door", "at": list(door)}, {"kind": "door", "at": list(inner)}]
    g_win = [(1, H), (6, H)] if wx0 > 6 else [(1, H)]
    g_win += [(x, 0) for x in range(2, W - 1, 3)]
    g_win += [(wx0, H + D // 2), (W - ww // 2, H + D), (W, H + D // 2)]
    for side, x in (("W", 0), ("E", W)):
        for y in (2, 5):
            if side == hearth_side and y in (2, 3, 4, 5):
                continue
            if side == bay_side:
                continue
            g_win.append((x, y))
    g_win = [c for c in g_win if straight(g_walls, c) and c != door]
    g_open += [{"kind": "window", "at": list(c), "set": "large"} for c in g_win]
    ground = {"openings": g_open, "stairs": [stair], "partitions": [{"y": H, "from": wx0, "to": W}],
              "floor": parts.FLOORS[spec.get("ground_floor", spec.get("floor", "boards"))]}
    # upper: a landing along the arrival row, two bedrooms beside it
    parts_up = [{"y": part_y, "from": 0, "to": W}, bay_part]
    rx0, rx1 = (1, part_x - 1) if bay_side == "E" else (part_x + 1, W - 1)
    mid = (rx0 + rx1 + 1) // 2
    parts_up.append({"x": mid, "from": part_y, "to": H} if rise == "N" else {"x": mid, "from": 0, "to": part_y})
    rooms = [{"name": "kitchen", "type": "kitchen", "storey": 0, "box": [1, 1, W - 1, H - 1]},
             {"name": "store", "type": "store", "storey": 0, "box": [wx0 + 1, H + 1, W - 1, H + D - 1]},
             {"name": "landing", "type": "hall", "storey": 1, "box": [1, cy, W - 1, cy]}]
    u_open = []
    for k, (a, b) in enumerate(((rx0, mid - 1), (mid + 1, rx1))):
        rooms.append({"name": f"bedroom_{k + 1}", "type": "bedroom", "storey": 1, "box": [a, band[0], b, band[1]]})
        u_open.append({"kind": "door", "at": [(a + b) // 2, part_y]})
    u_walls = wall_line((0, 0, W, H))
    for p in parts_up:
        u_walls |= part_cells(p)
    # no upper front window over the wing: its roof rises across that part of the wall
    u_win = [(x, y) for x in range(2, W - 1, 3) for y in (0, H) if not (y == H and x >= wx0 - 1)]
    for side, x in (("W", 0), ("E", W)):
        if side != hearth_side and side != bay_side:
            u_win += [(x, band[0] + 1)]
    u_win = [c for c in u_win if straight(u_walls, c) and list(c) not in [o["at"] for o in u_open]]
    u_open += [{"kind": "window", "at": list(c)} for c in u_win]
    upper = {"openings": u_open, "partitions": parts_up, "floor": mats["floor"], "floor_holes": [list(foot)]}
    roof_mat = parts.ROOFS[spec.get("roof", {}).get("material", "tile")]
    rects = [{"box": [0, 0, W, H], "storeys": 2, "roof": roof_of(spec, W, H)},
             {"box": [wx0, H, W, H + D], "storeys": 1, "roof": {"style": "gable", "ridge": "y", "material": roof_mat}}]
    desc = {"format": 1, "name": spec.get("name", "house_l"), "rects": rects, "materials": mats,
            "storeys": [ground, upper], "floor_z": 7, "storey_height": 20, "wall_height": 19}
    Y = H + D
    yard = {"fence": [[[0, H], [0, Y]], [[0, Y], [wx0, Y]]], "gate": [door[0], Y],
            "inside": [1, H + 1, wx0 - 1, Y - 1], "path": [[door[0], y] for y in range(H + 1, Y)],
            "garden": [1, H + 2, 2, Y - 2], "woodpile": [[wx0 - 1, Y - 2], [wx0 - 1, Y - 1]],
            "barrel": [wx0 - 1, H + 1], "material": spec.get("yard", {}).get("fence", "wood")}
    marks = {"front": {"door": list(door), "doors": [list(door)], "side": "S"},
             "hearth": {"room": "kitchen", "side": hearth_side, "cells": [[hx, hearth_rows[0]], [hx, hearth_rows[1]]]},
             "gable_windows": True, "yard": yard if spec.get("yard", True) else None}
    return {"W": W, "H": Y, "desc": desc, "rooms": rooms, "marks": marks}


def house_u(spec):
    """U-shaped manor or inn: a two-storey back block across the full width and two one-storey wings reaching
    forward from its ends, round a courtyard that opens to the street through a fence and a gate. The front door
    is in the back block's front wall, on the court (the wings' roofs stand lower, so no roof seams).

    Default 24 wide, back block 8 deep, wings 6 wide and 6 deep (24 x 14 overall):
        ground: one hall across the back block (hearth on a side wall, stair in a walled bay at the other end), a
                workroom in each wing through a door in the block's front wall
        upper:  landing along the stair's arrival row, bedrooms beside it
        court:  x6..18 y9..14, fenced on the south line, a gate in line with the front door, a vegetable patch,
                woodpile and barrel against the wings
    """
    W, H = spec.get("size", [24, 8])
    ww = spec.get("wing_width", 6)
    D = spec.get("wing_depth", 6)
    if W < 20 or W % 2 or ww % 2 or D % 2 or not 4 <= ww <= 8 or not 4 <= D <= 10:
        raise LayoutError(f"the U house needs an even width of at least 20, even wings 4..8 wide and 4..10 deep (got {W}, {ww}x{D})")
    H = 8
    facing = spec.get("facing", "S")
    hearth_side, bay_side, rise = SIDE_PLAN[facing]
    mats = materials(spec)
    mid = W // 2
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
    door = (mid, H)
    wing_doors = [(ww // 2, H), (W - ww // 2, H)]
    hx = 1 if hearth_side == "W" else W - 1
    wings = [[0, H, ww, H + D], [W - ww, H, W, H + D]]
    g_walls = wall_line((0, 0, W, H)) | wall_line(tuple(wings[0])) | wall_line(tuple(wings[1]))
    g_open = [{"kind": "door", "at": list(door)}] + [{"kind": "door", "at": list(c)} for c in wing_doors]
    g_win = [(x, 0) for x in range(2, W - 1, 3)] + [(x, H) for x in (4, W - 4) if abs(x - mid) > 2 and x not in (ww // 2, W - ww // 2)]
    for wx0, wx1 in ((0, ww), (W - ww, W)):
        g_win += [(wx0 if wx0 == 0 else wx1, H + D // 2), (wx1 if wx0 == 0 else wx0, H + D // 2), ((wx0 + wx1) // 2, H + D)]
    for side, x in (("W", 0), ("E", W)):
        if side != hearth_side and side != bay_side:
            g_win += [(x, 2), (x, 5)]
    g_win = [c for c in g_win if straight(g_walls, c) and c != door and c not in wing_doors
             and not (c[1] == H and c[0] == part_x)]
    g_open += [{"kind": "window", "at": list(c), "set": "large"} for c in g_win]
    ground = {"openings": g_open, "stairs": [stair], "partitions": [{"y": H, "from": 0, "to": ww}, {"y": H, "from": W - ww, "to": W}],
              "floor": parts.FLOORS[spec.get("ground_floor", spec.get("floor", "boards"))]}
    parts_up = [{"y": part_y, "from": 0, "to": W}, bay_part]
    rx0, rx1 = (1, part_x - 1) if bay_side == "E" else (part_x + 1, W - 1)
    nbed = 3 if rx1 - rx0 >= 15 else 2
    cuts = [rx0 + (rx1 - rx0 + 1) * k // nbed for k in range(nbed + 1)]
    rooms = [{"name": "hall", "type": "kitchen", "storey": 0, "box": [1, 1, W - 1, H - 1]},
             {"name": "workroom_w", "type": "store", "storey": 0, "box": [1, H + 1, ww - 1, H + D - 1]},
             {"name": "workroom_e", "type": "workshop", "storey": 0, "box": [W - ww + 1, H + 1, W - 1, H + D - 1]},
             {"name": "landing", "type": "hall", "storey": 1, "box": [1, cy, W - 1, cy]}]
    u_open = []
    for k in range(nbed):
        a, b = cuts[k] + (1 if k else 0), cuts[k + 1] - 1
        if k:
            parts_up.append({"x": cuts[k], "from": part_y, "to": H} if rise == "N" else {"x": cuts[k], "from": 0, "to": part_y})
        rooms.append({"name": f"bedroom_{k + 1}", "type": "bedroom", "storey": 1, "box": [a, band[0], b, band[1]]})
        u_open.append({"kind": "door", "at": [(a + b) // 2, part_y]})
    u_walls = wall_line((0, 0, W, H))
    for q in parts_up:
        u_walls |= part_cells(q)
    u_win = [(x, y) for x in range(2, W - 1, 3) for y in (0, H)]
    for side, x in (("W", 0), ("E", W)):
        if side != hearth_side and side != bay_side:
            u_win += [(x, band[0] + 1)]
    u_win = [c for c in u_win if straight(u_walls, c) and list(c) not in [o["at"] for o in u_open]]
    u_open += [{"kind": "window", "at": list(c)} for c in u_win]
    upper = {"openings": u_open, "partitions": parts_up, "floor": mats["floor"], "floor_holes": [list(foot)]}
    roof_mat = parts.ROOFS[spec.get("roof", {}).get("material", "tile")]
    rects = [{"box": [0, 0, W, H], "storeys": 2, "roof": roof_of(spec, W, H)}] + \
            [{"box": list(b), "storeys": 1, "roof": {"style": "gable", "ridge": "y", "material": roof_mat}} for b in wings]
    desc = {"format": 1, "name": spec.get("name", "house_u"), "rects": rects, "materials": mats,
            "storeys": [ground, upper], "floor_z": 7, "storey_height": 20, "wall_height": 19}
    Y = H + D
    yard = {"fence": [[[ww, Y], [W - ww, Y]]], "gate": [mid, Y],
            "inside": [ww + 1, H + 1, W - ww - 1, Y - 1], "path": [[mid, y] for y in range(H + 1, Y)],
            "garden": [ww + 2, Y - 3, mid - 3, Y - 1] if mid - 3 - (ww + 2) >= 3 else None,
            "woodpile": [[W - ww - 1, H + 2], [W - ww - 1, H + 3]], "barrel": [ww + 1, H + 1],
            "material": spec.get("yard", {}).get("fence", "wood")}
    if not yard["garden"]:
        del yard["garden"]
    marks = {"front": {"door": list(door), "doors": [list(door)], "side": "S"},
             "hearth": {"room": "hall", "side": hearth_side, "cells": [[hx, 3], [hx, 4]]},
             "gable_windows": True, "yard": yard if spec.get("yard", True) else None}
    return {"W": W, "H": Y, "desc": desc, "rooms": rooms, "marks": marks}


def courtyard(spec):
    """Courtyard house or caravanserai: four one-storey ranges round a closed court, a carriage arch through the
    front range (open at both ends, its two cells wide) and a street door beside it. Every range is a hip-roofed
    block; the court is dirt with a well-side barrel and a garden bed.

    Default 24 x 20: ranges 6 deep, court x6..18 y6..14. Rooms: a hall in the front range (street door), a kitchen
    in the back range, a store and a bedroom range on the sides.
    """
    W, H = spec.get("size", [24, 20])
    R = spec.get("range_depth", 6)
    if W < 20 or H < 18 or W % 2 or H % 2 or R % 2 or not 6 <= R <= 8:
        raise LayoutError(f"a courtyard house needs an even size of at least 20 x 18 and even ranges 6..8 deep (got {W}x{H}, {R})")
    facing = spec.get("facing", "S")
    hearth_side, _, _ = SIDE_PLAN[facing]
    mats = materials(spec)
    mid = W // 2
    arch = [mid - 1, mid]
    front = [0, H - R, W, H]
    back = [0, 0, W, R]
    west = [0, R, R, H - R]
    east = [W - R, R, W, H - R]
    boxes = [back, west, east, front]
    walls = set()
    for b in boxes:
        walls |= wall_line(tuple(b))
    street_door = (3, H)
    # the arch: a passage through the front range, walled either side, open as door cells at both ends
    f_parts = [{"x": arch[0] - 1, "from": H - R, "to": H}, {"x": arch[1] + 1, "from": H - R, "to": H}]
    g_open = [{"kind": "door", "at": list(street_door)}]
    g_open += [{"kind": "door", "at": [x, H]} for x in arch] + [{"kind": "door", "at": [x, H - R]} for x in arch]
    g_open += [{"kind": "door", "at": [arch[0] - 1, H - 3]}, {"kind": "door", "at": [arch[1] + 1, H - 3]}]   # hall and store off the arch
    # every range opens to the court through a door, and the back range to the sides through the corners' shared walls
    court_doors = [(R // 2, H - R), (W - R // 2, H - R), (R // 2, R), (W - R // 2, R), (mid - 3, R), (mid + 3, R)]
    g_open += [{"kind": "door", "at": list(c)} for c in court_doors]
    all_walls = walls | set().union(*[part_cells(q) for q in f_parts])
    win = [(x, 0) for x in range(2, W - 1, 3)] + [(0, y) for y in range(2, H - 1, 3)] + [(W, y) for y in range(2, H - 1, 3)]
    win += [(x, H) for x in range(7, W - 6, 3) if x not in (3, *arch)]
    ex = {tuple(o["at"]) for o in g_open}
    win = [c for c in win if straight(all_walls, c) and c not in ex and not (c[1] == H and arch[0] - 2 <= c[0] <= arch[1] + 2)
           and not (c[1] == H and c[0] == street_door[0])]
    g_open += [{"kind": "window", "at": list(c), "set": "large"} for c in win]
    f_parts += [{"y": R, "from": 0, "to": R}, {"y": R, "from": W - R, "to": W},
                {"y": H - R, "from": 0, "to": R}, {"y": H - R, "from": W - R, "to": W}]
    storey = {"openings": g_open, "partitions": f_parts, "stairs": [],
              "floor": parts.FLOORS[spec.get("ground_floor", "flagstone")]}
    hip = {"style": "hip", "material": parts.ROOFS[spec.get("roof", {}).get("material", "tile")]}
    rects = [{"box": list(b), "storeys": 1, "roof": dict(hip)} for b in boxes]
    rooms = [{"name": "hall", "type": "parlour", "storey": 0, "box": [1, H - R + 1, arch[0] - 2, H - 1]},
             {"name": "gatehouse_room", "type": "store", "storey": 0, "box": [arch[1] + 2, H - R + 1, W - 1, H - 1]},
             {"name": "kitchen", "type": "kitchen", "storey": 0, "box": [1, 1, W - 1, R - 1]},
             {"name": "bedrooms_w", "type": "bedroom", "storey": 0, "box": [1, R + 1, R - 1, H - R - 1]},
             {"name": "bedrooms_e", "type": "workshop", "storey": 0, "box": [W - R + 1, R + 1, W - 1, H - R - 1]}]
    desc = {"format": 1, "name": spec.get("name", "courtyard"), "rects": rects, "materials": mats,
            "storeys": [storey], "floor_z": 7, "storey_height": 20, "wall_height": 19}
    cx0, cy0, cx1, cy1 = R + 1, R + 1, W - R - 1, H - R - 1
    yard = {"fence": [], "gate": [-99, -99], "inside": [cx0, cy0, cx1, cy1], "ground": "dirt",
            "path": [[mid, y] for y in range(cy0, cy1 + 1)] + [[mid - 1, y] for y in range(cy0, cy1 + 1)],
            "garden": [cx0 + 1, cy0 + 1, cx0 + 4, cy1 - 1], "woodpile": [], "barrel": [cx1 - 1, cy0],
            "material": spec.get("yard", {}).get("fence", "wood")}
    marks = {"front": {"door": list(street_door), "doors": [list(street_door)], "side": "S"},
             "hearth": {"room": "kitchen", "side": hearth_side, "cells": [[1 if hearth_side == "W" else W - 1, 2], [1 if hearth_side == "W" else W - 1, 3]]},
             "open_bay": [[x, H] for x in arch] + [[x, H - R] for x in arch],
             "passage": [[x, y] for x in arch for y in range(H - R, H + 3)], "gable_windows": False,
             "yard": yard if spec.get("yard", True) else None}
    return {"W": W, "H": H, "desc": desc, "rooms": rooms, "marks": marks}


# --------------------------------------------------------------------------------------------------- civic
def mirror_x(lay_desc, rooms, marks, W):
    """Mirror a layout left-right (x -> W - x): the stairwell bay goes to the west side. Lines and cells map alike."""
    def pt(c):
        return [W - c[0], c[1]]

    def box(b):
        return [W - b[2], b[1], W - b[0], b[3]]
    for r in lay_desc["rects"]:
        r["box"] = box(r["box"])
    for p in lay_desc.get("porches", []):
        p["box"] = box(p["box"])
        if "at" in p.get("entry", {}):
            p["entry"]["at"] = pt(p["entry"]["at"])
    for st in lay_desc["storeys"]:
        for o in st.get("openings", []):
            o["at"] = pt(o["at"])
        for q in st.get("partitions", []):
            if "x" in q:
                q["x"] = W - q["x"]
            else:
                q["from"], q["to"] = W - q["to"], W - q["from"]
        for s in st.get("stairs", []):
            s["at"] = pt(s["at"])
        st["floor_holes"] = [pt(c) for c in st.get("floor_holes", [])]
    for r in rooms:
        r["box"] = box(r["box"])

    def walk(v, key=None):
        if isinstance(v, dict):
            return {k: (x if k in ("side", "guest_side", "material", "props", "room") else walk(x, k))
                    for k, x in v.items()}
        if isinstance(v, list) and len(v) == 4 and key in ("inside", "garden", "box") and all(isinstance(a, int) for a in v):
            return box(v)
        if isinstance(v, list) and len(v) == 2 and all(isinstance(a, int) for a in v):
            return pt(v)
        if isinstance(v, list):
            return [walk(x, key) for x in v]
        return v
    return walk(marks)


def stair_pair(W, H, rise, storeys, cols=None):
    """Stacked straight flights in a two-column bay on the east side (canonical frame): flight n climbs from
    storey n in column W-1-(n % 2), so each flight's foot is beside the hole of the one below. Returns
    (stairs per storey, floor holes per storey, the corridor row, the bay rows)."""
    out_st, holes = [[] for _ in range(storeys)], [[] for _ in range(storeys)]
    if rise == "N":
        cy = H - 7
        at_y, foot_y, rows = cy + 5, cy + 6, (cy + 1, H - 1)
    else:
        cy = 7
        at_y, foot_y, rows = cy - 5, cy - 6, (1, cy - 1)
    # two columns serve two flights; from three flights on, the foot of a flight would be boxed in between
    # the hole of the one below and the wall, so the flights turn over three columns
    cols = cols or (2 if storeys <= 3 else 3)
    for n in range(storeys - 1):
        x = W - 1 - (n % cols)
        out_st[n].append({"at": [x, at_y], "rise": rise})
        holes[n + 1].append([x, foot_y])
    return out_st, holes, cy, rows, foot_y


def translate(desc, rooms, marks, dx):
    """Shift a layout east by dx (an attached tower drawn at negative x comes back on the grid)."""
    def pt(c):
        return [c[0] + dx, c[1]]

    def box(b):
        return [b[0] + dx, b[1], b[2] + dx, b[3]]
    for r in desc["rects"]:
        r["box"] = box(r["box"])
    for p in desc.get("porches", []):
        p["box"] = box(p["box"])
        if "at" in p.get("entry", {}):
            p["entry"]["at"] = pt(p["entry"]["at"])
    for st in desc["storeys"]:
        for o in st.get("openings", []):
            o["at"] = pt(o["at"])
        for q in st.get("partitions", []):
            if "x" in q:
                q["x"] += dx
            else:
                q["from"], q["to"] = q["from"] + dx, q["to"] + dx
        for s_ in st.get("stairs", []):
            s_["at"] = pt(s_["at"])
        st["floor_holes"] = [pt(c) for c in st.get("floor_holes", [])]
    for r in rooms:
        r["box"] = box(r["box"])

    def walk(v, key=None):
        if isinstance(v, dict):
            return {k: (x if k in ("side", "guest_side", "material", "props", "room") else walk(x, k)) for k, x in v.items()}
        if isinstance(v, list) and len(v) == 4 and key in ("inside", "garden", "box") and all(isinstance(a, int) for a in v):
            return box(v)
        if isinstance(v, list) and len(v) == 2 and all(isinstance(a, int) for a in v):
            return pt(v)
        if isinstance(v, list):
            return [walk(x, key) for x in v]
        return v
    return walk(marks)


def civic(spec, cfg):
    """A civic or guild set piece: a main block of 2 to 4 storeys with a double door centred on its front, three
    rooms across the back and one big room before them on the ground floor, rooms off one straight corridor
    upstairs, stairs as stacked flights in a walled two-column bay on one side; optionally a columned portico with
    a balcony, a tower attached on the far side (one storey taller, its own stair to the top), and a walled yard
    on the bay side with a gate on the front line. Written for bay east / tower west, mirrored for the facings
    whose stairs must rise the other way.

    cfg: back [(name, type) x3], hall type, upper [type per storey], counter (bool), metal_back (index or None),
         portico (bool), tower {size, extra, rooms, roof}, yard {depth, wall, props, garden}.
    """
    cfg = {k: v for k, v in cfg.items() if k not in spec.get("without", ())}      # a tight town plot: no yard, tower or portico
    W, H = spec.get("size", cfg.get("size", [24, 16]))
    n_st = spec.get("storeys", cfg.get("storeys", 3))
    if W < 20 or H < 16 or W % 2 or H % 2 or not 2 <= n_st <= 4:
        raise LayoutError(f"a civic building needs an even size of at least 20 x 16 and 2 to 4 storeys (got {W}x{H}, {n_st})")
    facing = spec.get("facing", "S")
    _, bay_side, rise = SIDE_PLAN[facing]
    mats = materials(spec)
    # two flights turn in a two-column bay; three (4 storeys) need three columns or a foot is boxed in
    cols = 2 if n_st <= 3 else 3
    stairs, holes, cy, bay_rows, foot_y = stair_pair(W, H, rise, n_st, cols=cols)
    bw = W - 1 - cols                                   # the upper storeys' bay partition
    mid = W // 2
    doors = [(mid - 1, H), (mid, H)]
    a3, b3 = W // 3, 2 * W // 3
    tower = cfg.get("tower")
    T = tower["size"] if tower else 0
    t_st = n_st + tower.get("extra", 1) if tower else n_st
    tdoor_y = stair_pair(0, T, rise, t_st)[4] if tower else 0      # the tower flight's foot row: its door row
    # ground
    g_parts = [{"y": 5, "from": 0, "to": W if rise == "N" else W - 2}, {"x": a3, "from": 0, "to": 5},
               {"x": b3, "from": 0, "to": 5}]
    if rise == "N":
        g_parts.append({"x": W - 2, "from": bay_rows[0] - 1, "to": H})
    else:
        g_parts.append({"x": W - 2, "from": 0, "to": bay_rows[1] + 1})
    g_open = [{"kind": "door", "at": list(c)} for c in doors]
    back_boxes = [[1, 1, a3 - 1, 4], [a3 + 1, 1, b3 - 1, 4], [b3 + 1, 1, W - 1 if rise == "N" else W - 3, 4]]
    for bx in back_boxes:
        g_open.append({"kind": "door", "at": [(bx[0] + bx[2]) // 2, 5]})
    g_open.append({"kind": "door", "at": [W - 2, foot_y]})
    if tower:
        g_parts.append({"x": 0, "from": 0, "to": T})
        g_open.append({"kind": "door", "at": [0, 6]})
    g_walls = wall_line((0, 0, W, H))
    for q in g_parts:
        g_walls |= part_cells(q)
    xs = list(range(2, W - 1, 3))
    g_win = [(x, H) for x in xs if abs(x - mid) > 2] + [(x, 0) for x in xs]
    g_win += [(W, y) for y in range(7, H - 1, 3)] + ([] if tower else [(0, y) for y in range(7, H - 1, 3)])
    g_win = [c for c in g_win if straight(g_walls, c) and not (c[0] >= W - 2 and bay_rows[0] - 1 <= c[1] <= bay_rows[1] + 1)]
    g_open += [{"kind": "window", "at": list(c), "set": "large"} for c in g_win]
    storeys = [{"openings": g_open, "partitions": g_parts, "stairs": list(stairs[0]),
                "floor": parts.FLOORS[spec.get("ground_floor", "flagstone")]}]
    rooms = [{"name": "hall", "type": cfg["hall"], "storey": 0, "box": [1, 6, W - 1, H - 1]}]
    for (name, typ), bx in zip(cfg["back"], back_boxes):
        rooms.append({"name": name, "type": typ, "storey": 0, "box": bx})
    # upper storeys of the main block
    nb, sb, pn, ps = (1, cy - 2), (cy + 2, H - 1), cy - 1, cy + 1
    bay_band = sb if rise == "N" else nb
    m2 = bw // 2
    upper = cfg.get("upper", ["office"])
    for n in range(1, n_st):
        typ = upper[min(n - 1, len(upper) - 1)]
        # a storey's rooms: one type, or a list cycled room by room (a dormitory floor with an armoury and an office)
        mix = typ if isinstance(typ, list) else [typ]
        typ = mix[0]
        r_i = 0
        u_parts = [{"y": pn, "from": 0, "to": W if rise == "N" else bw},
                   {"y": ps, "from": 0, "to": bw if rise == "N" else W}]
        u_open = []
        for tag, (y0, y1), py in (("n", nb, pn), ("s", sb, ps)):
            if (y0, y1) == bay_band:
                u_parts.append({"x": bw, "from": py if tag == "s" else 0, "to": H if tag == "s" else py})
                cuts = [(1, m2 - 1), (m2 + 1, bw - 1)]
                if n < n_st - 1:
                    u_open.append({"kind": "door", "at": [bw, foot_y]})
            else:
                cuts = [(1, a3 - 1), (a3 + 1, b3 - 1), (b3 + 1, W - 1)]
            for k, (a, b) in enumerate(cuts):
                if k:
                    u_parts.append({"x": a - 1, "from": 0 if tag == "n" else py, "to": py if tag == "n" else H})
                rt = mix[r_i % len(mix)]
                r_i += 1
                rooms.append({"name": f"{rt}_{n}{tag}{k + 1}", "type": rt, "storey": n, "box": [a, y0, b, y1]})
                u_open.append({"kind": "door", "at": [(a + b) // 2, py]})
        rooms.append({"name": f"corridor_{n}", "type": "hall", "storey": n, "box": [1, cy, W - 1, cy]})
        if n == 1 and cfg.get("portico"):
            u_open.append({"kind": "door", "at": [mid + 1, H]})
        if tower:
            u_parts.append({"x": 0, "from": 0, "to": T})
            u_open.append({"kind": "door", "at": [0, tdoor_y]})
        u_walls = wall_line((0, 0, W, H))
        for q in u_parts:
            u_walls |= part_cells(q)
        u_win = [(x, y) for x in xs for y in (0, H)] + [(W, y) for y in range(2, H - 1, 3)] + \
                ([(0, y) for y in range(2, H - 1, 3) if y > T] if tower else [(0, y) for y in range(2, H - 1, 3)])
        u_win = [c for c in u_win if straight(u_walls, c) and list(c) not in [o["at"] for o in u_open]
                 and not (c[0] == W and bay_rows[0] - 1 <= c[1] <= bay_rows[1] + 1)]
        u_open += [{"kind": "window", "at": list(c)} for c in u_win]
        storeys.append({"openings": u_open, "partitions": u_parts, "stairs": list(stairs[n]), "floor_holes": holes[n],
                        "floor": mats["floor"]})
    roof = spec.get("roof", cfg.get("roof", {"style": "hip", "material": "slate"}))
    rects = [{"box": [0, 0, W, H], "storeys": n_st, "roof": roof_of({**spec, "roof": roof}, W, H)}]
    if roof.get("style") == "flat" and roof.get("parapet", True):
        rects[0]["roof"].update({"parapet": mats["wall"], "parapet_height": 6})
        if not tower:
            rects[0]["roof"]["access"] = False      # no stair to this roof (a tower's top-room door is the way up)
    # the tower: on the far side from the stair bay, its own flights in its two columns beside the main block
    if tower:
        tst, tholes, tcy, _, tfoot = stair_pair(0, T, rise, t_st)    # columns -1 and -2
        rects.append({"box": [-T, 0, 0, T], "storeys": t_st,
                      "roof": roof_of({"roof": tower.get("roof", {"style": "hip", "material": "slate"})}, T, T)})
        if tower.get("roof", {}).get("style") == "flat":
            rects[-1]["roof"].update({"parapet": mats["wall"], "parapet_height": 6})   # crenellated with the main roof
            if t_st > n_st:
                rects[-1]["roof"]["access"] = False     # the turret's lid stands a storey over the walkable main roof
        troom = tower.get("rooms", "library")
        while len(storeys) < t_st:
            storeys.append({"openings": [], "partitions": [], "stairs": [], "floor_holes": [], "floor": mats["floor"]})
        for n in range(t_st):
            st = storeys[n]
            if n >= n_st - 1 and n < t_st - 1:
                k = n - (n_st - 1)
                fl = tst[k] if k < len(tst) else []
                x = -1 - (k % 2)
                st["stairs"] = st.get("stairs", []) + [{"at": [x, tst[0][0]["at"][1]], "rise": rise}]
                storeys[n + 1].setdefault("floor_holes", [])
                storeys[n + 1]["floor_holes"] = storeys[n + 1]["floor_holes"] + [[x, tfoot]]
            t_typ = troom[min(n, len(troom) - 1)] if isinstance(troom, list) else troom
            rooms.append({"name": f"tower_{n}", "type": t_typ, "storey": n, "box": [-T + 1, 1, -1, T - 1]})
            tw = [(-T, y) for y in range(2, T - 1, 3)] + [(x, T) for x in range(-T + 2, -1, 3)]
            st["openings"] = st["openings"] + [{"kind": "window", "at": list(c)} for c in tw]
        # roof access: a tower that stands a storey above a flat main roof gets a door from its top room onto that
        # roof (the parapet is cut for it), so the battlements are reachable on foot (without it no stair reached that roof)
        if roof.get("style") == "flat" and t_st > n_st and spec.get("roof_access", cfg.get("roof_access", True)):
            storeys[n_st]["openings"] = storeys[n_st].get("openings", []) + [{"kind": "door", "at": [0, 1 if rise == "N" else T - 1]}]
    porches = []
    if cfg.get("portico"):
        px0, px1 = mid - 5, mid + 5
        porches.append({"box": [px0, H, px1, H + 3], "entry": {"side": "S", "at": [mid, H + 3]},
                        "floor": storeys[0]["floor"], "balcony": {"rail": mats["wall"], "rail_height": 5}})
    desc = {"format": 1, "name": spec.get("name", cfg.get("name", "civic")), "rects": rects, "materials": mats,
            "storeys": storeys, "floor_z": 7, "storey_height": 20, "wall_height": 19}
    if porches:
        desc["porches"] = porches
    marks = {"front": {"door": list(doors[0]), "doors": [list(c) for c in doors], "side": "S"},
             "gable_windows": roof.get("style", "hip") == "gable", "battlements": bool(roof.get("battlements"))}
    if cfg.get("counter"):
        marks["counter"] = {"room": "hall", "cells": [[x, 9] for x in range(4, W - 4)], "guest_side": "S"}
    if cfg.get("metal_back") is not None:
        bx = back_boxes[cfg["metal_back"]]
        marks["metal_doors"] = [[(bx[0] + bx[2]) // 2, 5]]
    if porches:
        px0, px1 = mid - 5, mid + 5
        marks["colonnade"] = [[x, H + 3] for x in range(px0, px1 + 1, 2)] + [[px0, H + 1], [px1, H + 1]]
    yd = cfg.get("yard")
    Wt = W
    if yd:
        D = yd.get("depth", 8)
        gate = [W + D // 2, H]
        marks["yard"] = {"fence": [[[W, 0], [W + D, 0]], [[W + D, 0], [W + D, H]], [[W, H], [W + D, H]]],
                         "gate": gate, "inside": [W + 1, 1, W + D - 1, H - 1], "ground": yd.get("ground"),
                         "path": [[gate[0], y] for y in range(H - 2, H)], "material": yd.get("wall", "stone"),
                         "props": yd.get("props", [])}
        if yd.get("garden"):
            marks["yard"]["garden"] = [W + 2, 2, W + D - 2, H - 4]
        Wt = W + D
    if bay_side == "W":
        marks = mirror_x(desc, rooms, marks, Wt)
        if tower:
            marks = translate(desc, rooms, marks, -(Wt - W))     # back on the grid: mirrored tower sits past W
    if tower and bay_side != "W":
        marks = translate(desc, rooms, marks, T)
    return {"W": Wt + T, "H": H + (3 if porches else 0), "desc": desc, "rooms": rooms, "marks": marks}


GUILDS = {
    "bank": {"name": "grand_bank", "back": [("manager", "office"), ("strongroom", "strongroom"), ("records", "office")],
             "hall": "bank_hall", "upper": [["office", "library", "office", "strongroom", "office"], ["office", "strongroom", "office", "library"]], "counter": True, "metal_back": 1, "portico": True},
    "guild_warriors": {"name": "warriors_guild", "storeys": 2,
                       "back": [("armoury", "armoury"), ("guildmaster", "office"), ("stores", "store")],
                       "hall": "guild_hall", "upper": [["dormitory", "armoury", "dormitory", "office", "dormitory", "store"]],
                       "yard": {"depth": 10, "wall": "stone", "props": [["dummy", 4], ["butte", 2], ["barrel", 2]]}},
    "guild_mages": {"name": "mages_guild", "storeys": 2,
                    "back": [("library", "library"), ("archmage", "office"), ("reagents", "lab")],
                    "hall": "library", "upper": [["lab", "library", "bedroom", "lab", "office"]],
                    "tower": {"size": 8, "extra": 2, "rooms": ["lab", "library", "lab", "throne_room"],
                              "roof": {"style": "hip", "material": "slate"}}},
    "guild_healers": {"name": "healers_guild", "storeys": 2,
                      "back": [("apothecary", "lab"), ("surgeon", "office"), ("linen", "store")],
                      "hall": "ward", "upper": [["ward", "office", "ward", "bedroom", "lab"]],
                      "yard": {"depth": 10, "wall": "wood", "garden": True, "props": [["barrel", 1]]}},
    "guild_bards": {"name": "bards_guild", "storeys": 2,
                    "back": [("green_room", "office"), ("instruments", "store"), ("scores", "library")],
                    "hall": "stage_hall", "upper": [["bedroom", "library", "store", "bedroom", "office"]], "portico": True},
    "guild_rangers": {"name": "rangers_guild", "storeys": 2,
                      "back": [("fletcher", "workshop"), ("warden", "office"), ("stores", "store")],
                      "hall": "lodge", "upper": [["dormitory", "workshop", "dormitory", "office", "store"]],
                      "yard": {"depth": 12, "wall": "wood", "props": [["butte", 4], ["hay", 2]]}},
    "guild_crafters": {"name": "crafters_guild", "storeys": 2,
                       "back": [("smithy", "smithy"), ("master", "office"), ("timber", "store")],
                       "hall": "workshop", "upper": [["workshop", "store", "office", "workshop", "bedroom"]],
                       "yard": {"depth": 10, "wall": "stone", "props": [["anvil_free", 2], ["barrel", 2], ["hay", 1]]}},
    "guild_merchants": {"name": "merchants_guild", "storeys": 3,
                        "back": [("vault", "strongroom"), ("factor", "office"), ("ledgers", "library")],
                        "hall": "exchange", "upper": [["office", "library", "office", "strongroom", "office"], ["office", "bedroom", "library"]], "counter": True, "metal_back": 0, "portico": True},
    "customs_house": {"name": "customs_house", "storeys": 2,
                      "back": [("tally", "office"), ("bonded", "stores"), ("seizures", "strongroom")],
                      "hall": "exchange", "upper": [["office", "chartroom", "office", "stores"]], "counter": True,
                      "metal_back": 0},
    "harbourmaster": {"name": "harbourmaster", "storeys": 2,
                      "back": [("charts", "chartroom"), ("harbourmaster", "office"), ("customs_store", "warehouse")],
                      "hall": "exchange", "upper": ["chartroom", "bedroom"], "counter": True, "metal_back": 2,
                      "tower": {"size": 8, "extra": 1, "rooms": ["chartroom", "office", "throne_room"],
                                "roof": {"style": "hip", "material": "shingle"}}},
    "warehouse": {"name": "dock_warehouse", "storeys": 2,
                  "back": [("tally", "office"), ("bonded", "warehouse"), ("cooper", "workshop")],
                  "hall": "warehouse", "upper": ["warehouse"],
                  "yard": {"depth": 8, "wall": "wood", "props": [["crate", 4], ["barrel", 4], ["rope", 1]]}},
    "chapel": {"name": "chapel", "storeys": 2,
               "back": [("vestry", "vestry"), ("chaplain", "office"), ("alms", "store")],
               "hall": "nave", "upper": ["store"],
               "tower": {"size": 8, "extra": 2, "rooms": ["vestry", "bedroom", "library", "store"],
                         "roof": {"style": "hip", "material": "slate"}}},
    "cathedral": {"name": "cathedral", "storeys": 2,
                  "back": [("vestry", "vestry"), ("chaplain", "office"), ("alms", "store")],
                  "hall": "nave", "upper": ["store"],
                  "tower": {"size": 8, "extra": 1, "rooms": ["vestry", "bedroom", "library", "store"],
                            "roof": {"style": "hip", "material": "slate"}}},
    "inn": {"name": "inn", "storeys": 3,
            "back": [("kitchen", "pantry"), ("innkeeper", "office"), ("cellar", "store")],
            "hall": "taproom", "upper": [["bedroom", "bedroom", "bedroom", "store", "bedroom"],
                                         ["bedroom", "bedroom", "office", "bedroom", "bedroom"]],
            "yard": {"depth": 10, "wall": "wood", "ground": "dirt", "props": [["hay", 2], ["trough", 1], ["barrel", 2]]}},
    "keep": {"name": "keep", "storeys": 3,
             "back": [("guardroom", "armoury"), ("captain", "office"), ("stores", "store")],
             "hall": "throne_room", "upper": [["dormitory", "armoury", "dormitory", "office"],
                                              ["library", "bedroom", "office", "store"]],
             "tower": {"size": 8, "extra": 1, "rooms": ["armoury", "store", "office", "landing"],
                       "roof": {"style": "flat", "material": "flagstone"}},
             "yard": {"depth": 10, "wall": "stone", "ground": "dirt", "props": [["dummy", 2], ["butte", 1], ["barrel", 2]]}},
    "guild_thieves": {"name": "thieves_guild", "storeys": 2,
                      "back": [("fence", "cellar"), ("den", "cellar"), ("stash", "store")],
                      "hall": "common", "upper": [["bedroom", "store", "office", "bedroom", "cellar"]]},
}


def bank(spec):
    return civic(spec, GUILDS["bank"])


def _civic_program(kind):
    return lambda spec: civic(spec, GUILDS[kind])


# --------------------------------------------------------------------------------------------------- blacksmith
def smithy(spec):
    """A blacksmith: one storey under a gable. The shop on the west (a door with the sign beside it, a counter,
    arms on the walls), the forge on the east behind a partition, its front left open as a wide bay (door cells
    with no doors) so the forge, anvils and quench trough are seen from the street; a chimney over the forge.

    Default 16 x 10 facing south: shop x1..8, forge x10..15, open bay x11..14 on the front line.
    """
    W, H = spec.get("size", [16, 10])
    if W < 14 or H < 8 or H % 2:
        raise LayoutError(f"a smithy needs at least 14 x 8 with an even depth (got {W}x{H})")
    mats = materials(spec)
    px = W // 2 + 1
    door = (px // 2, H)
    bay = [(x, H) for x in range(px + 2, W - 1)]
    parts_ = [{"x": px, "from": 0, "to": H}]
    walls = wall_line((0, 0, W, H)) | part_cells(parts_[0])
    opens = [{"kind": "door", "at": list(door)}, {"kind": "door", "at": [px, H // 2]}]
    opens += [{"kind": "door", "at": list(c)} for c in bay]
    win = [(2, H), (px - 2, H), (2, 0), (px - 2, 0), (0, H // 2), (W, H // 2)]
    win = [c for c in win if straight(walls, c) and c != door]
    opens += [{"kind": "window", "at": list(c)} for c in win]
    ground = {"openings": opens, "partitions": parts_,
              "floor": parts.FLOORS[spec.get("ground_floor", "cobble")]}
    rooms = [{"name": "shop", "type": "smith_shop", "storey": 0, "box": [1, 1, px - 1, H - 1]},
             {"name": "forge", "type": "smithy", "storey": 0, "box": [px + 1, 1, W - 1, H - 1]}]
    desc = {"format": 1, "name": spec.get("name", "smithy"),
            "rects": [{"box": [0, 0, W, H], "storeys": 1, "roof": roof_of(spec, W, H)}],
            "materials": mats, "storeys": [ground], "floor_z": 7, "storey_height": 20, "wall_height": 19}
    marks = {"front": {"door": list(door), "doors": [list(door)], "side": "S"},
             "open_bay": [list(c) for c in bay], "forge_chimney": "forge", "gable_windows": False,
             "counter": {"room": "shop", "cells": [[x, H // 2] for x in range(2, px - 2)], "guest_side": "S"}}
    return {"W": W, "H": H, "desc": desc, "rooms": rooms, "marks": marks}


# --------------------------------------------------------------------------------------------------- gatehouse
def gatehouse(spec):
    """A gatehouse: two square towers flanking a gate passage that runs clean through the building, a guard
    floor over the passage between them, flat roofs behind crenellated parapets, the towers a storey higher.
    The passage is open at both ends (door cells with no doors hung); the guardrooms open off it; the street
    door is in the west tower's front. Stairs: flights stacked in the east tower (ground to its top) and one
    flight in the west tower from the guard floor to its top. Written with the bay east, mirrored for the
    facings whose stairs must rise the other way.

    Default 22 x 12 facing south: towers x0..6 and x16..22, passage x10..12.
    """
    W, H = spec.get("size", [22, 12])
    n_st = spec.get("storeys", 2)
    T = spec.get("tower_width", 6)
    if W < 2 * T + 8 or H < 12 or H % 2 or n_st < 2:
        raise LayoutError(f"a gatehouse needs at least {2 * T + 8} x 12 with an even depth and 2 storeys (got {W}x{H})")
    facing = spec.get("facing", "S")
    _, bay_side, rise = SIDE_PLAN[facing]
    mats = materials(spec)
    t_st = n_st + spec.get("tower_extra", 1)
    stairs, holes, cy, bay_rows, foot_y = stair_pair(W, H, rise, t_st)
    xa, xb, mid = T, W - T, W // 2
    lane = [mid - 1, mid, mid + 1]
    # the west tower's flights: from the guard floor up, in its two columns by the passage wall
    w_st, w_holes = [[] for _ in range(t_st)], [[] for _ in range(t_st)]
    for n in range(1, t_st - 1):
        x = xa - 1 - ((n - 1) % 2)
        w_st[n].append({"at": [x, stairs[0][0]["at"][1]], "rise": rise})
        w_holes[n + 1].append([x, foot_y])
    gate = mats["wall"]
    storeys, rooms = [], []
    door_y = H // 2 if not (bay_rows[0] - 1 <= H // 2 <= bay_rows[1] + 1) else (bay_rows[0] - 2 if rise == "N" else bay_rows[1] + 2)
    door_y = max(2, min(H - 2, door_y))
    for n in range(t_st):
        parts_, opens = [], []
        if n < n_st:
            parts_ += [{"x": xa, "from": 0, "to": H}, {"x": xb, "from": 0, "to": H}]
            opens += [{"kind": "door", "at": [xa, door_y]}, {"kind": "door", "at": [xb, door_y]}]
        if n == 0:
            opens += [{"kind": "door", "at": [x, H]} for x in lane] + [{"kind": "door", "at": [x, 0]} for x in lane]
            opens.append({"kind": "door", "at": [T // 2, H]})
        # arrow slits up the towers, windows on the guard floor
        win = [(0, y) for y in range(2, H - 1, 3)] + [(W, y) for y in range(2, H - 1, 3)
                                                     if not bay_rows[0] - 1 <= y <= bay_rows[1] + 1]
        win += [(T // 2 + (2 if n == 0 else 0), H), (T // 2, 0), (W - T // 2, H), (W - T // 2, 0)]
        if 0 < n < n_st:
            win += [(x, y) for x in (xa + 2, xb - 2) for y in (0, H)]
        opens += [{"kind": "window", "at": list(c)} for c in win if c[0] != T // 2 or n or c[1] != H]
        st = {"openings": opens, "partitions": parts_, "stairs": stairs[n] + w_st[n],
              "floor_holes": holes[n] + w_holes[n], "floor": mats["floor"]}
        if n == 0:
            st["floor"] = parts.FLOORS[spec.get("ground_floor", "cobble")]
        storeys.append(st)
        w_types = ["armoury", "office", "armoury", "store"]
        e_types = ["guild_hall", "store", "store", "store"]
        rooms.append({"name": f"west_tower_{n}", "type": w_types[min(n, 3)], "storey": n, "box": [1, 1, xa - 1, H - 1]})
        rooms.append({"name": f"east_tower_{n}", "type": e_types[min(n, 3)], "storey": n, "box": [xb + 1, 1, W - 1, H - 1]})
        if n == 0:
            rooms.append({"name": "passage", "type": "passage", "storey": 0, "box": [xa + 1, 1, xb - 1, H - 1]})
        elif n < n_st:
            rooms.append({"name": f"guard_floor_{n}", "type": "dormitory" if n == 1 else "armoury", "storey": n,
                          "box": [xa + 1, 1, xb - 1, H - 1]})
    roof = {"style": "flat", "material": parts.FLOORS[spec.get("roof_floor", "flagstone")], "parapet": gate,
            "parapet_height": 6}
    rects = [{"box": [0, 0, xa, H], "storeys": t_st, "roof": {**roof, "access": False}},
             {"box": [xa, 0, xb, H], "storeys": n_st, "roof": dict(roof)},
             {"box": [xb, 0, W, H], "storeys": t_st, "roof": {**roof, "access": False}}]
    if t_st > n_st and spec.get("roof_access", True):
        # roof access: each tower's top room opens through its wall onto the guard floor's roof between them, on the
        # row where its flight arrives (the roof walk the parapet's battlements run along)
        storeys[n_st]["openings"] = storeys[n_st].get("openings", []) + [
            {"kind": "door", "at": [xa, cy]}, {"kind": "door", "at": [xb, cy]}]
    desc = {"format": 1, "name": spec.get("name", "gatehouse"), "rects": rects, "materials": mats,
            "storeys": storeys, "floor_z": 7, "storey_height": 20, "wall_height": 19}
    marks = {"front": {"door": [T // 2, H], "doors": [[T // 2, H]], "side": "S"},
             "open_bay": [[x, H] for x in lane] + [[x, 0] for x in lane], "gable_windows": False,
             "battlements": True, "no_front_props": True,
             "passage": [[x, y] for x in lane for y in range(-3, H + 4)],
             "road": [[x, y] for x in range(mid - 2, mid + 3) for y in list(range(-4, 0)) + list(range(H + 1, H + 5))]
                     + [[x, y] for x in lane for y in range(1, H)],
             "gate_lights": [[mid - 2, H + 1], [mid + 2, H + 1], [mid - 2, -1], [mid + 2, -1]]}
    if bay_side == "W":
        marks = mirror_x(desc, rooms, marks, W)
    return {"W": W, "H": H, "desc": desc, "rooms": rooms, "marks": marks}


# --------------------------------------------------------------------------------------------------- open halls
OPEN_HALLS = {
    "stables": {"size": [24, 12], "end": ("tack", "store", 6), "hall": "stable", "bay_every": 8, "back_bays": False,
                "yard": {"depth": 12, "wall": "wood", "ground": "dirt", "props": [["hay", 3], ["trough", 2], ["barrel", 1]]},
                "apron": False},
    "market_hall": {"size": [28, 12], "end": ("weights", "office", 6), "hall": "market", "bay_every": 5,
                    "back_bays": False, "yard": None, "apron": True},
    "market_arcade": {"size": [24, 12], "end": ("weights", "office", 5), "hall": "market", "bay_every": 4,
                      "back_bays": True, "yard": None, "apron": True},
}


def open_hall(spec, cfg):
    """A long single-storey hall under one gable, open to the street through wide bays (door cells with no
    doors hung): a market hall or a stable. A closed room at the west end has the street door and the sign;
    the hall has high windows on the back wall; a stable has bays through the back as well and a fenced
    paddock on dirt beyond its east gable; a market has a dirt apron along its front."""
    cfg = {k: v for k, v in cfg.items() if k not in spec.get("without", ())}
    W, H = spec.get("size", cfg["size"])
    if W < 18 or H < 10 or H % 2:
        raise LayoutError(f"an open hall needs at least 18 x 10 with an even depth (got {W}x{H})")
    mats = materials(spec)
    name, typ, E = cfg["end"]
    door = (E // 2, H)
    bays = []
    step = cfg.get("bay_every", 6)
    c = E + 3
    while c + 2 <= W - 2:
        bays += [(c - 1, H), (c, H), (c + 1, H)]
        c += step
    back = [(x, 0) for (x, _) in bays] if cfg.get("back_bays") else []
    parts_ = [{"x": E, "from": 0, "to": H}]
    walls = wall_line((0, 0, W, H)) | part_cells(parts_[0])
    opens = [{"kind": "door", "at": list(door)}, {"kind": "door", "at": [E, H // 2]}]
    opens += [{"kind": "door", "at": list(c)} for c in bays + back]
    taken = set(bays + back) | {door}
    win = [(x, 0) for x in range(E + 2, W - 1, 3)] + [(2, 0), (E - 2, 0), (0, H // 2), (W, H // 2)]
    win = [c for c in win if straight(walls, c) and c not in taken and all((c[0] + d, c[1]) not in taken for d in (-1, 1))]
    opens += [{"kind": "window", "at": list(c)} for c in win]
    ground = {"openings": opens, "partitions": parts_, "floor": parts.FLOORS[spec.get("ground_floor", "cobble")]}
    rooms = [{"name": name, "type": typ, "storey": 0, "box": [1, 1, E - 1, H - 1]},
             {"name": "hall", "type": cfg["hall"], "storey": 0, "box": [E + 1, 1, W - 1, H - 1]}]
    desc = {"format": 1, "name": spec.get("name", cfg.get("name", "hall")),
            "rects": [{"box": [0, 0, W, H], "storeys": 1, "roof": roof_of(spec, W, H)}],
            "materials": mats, "storeys": [ground], "floor_z": 7, "storey_height": 20, "wall_height": 19}
    marks = {"front": {"door": list(door), "doors": [list(door)], "side": "S"},
             "open_bay": [list(c) for c in bays + back], "gable_windows": False,
             "passage": [[x, y] for (x, _) in bays for y in range(H, H + 3)] +
                        [[x, y] for (x, _) in back for y in range(-2, 1)]}
    if cfg.get("apron"):
        marks["apron"] = [[x, y] for x in range(-1, W + 2) for y in range(H + 1, H + 4)]
    Wt = W
    yd = cfg.get("yard")
    if yd:
        D = yd.get("depth", 8)
        gate = [W + D // 2, H]
        marks["yard"] = {"fence": [[[W, 0], [W + D, 0]], [[W + D, 0], [W + D, H]], [[W, H], [W + D, H]]],
                         "gate": gate, "inside": [W + 1, 1, W + D - 1, H - 1], "ground": yd.get("ground"),
                         "path": [[gate[0], y] for y in range(H - 2, H)], "material": yd.get("wall", "wood"),
                         "props": yd.get("props", [])}
        Wt = W + D
    return {"W": Wt, "H": H, "desc": desc, "rooms": rooms, "marks": marks}


# ------------------------------------------------------------------------------------------------ market stalls
STALL_GOODS = parts.STALL_GOODS


def stall(spec):
    """A covered market stall: corner posts and a back wall (stock walls), open bays on the other three sides (door
    cells with no doors hung), a canvas (`tent`) or tiled roof, and a counter across the front with the stall's
    wares on it (spec `goods`: produce, cloth, fish, bread, pottery), stock behind. One storey."""
    W, H = spec.get("size", [6, 4])
    if W < 4 or H < 4 or W % 2:
        raise LayoutError(f"a stall needs at least 4 x 4, an even width (got {W}x{H})")
    goods = spec.get("goods", "produce")
    if goods not in STALL_GOODS:
        raise LayoutError(f"unknown stall goods '{goods}' (one of {sorted(STALL_GOODS)})")
    mats = materials({**spec, "roof": {"material": "tile", **spec.get("roof", {})}})
    door = (W // 2, H)
    # spec `open_sides` (south-frame "W", "E"; default both): a stall in a row is walled where it meets the next
    sides = spec.get("open_sides", ["W", "E"])
    bays = [(x, H) for x in range(1, W)] + ([(0, y) for y in range(1, H)] if "W" in sides else []) + \
        ([(W, y) for y in range(1, H)] if "E" in sides else [])
    opens = [{"kind": "door", "at": list(c)} for c in bays]
    ground = {"openings": opens, "partitions": [], "floor": parts.FLOORS[spec.get("ground_floor", "cobble")]}
    roof = spec.get("roof", {"style": "gable", "material": "tent"})
    desc = {"format": 1, "name": spec.get("name", f"{goods}_stall"),
            "rects": [{"box": [0, 0, W, H], "storeys": 1, "roof": roof_of({**spec, "roof": roof}, W, H)}],
            "materials": mats, "storeys": [ground], "floor_z": 7, "storey_height": 20, "wall_height": 19}
    rooms = [{"name": "stall", "type": f"stall_{goods}", "storey": 0, "box": [1, 1, W - 1, H - 1]}]
    marks = {"front": {"door": list(door), "doors": [list(door)], "side": "S", "open": True},
             "open_bay": [list(c) for c in bays],
             "gable_windows": False,
             # one row in from the open front (the cells along a bay are kept clear as its doorway)
             "counter": {"room": "stall", "cells": [[x, H - 2] for x in range(1, W) if x != door[0]], "guest_side": "S",
                         "goods": STALL_GOODS[goods]}}
    return {"W": W, "H": H, "desc": desc, "rooms": rooms, "marks": marks}


# --------------------------------------------------------------------------------------------------- skyline
def clock_tower(spec):
    """A clock tower: a slim square tower of 4 to 6 storeys under a pyramid roof. A plain door on the front,
    stairs turning over three columns along the east wall, one room a storey, the top storey a clock room with
    an open stage of windows on every face. Written with the stairs east, mirrored for the other facings.

    No large clock-face art exists, so the clock is shown inside: clocks, clock frames and parts, a bell."""
    W, H = spec.get("size", [10, 10])
    n_st = spec.get("storeys", 5)
    if W < 9 or H < 10 or W % 2 or H % 2 or not 3 <= n_st <= 5:
        raise LayoutError(f"a clock tower needs at least 9 x 10, even, and 3 to 5 storeys (got {W}x{H}, {n_st})")
    if 7 + 20 * n_st + 3 * (min(W, H) // 2) > 127:          # the pyramid's tip must stay under UO's z limit
        raise LayoutError(f"a {n_st}-storey tower {W}x{H} would rise above z 127: fewer storeys or a narrower tower")
    facing = spec.get("facing", "S")
    _, bay_side, rise = SIDE_PLAN[facing]
    mats = materials(spec)
    stairs, holes, cy, bay_rows, foot_y = stair_pair(W, H, rise, n_st, cols=3)
    mid = W // 2 - 1
    storeys, rooms = [], []
    for n in range(n_st):
        top = n == n_st - 1
        opens = [{"kind": "door", "at": [mid, H]}] if n == 0 else []
        if top:
            win = [(x, y) for x in range(1, W) for y in (0, H) if x % 2 == 0] + \
                  [(x, y) for y in range(1, H) for x in (0, W) if y % 2 == 0]
        else:
            # two windows a face, either side of the middle (the middle of the front is the door line); the east
            # pair lights the stair that climbs along that wall (without them the face was a blank silo)
            xs, ys = (W // 2 - 2, W // 2 + 2), (H // 2 - 2, H // 2 + 2)
            win = [(x, y) for x in xs for y in (0, H)] + [(x, y) for y in ys for x in (0, W)]
        opens += [{"kind": "window", "at": list(c), **({"set": "large"} if top else {})}
                  for c in win if list(c) != [mid, H]]
        st = {"openings": opens, "partitions": [], "stairs": stairs[n], "floor_holes": holes[n],
              "floor": mats["floor"] if n else parts.FLOORS[spec.get("ground_floor", "flagstone")]}
        storeys.append(st)
        middle = spec.get("rooms", ["store", "bedroom", "library", "office", "store"])
        typ = spec.get("top_room", "clock_room") if top else \
            (spec.get("ground_room", "parlour") if n == 0 else middle[(n - 1) % len(middle)])
        rooms.append({"name": f"storey_{n}", "type": typ, "storey": n, "box": [1, 1, W - 4, H - 1]})
    roof = spec.get("roof", {"style": "hip", "material": "slate"})
    desc = {"format": 1, "name": spec.get("name", "clock_tower"),
            "rects": [{"box": [0, 0, W, H], "storeys": n_st, "roof": roof_of({**spec, "roof": roof}, W, H)}],
            "materials": mats, "storeys": storeys, "floor_z": 7, "storey_height": 20, "wall_height": 19}
    marks = {"front": {"door": [mid, H], "doors": [[mid, H]], "side": "S"}, "gable_windows": False}
    if bay_side == "W":
        marks = mirror_x(desc, rooms, marks, W)
    return {"W": W, "H": H, "desc": desc, "rooms": rooms, "marks": marks}


def townhouse(spec):
    """A tall merchant's townhouse on a narrow plot: 3 or 4 storeys under a gable whose end faces the street.
    The ground floor is a shop behind a glazed front (display cases, a counter across it, the sign by the door)
    with a store behind; above, a parlour to the street and a bedroom behind on each floor, the attic storey a
    store; stairs turning over three columns in a walled bay along the east wall. Optional corner turrets
    (spec `turrets`: corners of the front, "SW"/"SE") rise a storey above the eaves under pyramid roofs.
    Written with the bay east, mirrored for the other facings."""
    W, H = spec.get("size", [12, 14])
    n_st = spec.get("storeys", 4)
    # 3 to 4: a fifth storey's flight would come back to the bay door's column (three-column turn)
    if W < 11 or H < 12 or W % 2 or H % 2 or not 3 <= n_st <= 4:
        raise LayoutError(f"a townhouse needs at least 11 x 12, even, and 3 to 4 storeys (got {W}x{H}, {n_st})")
    facing = spec.get("facing", "S")
    _, bay_side, rise = SIDE_PLAN[facing]
    mats = materials(spec)
    stairs, holes, cy, bay_rows, foot_y = stair_pair(W, H, rise, n_st, cols=3)
    party = party_x(spec, W, bay_side)
    bx = W - 4                                   # the bay's wall
    split = cy + 1 if cy + 1 < foot_y else cy - 1   # front/back wall: never the stair's arrival row
    if rise == "S":
        split = cy + 1
    turrets = spec.get("turrets", [])
    door = (4 if "SW" in turrets else 2, H)
    storeys, rooms = [], []
    for n in range(n_st):
        parts_ = [{"x": bx, "from": 0, "to": H}, {"y": split, "from": 0, "to": bx}]
        opens = [{"kind": "door", "at": [bx, cy]}, {"kind": "door", "at": [bx // 2, split]}]
        if n < n_st - 1:
            opens.append({"kind": "door", "at": [bx, foot_y]})
        if n == 0:
            opens.append({"kind": "door", "at": list(door)})
            win = [(x, H) for x in range(door[0] + 2, bx)] + [(bx // 2, 0)]
            wset = "large"
        else:
            win = [(x, H) for x in range(2, bx, 2)] + [(x, 0) for x in range(2, bx, 3)] + \
                  [(0, y) for y in range(2, H - 1, 3) if y != split] + [(W, y) for y in range(2, H - 1, 3)]
            wset = None
        walls = wall_line((0, 0, W, H))
        for q in parts_:
            walls |= part_cells(q)
        taken = {tuple(o["at"]) for o in opens}
        win = [c for c in win if straight(walls, c) and c not in taken and c[0] not in party]
        for c in win:
            o = {"kind": "window", "at": list(c)}
            if wset:
                o["set"] = wset
            opens.append(o)
        storeys.append({"openings": opens, "partitions": parts_, "stairs": stairs[n], "floor_holes": holes[n],
                        "floor": mats["floor"] if n else parts.FLOORS[spec.get("ground_floor", "boards")]})
        front_t, back_t = (("shop", "store") if n == 0 else
                           ("store", "store") if n == n_st - 1 and n_st > 3 else ("parlour", "bedroom"))
        rooms.append({"name": f"front_{n}", "type": front_t, "storey": n, "box": [1, split + 1, bx - 1, H - 1]})
        rooms.append({"name": f"back_{n}", "type": back_t, "storey": n, "box": [1, 1, bx - 1, split - 1]})
        rooms.append({"name": f"stair_{n}", "type": "landing", "storey": n, "box": [bx + 1, 1, W - 1, H - 1]})
    rects = [{"box": [0, 0, W, H], "storeys": n_st, "roof": roof_of({**spec, "roof": {**spec.get("roof", {}), "style": "gable"}},
                                                                     W, H) | {"ridge": "y"}}]
    for corner in turrets:
        # a corner turret: a square of walls on the front corner away from the stair bay, the house's own
        # storeys inside it, under a pyramid roof or a crenellated flat top
        tx = -2 if corner.endswith("W") else W - 2
        tr = spec.get("turret_roof", "slate")
        # battlements: the turret's walls run a storey on above the eaves, hollow, crenellated at the top
        roof = ({"style": "flat", "material": mats["floor"], "parapet": mats["wall"], "parapet_height": 20, "access": False}   # a sealed lid: no way up
                if tr == "battlements" else roof_of({"roof": {"style": "hip", "material": tr}}, 4, 4))
        rects.append({"box": [tx, H - 2, tx + 4, H + 2], "storeys": n_st, "roof": roof})
    desc = {"format": 1, "name": spec.get("name", "townhouse"), "rects": rects, "materials": mats,
            "storeys": storeys, "floor_z": 7, "storey_height": 20, "wall_height": 19}
    marks = {"front": {"door": list(door), "doors": [list(door)], "side": "S"}, "gable_windows": n_st >= 2,
             "battlements": spec.get("turret_roof") == "battlements",
             "counter": {"room": "front_0", "cells": [[x, split + 3] for x in range(2, bx - 2)], "guest_side": "S"}}
    Wt, Ht = W + (2 if "SE" in turrets else 0), H + (2 if turrets else 0)
    if bay_side == "W":
        marks = mirror_x(desc, rooms, marks, Wt)
        if "SE" in turrets and "SW" not in turrets:
            marks = translate(desc, rooms, marks, -2)
    if "SW" in turrets and not (bay_side == "W" and "SE" not in turrets):
        marks = translate(desc, rooms, marks, 2)
        Wt += 2
    return {"W": Wt, "H": Ht, "desc": desc, "rooms": rooms, "marks": marks}


# --------------------------------------------------------------------------------------------------- shops
TRADES = {
    "baker": ("bakeshop", "bakery", "bakery"),
    "tailor": ("tailor_shop", "tailor_work", "tailor"),
    "alchemist": ("alchemist_shop", "lab", "healer"),
    "provisioner": ("provisioner_shop", "stores", "provisioner"),
    "tinker": ("shop", "tinker_work", "tinker"),
    "bowyer": ("shop", "bowyer_work", "bowyer"),
    "butcher": ("shop", "butchery", "butcher"),
    "jeweler": ("shop", "jeweler_work", "jeweler"),
    "mage": ("mage_shop", "lab", "mage"),
    "armourer": ("armourer_shop", "smithy", "armourer"),
    # a quay warehouse: goods on both floors, a tally office upstairs; no stock sign names a warehouse
    "warehouse": ("warehouse", "stores", None, ("stores", "office")),
}


def party_x(spec, W, bay_side):
    """Program-frame x lines of the side walls shared with a neighbour (spec `party`: south-frame sides "W" (x 0)
    and/or "E" (x W)); a mirrored program (bay west) has them swapped. No windows go in a party wall."""
    xs = {0 if s_ == "W" else W for s_ in spec.get("party", [])}
    return {W - x for x in xs} if bay_side == "W" else xs


def shop(spec):
    """A shop with the family living over it: two storeys under a gable along the street. Ground: the shop to
    the street behind a glazed front (display cases, a counter, the trade's sign by the door) and the trade's
    workroom behind (a baker's ovens with a flue through the roof, a tailor's looms, an alchemist's lab, a
    provisioner's stores); upstairs a parlour to the street and a bedroom behind; one flight in a walled bay
    along the east wall. Spec `trade`: baker, tailor, alchemist or provisioner. Written with the bay east,
    mirrored for the other facings."""
    W, H = spec.get("size", [12, 10])
    trade = spec.get("trade", "provisioner")
    if trade not in TRADES:
        raise LayoutError(f"unknown trade '{trade}' (one of {sorted(TRADES)})")
    if W < 11 or H < 10 or W % 2 or H % 2:
        raise LayoutError(f"a shop needs at least 11 x 10, even (got {W}x{H})")
    n_st = 2
    facing = spec.get("facing", "S")
    _, bay_side, rise = SIDE_PLAN[facing]
    side_door = spec.get("side_door")              # a corner shop: a second street door in a side wall
    mats = materials(spec)
    stairs, holes, cy, bay_rows, foot_y = stair_pair(W, H, rise, n_st)
    party = party_x(spec, W, bay_side)
    bx = W - 3
    split = H // 2
    if split in (cy, foot_y):
        split += 1
    door = (2, H)
    # a warehouse's cargo doors: a pair (a double door) where a shop has one
    cargo = [(door[0] + 1, H)] if spec.get("cargo_doors", trade == "warehouse") else []
    # the side door: into the shop room mid-way along its side wall, or, where that side is the stair bay's, into
    # the bay on a row clear of the flights (the program is mirrored for a bay on the west)
    on_bay = side_door and (side_door == "W") != (bay_side == "E")
    side_at = ((W, bay_rows[0] - 2 if bay_rows[0] - 2 >= 1 else bay_rows[1] + 2) if on_bay
               else (0, split + 1 + (H - split) // 2))
    front_t, back_t = TRADES[trade][:2]
    storeys, rooms = [], []
    for n in range(n_st):
        parts_ = [{"x": bx, "from": 0, "to": H}, {"y": split, "from": 0, "to": bx}]
        opens = [{"kind": "door", "at": [bx // 2, split]}]
        # a wide shop's upper floor: the back room split into a bedroom and an office, a door from the parlour each
        sx = bx // 2 if n and bx >= 13 else None
        if sx:
            parts_.append({"x": sx, "from": 0, "to": split})
            opens = [{"kind": "door", "at": [sx // 2, split]}, {"kind": "door", "at": [(sx + bx) // 2, split]}]
        opens.append({"kind": "door", "at": [bx, foot_y if n == 0 else cy]})
        if n == 0:
            opens.append({"kind": "door", "at": list(door)})
            opens += [{"kind": "door", "at": list(d)} for d in cargo]
            if side_door:
                opens.append({"kind": "door", "at": list(side_at)})
            win = [(x, H) for x in range(door[0] + 2 + len(cargo), bx - 1)] + [(bx // 2, 0), (0, split + 2), (0, 2)] + \
                  [(W, y) for y in range(2, H - 1, 3) if not bay_rows[0] - 1 <= y <= bay_rows[1] + 1]
        else:
            # upper storeys: a window every third cell (every second read as stripes of glass, compared with stock)
            win = [(x, H) for x in range(2, bx, 3)] + [(x, 0) for x in range(2, bx, 3)] + \
                  [(0, y) for y in range(2, H - 1, 3) if y != split] + [(W, y) for y in range(2, H - 1, 3)]
        walls = wall_line((0, 0, W, H))
        for q in parts_:
            walls |= part_cells(q)
        taken = {tuple(o["at"]) for o in opens}
        for c in win:
            if straight(walls, c) and c not in taken and c[0] not in party:
                opens.append({"kind": "window", "at": list(c), **({"set": "large"} if n == 0 and c[1] == H else {})})
        storeys.append({"openings": opens, "partitions": parts_, "stairs": stairs[n], "floor_holes": holes[n],
                        "floor": mats["floor"] if n else parts.FLOORS[spec.get("ground_floor", "boards")]})
        ft, bt = (front_t, back_t) if n == 0 else (TRADES[trade][3] if len(TRADES[trade]) > 3 else ("parlour", "bedroom"))
        rooms.append({"name": f"front_{n}", "type": ft, "storey": n, "box": [1, split + 1, bx - 1, H - 1]})
        if sx:
            rooms.append({"name": f"back_{n}", "type": bt, "storey": n, "box": [1, 1, sx - 1, split - 1]})
            rooms.append({"name": f"study_{n}", "type": "office", "storey": n, "box": [sx + 1, 1, bx - 1, split - 1]})
        else:
            rooms.append({"name": f"back_{n}", "type": bt, "storey": n, "box": [1, 1, bx - 1, split - 1]})
        rooms.append({"name": f"stair_{n}", "type": "landing", "storey": n, "box": [bx + 1, 1, W - 1, H - 1]})
    desc = {"format": 1, "name": spec.get("name", f"{trade}_shop"),
            "rects": [{"box": [0, 0, W, H], "storeys": n_st, "roof": roof_of(spec, W, H)}],
            "materials": mats, "storeys": storeys, "floor_z": 7, "storey_height": 20, "wall_height": 19}
    marks = {"front": {"door": list(door), "doors": [list(door)] + [list(d) for d in cargo], "side": "S"},
             "gable_windows": False,
             "counter": {"room": "front_0", "cells": [[x, split + 2] for x in range(door[0] + 2 + len(cargo), bx - 2)],
                         "guest_side": "S"},
             "keep_clear": [[x, y] for x in (bx - 2, bx - 1) for y in range(split + 1, H)]}
    if trade == "armourer":
        marks.update({"forge_chimney": True, "flue_part": "forge"})
    if trade == "baker":
        # the bake oven: a hearth on the workroom's drawn side wall, its flue through the roof
        hearth_side = SIDE_PLAN[facing][0]
        hx = 1 if (hearth_side == "W") == (bay_side == "E") else bx - 1
        marks["hearth"] = {"room": "back_0", "side": hearth_side, "cells": [[hx, 2], [hx, 3]]}
    if bay_side == "W":
        marks = mirror_x(desc, rooms, marks, W)
    return {"W": W, "H": H, "desc": desc, "rooms": rooms, "marks": marks}


# --------------------------------------------------------------------------------------------------- row houses
def rowhouse(spec):
    """A row house for a dense street: a narrow plot, 2 or 3 storeys, one stair flight per storey in a walled bay
    on the east side, a parlour to the street and a kitchen with its hearth (and chimney) behind on the ground
    floor, bedrooms above. Its face varies by spec so a block of them does not repeat:
      roof.ridge   "x" (gable along the street) or "y" (gable end to the street)
      storeys      2 or 3
      arcade       true: the upper floors run out over an open arcade (posts only) before the front door
      ground_walls another wall family for the ground storey (stone under plaster)
      walls, trim, roof material, windows set, hearth: as for every building
    Written with the bay east, mirrored for the other facings."""
    W, H = spec.get("size", [10, 10])
    n_st = spec.get("storeys", 2)
    if W < 9 or H < 8 or W % 2 or H % 2 or not 2 <= n_st <= 3:
        raise LayoutError(f"a row house needs at least 9 x 8, even, and 2 or 3 storeys (got {W}x{H}, {n_st})")
    facing = spec.get("facing", "S")
    hearth_side, bay_side, rise = SIDE_PLAN[facing]
    mats = materials(spec)
    stairs, holes, cy, bay_rows, foot_y = stair_pair(W, H, rise, n_st)
    party = party_x(spec, W, bay_side)
    A = 2 if spec.get("arcade") else 0
    D = H + A                                         # the house's depth over the arcade
    # a gabled front bay (no arcade): a 4-wide, 2-deep box on the street front, its own gable end-on to the street
    G = None if A or not spec.get("front_gable") else (1, H, 5, H + 2)
    bx = W - 3
    split = H // 2
    if split in (cy, foot_y, cy + 1):
        split = split - 1 if split - 1 not in (cy, foot_y) else split + 2
    door = (3, H + 2) if G else (2, H)
    storeys, rooms = [], []
    for n in range(n_st):
        one = H < 10 and n == 0                       # a cottage: one ground-floor room (3-deep halves read as corridors)
        parts_ = [{"x": bx, "from": 0, "to": H if (n == 0 and A) else D}] + ([] if one else [{"y": split, "from": 0, "to": bx}])
        opens = ([] if one else [{"kind": "door", "at": [bx // 2, split]}]) + \
            [{"kind": "door", "at": [bx, foot_y if n == 0 else cy]}]
        if 0 < n < n_st - 1:
            opens.append({"kind": "door", "at": [bx, foot_y]})        # on to the next flight's foot
        if n == 0:
            opens.append({"kind": "door", "at": list(door)})
            if A:
                parts_.append({"y": H, "from": 0, "to": W})
                opens += [{"kind": "door", "at": [x, D]} for x in range(1, W)]
            win = [(x, H) for x in range(door[0] + 2, bx, 2)] + [(0, 2), (W, 2)]
        else:
            win = [(x, D) for x in range(2, W - 1, 2 if spec.get("roof", {}).get("ridge") == "y" else 3)] + \
                  [(x, 0) for x in range(2, bx, 3)]
            # the side walls too, clear of the back hearth's flue (rows 1-3): an end or freestanding house's
            # gable stood blank above the ground floor (party walls are filtered out below)
            win += [(x, y) for x in (0, W) for y in sorted({D // 2, D - 2}) if y > 3]
        walls = wall_line((0, 0, W, D))
        if G:
            gx0, gy0, gx1, gy1 = G
            walls = (walls - {(x, H) for x in range(gx0 + 1, gx1)}) | wall_line(G)
            win = [c for c in win if not gx0 <= c[0] <= gx1] + [(gx0 + 2 if n else gx0 + 1, gy1)]
            if n == 0:
                win.append((gx1 - 1, gy1))
        for q in parts_:
            walls |= part_cells(q)
        taken = {tuple(o["at"]) for o in opens}
        for c in win:
            if straight(walls, c) and c not in taken and c[0] not in party:
                opens.append({"kind": "window", "at": list(c)})
        storeys.append({"openings": opens, "partitions": parts_, "stairs": stairs[n], "floor_holes": holes[n],
                        "floor": mats["floor"] if n else parts.FLOORS[spec.get("ground_floor", "boards")]})
        ft, bt = ("parlour", "scullery") if n == 0 else ("bedroom", "bedroom" if n == 1 else "store")
        if one:                                       # kitchen and living room in one, the hearth on its back wall
            rooms.append({"name": "back_0", "type": "kitchen", "storey": 0, "box": [1, 1, bx - 1, H - 1]})
            continue
        rooms.append({"name": f"front_{n}", "type": ft, "storey": n, "box": [1, split + 1, bx - 1, (H if n == 0 else D) - 1]})
        rooms.append({"name": f"back_{n}", "type": bt, "storey": n, "box": [1, 1, bx - 1, split - 1]})
    ridge = spec.get("roof", {}).get("ridge", "x")
    roof = roof_of({**spec, "roof": {**spec.get("roof", {}), "style": "gable"}}, W, D)
    roof["ridge"] = ridge
    rects = [{"box": [0, 0, W, D], "storeys": n_st, "roof": roof}]
    if G:
        groof = roof_of({**spec, "roof": {**spec.get("roof", {}), "style": "gable"}}, G[2] - G[0], G[3] - G[1])
        groof["ridge"] = "y"
        rects.append({"box": list(G), "storeys": n_st, "roof": groof})
    desc = {"format": 1, "name": spec.get("name", "row_house"),
            "rects": rects,
            "materials": mats, "storeys": storeys, "floor_z": 7, "storey_height": 20, "wall_height": 19}
    hx = 1 if (hearth_side == "W") == (bay_side == "E") else bx - 1
    marks = {"front": {"door": list(door), "doors": [list(door)], "side": "S"}, "gable_windows": True,
             "hearth": {"room": "back_0", "side": hearth_side, "cells": [[hx, 1], [hx, 2]]}}
    if A:
        marks["open_bay"] = [[x, D] for x in range(1, W)]
        marks["passage"] = [[x, y] for x in range(0, W + 1) for y in range(H + 1, D + 3)]
    if bay_side == "W":
        marks = mirror_x(desc, rooms, marks, W)
    return {"W": W, "H": D, "desc": desc, "rooms": rooms, "marks": marks}


# faces a row house may wear (wall family, trim, ground storey, roof material): `auto_face` picks one per seed
ROW_FACES = [
    {"walls": "plaster", "trim": "timber", "foundation_look": "brick", "roof_material": "tile"},
    {"walls": "plaster", "roof_material": "thatch"},
    {"walls": "plaster", "trim": "timber", "ground_walls": "stone", "roof_material": "slate"},
    {"walls": "plaster", "trim": "timber", "roof_material": "shingle", "arcade": True},
    {"walls": "stone", "roof_material": "shingle"},
    {"walls": "sandstone", "roof_material": "slate"},
    {"walls": "plaster", "ground_walls": "sandstone", "roof_material": "tile", "arcade": True},
    {"walls": "log", "roof_material": "thatch"},
    {"walls": "stone", "roof_material": "slate"},
    {"walls": "plaster", "trim": "timber", "ground_walls": "stone", "roof_material": "thatch"},
    {"walls": "plaster", "trim": "timber", "roof_material": "slate", "front_gable": True},
    {"walls": "stone", "roof_material": "tile", "front_gable": True},
]


def expand_spec(spec):
    """Fill a spec's open choices from its seed (deterministic). `auto_face: true` on a row house picks a face
    (ROW_FACES[face or seed mod 10]), and from the seed a ridge, a storey count and a window set (a cottage under
    10 deep: 2 storeys, ridge x); keys the spec already gives are kept."""
    kind = spec.get("kind")
    if not spec.get("auto_face") or kind not in ("rowhouse", "shop", "townhouse"):
        return spec
    if kind != "rowhouse":
        return _expand_shop(spec)
    import random
    rng = random.Random(f"face:{spec.get('seed', 1)}")
    # the face by index (spec `face`, else the seed): lots seeded in sequence along a street never repeat next door
    face = dict(ROW_FACES[spec.get("face", spec.get("seed", 1)) % len(ROW_FACES)])
    roof_mat = face.pop("roof_material")
    out = dict(face)
    out["storeys"] = rng.choice([2, 2, 3])
    out["roof"] = {"ridge": rng.choice(["x", "y"]), "material": roof_mat}
    if spec.get("size", [10, 10])[1] < 10:            # a cottage (under 10 deep): 2 storeys, ridge along the street;
        out["storeys"] = 2                            # 3 on 8 deep read as a slab, a gable end to the street
        out["roof"]["ridge"] = "x"                    # stood over the neighbours on a shallow row
    out["windows"] = {"set": rng.choice([1, 2, 3])}
    out["stairs"] = {"log": "log", "stone": "stone"}.get(face["walls"], "wood")
    out["ground_floor"] = "cobble" if face.get("arcade") else rng.choice(["boards", "flagstone"])
    out["hearth"], out["apron"] = "stone", True
    out.update({k: v for k, v in spec.items() if k != "roof" or "material" in v})
    if "roof" in spec and "material" not in spec["roof"]:
        out["roof"] = {**out["roof"], **spec["roof"]}
    return out


TRADE_SIGNS = {"baker": "bakery", "tailor": "tailor", "alchemist": "reagents", "provisioner": "provisioner",
               "tinker": "tinker", "bowyer": "bowyer", "butcher": "butcher", "jeweler": "jeweler", "mage": "mage",
               "armourer": "armourer", "warehouse": None}


def _expand_shop(spec):
    """auto_face for a shop or a townhouse: a face without the row-house-only features (arcade, front bay), from
    the seed or `face`; a shop also gets a trade (spec `trade` or from the seed) and its sign."""
    import random
    rng = random.Random(f"face:{spec.get('seed', 1)}")
    faces = [f for f in ROW_FACES if not f.get("arcade") and not f.get("front_gable")]
    face = dict(faces[spec.get("face", spec.get("seed", 1)) % len(faces)])
    out = {"walls": face["walls"], "roof": {"material": face["roof_material"]},
           "windows": {"set": rng.choice([1, 2, 3])}, "hearth": "stone", "apron": True,
           "stairs": {"log": "log", "stone": "stone"}.get(face["walls"], "wood"),
           "ground_floor": rng.choice(["boards", "flagstone"])}
    out.update({k: v for k, v in face.items() if k in ("trim", "ground_walls", "foundation_look")})
    if spec.get("kind") == "shop":
        out["size"] = rng.choice([[12, 10], [12, 12], [14, 10], [14, 12]])
        retail = sorted(t_ for t_ in TRADES if TRADE_SIGNS.get(t_))
        trade = spec.get("trade") or retail[rng.randrange(len(retail))]
        out["trade"] = trade
        if trade == "warehouse":
            out.setdefault("frontage", "cargo")
        if TRADE_SIGNS[trade]:
            out["sign"] = {"kind": TRADE_SIGNS[trade], "post": "metal" if face["walls"] in ("stone", "sandstone") else "wood"}
    else:
        out["storeys"] = rng.choice([3, 4, 4])
        out["sign"] = {"kind": rng.choice(["provisioner", "tailor", "bakery"]), "post": "wood"}
    out.update({k: v for k, v in spec.items() if k != "roof"})
    if "roof" in spec:
        out["roof"] = {**out["roof"], **spec["roof"]}
    return out


PROGRAMS = {"stall": stall, "tavern": tavern, "house_l": house_l, "house_u": house_u, "courtyard": courtyard, "bank": bank, "smithy": smithy, "gatehouse": gatehouse,
            "clock_tower": clock_tower, "townhouse": townhouse, "shop": shop,
            "rowhouse": rowhouse}
PROGRAMS.update({k: _civic_program(k) for k in GUILDS if k != "bank"})
PROGRAMS.update({k: (lambda k: lambda spec: open_hall(spec, OPEN_HALLS[k]))(k) for k in OPEN_HALLS})


def layout(spec):
    kind = spec.get("kind")
    if kind not in PROGRAMS:
        raise LayoutError(f"no program for kind '{kind}' (have {sorted(PROGRAMS)})")
    return PROGRAMS[kind](spec)

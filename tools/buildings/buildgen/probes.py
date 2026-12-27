"""Checks on a built building. Probes are blind to what the iso view shows: every defect found by eye in a render
gets a probe here (see the `rule` of each)."""
from collections import deque

from . import stock_walls

WANT = {"common": ["bar", "tables"], "bedroom": ["bed"], "smithy": ["forge", "anvil"], "kitchen": ["tables"],
        "hall": [], "parlour": [], "store": ["crates"], "strongroom": ["strongbox"],
        "office": ["desk"], "bank_hall": ["counter"], "dormitory": ["bed"], "ward": ["bed"],
        "library": ["bookcase"], "nave": ["altar", "pews"], "market": ["stall"], "stable": ["stall"], "shop": ["display"], "bakery": ["hearth"], "scullery": ["hearth"], "butchery": ["carcass"], "armourer_shop": ["armor_stand"], "mage_shop": ["display"], "taproom": ["tables"], "pantry": ["shelf"], "stores": ["crates"], "stall": ["counter"], "stall_produce": ["counter"], "stall_cloth": ["counter"], "stall_fish": ["counter"], "stall_bread": ["counter"], "stall_pottery": ["counter"], "tailor_work": ["loom"], "bakeshop": ["display"],
        "tailor_shop": ["display"], "alchemist_shop": ["display"], "provisioner_shop": ["display"], "clock_room": ["clock"], "lab": ["alchemy"],
        "guest_room": ["bed"], "guest_twin": ["bed"], "children_room": ["bed"], "priest_room": ["bed", "desk"], "scriptorium": ["desk", "bookcase"], "sacristy": ["armoire"],
        "study": ["desk"], "drawing_office": ["desk"], "counting_room": ["desk", "strongbox"], "sewing_room": ["loom"], "linen_room": ["armoire"], "meeting_room": ["tables"],
        "dining_room": ["tables"], "mess": ["tables"], "practice_room": ["dummy"], "herb_room": ["alchemy"], "observatory": ["globe"], "smithy": ["forge", "anvil"]}

BED_IDS = frozenset({
    0xA5A, 0xA5B, 0xA5C, 0xA5D, 0xA5E, 0xA5F, 0xA60, 0xA61, 0xA62, 0xA63,
    0xA64, 0xA65, 0xA66, 0xA67, 0xA68, 0xA69, 0xA6A, 0xA6B, 0xA6C,
    0xA78, 0xA79, 0xA7E, 0xA7F,
})
HEARTH_IDS = frozenset({0x8DA, 0x8DB, 0x8DC, 0x8DD, 0x8DE, 0x8DF})

ITEM_TO_PARTS: dict[int, tuple[str, ...]] = {
    **{i: ("crates",) for i in (0xE3C, 0xE3D, 0xE3E, 0xE3F, 0xE77, 0xE7F, 0xE42, 0xE43, 0x1AD6)},
    **{i: ("tables",) for i in (0xB75, 0xB76, 0xB7A, 0xB7D, 0xB7E, 0xB7F, 0xB80, 0xB34, 0xB35, 0xB36, 0x2819, 0x11D6)},
    **{i: ("counter", "bar", "stall") for i in (0xB3D, 0xB3E, 0xB3F, 0xB40)},
    0x1223: ("altar",),
    0xB2D: ("pews",),
    0x120A: ("pews",),
    **{i: ("stall",) for i in (0xB41, 0xB42, 0xB43, 0xB44)},
    **{i: ("bookcase", "shelf") for i in (0xA97, 0xA98, 0xA99, 0xA9A, 0xA9D, 0xA9E)},
    **{i: ("forge",) for i in (0x197E, 0x1982)},
    **{i: ("anvil",) for i in (0xFAF, 0xFB0)},
    **{i: ("desk",) for i in (0xB49, 0xB4A, 0xB4B, 0xB4C)},
    **{i: ("strongbox",) for i in (0xE7C, 0xE80, 0x9AB)},
    **{i: ("display",) for i in (0xB07, 0xB0B)},
    **{i: ("loom",) for i in (0x105F, 0x1060, 0x1061, 0x1062)},
    **{i: ("clock",) for i in (0x104B, 0x104C)},
    **{i: ("armor_stand",) for i in (0x1508, 0x1509, 0x1512, 0x1513)},
    **{i: ("carcass",) for i in (0x1871, 0x1872)},
    **{i: ("hearth",) for i in (0x8DA, 0x8DB, 0x8DE, 0x8DF, 0x461, 0x46F)},
    **{i: ("alchemy",) for i in (0x974, 0xE9B)},
    **{i: ("armoire",) for i in (0xA4F, 0xA53)},
    **{i: ("dummy",) for i in (0x1070, 0x1074)},
    0x1047: ("globe",),
}


# Ordered (head_id, foot_id) pairs for N (dy=+1) and W (dx=+1) beds, matching parts.GROUPS
BED_PAIRS_NS = frozenset({(0xA5B, 0xA5A), (0xA66, 0xA68), (0xA79, 0xA78), (0xA63, 0xA5C), (0xA64, 0xA65), (0xA5E, 0xA5F)})
BED_PAIRS_EW = frozenset({(0xA69, 0xA6B), (0xA7F, 0xA7E), (0xA5D, 0xA62), (0xA60, 0xA61)})


def _complete_bed_cells_in_room(statics, room, geo):
    """Return list of oriented 2-tile bed cell pairs actually present in `statics` inside `room['box']`."""
    x0, y0, x1, y1 = room["box"]
    rz0 = geo[room["storey"]]["z"]
    by_xy = {}
    for x, y, z, i, k in statics:
        if k != "furniture" or i not in BED_IDS:
            continue
        if x0 <= x <= x1 and y0 <= y <= y1 and z == rz0:
            by_xy[(x, y)] = i
    pairs = []
    used = set()
    for (x, y), head_id in sorted(by_xy.items()):
        if (x, y) in used:
            continue
        east_id = by_xy.get((x + 1, y))
        if east_id is not None and (x + 1, y) not in used and (head_id, east_id) in BED_PAIRS_EW:
            pairs.append([(x, y), (x + 1, y)])
            used.add((x, y))
            used.add((x + 1, y))
            continue
        south_id = by_xy.get((x, y + 1))
        if south_id is not None and (x, y + 1) not in used and (head_id, south_id) in BED_PAIRS_NS:
            pairs.append([(x, y), (x, y + 1)])
            used.add((x, y))
            used.add((x, y + 1))
    return pairs


def run(r, geo, td):
    out = []
    out.append({"name": "kit_valid", "value": r["kit_problems"], "pass": not r["kit_problems"],
                "rule": "GUO's validator: walls closed, floors reachable through doors and stairs, a door"})
    ground_doors = [d for d in r["doors"] if d["z"] == geo[0]["z"]]
    out.append({"name": "doors_are_server_items", "value": {"server_doors": len(r["doors"]), "door_art_statics": r["door_art_left"]},
                "pass": r["door_art_left"] == 0 and (bool(ground_doors) or bool(r["front"].get("open"))),
                "rule": "no door art stamped as a static (it blocks and cannot open); doors go to the decoration cfg"})
    fd = tuple(r["front"]["door"])
    out.append({"name": "front_door", "value": list(fd),
                "pass": any((d["x"], d["y"]) == fd for d in ground_doors) or bool(r["front"].get("open")),
                "rule": "a server door in the front wall, on the facing side (or an open front: a stall)"})
    furn = [(x, y, z, i) for x, y, z, i, k in r["statics"] if k == "furniture"]
    bad = []
    for g in geo:
        keep = set(g["stair_cells"]) | set(g["foot"]) | set(g["arrive"]) | set(g["doors"]) | set(g["holes"])
        bad += [[x, y, z] for x, y, z, i in furn if (x, y) in keep and g["z"] <= z < g["z"] + 20]
    out.append({"name": "stairs_and_doors_clear", "value": bad[:10], "pass": not bad,
                "rule": "no furniture on a stair, its foot or arrival, a stairwell or a doorway"})
    placed = {}
    missing = {}
    for room in r["rooms"]:
        need = list(WANT.get(room["type"], []))
        if r["spec"].get("hearth") and any(h["room"] == room["name"] for h in r["hearths"]) is False \
                and room["type"] == "common":
            need.append("hearth")
        if not need:
            continue
        x0, y0, x1, y1 = room["box"]
        rz0 = geo[room["storey"]]["z"]
        room_furn = [
            (x, y, z, i)
            for x, y, z, i, k in r["statics"]
            if k == "furniture"
            and x0 <= x <= x1 and y0 <= y <= y1 and rz0 <= z < rz0 + 20
        ]
        if "bed" in need:
            bed_pairs = _complete_bed_cells_in_room(r["statics"], room, geo)
            if bed_pairs:
                placed.setdefault(room["name"], set()).add("bed")

        for _x, _y, _z, item_id in room_furn:
            for p_name in ITEM_TO_PARTS.get(item_id, ()):
                placed.setdefault(room["name"], set()).add(p_name)
        lack = [p for p in need if p not in placed.get(room["name"], set()) or not room_furn]
        if lack:
            missing[room["name"]] = lack
    out.append({"name": "rooms_furnished", "value": missing, "pass": not missing,
                "rule": "every room has its type's pieces (common: bar, tables, hearth; bedroom: bed; smithy: forge, anvil)"})
    from .build import hidden_gable_cells
    left = [[x, y, z] for x, y, z, i, k in r["statics"] if k == "structure" and td.item[i]["wall"]
            and any((x, y) in line and z >= top for line, top in hidden_gable_cells(r["desc"]))]
    odd = stock_walls.misfits(r["statics"], (r.get("spec") or {}).get("kind", ""))
    out.append({"name": "windows_match_walls", "value": odd[:6], "pass": not odd,
                "rule": "a window stands only in the wall it belongs to in stock buildings"})
    out.append({"name": "no_hidden_gable_fill", "value": left[:6], "pass": not left,
                "rule": "no gable-end fill on a north or west end (it stands outside the roof as a pale sliver)"})
    by_xy = {}
    for x, y, z, i, k in r["statics"]:
        by_xy.setdefault((x, y), []).append((z, i, k))
    clips = []
    all_stair_cells = {c for g in geo for c in g["stair_cells"]}
    for (x, y), items in by_xy.items():
        roofs_xy = [z for z, i, _ in items if td.item[i]["roof"]]
        for wz, wi, wk in items:
            if wk == "chimney" or td.item[wi]["roof"] or wi in HEARTH_IDS:
                continue
            if not (td.item[wi]["wall"] or td.item[wi]["impassable"]):
                continue
            top_z = wz + int(td.item[wi]["height"])
            # Check against local roof Z above/at this static
            roofs_above = [rz for rz in roofs_xy if rz >= wz]
            if roofs_above:
                min_rz = min(roofs_above)
                if top_z > min_rz + 2:
                    clips.append([x, y, wz, hex(wi), wk, min_rz])
                    continue
            # Check against local ceiling Z (next storey floor)
            for n in range(len(geo) - 1):
                if geo[n]["z"] <= wz < geo[n + 1]["z"]:
                    g_up = geo[n + 1]
                    if (x, y) in g_up["fp"] and (x, y) not in g_up["holes"] and (x, y) not in all_stair_cells:
                        if top_z > g_up["z"] + 2:
                            clips.append([x, y, wz, hex(wi), wk, g_up["z"]])
                    break
    out.append({"name": "no_roof_wall_clip", "value": clips[:6], "pass": not clips,
                "rule": "no wall or impassable fixture pokes above a local ceiling or roof (only designed chimneys/flues)"})
    if r.get("desc"):
        uncovered = []
        z0 = r["desc"].get("floor_z", 7)
        step = r["desc"].get("storey_height", 20)
        rects = r["desc"].get("rects") or []
        for rect in rects:
            roof = rect.get("roof") or {}
            if roof.get("style") not in ("gable", "hip"):
                continue
            rx0, ry0, rx1, ry1 = rect["box"]
            top_z = z0 + rect["storeys"] * step
            for cx in range(rx0 + 1, rx1 + 1):
                for cy in range(ry0 + 1, ry1 + 1):
                    has_roof = any(td.item[i]["roof"] and z >= top_z - 2 for z, i, _ in by_xy.get((cx, cy), ()))
                    if has_roof:
                        continue
                    taller = any(
                        (
                            o["storeys"] > rect["storeys"]
                            or (
                                o["storeys"] == rect["storeys"]
                                and o is not rect
                                and (o.get("roof") or {}).get("style") == "flat"
                            )
                        )
                        and o["box"][0] <= cx <= o["box"][2]
                        and o["box"][1] <= cy <= o["box"][3]
                        for o in rects
                    )
                    if not taller:
                        uncovered.append([cx, cy, top_z])
        out.append({"name": "roof_coverage", "value": uncovered[:6], "pass": not uncovered,
                    "rule": "every pitched roof rect has roof tiles covering its interior footprint"})
        from . import roofgen
        wrong = []
        for key, eave, wings in roofgen.groups(r["desc"]):
            m = str(key).replace("roof_", "")
            if m not in roofgen.FAMILIES:
                continue
            for x, y, z, item, role, n in roofgen.roof(m, wings, eave):
                here = [i for zz, i, _ in by_xy.get((x, y), ()) if zz == z and roofgen.role_of(i)]
                if here and here != [item]:
                    wrong.append([x, y, z, [hex(i) for i in here], hex(item), role])
        out.append({"name": "roof_pieces", "value": wrong[:6], "pass": not wrong,
                    "rule": "every roof tile is the one stock lays between neighbours of those heights"})
    walk = walk_check(r, geo, td)
    from .build import roof_cells
    roofs = roof_cells(r["desc"])
    if roofs:
        lost = {n: walk["roof_lost"].get(n, 0) for n in roofs}
        out.append({"name": "roof_reachable", "value": {"cells": {n: len(c) for n, c in roofs.items()}, "unreached": lost},
                    "pass": not any(lost.values()),
                    "rule": "every flat roof's walkable top is reachable on foot from the front door (a stair or a door "
                            "from a tower's top room), so the battlements can be walked (the keep's z109 roof had no way up)"})
    out.append({"name": "walkable_with_furniture", "value": walk, "pass": walk["ok"],
                "rule": "from the front door, with furniture in place: every door, room, stair foot and arrival and "
                        "every bed is reachable on foot"})
    low = [f for f in r["chimneys"] if f["top"] < f["roof_top"] + 5]
    out.append({"name": "chimney_clears_roof", "value": r["chimneys"], "pass": not low and len(r["chimneys"]) >= len(r["hearths"]),
                "rule": "every hearth has a flue standing at least 5 over the roof above it"})
    if r["spec"].get("sign"):
        s = r["sign"]
        side = r["front"]["side"]
        ok = bool(s) and s["side"] == side and tuple(s["cell"]) not in geo[0]["fp"] - set(geo[0]["walls"])
        if ok:
            k = 0 if side in "NS" else 1
            ok = min(abs(s["cell"][k] - d[k]) for d in r["front"]["doors"]) <= 3
        out.append({"name": "sign_beside_front_door", "value": s, "pass": ok,
                    "rule": "the sign hangs on the facing side, within 3 cells of the front door, outside the walls "
                            "(it was on a side wall in N and W facings)"})
    zone = []
    for g in geo:
        cells = set(g["stair_cells"]) | set(g["foot"])
        ring = {(x + i, y + j) for x, y in cells for i in (-1, 0, 1) for j in (-1, 0, 1)}
        ring |= {(x + i, y + j) for x, y in g["foot"] for i in range(-2, 3) for j in range(-2, 3)}
        zone += [[x, y, z] for x, y, z, i in furn if (x, y) in ring and g["z"] <= z < g["z"] + 20
                 and td.item[i]["impassable"]]
    out.append({"name": "stair_zone_clear", "value": zone[:10], "pass": not zone,
                "rule": "nothing solid beside a flight or within two cells of its foot (a table on the stair)"})
    return out


def walk_check(r, geo, td):
    """Flood fill per storey over floor cells that hold nothing impassable at walking height; stairs join a
    storey's stair foot to the next storey's arrival."""
    imp = td.item.column("impassable")
    blocked = [set() for _ in geo]
    for x, y, z, i, kind in r["statics"]:
        if kind == "structure" and not imp[i]:
            continue
        for n, g in enumerate(geo):
            if g["z"] <= z < g["z"] + 16 and imp[i]:
                blocked[n].add((x, y))
    walls = [set(g["walls"]) for g in geo]
    floors = []
    for n, g in enumerate(geo):
        cells = {c for c in g["fp"] if c not in walls[n]} | set(g["doors"])
        cells -= set(g["holes"])
        cells -= set(g["stair_cells"])
        floors.append(cells - blocked[n])
    z_to_storey = {g["z"]: n for n, g in enumerate(geo)}
    by_xy_struct = {}
    for x, y, z, i, kind in r["statics"]:
        tile = td.item[i]
        if (kind == "structure" and tile["surface"] and tile["bridge"]
                and not tile["impassable"] and not tile["wall"] and not tile["roof"]):
            # Bridge surfaces support the player at half their art height.
            by_xy_struct.setdefault((x, y), []).append(z + int(tile["height"]) // 2)
    solid = {}
    for x, y, z, i, _kind in r["statics"]:
        if imp[i]:
            solid.setdefault((x, y), []).append((z, int(td.item[i]["height"])))
    links = {}
    valid_flights = {}
    for index, s in enumerate(r["stairs"]):
        n = z_to_storey.get(s["z"])
        if n is None:
            continue
        rise = s.get("rise", (geo[n + 1]["z"] - geo[n]["z"]) if n + 1 < len(geo) else 20)
        n_up = z_to_storey.get(s["z"] + rise)
        if n_up is None:
            continue
        cells = [tuple(c) for c in (s.get("cells") or [])]
        if not cells:
            continue
        # Every cell in the flight must have a walkable tread static rising smoothly from geo[n]["z"] to geo[n_up]["z"]
        foot_pt = tuple(s["foot"])
        if len(cells) > 1:
            d_first = abs(cells[0][0] - foot_pt[0]) + abs(cells[0][1] - foot_pt[1])
            d_last = abs(cells[-1][0] - foot_pt[0]) + abs(cells[-1][1] - foot_pt[1])
            if d_last < d_first:
                cells = list(reversed(cells))
        path = [foot_pt, *cells, tuple(s["arrive"])]
        if any(abs(x - u) + abs(y - v) != 1 for (x, y), (u, v) in zip(path, path[1:])):
            continue
        prev_z = geo[n]["z"]
        flight_ok = True
        for cx, cy in cells:
            cell_zs = sorted(
                sz
                for sz in by_xy_struct.get((cx, cy), ())
                if geo[n]["z"] < sz <= geo[n_up]["z"]
            )
            # Pick the highest tread on this cell within climbable reach of prev_z
            reachable = [sz for sz in cell_zs if 0 < sz - prev_z <= 5]
            if not reachable:
                flight_ok = False
                break
            prev_z = max(reachable)
            if any(z < prev_z + 16 and z + max(h, 1) > prev_z for z, h in solid.get((cx, cy), ())):
                flight_ok = False              # a wall or a cupboard on the step (a hall wall on the landing)
                break
        if not flight_ok or geo[n_up]["z"] - prev_z > 5:
            continue
        valid_flights[index] = n_up
        links.setdefault((n, tuple(s["foot"])), []).append((n_up, tuple(s["arrive"])))
        links.setdefault((n_up, tuple(s["arrive"])), []).append((n, tuple(s["foot"])))
    # flat roofs: the cells inside the parapet join the floor at their level (a tower's top room opens onto them);
    # a roof above the last storey is a level of its own that nothing leads to, so it counts as lost
    from .build import roof_cells
    roofs = roof_cells(r["desc"])
    while len(floors) <= max(roofs, default=-1):
        floors.append(set())
    for n, cells in roofs.items():
        floors[n] |= cells - blocked[n] if n < len(blocked) else cells
    fd = tuple(r["front"]["door"])
    starts = []
    if fd in floors[0]:
        starts.append((0, fd))
    elif r["front"].get("open"):
        for d in r["front"].get("doors", []):
            if tuple(d) in floors[0]:
                starts.append((0, tuple(d)))
                break
    blocked_start = not starts
    seen = set(starts)
    q = deque(starts)
    while q:
        n, (x, y) = q.popleft()
        for nb in [(n, (x + 1, y)), (n, (x - 1, y)), (n, (x, y + 1)), (n, (x, y - 1))] + links.get((n, (x, y)), []):
            if nb not in seen and nb[1] in floors[nb[0]]:
                seen.add(nb)
                q.append(nb)
    reach = [{c for m, c in seen if m == n} for n in range(len(floors))]
    roof_lost = {n: len(cells - reach[n]) for n, cells in roofs.items()}
    lost_doors = [[n, list(d)] for n, g in enumerate(geo) for d in g["doors"] if d not in reach[n]]
    lost_rooms = []
    for room in r["rooms"]:
        x0, y0, x1, y1 = room["box"]
        cells = {(x, y) for x in range(x0, x1 + 1) for y in range(y0, y1 + 1)}
        if not cells & reach[room["storey"]]:
            lost_rooms.append(room["name"])
    lost_beds = []
    checked_bed_rooms = set()
    for room, part, cells in r["furniture"]:
        if part not in ("bed", "canopy_bed"):
            continue
        checked_bed_rooms.add(room)
        n = next(rm["storey"] for rm in r["rooms"] if rm["name"] == room)
        if not any((c[0] + i, c[1] + j) in reach[n] for c in cells for i, j in ((1, 0), (-1, 0), (0, 1), (0, -1))):
            lost_beds.append(room)
    for room in r["rooms"]:
        if room["type"] in ("bedroom", "dormitory", "ward") and room["name"] not in checked_bed_rooms:
            pairs = _complete_bed_cells_in_room(r["statics"], room, geo)
            n = room["storey"]
            if not pairs or not any(
                (c[0] + i, c[1] + j) in reach[n]
                for pair in pairs for c in pair for i, j in ((1, 0), (-1, 0), (0, 1), (0, -1))
            ):
                lost_beds.append(room["name"])
    lost_stairs = [
        list(s["foot"])
        for index, s in enumerate(r["stairs"])
        if index not in valid_flights or tuple(s["foot"]) not in reach[z_to_storey[s["z"]]]
        or tuple(s["arrive"]) not in reach[valid_flights[index]]
    ]
    reached = {n: len(reach[n]) for n in range(len(geo))}
    ok = not (blocked_start or lost_doors or lost_rooms or lost_beds or lost_stairs)
    return {"ok": ok, "blocked_start": blocked_start, "reached": reached, "lost_doors": lost_doors, "lost_rooms": lost_rooms,
            "lost_beds": lost_beds, "lost_stairs": lost_stairs, "roof_lost": roof_lost}

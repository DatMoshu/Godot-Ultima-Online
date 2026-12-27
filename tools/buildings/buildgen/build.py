"""buildgen pipeline: a building spec -> statics, server doors and land, in the building's own frame.

1. programs.layout writes the layout facing south (GUO description + rooms + marks).
2. turn.Turner turns it to the spec's facing (the description, never the built pieces).
3. GUO's multi kit builds the structure (kit.py) and validates it.
4. Door art becomes ModernUO server doors (door art is impassable; a static cannot open).
5. furnish.Furnisher dresses each room in the final frame; exterior adds chimneys, the sign and the yard.
6. probes check the result (structure, doors, stairs, furnishing, walkability with furniture, chimney, sign).

The result is in the building frame: x, y as the turned description has them, z above the ground (the ground
floor is at 7 on a 5-high foundation at 0). output.py writes it out.
"""
import re

from . import exterior, facade, furnish, parts, plinth, probes, programs, roofgen, shapes, themes, stock_walls, upper_rooms
from .kit import Kit
from .stock import tiledata
from . import spec as specs
from .turn import Turner, turn_desc

CENTRE_MARKER = 0x0001

FLIGHT = 5                # cells of a straight stair: four steps and a landing


def load_spec(path_or_dict):
    return dict(path_or_dict) if isinstance(path_or_dict, dict) else specs.load(path_or_dict)


def edge(cells):
    return {c for c in cells if any((c[0] + dx, c[1] + dy) not in cells for dx in (-1, 0, 1) for dy in (-1, 0, 1))}


def region(boxes):
    return {(x, y) for b in boxes for x in range(b[0], b[2] + 1) for y in range(b[1], b[3] + 1)}


def storey_geometry(desc, stairs_built, front=None):
    """Per storey: walls (outer edge + partitions), doors, windows, floor cells, and the stair cells to keep
    clear, all in the turned building frame."""
    out = []
    z0, step = desc.get("floor_z", 7), desc.get("storey_height", 20)
    for n, st in enumerate(desc["storeys"]):
        fp = region(r["box"] for r in desc["rects"] if r["storeys"] > n)
        walls = edge(fp)
        for p in st.get("partitions", []):
            walls |= programs.part_cells(p)
        doors = {tuple(o["at"]) for o in st.get("openings", []) if o["kind"] == "door"}
        windows = {tuple(o["at"]) for o in st.get("openings", []) if o["kind"] == "window"}
        out.append({"n": n, "z": z0 + n * step, "fp": fp, "walls": walls - doors, "doors": doors, "windows": windows,
                    "blocked": set(), "stair_cells": set(), "holes": set(), "arrive": set(), "foot": set()})
    for s in stairs_built:
        n = (s["z"] - z0) // step
        cells = {tuple(c) for c in s["cells"]}
        out[n]["stair_cells"] |= cells
        out[n]["foot"].add(tuple(s["foot"]))
        # a clear zone round the flight and two cells round its foot (a table stood on the stair)
        out[n]["blocked"] |= near(cells) | near(near({tuple(s["foot"])}))
        a = tuple(s["arrive"])
        if n + 1 < len(out):
            out[n + 1]["holes"] |= cells
            out[n + 1]["arrive"].add(a)
            out[n + 1]["blocked"] |= cells | near({a})
    for n, st in enumerate(desc["storeys"]):
        out[n]["holes"] |= {tuple(c) for c in st.get("floor_holes", [])}
        out[n]["blocked"] |= out[n]["holes"]
    fronts = {tuple(d) for d in (front or {}).get("doors", [])}
    for g in out:
        for d in g["doors"]:
            # a front door keeps a wide clearance; an open front (a stall, every bay a way in) the ordinary one
            wide = d in fronts and g["n"] == 0 and not (front or {}).get("open")
            ring = near(near({d})) if wide else near({d}, diag=False)
            # and the cell straight on past each side's first cell: a door in a room's corner keeps a way in even
            # when furniture stands along both walls beside its first cell
            # (not in an open-fronted stall, every bay of which counts as a door)
            if not (front or {}).get("open"):
                ring |= {(2 * c[0] - d[0], 2 * c[1] - d[1]) for c in near({d}, diag=False)
                         if c in g["fp"] and c not in g["walls"]}
            g["blocked"] |= {c for c in ring if c in g["fp"]} | {d}
    return out


def open_stairheads(desc):
    """Cut upstairs partitions back from every flight below them: the kit lays walls without looking at stairs, and a hall
    wall drawn across the landing shut the whole upper floor of the L, U and tavern plans."""
    way = {"N": (0, -1), "S": (0, 1), "E": (1, 0), "W": (-1, 0)}
    for below, above in zip(desc["storeys"], desc["storeys"][1:]):
        flight = set()
        for s in below.get("stairs", []):
            (x, y), (dx, dy) = s["at"], way[s["rise"]]
            px, py = (1, 0) if dx == 0 else (0, 1)
            flight |= {(x + i * dx + k * px, y + i * dy + k * py) for i in range(FLIGHT) for k in range(s.get("width", 1))}
        kept = []
        for p in above.get("partitions", []):
            line = "x" if "x" in p else "y"
            cell = (lambda v: (p["x"], v)) if line == "x" else (lambda v: (v, p["y"]))
            run = []
            for v in [*range(p["from"], p["to"] + 1), None]:
                if v is not None and cell(v) not in flight:
                    run.append(v)
                    continue
                if len(run) > 1 or run and run == list(range(p["from"], p["to"] + 1)):     # one cell left over is the outer wall's own
                    kept.append({**p, "from": run[0], "to": run[-1]})
                run = []
        if "partitions" in above:
            above["partitions"] = kept
    return desc


def near(cells, diag=True):
    k = [(i, j) for i in (-1, 0, 1) for j in (-1, 0, 1)] if diag else [(0, 0), (1, 0), (-1, 0), (0, 1), (0, -1)]
    return {(x + i, y + j) for x, y in cells for i, j in k}


def hidden_gable_cells(desc):
    """The gable-end lines GUO fills on the north or west end of a gable roof. The roof covers x 1..W+1 and
    y 1..H+1 (it overhangs east and south only), so a fill on the x0 or y0 line stands outside the roof and shows
    as a pale sliver over the eaves; stock buildings fill only the end the client shows."""
    out = []
    z0, step = desc.get("floor_z", 7), desc.get("storey_height", 20)
    for r in desc["rects"]:
        roof = r.get("roof") or {}
        if roof.get("style") != "gable":
            continue
        x0, y0, x1, y1 = r["box"]
        top = z0 + r["storeys"] * step
        ridge = roof.get("ridge")
        if ridge not in ("x", "y"):
            ridge = "x" if (x1 - x0) >= (y1 - y0) else "y"
        line = {(x0, y) for y in range(y0, y1 + 1)} if ridge == "x" else {(x, y0) for x in range(x0, x1 + 1)}
        # where a lower wing's gable line is a taller block's outer wall, that wall is no fill
        for o in desc["rects"]:
            ox0, oy0, ox1, oy1 = o["box"]
            if z0 + o["storeys"] * step > top:
                line -= {(x, y) for x, y in line if ox0 <= x <= ox1 and oy0 <= y <= oy1}
        out.append((line, top))
    return out


def stock_roofs(statics, desc):
    """Swap the kit's pitched roofs for roofgen's: wings of one height meet in valleys, every piece by stock's rule.
    Canvas (stall) roofs keep the kit's pieces. Returns (statics, roof joints stock never shows)."""
    todo = [(str(k).replace("roof_", ""), eave, wings) for k, eave, wings in roofgen.groups(desc)]
    todo = [g for g in todo if g[0] in roofgen.FAMILIES]
    strip = [({c for w in wings for c in roofgen.wing_cells(w)}, eave) for _m, eave, wings in todo]
    out = [s for s in statics if not (roofgen.role_of(s[3]) and any((s[0], s[1]) in cells and s[2] >= eave for cells, eave in strip))]
    z0, step = desc.get("floor_z", 7), desc.get("storey_height", 20)
    derived = []
    for material, eave, wings in todo:
        # a lower wing's eave runs one cell under the taller block it leans on: inside that block it would be furniture height
        taller = [r["box"] for r in desc["rects"] if z0 + r["storeys"] * step > eave]
        for x, y, z, item, role, n in roofgen.roof(material, wings, eave):
            if any(b[0] <= x <= b[2] and b[1] <= y <= b[3] for b in taller):
                continue
            out.append((x, y, z, item, "structure"))
            if not n:
                derived.append([x, y, z, role])
    return out, derived


def drop_hidden_gable_fill(statics, desc, td):
    """Drop hidden north/west gable-end fill AND any above-eave gable wall piece that pokes above its roof."""
    lines = hidden_gable_cells(desc)
    z0, step = desc.get("floor_z", 7), desc.get("storey_height", 20)
    min_top = min((z0 + r["storeys"] * step for r in desc["rects"]), default=z0 + step)
    roof_min = {}
    for x, y, z, item, kind in statics:
        if td.item[item]["roof"]:
            if (x, y) not in roof_min or z < roof_min[(x, y)]:
                roof_min[(x, y)] = z
    keep, dropped = [], []
    for s in statics:
        x, y, z, item, kind = s
        if kind == "structure" and td.item[item]["wall"]:
            if any((x, y) in line and z >= top for line, top in lines):
                dropped.append(s)
                continue
            if z >= min_top and (x, y) in roof_min and z + int(td.item[item]["height"]) > roof_min[(x, y)] + 2:
                dropped.append(s)
                continue
        keep.append(s)
    return keep, dropped


def drop_wing_roof_wall_clips(statics, desc, td):
    """On multi-wing footprints, drop any lower-wing overhanging roof static that clips into a taller block's wall."""
    if len(desc.get("rects", ())) <= 1:
        return statics, []
    wall_top_at = {}
    for x, y, z, item, kind in statics:
        if kind == "structure" and td.item[item]["wall"]:
            top_z = z + int(td.item[item]["height"])
            if top_z > wall_top_at.get((x, y), -999):
                wall_top_at[(x, y)] = top_z
    keep, dropped = [], []
    for s in statics:
        x, y, z, item, kind = s
        if kind == "structure" and td.item[item]["roof"] and z < wall_top_at.get((x, y), -999) - 2:
            dropped.append(s)
            continue
        keep.append(s)
    return keep, dropped


def battlements(statics, desc, td):
    """Merlons on every flat roof's parapet: on every other cell of the ring (and every corner) the parapet's
    low course is doubled, so the roof line reads crenellated. A ring cell that is a taller rect's wall is left."""
    top = {}
    for x, y, z, i, kind in statics:
        if (x, y) not in top or z > top[(x, y)][0]:
            top[(x, y)] = (z, i, kind)
    out = []
    for r in desc["rects"]:
        if r["roof"].get("style") != "flat" or not r["roof"].get("parapet"):
            continue
        x0, y0, x1, y1 = r["box"]
        for x in range(x0, x1 + 1):
            for y in range(y0, y1 + 1):
                if x not in (x0, x1) and y not in (y0, y1):
                    continue
                corner = x in (x0, x1) and y in (y0, y1)
                if not (corner or (x + y) % 2 == 0) or (x, y) not in top:
                    continue
                z, i, kind = top[(x, y)]
                h = int(td.item[i]["height"])
                if td.item[i]["wall"] and 0 < h <= 6:
                    out.append((x, y, z + h, i, "battlement"))
    return out


def roof_cells(desc):
    """{storey n: cells} of every flat roof's walkable top (the box inside its parapet) that lies at storey n's level."""
    out = {}
    for r in desc["rects"]:
        if (r.get("roof") or {}).get("style") == "flat" and (r["roof"].get("access", True)):
            x0, y0, x1, y1 = r["box"]
            out.setdefault(r["storeys"], set()).update((x, y) for x in range(x0 + 1, x1) for y in range(y0 + 1, y1))
    return out


def roof_door_problems(desc, problems):
    """GUO's door check wants floor on both sides of a door and knows no roofs. A door from a tower's top room onto the
    flat roof of the block beside it (the keep's battlements) is real, so its 'nowhere to stand' on the roof side is
    dropped here; build.probes walks the roof itself (roof_reachable)."""
    roofs = roof_cells(desc)
    keep = []
    for q in problems:
        m = re.match(r"door at \[(\d+), (\d+)\] \(storey (\d+)\): nowhere to stand at \[(\d+), (\d+)\]", q)
        if m and (int(m.group(4)), int(m.group(5))) in roofs.get(int(m.group(3)), ()):
            continue
        keep.append(q)
    return keep


def fit(spec, fallbacks=(), kit=None):
    """Build the first candidate a lot can take: the spec, then one storey fewer at a time, then each fallback
    (merged over the spec; a None value drops the key) the same way. Prefers a candidate whose probes pass.
    Raises ValueError only when nothing builds. The result's `fit` lists what was tried and why it was refused."""
    tried, first = [], None
    for over in [{}] + [dict(f) for f in fallbacks]:
        cand = {k: v for k, v in {**spec, **over}.items() if v is not None}
        n = cand.get("storeys")
        steps = [n - k for k in range(n)] if isinstance(n, int) and n > 1 else [n]
        for st in steps:
            c = dict(cand) if st is None else {**cand, "storeys": st}
            try:
                res = build(c, kit)
            except ValueError as e:
                tried.append([c, str(e)[:200]])
                continue
            if res["pass"]:
                res["fit"] = {"used": c, "tried": tried}
                return res
            tried.append([c, "probes failed: " + ", ".join(p["name"] for p in res["probes"] if not p["pass"])[:200]])
            first = first or (c, res)
    if first:
        first[1]["fit"] = {"used": first[0], "tried": tried}
        return first[1]
    raise programs.LayoutError("no candidate fits: " + "; ".join(r for _, r in tried[-4:]))


def build(spec, kit=None):
    spec = load_spec(spec)
    area_theme = spec.get("area_theme") or spec.get("theme")
    if area_theme:
        spec = themes.apply_theme_to_spec(spec, area_theme)
        area_theme = spec["area_theme"]
    if spec.get("kind") == "terrace" or (spec.get("shape") and shapes.canonical_shape(spec["shape"]) == "terrace"):
        from . import terrace
        res = terrace.build(spec, kit)
        if area_theme and res.get("area_theme") != area_theme:
            res["statics"] = themes.apply_theme_to_statics(res["statics"], area_theme, seed=spec.get("seed", 1))
            res["area_theme"] = area_theme
        return res
    if spec.get("kind") == "stalls":
        from . import market
        return market.build(spec, kit)
    spec = programs.expand_spec(spec)
    if spec.get("shape") or spec.get("kind") in shapes.SHAPE_PROGRAMS:
        lay = shapes.layout_shape(spec)
    else:
        lay = programs.layout(spec)
    facing = spec.get("facing", "S")
    t = Turner(lay["W"], lay["H"], facing)
    desc = open_stairheads(roofgen.plan(turn_desc(lay["desc"], t)))
    P = plinth.height(spec)
    desc["floor_z"] = desc.get("floor_z", 7) + P
    rooms = upper_rooms.assign(spec, [dict(r, box=t.box(r["box"])) for r in lay["rooms"]])
    marks = lay["marks"]
    fdoors = marks["front"].get("doors", [marks["front"]["door"]])
    front = {"door": t.pt(marks["front"]["door"]), "doors": [t.pt(c) for c in fdoors],
             "side": t.side(marks["front"]["side"])}
    if marks["front"].get("open"):
        front["open"] = True                    # an open front (a stall): the way in is a bay with no door hung
    own = kit is None
    kit = kit or Kit()
    try:
        wset = spec.get("windows", {}).get("set", spec.get("seed", 1))
        res = kit.ask("build_desc", desc=desc, window=wset)
        res["problems"] = roof_door_problems(desc, res["problems"])
        over = [q for q in res["problems"] if "out of range" in q or "the shard reads at most" in q]
        if over:
            # too tall or too many pieces for UO: refused like a lot too small, so a caller tries a smaller program
            raise programs.LayoutError(f"{spec.get('kind')} {desc['rects'][0]['box'][2:]} x {len(desc['storeys'])} "
                                       f"storeys is over UO's limits: {over[0]}")
        if spec.get("ground_walls"):
            # mixed walls: the ground storey from a second build in another family (stone under plaster),
            # everything from the first floor's level up from the first: the two share every line and opening
            import copy
            desc2 = copy.deepcopy(desc)
            desc2["materials"]["wall"] = programs.materials({**spec, "walls": spec["ground_walls"]})["wall"]
            res2 = kit.ask("build_desc", desc=desc2, window=wset)
            z1 = desc["floor_z"] + desc.get("storey_height", 20)
            if tuple(res2["centre"]) != tuple(res["centre"]):
                raise ValueError("ground_walls: the two builds do not share a centre")
            res["components"] = [c for c in res2["components"] if c[3] < z1] + \
                                [c for c in res["components"] if c[3] >= z1]
    finally:
        if own:
            kit.close()
    cx, cy = res["centre"]
    td = tiledata()
    statics, doors, door_art_left = [], [], 0
    for c in res["components"]:
        item, x, y, z = c[:4]
        x, y = x + cx, y + cy
        d = parts.door_type(item)
        if d:
            doors.append({"type": d[0], "item": item, "facing": d[1], "x": x, "y": y, "z": z})
            continue
        if item == CENTRE_MARKER or (len(c) > 4 and c[4] == 0):
            continue
        if td.item[item]["door"]:
            door_art_left += 1
        statics.append((x, y, z, item, "structure"))
    statics, derived_roof = stock_roofs(statics, desc)
    statics, dropped = drop_hidden_gable_fill(statics, desc, td)
    statics, wing_roof_dropped = drop_wing_roof_wall_clips(statics, desc, td)
    dropped += wing_roof_dropped
    plinth_info = None
    if P:
        rows, plinth_info = plinth.build(statics, desc, front, td)
        # `fill: false` (the terrace's own land is raised): keep only the steps down to the street
        statics += rows if plinth.fill(spec) else [r for r in rows if r[4] == "steps"]
    # an open bay: doorways the kit leaves as gaps, with no door hung in them
    bay = [t.pt(c) for c in marks.get("open_bay", [])]
    doors = [d for d in doors if [d["x"], d["y"]] not in bay]
    for d in doors:
        if [d["x"], d["y"]] in [t.pt(c) for c in marks.get("metal_doors", [])]:
            d["type"], d["item"] = "MetalDoor", 0x675 + 2 * parts.DOOR_FACINGS.index(d["facing"])
    geo = storey_geometry(desc, res["stairs"], front)
    storeys = [furnish.Storey(g["n"], g["z"], g["walls"], g["doors"], g["windows"], g["blocked"]) for g in geo]
    for st, g in zip(storeys, geo):
        st.stairs = g["stair_cells"] | g["holes"]
    fur = furnish.Furnisher(storeys, spec.get("seed", 1))
    room_objs = [furnish.Room(r, storeys[r["storey"]]) for r in rooms]
    hearth = marks.get("hearth")
    if hearth and spec.get("hearth"):
        hearth = {"room": hearth["room"], "side": t.side(hearth["side"]), "cells": [t.pt(c) for c in hearth["cells"]]}
        # a flue rises through every storey above the hearth: keep its cells clear upstairs
        for st in storeys[1:]:
            st.used |= {tuple(c) for c in hearth["cells"]}
    else:
        hearth = None
    corners = ["".join(sorted((t.side(c[0]), t.side(c[1])), key=lambda v: "NSEW".index(v))) for c in marks.get("bar_corners", [])]
    # a forge's stack rises through every storey above it: the forge may not stand under an upper storey's door
    # clearance or stair cells, so the stack never stands in a way upstairs
    if marks.get("forge_chimney") and len(storeys) > 1:
        fur.avoid[marks.get("flue_part", "forge")] = set().union(*(st.blocked | st.walls for st in storeys[1:]))
    room_metadata = []
    upper_done = False
    for room in sorted(room_objs, key=lambda r: r.storey.n):
        if room.storey.n > 0 and not upper_done:
            upper_done = True
            for _, part, cells in (fur.placed if marks.get("forge_chimney") else []):
                if part == marks.get("flue_part", "forge"):
                    stack = {tuple(c) for c in cells}
                    ring = {(x + dx, y + dy) for x, y in stack for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1))}
                    for st in storeys[1:]:          # the stack's cells clear upstairs, and a way round it
                        st.used |= stack
                        # the way round: all round it in a bedroom (a bed must stay reachable), elsewhere on the
                        # room side only, so the cells along the wall stay free for a desk or a shelf
                        beds = set().union(*[r_.cells for r_ in room_objs if r_.storey is st and r_.type in upper_rooms.SLEEPING])
                        st.blocked |= {c for c in ring - stack - st.walls
                                       if c in beds or not any((c[0] + dx, c[1] + dy) in st.walls
                                                               for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)))}
        h = hearth if hearth and hearth["room"] == room.name else None
        for kc in (marks.get("keep_clear", []) if room.storey.n == 0 else []):
            # a way round the end of a counter to the room behind it
            room.storey.blocked.add(tuple(t.pt(kc)))
        c = marks.get("counter")
        if c and room.name == c["room"] and room.type != "bank_hall":
            fur.counter_line(room, [t.pt(x) for x in c["cells"]], t.side(c["guest_side"]), c.get("goods"))
        before_rows = len(fur.rows)
        if room.type == "bank_hall":
            c = marks.get("counter")
            fur.bank_hall(room, {"cells": [t.pt(x) for x in c["cells"]], "guest_side": t.side(c["guest_side"])} if c else None)
        elif room.type == "common":
            fur.common(room, h, corners or ("NW", "NE", "SW", "SE"), spec.get("hearth", "stone"))
        else:
            if h:
                fur.hearth_at(room, h["side"], h["cells"], spec.get("hearth", "stone"))
            fur.furnish(room)
        rx0, ry0, rx1, ry1 = room.box
        room_metadata.append({"room_name": room.name, "room_type": room.type, "area_theme": area_theme, "box": [rx0, ry0, rx1, ry1],
                              "size": [rx1 - rx0 + 1, ry1 - ry0 + 1], "z": room.storey.z, "door_side": front["side"],
                              "item_count": len(fur.rows) - before_rows})
    statics = statics + [(x, y, z, i, "furniture") for x, y, z, i in fur.rows]
    ext = exterior.Exterior(spec, desc, geo, statics, front, td)
    flues = list(fur.hearths)
    if marks.get("forge_chimney"):
        # the forge's (or an oven's) flue: a stack over its cells, as over a hearth on the same wall
        flue_part = marks.get("flue_part", "forge")
        for room, part, cells in fur.placed:
            if part == flue_part:
                cells = list(cells) if len(cells) >= 2 else [cells[0], (cells[0][0] + 1, cells[0][1])]
                side = "N" if cells[0][1] == cells[1][1] else "W"
                z = storeys[0].z
                flues.append({"room": room, "side": side, "cells": sorted(cells)[:2], "z": z - 6, "kind": "stone"})
                break
    ext.chimneys(flues)
    ext.taken |= {tuple(t.pt(c)) for c in marks.get("passage", [])}     # a gate passage stays clear
    for c in marks.get("road", []):
        x, y = t.pt(c)
        ext.land[(x, y)] = exterior.DIRT[(x * 5 + y * 3) % len(exterior.DIRT)]
    for c in marks.get("gate_lights", []):
        x, y = t.pt(c)
        ext.put(x, y, 0, exterior.LAMP_POSTS[0], "light")
        ext.taken.add((x, y))
    if spec.get("apron"):
        # an apron two cells round the ground floor's footprint: true or "dirt", or "cobble" (paving)
        tiles = exterior.APRONS["dirt" if spec["apron"] is True else spec["apron"]]
        fp = set(geo[0]["fp"])
        ring = {(x + dx, y + dy) for x, y in fp for dx in range(-2, 3) for dy in range(-2, 3)} - fp
        for x, y in ring:
            ext.land.setdefault((x, y), tiles[(x * 5 + y * 3) % len(tiles)])
    for c in marks.get("apron", []):
        x, y = t.pt(c)
        ext.land[(x, y)] = exterior.DIRT[(x * 5 + y * 3) % len(exterior.DIRT)]
    ext.front_dressing()
    ext.street_props()
    if marks.get("colonnade"):
        ext.colonnade([t.pt(c) for c in marks["colonnade"]], spec.get("columns", "marble"))
    if marks.get("yard"):
        ext.yard(marks["yard"], t, set(geo[0]["walls"]))
    drop = ext.gable_windows(statics) if marks.get("gable_windows") else set()
    statics = [st for st in statics if tuple(st[:4]) not in drop]
    statics += [(x, y, z, i, kind) for x, y, z, i, kind in ext.rows]
    statics, fnotes = facade.apply(statics, desc, spec, geo, marks, t)
    statics = [tuple(st) for st in statics]
    if area_theme:
        statics = themes.apply_theme_to_statics(statics, area_theme, seed=spec.get("seed", 1))
    statics = stock_walls.gables(stock_walls.windows(statics, spec.get("kind", "")), lambda i: bool(td.item[i]["roof"]))
    if marks.get("battlements"):
        statics += battlements(statics, desc, td)
    doors = facade.pair_doors(doors, [front["doors"][i:i + 2] for i in range(0, len(front["doors"]) - 1, 2)])
    doors += ext.doors
    result = {"spec": spec, "facing": facing, "size": t.size(), "desc": desc, "rooms": rooms, "front": front,
              "statics": statics, "doors": doors, "land": ext.land, "stairs": res["stairs"], "storeys": res["storeys"],
              "roof_z": res["roof_z"], "floor_z": desc["floor_z"], "local": res["local"], "kit_problems": res["problems"], "kit_notes": res["notes"],
              "furniture": fur.placed, "hearths": fur.hearths, "sign": ext.sign_at, "yard": ext.yard_at, "chimneys": ext.flues,
              "notes": fur.notes + ext.notes, "door_art_left": door_art_left, "plinth": plinth_info, "gable_fill_dropped": len(dropped),
              "area_theme": area_theme, "room_metadata": room_metadata,
              "geometry": [{k: (sorted(v) if isinstance(v, set) else v) for k, v in g.items() if k != "fp"} for g in geo]}
    result["probes"] = probes.run(result, geo, td)
    result["pass"] = all(p["pass"] for p in result["probes"])
    return result

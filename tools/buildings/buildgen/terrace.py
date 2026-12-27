"""A terrace: one lot filled wall to wall along its street front with 2 to 4 row houses and shops of seeded widths.

    {"kind": "terrace", "size": [W, H], "seed": n, "facing": "S"}     W 14..40, H 8..16 (8-9 deep: row houses only; the lot's box, as `size`
                                                                       is for every kind: cells 0..W by 0..H)

Each unit is an ordinary `rowhouse` or `shop` spec with `auto_face` (its own walls, roof, storeys and trade from
its seed), built in the terrace's facing and laid along the frontage. Next-door units share one wall line (the party
wall): neither puts a window in it, and where both stand on it the unit laid first keeps its pieces up to its own
height while the taller neighbour's walls and roof rise above. Every unit keeps its own door on the front, its own
stair and its own probes; the terrace adds `frontage_filled` (the units cover the lot's frontage end to end, fronts
on one line). Spec `yard_depth` (0, or 3..6 on lots deep enough to keep 10 for the houses): the houses stand that
much shallower at the front of the lot and each gets a fenced back yard with a gate on the back line. Spec `corner` ("W", "E" or "WE"): the end unit on that south-frame side is a corner shop with a second door on the
side street. Spec `unit` ({kind, and any unit spec keys}) gives every unit that kind: {"kind": "shop", "trade":
"warehouse"} makes a warehouse row for a quay. Spec keys: `units` (a list of {kind, width} to fix the split), `shop_share` (0..1, default 0.35), `townhouse_share` (default 0.25 when H >= 12).
"""
import random

STRUCTURE = "structure"
# a unit's street props (spec front_props), one set per unit from the seed
FRONTAGES = [["lamp"], ["barrel", "keg"], ["bench"], ["lamp", "barrel"], [], ["keg", "lamp"]]
# roof materials that read as one colour from the street (shingle and tile are both brown)
ROOF_TONE = {"shingle": "brown", "tile": "brown"}


def plan(spec):
    """The units: widths (even, 10..18, summing to the lot's even width) and kinds, from the seed."""
    W, H = spec["size"]
    if not (14 <= W <= 40 and 8 <= H <= 16):
        raise ValueError(f"a terrace lot is 14..40 wide and 8..16 deep (got {W}x{H})")
    Wu, Hu = W - W % 2, H - H % 2
    rng = random.Random(f"terrace:{spec.get('seed', 1)}")
    if spec.get("units"):
        units = [dict(u) for u in spec["units"]]
        if sum(u["width"] for u in units) != Wu:
            raise ValueError(f"terrace units are {sum(u['width'] for u in units)} wide, the lot {Wu}")
        corner(spec, units)
        return units, Wu, Hu
    fixed = spec.get("unit")                          # every unit one kind (a warehouse row: shop, trade warehouse)
    wmin = 12 if fixed and fixed.get("kind") in ("shop", "townhouse") else 10
    n_max = max(1, min(4, Wu // wmin))
    n_min = min(n_max, max(1, -(-Wu // 18), 2 if Wu >= 2 * wmin else 1))
    if not (n_min * wmin <= Wu <= n_max * 18):
        # e.g. a 20-wide warehouse row: one unit is at most 18 wide, two at least 24
        raise ValueError(f"a terrace of {(fixed or {}).get('kind', 'mixed')} units cannot fill {Wu} cells "
                         f"(units {wmin}..18 wide, at most 4)")
    n = rng.randint(n_min, n_max)
    while n > n_min and 12 * n > Wu:
        n -= 1                                        # fewer, wider units rather than 10-wide slivers
    w0 = 12 if 12 * n <= Wu else 10
    widths, rest = [w0] * n, Wu - w0 * n
    while rest > 0:
        if all(w_ >= 18 for w_ in widths):
            raise ValueError(f"a terrace of {n} units cannot fill {Wu} cells")   # never spin
        i = rng.randrange(n)
        if widths[i] < 18:
            widths[i] += 2
            rest -= 2
    # townhouses need 12 deep: the houses' depth, after any back yard (a 14-deep lot with a 4-cell yard has 10)
    Hh = Hu - yard_depth(spec, Hu)
    share, tall = spec.get("shop_share", 0.35), (spec.get("townhouse_share", 0.25) if Hh >= 12 else 0)
    units = []
    for w in widths:
        r = rng.random()
        kind = "townhouse" if w >= 12 and r < tall else "shop" if w >= 12 and r < tall + share else "rowhouse"
        if Hh < 10:
            kind = "rowhouse"                         # a shop needs 10 deep: shallow lots are cottages
        units.append({"kind": kind, "width": w, "front_props": rng.choice(FRONTAGES)})
        if fixed:
            units[-1].update(fixed)
    corner(spec, units)
    return units, Wu, Hu


def corner(spec, units):
    """Spec `corner`: "W", "E" or both ("WE"), the lot's south-frame ends on a side street. The end unit there is a
    shop with a second door in its outer side wall (a corner shop), at least 12 wide (taken from its neighbour)."""
    for side in spec.get("corner", ""):
        H = spec["size"][1]
        if H - H % 2 - yard_depth(spec, H - H % 2) < 10:
            raise ValueError(f"terrace corner {side}: a corner shop needs 10 deep (lot {H})")
        i = 0 if side == "W" else len(units) - 1
        u = units[i]
        if u["width"] < 12:
            j = i + 1 if side == "W" else i - 1
            if 0 <= j < len(units) and units[j]["width"] >= 12 and j != i:
                units[j]["width"] -= 2
                u["width"] += 2
            else:
                raise ValueError(f"terrace corner {side}: the end unit is {u['width']} wide, a corner shop needs 12")
        u["kind"] = "shop"
        u["side_door"] = side                       # a lone unit on a "WE" lot keeps the last: one side door


def yard_depth(spec, Hu):
    yd = int(spec.get("yard_depth", 0))
    if yd == 0:
        return 0
    if not 3 <= yd <= 6 or Hu - yd < 10:
        raise ValueError(f"yard_depth is 0 or 3..6 and leaves at least 10 for the houses (lot {Hu} deep, yard {yd})")
    return Hu - ((Hu - yd) - (Hu - yd) % 2)          # the houses keep an even depth; the yard takes the odd row


def merge_local(local, storeys, d):
    """One unit's floor plan per storey, moved by `d` and added to the row's (what the multi validator reads)."""
    for n, st in enumerate(storeys):
        if n == len(local):
            local.append({"z": st["z"], "walls": [], "doors": [], "windows": [], "floor": [], "open": [], "arrivals": []})
        for key in ("walls", "doors", "windows", "floor", "open", "arrivals"):
            local[n][key] += [[c[0] + d[0], c[1] + d[1]] for c in st[key]]


def build(spec, kit=None):
    from . import build as B
    from . import exterior, parts, programs

    facing = spec.get("facing", "S")
    units, Wu, Hu = plan(spec)
    yd = yard_depth(spec, Hu)
    Hh = Hu - yd
    L = B.Turner(Wu, Hu, facing)                         # the lot, south frame -> world
    a = 0 if facing in "NS" else 1                      # the frontage runs along x (S/N fronts) or y (E/W)
    base = random.Random(f"terrace-seeds:{spec.get('seed', 1)}").randrange(1, 10_000)
    name = spec.get("name", "terrace")
    statics, doors, land, probes, rooms, fronts, info = [], [], {}, [], [], [], []
    furniture, chimneys, notes, kit_problems, kit_notes, hearths = [], [], [], [], [], []
    stairs, room_metadata, geometry = [], [], []
    door_art_left = 0
    area_theme = spec.get("area_theme") or spec.get("theme")
    top = {}                                             # (x, y) -> highest non-roof structure z laid so far
    party_lines, held = set(), []
    td = B.tiledata()
    storeys, roof_z, off, prev_look = [], 0, 0, None
    local, floor_z = [], 7
    trades = set()
    bounds = [0]
    unit_records = []
    for i, u in enumerate(units):
        w = u["width"]
        t = B.Turner(w, Hh, facing)
        # neighbours in the south frame: the one before on the west side, the one after on the east
        party = (["W"] if i > 0 else []) + (["E"] if i < len(units) - 1 else [])
        us = {"format": B.specs.SPEC_FORMAT, "kind": u["kind"], "name": f"{name}_{i + 1}", "seed": base + i,
              "auto_face": True, "size": [w, Hh], "facing": facing, "party": party,
              "arcade": False, "front_gable": False, "turrets": [], "hearth": "stone", "apron": True,
              **{k: v for k, v in u.items() if k not in ("kind", "width")}}
        if area_theme:
            us["area_theme"] = area_theme
        if spec.get("storeys") is not None:
            us["storeys"] = int(spec["storeys"])
        if not us.get("front_props"):
            us.pop("front_props", None)
        # next door never wears the same face: step the seed until walls, trim or roof differ; and no two shops in
        # one terrace keep the same trade (unless the spec fixes it)
        for k in range(24):
            e = programs.expand_spec({**us, "seed": base + i + 37 * k})
            roof = (e.get("roof") or {}).get("material")
            look = (e.get("walls"), e.get("trim"), e.get("ground_walls"), ROOF_TONE.get(roof, roof))
            fresh = "trade" in us or not e.get("trade") or e["trade"] not in trades
            if look != prev_look and fresh:
                break
        us["seed"], prev_look = e["seed"], look
        if e.get("trade"):
            trades.add(e["trade"])
        res = B.build(us, kit)
        o, q = L.pt((off, yd)), t.pt((0, 0))
        d = (o[0] - q[0], o[1] - q[1])                   # the unit's frame into the lot's (one rotation for both)
        s0, s1 = L.pt((off, 0))[a], L.pt((off + w, 0))[a]
        lo, hi = min(s0, s1), max(s0, s1)
        shared = s0 if i > 0 else None
        if shared is not None:
            party_lines.add(shared)
        for x, y, z, item, kind in res["statics"]:
            X, Y = x + d[0], y + d[1]
            along = (X, Y)[a]
            if kind != STRUCTURE and not lo <= along <= hi:
                continue                                 # its street dressing stays on its own frontage
            if kind == STRUCTURE and td.item[item]["roof"] and not lo <= along <= hi:
                cross_prev = i > 0 and ((s0 <= s1 and along < lo) or (s0 > s1 and along > hi))
                cross_next = i < len(units) - 1 and ((s0 <= s1 and along > hi) or (s0 > s1 and along < lo))
                if cross_prev or cross_next:
                    held.append((X, Y, z, item, kind))   # an eave over a party wall: kept only above a lower neighbour
                    continue
            if along == shared and z <= top.get((X, Y), -999):
                continue                                 # the party wall: the first unit's wall pieces stand
            statics.append((X, Y, z, item, kind))
            if kind == STRUCTURE and not td.item[item]["roof"]:
                top[(X, Y)] = max(top.get((X, Y), -999), z)
        unit_doors = [{**q_, "x": q_["x"] + d[0], "y": q_["y"] + d[1]} for q_ in res["doors"]]
        doors += unit_doors
        for (x, y), tid in res["land"].items():
            land.setdefault((x + d[0], y + d[1]), tid)
        unit_rooms = []
        for r in res["rooms"]:
            b = r["box"]
            ur = {**r, "name": f"u{i + 1}.{r['name']}", "box": [b[0] + d[0], b[1] + d[1], b[2] + d[0], b[3] + d[1]]}
            rooms.append(ur)
            unit_rooms.append(ur)
        unit_stairs = []
        for s_rec in res.get("stairs") or []:
            us_rec = {
                **s_rec,
                "foot": [s_rec["foot"][0] + d[0], s_rec["foot"][1] + d[1]],
                "arrive": [s_rec["arrive"][0] + d[0], s_rec["arrive"][1] + d[1]],
                "cells": [[c[0] + d[0], c[1] + d[1]] for c in s_rec.get("cells", ())],
            }
            stairs.append(us_rec)
            unit_stairs.append(us_rec)
        for rm in res.get("room_metadata") or []:
            b = rm["box"]
            room_metadata.append({
                **rm,
                "room_name": f"u{i + 1}.{rm['room_name']}",
                "box": [b[0] + d[0], b[1] + d[1], b[2] + d[0], b[3] + d[1]],
            })
        unit_geo = []
        for g in res.get("geometry") or []:
            ug = {**g}
            for gk in ("walls", "doors", "windows", "blocked", "stair_cells", "holes", "arrive", "foot"):
                if gk in ug:
                    ug[gk] = [[c[0] + d[0], c[1] + d[1]] for c in ug[gk]]
            unit_geo.append(ug)
            geometry.append(ug)
        front_pt = [res["front"]["door"][0] + d[0], res["front"]["door"][1] + d[1]]
        fronts.append(front_pt)
        unit_furn = [(f"u{i + 1}.{f[0]}", f[1], [(c[0] + d[0], c[1] + d[1]) for c in f[2]]) for f in res["furniture"]]
        furniture += unit_furn
        chimneys += [
            {**ch, **({"room": f"u{i + 1}.{ch['room']}"} if "room" in ch else {}),
             "cells": [[c[0] + d[0], c[1] + d[1]] for c in ch.get("cells", ())]}
            for ch in (res["chimneys"] or [])
        ]
        hearths += [
            {**hr, **({"room": f"u{i + 1}.{hr['room']}"} if "room" in hr else {}),
             "cells": [[c[0] + d[0], c[1] + d[1]] for c in hr.get("cells", ())]}
            for hr in (res["hearths"] or [])
        ]
        notes += [f"u{i + 1}: {n_}" for n_ in res["notes"]]
        kit_problems += res["kit_problems"]
        kit_notes += res["kit_notes"]
        door_art_left += int(res.get("door_art_left") or 0)
        floor_z = res["floor_z"]
        merge_local(local, res["local"], d)
        if len(res["storeys"]) > len(storeys):
            storeys = res["storeys"]
        roof_z = max(roof_z, res["roof_z"] or 0)
        unit_records.append({
            "idx": i + 1, "res": res, "d": d, "lo": lo, "hi": hi,
            "rooms": unit_rooms, "stairs": unit_stairs, "furniture": unit_furn,
            "front_pt": front_pt, "geo": unit_geo,
        })
        info.append({"name": us["name"], "kind": u["kind"], "width": w, "seed": us["seed"], "offset": off,
                     "storeys": len(res["storeys"]), "walls": res["spec"].get("walls"), "look": list(look),
                     "roof": res["spec"].get("roof", {}).get("material"), "trade": res["spec"].get("trade"),
                     "pass": res["pass"]})
        off += w
        bounds.append(off)
    if party_lines:
        # On and adjacent to shared party walls (roofs overhang 1 tile east/south), drop any lower unit's
        # overhanging roof piece that clips into a taller neighbour's wall.
        party_band = {p + d_ for p in party_lines for d_ in (-1, 0, 1)}
        wall_top_at = {}
        for X, Y, z, item, kind in statics:
            if (X, Y)[a] in party_band and kind == STRUCTURE and td.item[item]["wall"]:
                top_z = z + int(td.item[item]["height"])
                if top_z > wall_top_at.get((X, Y), -999):
                    wall_top_at[(X, Y)] = top_z
        statics = [s for s in statics if not (
            (s[0], s[1])[a] in party_band and s[4] == STRUCTURE and td.item[s[3]]["roof"]
            and s[2] < wall_top_at.get((s[0], s[1]), -999) - 2
        )]
        # a taller house keeps its own eave over the neighbour's roof; without it its floor edge shows
        peak = {}
        for X, Y, z, item, kind in statics:
            peak[(X, Y)] = max(peak.get((X, Y), -999), z + int(td.item[item]["height"]))
        statics += [h for h in held if peak.get((h[0], h[1]), -999) <= h[2]]
    if yd:
        gates = yards(L, bounds, yd, statics, doors, land, parts, exterior, random.Random(f"yards:{spec.get('seed', 1)}"))
        # the houses' ground storey (a roof's eave may run out over the fence, high above it)
        house = {(x, y) for x, y, z, i_, k in statics if k == STRUCTURE and z < 20}
        fence = {(x, y) for x, y, z, i_, k in statics if k == "fence"}
        probes.append({"name": "yard_gates", "pass": len(gates) == len(units) and not (fence & house),
                       "value": {"gates": gates, "fence_on_house": sorted(fence & house)[:5]},
                       "rule": "every unit's back yard has a gate on the back line; no fence stands on a house's ground storey"})
    side = L.side("S")
    line = {f[1 - a] for f in fronts}
    probes.append({"name": "frontage_filled", "pass": off == Wu and len(line) == 1,
                   "value": {"covered": off, "lot": Wu, "front_lines": sorted(line)}})

    # Re-run validation probes AFTER party-wall and yard edits on the merged statics
    from . import probes as _probes
    by_xy = {}
    for x, y, z, item, kind in statics:
        by_xy.setdefault((x, y), []).append((z, item, kind))
    merged_clips = []
    for (x, y), items in by_xy.items():
        roofs_xy = [z for z, i_, _ in items if td.item[i_]["roof"]]
        if not roofs_xy:
            continue
        for wz, wi, wk in items:
            if wk == "chimney" or td.item[wi]["roof"] or wi in _probes.HEARTH_IDS:
                continue
            if not (td.item[wi]["wall"] or td.item[wi]["impassable"]):
                continue
            roofs_above = [rz for rz in roofs_xy if rz >= wz]
            if roofs_above and wz + int(td.item[wi]["height"]) > min(roofs_above) + 2:
                merged_clips.append([x, y, wz, hex(wi), wk, min(roofs_above)])
    probes.append({"name": "no_roof_wall_clip", "value": merged_clips[:6], "pass": not merged_clips,
                   "rule": "no wall or impassable fixture pokes above a roof static after party-wall composition"})

    for urec in unit_records:
        ures = urec["res"]
        ui = urec["idx"]
        # Recompute unit geo with fp restored in merged coordinates for post-merge probes
        dx_, dy_ = urec["d"]
        u_geo = B.storey_geometry(ures["desc"], ures["stairs"], ures["front"])
        for g in u_geo:
            g["fp"] = {(c[0] + dx_, c[1] + dy_) for c in g["fp"]}
            for gk in ("walls", "doors", "windows", "blocked", "stair_cells", "holes", "arrive", "foot"):
                g[gk] = {(c[0] + dx_, c[1] + dy_) for c in g[gk]}
        lo_, hi_ = urec["lo"], urec["hi"]
        u_statics = [s for s in statics if lo_ <= (s[0], s[1])[a] <= hi_]
        u_merged = {
            **ures,
            "statics": u_statics,
            "rooms": urec["rooms"],
            "stairs": urec["stairs"],
            "furniture": urec["furniture"],
            "front": {"door": urec["front_pt"], "doors": [urec["front_pt"]], "side": side},
        }
        walk_post = _probes.walk_check(u_merged, u_geo, td)
        for p in ures["probes"]:
            if p["name"] == "walkable_with_furniture":
                probes.append({**p, "name": f"u{ui}:{p['name']}", "value": walk_post, "pass": walk_post["ok"]})
            else:
                probes.append({**p, "name": f"u{ui}:{p['name']}"})
        info[ui - 1]["pass"] = all(
            p["pass"] for p in probes if p["name"].startswith(f"u{ui}:")
        )

    result = {"spec": spec, "facing": facing, "size": L.size(), "desc": None, "rooms": rooms,
              "front": {"door": fronts[0], "doors": fronts, "side": side}, "statics": statics, "doors": doors,
              "land": land, "stairs": stairs, "storeys": storeys, "roof_z": roof_z, "floor_z": floor_z, "local": local, "kit_problems": kit_problems,
              "kit_notes": kit_notes, "furniture": furniture, "hearths": hearths, "sign": None, "yard": None,
              "chimneys": chimneys, "notes": notes, "door_art_left": door_art_left, "plinth": None, "gable_fill_dropped": 0,
              "area_theme": area_theme, "room_metadata": room_metadata,
              "geometry": geometry, "units": info, "yard_depth": yd, "probes": probes}
    result["pass"] = all(p["pass"] for p in probes)
    return result


def yards(L, bounds, yd, statics, doors, land, parts, exterior, rng):
    """Back yards behind the houses (south frame y 0..yd, the houses' back walls on y = yd): a wooden fence on the
    back line and on every unit boundary, a gate in each unit's back fence, dirt underfoot and a prop or two."""
    W = bounds[-1]
    gates_s = [((b0 + b1) // 2, 0) for b0, b1 in zip(bounds, bounds[1:])]
    gates = {tuple(L.pt(c)) for c in gates_s}
    house_edge = {tuple(L.pt((x, yd))) for x in range(0, W + 1)}
    from .fence import fence
    lines = [[L.pt((0, 0)), L.pt((W, 0))]] + [[L.pt((b, 0)), L.pt((b, yd))] for b in bounds]
    res = fence(parts.FENCE_SETS["wood"], lines, [{"at": list(g)} for g in sorted(gates)])
    statics += [(x, y, z, i, "fence") for x, y, z, i in res["statics"] if (x, y) not in house_edge]
    doors += [{k: d[k] for k in ("type", "item", "facing", "x", "y", "z")} for d in res["doors"]]
    props = [parts.FREE["barrel"][0], parts.FREE["crate"][0], parts.FREE["hay"][0], 0x154D]
    for b0, b1 in zip(bounds, bounds[1:]):
        gx = (b0 + b1) // 2
        for x in range(b0 + 1, b1):
            for y in range(1, yd):
                land[tuple(L.pt((x, y)))] = exterior.DIRT[(x * 5 + y * 3) % len(exterior.DIRT)]
        spots = [(x, 1) for x in (b0 + 1, b1 - 1) if abs(x - gx) > 1]
        for c in spots[: 1 + rng.randrange(2)]:
            X, Y = L.pt(c)
            statics.append((X, Y, 0, rng.choice(props), "yard"))
    return sorted(gates)

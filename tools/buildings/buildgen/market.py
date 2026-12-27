"""A row of covered market stalls for a plaza edge: {"kind": "stalls", "size": [W, H], "seed": n, "facing": "S"}.

W 10..48 and H 4..8 (the lot's box, cells 0..W by 0..H, as for every kind). Stalls of seeded widths 6 or 8 stand wall to
wall along the frontage (next-door stalls share a side wall; the row's two ends are open), each a `stall` (posts,
open bays, a counter of its wares) selling something else (produce, cloth, fish, bread, pottery); the row has one
roof (canvas, tile or shingle) and one face from the seed. The
stalls fill the lot's frontage from its west end (south frame); what is left over at the east end stays open.
Result as for a terrace: `units` and one probe set per stall (prefixed `s1:` ...) plus `row_filled`.
"""
import random

ROOFS = ["tent", "tent", "tile", "shingle"]
FACES = [{"walls": "plaster", "trim": "timber"}, {"walls": "log"}, {"walls": "plaster", "trim": "timber"}]


def plan(spec):
    W, H = spec["size"]
    if not (10 <= W <= 48 and 4 <= H <= 8):
        raise ValueError(f"a stall row lot is 10..48 wide and 4..8 deep (got {W}x{H})")
    rng = random.Random(f"stalls:{spec.get('seed', 1)}")
    from .programs import STALL_GOODS
    goods = sorted(STALL_GOODS)
    rng.shuffle(goods)
    widths, used = [], 0
    while True:
        w = rng.choice([6, 8])
        if used + w > W:
            w = 6
        if used + w > W:
            break
        widths.append(w)
        used += w
    Hs = H - H % 2 if H % 2 == 0 else H - 1
    roof, face = ROOFS[rng.randrange(len(ROOFS))], FACES[rng.randrange(len(FACES))]   # one row, one roof and face
    return [{"width": w, "goods": goods[i % len(goods)], "roof": roof, "face": face}
            for i, w in enumerate(widths)], max(4, Hs)


def build(spec, kit=None):
    from . import build as B
    from .terrace import merge_local

    facing = spec.get("facing", "S")
    W, H = spec["size"]
    stalls, Hs = plan(spec)
    L = B.Turner(W, H, facing)
    a = 0 if facing in "NS" else 1
    name = spec.get("name", "stalls")
    statics, doors, land, probes, rooms, fronts, info, furniture, notes, kit_problems, kit_notes = \
        [], [], {}, [], [], [], [], [], [], [], []
    storeys, roof_z, off, top = [], 0, 0, {}
    local, floor_z = [], 7
    for i, u in enumerate(stalls):
        w = u["width"]
        us = {"format": B.specs.SPEC_FORMAT, "kind": "stall", "name": f"{name}_{i + 1}", "seed": spec.get("seed", 1) * 10 + i,
              "size": [w, Hs], "facing": facing, "goods": u["goods"], "roof": {"style": "gable", "material": u["roof"]},
              "open_sides": (["W"] if i == 0 else []) + (["E"] if i == len(stalls) - 1 else []), **u["face"]}
        res = B.build(us, kit)
        t = B.Turner(w, Hs, facing)
        o, q = L.pt((off, H - Hs)), t.pt((0, 0))
        d = (o[0] - q[0], o[1] - q[1])
        shared = L.pt((off, 0))[a] if i > 0 else None
        for x, y, z, item, kind in res["statics"]:
            X, Y = x + d[0], y + d[1]
            if shared is not None and (X, Y)[a] == shared and z <= top.get((X, Y), -999):
                continue                                 # the shared side wall: the first stall's pieces stand
            statics.append((X, Y, z, item, kind))
            if kind == "structure":
                top[(X, Y)] = max(top.get((X, Y), -999), z)
        doors += [{**q_, "x": q_["x"] + d[0], "y": q_["y"] + d[1]} for q_ in res["doors"]]
        for (x, y), tid in res["land"].items():
            land.setdefault((x + d[0], y + d[1]), tid)
        for r in res["rooms"]:
            b = r["box"]
            rooms.append({**r, "name": f"s{i + 1}.{r['name']}", "box": [b[0] + d[0], b[1] + d[1], b[2] + d[0], b[3] + d[1]]})
        fronts.append([res["front"]["door"][0] + d[0], res["front"]["door"][1] + d[1]])
        probes += [{**p, "name": f"s{i + 1}:{p['name']}"} for p in res["probes"]]
        furniture += [(f"s{i + 1}.{f[0]}",) + tuple(f[1:]) for f in res["furniture"]]
        notes += [f"s{i + 1}: {n_}" for n_ in res["notes"]]
        kit_problems += res["kit_problems"]
        kit_notes += res["kit_notes"]
        storeys = storeys or res["storeys"]
        floor_z = res["floor_z"]
        merge_local(local, res["local"], d)
        roof_z = max(roof_z, res["roof_z"] or 0)
        info.append({"name": us["name"], "kind": "stall", "width": w, "offset": off, "goods": u["goods"],
                     "roof": u["roof"], "walls": u["face"]["walls"], "pass": res["pass"]})
        off += w
    line = {f[1 - a] for f in fronts}
    probes.append({"name": "row_filled", "pass": bool(stalls) and len(line) == 1 and off <= W
                   and len({u["goods"] for u in info}) == min(len(info), 5),
                   "value": {"stalls": len(stalls), "used": off, "lot": W, "front_lines": sorted(line)},
                   "rule": "the stalls stand in one line on the lot, each selling something else"})
    result = {"spec": spec, "facing": facing, "size": L.size(), "desc": None, "rooms": rooms,
              "front": {"door": fronts[0], "doors": fronts, "side": L.side("S"), "open": True}, "statics": statics,
              "doors": doors, "land": land, "stairs": [], "storeys": storeys, "roof_z": roof_z, "floor_z": floor_z, "local": local,
              "kit_problems": kit_problems, "kit_notes": kit_notes, "furniture": furniture, "hearths": [], "sign": None,
              "yard": None, "chimneys": [], "notes": notes, "door_art_left": None, "plinth": None,
              "gable_fill_dropped": 0, "geometry": [], "units": info, "probes": probes}
    result["pass"] = all(p["pass"] for p in probes)
    return result

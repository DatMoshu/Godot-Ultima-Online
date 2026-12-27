"""Bridges: a level deck with rails, supports, stairs and graded banks over every span the roads cross.

plan() is pure: it returns the objects (x, y, z, tile, hue), the land heights to change and the cells to clear first.
Along the deck t = 0..n-1, where 0 and n-1 are the dry bank cells; across it s = 0..wd-1. Tiles: uo-tiles.json, bridges.
"""
import numpy as np

from . import uotiles
from .mapfiles import IMPASSABLE


def build(m, items, networks, seed):
    """Build every bridge of the world's roads into map m. Returns one report row per span."""
    wet = m.wet(items)
    spans, seen = [], set()
    for edge in networks["edges"]:
        for span in edge.get("bridges", []):
            key = tuple(map(tuple, span["cells"]))
            if key not in seen:
                seen.add(key)
                spans.append({**span, "width": edge["width"], "tier": edge["tier"]})
                for x, y in span["cells"]:
                    wet[y, x] = True
    tiles = uotiles.load()
    decks = _joined(spans)
    low = _crowded([deck for deck, _ in decks])
    plans = []
    for k, (deck, _) in enumerate(decks):
        # the dry ground around both ends, in a window that holds them
        xs, ys = zip(deck["a"], deck["b"])
        x0, y0 = max(0, min(xs) - 4), max(0, min(ys) - 4)
        window = np.s_[y0:max(ys) + 5, x0:max(xs) + 5]
        near = np.zeros(wet[window].shape, bool)
        for x, y in zip(xs, ys):
            near[max(0, y - 4 - y0):y + 5 - y0, max(0, x - 4 - x0):x + 5 - x0] = True
        around = tiles.ground[m.tile[window]][near & ~wet[window]]
        plans.append(plan(m.z, wet, deck, tiles, sandy=_mostly(around, "beach"), seed=seed + k, city=bool((around == uotiles.GROUND.index("paved")).any()), low=k in low))
    # a deck that lies under another needs no bridge of its own
    under = [{(x, y) for x, y, *_ in p["cells"]} if p["ok"] else set() for p in plans]
    inside = {k for k, (deck, _) in enumerate(decks) for j, cells in enumerate(under)
              if j != k and {tuple(c) for c in (*deck["cells"], deck["a"], deck["b"])} <= cells and (len(under[k]), k) < (len(cells), j)}
    # a rail never stands on a road, such as a second one that runs along the bank
    lanes = {tuple(p) for edge in networks["edges"] if edge["class"] in ("road", "trail") for p in edge["path"]}
    rows, kept = [], []
    for k, ((_, members), p) in enumerate(zip(decks, plans)):
        if k in inside:
            continue
        kept.append(p)
        if p["ok"]:
            p["rows"] = [r for r in p["rows"] if (r[0], r[1]) not in lanes or not int(items.item_flags[r[3]]) & IMPASSABLE]
            p["rails"] = [r for r in p["rails"] if (r[0], r[1]) not in lanes]
        for n, span in enumerate(members):
            rows.append({**span, "ok": p["ok"], **({"style": p["style"], "deck_z": p["deck_z"], "rails": [] if n else p["rails"]} if p["ok"] else {"why": p["why"]})})
    apply(m, kept, items.item_wet)
    return rows


def _crowded(decks, room=26):
    """The decks with another one so close that two ramps would run into each other; they are built low, without ramps."""
    out = set()
    for i, one in enumerate(decks):
        for j, two in enumerate(decks[:i]):
            if min(max(abs(p[0] - q[0]), abs(p[1] - q[1])) for p in (one["a"], one["b"]) for q in (two["a"], two["b"])) < room:
                out |= {i, j}
    return out


def _joined(spans, gap=12):
    """One deck per group of spans that follow each other in line with too little bank between them for two ramps:
    [(deck span, its spans)]."""
    order = sorted(spans, key=lambda s: min(s["a"][s["axis"] == "y"], s["b"][s["axis"] == "y"]))
    groups = []
    for span in order:
        i = 0 if span["axis"] == "x" else 1
        lo, hi = sorted((span["a"], span["b"]), key=lambda c: c[i])
        for group in groups:
            if group["axis"] == span["axis"] and 0 <= lo[i] - group["hi"][i] <= gap and abs(lo[1 - i] - group["hi"][1 - i]) <= 1:
                group["hi"] = hi
                group["members"].append(span)
                break
        else:
            groups.append({"axis": span["axis"], "lo": lo, "hi": hi, "members": [span]})
    out = []
    for group in groups:
        first = group["members"][0]
        if len(group["members"]) == 1:
            out.append((first, group["members"]))
            continue
        i = 0 if group["axis"] == "x" else 1
        a, b = list(group["lo"]), list(group["lo"])
        b[i] = group["hi"][i]
        a[1 - i] = b[1 - i] = round((group["lo"][1 - i] + group["hi"][1 - i]) / 2)
        cells = [[c, a[1]] if i == 0 else [a[0], c] for c in range(a[i] + 1, b[i])]
        out.append(({**first, "a": a, "b": b, "cells": cells, "width": max(s["width"] for s in group["members"])}, group["members"]))
    return out


def _mostly(ground, name):
    ground = ground[~np.isin(ground, [uotiles.GROUND.index(g) for g in ("unknown", "water", "dirt", "paved")])]
    return bool(len(ground)) and int(np.bincount(ground).argmax()) == uotiles.GROUND.index(name)


def choose_style(tier, width, length, span_wet, sandy=False, city=False):
    """Rope bridges on trails, wood on small roads, stone or sandstone on highways, wide roads and long spans."""
    if tier == "trail":
        return "rope" if span_wet >= 4 else "small_wood"
    if city or tier == "highway" or width >= 5 or length >= 24:
        return "sandstone" if sandy else "stone"
    return "small_wood" if length <= 12 and width <= 3 else "wood"


def _hash(x, y, seed):
    return (x * 73856093 ^ y * 19349663 ^ seed * 83492791) & 0x7FFFFFFF


def footprint(c, width, pad):
    ax = np.array([1, 0]) if c["axis"] == "x" else np.array([0, 1])
    lat = np.array([0, 1]) if c["axis"] == "x" else np.array([1, 0])
    a = np.array(c["a"])
    b = np.array(c["b"])
    if (b - a) @ ax < 0:
        a, b = b, a
    n = int((b - a) @ ax) + 1
    wd = width + pad
    lo = -(wd // 2)
    return a, b, ax, lat, n, wd, lo


def plan(m_z, m_wet, crossing, tiles, sandy=False, seed=0, city=False, style=None, low=False):
    """Plan one bridge. low: a level deck without a ramp. m_z: int grid of land z; m_wet: bool grid of water cells (tile or water static)."""
    H, W = m_z.shape
    c = crossing
    width = int(c.get("width", 3))
    span_wet = len(c.get("cells", [])) or 1
    a0 = np.array(c["a"])
    b0 = np.array(c["b"])
    n_guess = int(abs((b0 - a0)).sum()) + 1
    if style is None:
        style = choose_style(c.get("tier", "road"), width, n_guess, span_wet, sandy, city)
    S = tiles.bridges["styles"][style]
    width = int(min(max(width, S["min_width"]), S["max_width"]))
    pad = S["pad"]
    a, b, ax, lat, n, wd, lo = footprint(c, width, pad)
    axis = c["axis"]
    cells = []
    for t in range(n):
        for s in range(wd):
            p = a + ax * t + lat * (lo + s)
            cells.append((int(p[0]), int(p[1]), t, s))
    xs = np.array([p[0] for p in cells])
    ys = np.array([p[1] for p in cells])
    cable = "ropes" in S
    ext = 1 if cable else 0  # cable rows lie one cell outside the deck
    if xs.min() - ext < 0 or ys.min() - ext < 0 or xs.max() + ext >= W or ys.max() + ext >= H:
        return {"ok": False, "why": "outside the map", "style": style}
    za, zb = int(m_z[a[1], a[0]]), int(m_z[b[1], b[0]])
    lift = int(S.get("lift", 0))
    if style in ("stone", "sandstone") and n >= 20:
        lift = 15
    elif style == "small_wood" and n <= 4:
        lift = 0
    if low:
        lift = 0
    dz = max(za, zb, 0) + lift
    stairs = S.get("stairs", {}).get(axis)
    # each stair (height 5, stand = base + 2) can rise 4 per step; top stair at dz - 3 meets deck (stand = dz + 1) within STEP=2
    steps_lo = max(0, (dz - za + 4) // 4) if stairs and lift > 0 else 0
    steps_hi = max(0, (dz - zb + 4) // 4) if stairs and lift > 0 else 0
    if axis == "x":
        steps_lo = min(steps_lo, max(0, int(xs.min()) - 1))
        steps_hi = min(steps_hi, max(0, W - 2 - int(xs.max())))
    else:
        steps_lo = min(steps_lo, max(0, int(ys.min()) - 1))
        steps_hi = min(steps_hi, max(0, H - 2 - int(ys.max())))
    rows = []
    land = {}
    # abutments: grade the land beyond each stair/bank to meet the bottom stair (or deck if flat)
    for end, steps, sign in ((0, steps_lo, -1), (n - 1, steps_hi, 1)):
        base_z = (dz - 3 - (steps - 1) * 4) if steps > 0 else dz
        for k in range(1, steps + 1):
            tt = end + sign * k
            sz = dz + 1 - k * 4
            for s in range(wd):
                p = a + ax * tt + lat * (lo + s)
                if 0 <= p[0] < W and 0 <= p[1] < H:
                    land[(int(p[0]), int(p[1]))] = sz
        for k in range(0, 18):
            tt = end + sign * (steps + 1 + k)
            bound = 0 if k == 0 else ((k + 1) // 2 if k <= 4 else 2 + (k - 4))
            changed = False
            for s in range(wd):
                p = a + ax * tt + lat * (lo + s)
                if not (0 <= p[0] < W and 0 <= p[1] < H):
                    continue
                cur = land.get((int(p[0]), int(p[1])), int(m_z[p[1], p[0]]))
                new = int(np.clip(cur, base_z - bound, base_z + bound))
                if new != cur:
                    land[(int(p[0]), int(p[1]))] = new
                    changed = True
            if k >= 3 and not changed:
                break
    # a deck cell over dry ground: keep the ground just under the deck (raise pits, lower dry hummocks)
    for (x, y, t, s) in cells:
        if not m_wet[y, x]:
            cur = land.get((x, y), int(m_z[y, x]))
            if cur < dz - 1:
                land[(x, y)] = dz - 1
            elif cur > dz - 1:
                land[(x, y)] = dz - 1
    deck = S["deck"]
    rail = S.get("rail", {}).get(axis)
    rails = []
    for (x, y, t, s) in cells:
        rows.append((x, y, dz, deck[_hash(x, y, seed) % len(deck)], 0))
        edge = s == 0 or s == wd - 1
        if rail and edge and 0 < t < n - 1:
            rails.append((x, y, rail[(t + (s != 0)) % len(rail)]))
            rows.append((x, y, dz + S.get("rail_dz", 0), rails[-1][2], 0))
        over_water = bool(m_wet[y, x])
        if S.get("piers") and edge and ((over_water and (t % 6 == 3 or t in (1, n - 2))) or (lift > 0 and t in (0, n - 1))):
            floor = min(int(m_z[y, x]), -5) if over_water else (dz - 3 - max(steps_lo - 1, steps_hi - 1, 0) * 4)
            z = max(floor, dz - 40)
            while z <= dz - 10:
                rows.append((x, y, z, tiles.bridges["pier"], 0))
                z += 5
        if S.get("piles") and edge and over_water and t % 4 == 2 and 0 < t < n - 1:
            floor = min(int(m_z[y, x]), -5)
            z = max(floor, dz - 30)
            while z <= dz - 5:
                rows.append((x, y, z, tiles.bridges["pile"], 0))
                z += 5
        if S.get("lamps") and city and edge and t in (0, n - 1):
            rows.append((x, y, dz, tiles.bridges["lamp"], 0))
    stair_cells = []
    if stairs:
        s_lo, s_hi = pad // 2, wd - pad // 2
        for end, steps, sign, sid in ((0, steps_lo, -1, stairs[0]), (n - 1, steps_hi, 1, stairs[1])):
            for k in range(1, steps + 1):
                tt = end + sign * k
                sz = dz + 1 - k * 4
                for s in range(s_lo, s_hi):
                    p = a + ax * tt + lat * (lo + s)
                    if 0 <= p[0] < W and 0 <= p[1] < H:
                        rows.append((int(p[0]), int(p[1]), sz, sid, 0))
                        stair_cells.append((int(p[0]), int(p[1])))
    if cable:
        for side, srow in (("lo", lo - 1), ("hi", lo + wd)):
            rise, body, fall = S["ropes"][axis][side]
            r = min(len(rise), (n - 1) // 2)
            f = min(len(fall), n - 1 - r)
            for t in range(n):
                if t < r:
                    iid = rise[t]
                elif t >= n - f:
                    iid = fall[len(fall) - (n - t)]
                else:
                    iid = body
                p = a + ax * t + lat * srow
                rails.append((int(p[0]), int(p[1]), iid))
                rows.append((*rails[-1][:2], dz, iid, 0))
    clear = set()
    for (x, y) in [(p[0], p[1]) for p in cells] + stair_cells:
        for dx in (-2, -1, 0, 1, 2):
            for dy in (-2, -1, 0, 1, 2):
                clear.add((min(max(x + dx, 0), W - 1), min(max(y + dy, 0), H - 1)))
    return {"ok": True, "style": style, "axis": axis, "a": [int(a[0]), int(a[1])], "b": [int(b[0]), int(b[1])], "n": n,
            "wd": wd, "width": width, "deck_z": dz, "rows": rows, "land": land, "clear": clear,
            "cells": [(x, y, t, s) for x, y, t, s in cells], "rails": rails}


def apply(m, plans, wet_ids=None):
    """Write plans into map m: grade land, clear old statics (not water), add bridge statics."""
    st = m.statics
    keep = np.ones(len(st), bool)
    H, W = m.tile.shape
    clear = np.zeros((H, W), bool)
    for p in plans:
        if not p["ok"]:
            continue
        for (x, y) in p["clear"]:
            clear[y, x] = True
        for (x, y), z in p["land"].items():
            m.z[y, x] = z
    if len(st):
        on = clear[st["y"], st["x"]]
        if wet_ids is not None:
            on &= ~wet_ids[st["id"]]
        keep &= ~on
    m.statics = st[keep]
    rows = [r for p in plans if p["ok"] for r in p["rows"]]
    if rows:
        add = np.zeros(len(rows), dtype=m.statics.dtype)
        for f, col in zip(("x", "y", "z", "id", "hue"), zip(*rows)):
            add[f] = col
        m.statics = np.concatenate([m.statics, add])
    return m

"""Roofs from gable wings: one height rule and one piece rule, both read from stock and scored against every stock roof.

Height: each wing is a plain gable, one course (3 z) up per cell in from its two eaves; where wings overlap the higher
surface wins. 310 of 384 stock roofs are exactly one to five such wings, and 99.5% of all their cells (the rest are
chimney holes and roofs that run into another building). That gives gable, L, T, U, H, cross and courtyard roofs.
Stock has no pointed (hip or pyramid) roof, and cannot: the pieces named SW, NE, NW and SE are valleys (inside corners),
and no piece exists for a roof's outside corner. So a "hip" asked of the building generator becomes gables (`plan`).

Piece: the art follows from the heights of the eight neighbours (`roof_rules.json`, mined by `mine()` from the four
15-piece families: slate, tile, thatch, shingle). There is no table of corner pieces and nothing is patched afterwards.
"""
import collections
import json
from functools import lru_cache
from pathlib import Path

import numpy as np

RULES = Path(__file__).resolve().with_name("roof_rules.json")
STEP = 3
_A = ["ridge_y", "E", "W", "SW", "NE", "NW", "SE", "cap", "T_noS", "T_noN", "T_noE", "T_noW", "ridge_x", "S", "N"]
_B = ["E", "ridge_y", "W", "S", "ridge_x", "N", "SW", "NE", "NW", "SE", "cap", "T_noS", "T_noN", "T_noE", "T_noW"]
FAMILIES = {"slate": (0x595, _A), "tile": (0x5B3, _A), "shingle": (0x5C2, _A), "thatch": (0x5A4, _B)}
AROUND = ((0, -1), (1, 0), (0, 1), (-1, 0), (1, -1), (1, 1), (-1, 1), (-1, -1))  # N E S W NE SE SW NW


def item(material, role):
    base, roles = FAMILIES[material]
    return base + roles.index(role)


def role_of(i):
    for m, (base, roles) in FAMILIES.items():
        if base <= i < base + 15:
            return m, roles[i - base]
    return None


def pattern(cells, x, y, z):
    """The eight neighbours as + (a course up), = (level), - (a course down), . (no roof within a course)."""
    p = ""
    for dx, dy in AROUND:
        n = cells.get((x + dx, y + dy))
        zs = () if n is None else (n,) if isinstance(n, (int, np.integer)) else n
        d = [q - z for q in zs if q - z in (-STEP, 0, STEP)]
        p += "." if not d else "+" if STEP in d else "=" if 0 in d else "-"
    return p


@lru_cache(maxsize=1)
def rules():
    return json.loads(RULES.read_text(encoding="utf-8"))["rules"]


def _derived(p):
    """A joint stock never shows: the slope faces away from the higher neighbour; level runs are ridges."""
    up = {s for s, c in zip("NESW", p) if c == "+"}
    if len(up) >= 2:
        for a, b, r in (("N", "W", "SE"), ("N", "E", "SW"), ("S", "E", "NW"), ("S", "W", "NE")):
            if {a, b} <= up:
                return r if len(up) == 2 else {"N": "S", "S": "N", "E": "W", "W": "E"}[sorted(up)[0]]
        return "S" if "N" in up else "E"
    if up:
        return {"N": "S", "S": "N", "E": "W", "W": "E"}[up.pop()]
    level = {s for s, c in zip("NESW", p) if c == "="}
    if level <= {"N", "S"} and level:
        return "ridge_y"
    if level <= {"E", "W"} and level:
        return "ridge_x"
    if len(level) == 3:
        return "T_no" + ({"N", "E", "S", "W"} - level).pop()
    return "cap"


def piece(p, table=None):
    """(role, stock count) for a neighbour pattern; count 0 means derived, never seen in stock."""
    got = (table or rules()).get(p)
    if got:
        r = max(got, key=got.get)
        return r, got[r]
    return _derived(p), 0


def wing_cells(wing):
    """{(x, y): course} of one wing: {"box": [x0, y0, x1, y1] roof cells inclusive, "ridge": "x" or "y"}."""
    x0, y0, x1, y1 = wing["box"]
    out = {}
    for x in range(x0, x1 + 1):
        for y in range(y0, y1 + 1):
            a, b = min(x - x0, x1 - x), min(y - y0, y1 - y)
            out[(x, y)] = a if wing["ridge"] == "y" else b
    return out


def heights(wings):
    """Courses above the eave for every cell: the highest wing wins."""
    out = {}
    for w in wings:
        for c, k in wing_cells(w).items():
            out[c] = max(k, out.get(c, 0))
    return out


def join(wings):
    """Run each wing's ridge on under a wing it abuts or meets, as far as that wing's ridge, so the two roofs meet in
    valleys instead of ending at each other's eave. Cells stay inside the wings' own footprint."""
    foot = {c for w in wings for c in wing_cells(w)}
    out = []
    for i, w in enumerate(wings):
        x0, y0, x1, y1 = w["box"]
        ax = 0 if w["ridge"] == "x" else 1
        lo, hi = w["box"][ax], w["box"][ax + 2]
        for j, o in enumerate(wings):
            if i == j or o["ridge"] == w["ridge"]:
                continue
            c0, c1 = o["box"][1 - ax], o["box"][3 - ax]
            if c1 < w["box"][1 - ax] or c0 > w["box"][3 - ax]:
                continue                                    # the other wing does not lie across this one's end
            o0, o1 = o["box"][ax], o["box"][ax + 2]
            mid = (o0 + o1) // 2
            if o0 <= hi + 1 and hi < mid:
                hi = mid
            if o1 >= lo - 1 and lo > mid:
                lo = mid
        box = list(w["box"])
        box[ax], box[ax + 2] = lo, hi
        out.append({**w, "box": box})
    return out, foot


def pieces(material, zmap, table=None):
    """[(x, y, z, item, role, stock count)] for a map cell -> z. Where four ridges meet the cap sits one course lower,
    as in stock: its art is drawn a course higher than the other pieces."""
    cross = [c for c, z in zmap.items() if pattern(zmap, *c, z) == "====----"]
    zmap = {**zmap, **{c: zmap[c] - STEP for c in cross}}
    out = []
    for (x, y), z in sorted(zmap.items()):
        r, n = piece(pattern(zmap, x, y, z), table)
        out.append((x, y, z, item(material, r), r, n))
    return out


def roof(material, wings, base):
    """The whole roof of wings that share one eave height."""
    joined, foot = join(wings)
    return pieces(material, {c: base + STEP * k for c, k in heights(joined).items() if c in foot})


def wall_box(box):
    """Roof cells over a wall box: stock roofs overhang one cell east and south and stop inside the north and west wall."""
    x0, y0, x1, y1 = box
    return [x0 + 1, y0 + 1, x1 + 1, y1 + 1]


def _touch(a, b):
    """The side of wall box a on which wall box b stands ("N", "S", "E", "W"), or None."""
    over_x = min(a[2], b[2]) - max(a[0], b[0])
    over_y = min(a[3], b[3]) - max(a[1], b[1])
    if over_x > 0 and b[3] == a[1]:
        return "N"
    if over_x > 0 and b[1] == a[3]:
        return "S"
    if over_y > 0 and b[2] == a[0]:
        return "W"
    if over_y > 0 and b[0] == a[2]:
        return "E"
    return None


def plan(desc):
    """Give every pitched roof of a building description a stock shape: a gable whose ridge runs into the larger block
    it leans on, else along its longer side. The span across the ridge must be even (stock's ridge is one tile)."""
    rects = desc["rects"]
    area = lambda b: (b[2] - b[0]) * (b[3] - b[1])
    for r in rects:
        roof = r.get("roof")
        if not roof or roof.get("style") not in ("gable", "hip"):
            continue
        b = r["box"]
        w, h = b[2] - b[0], b[3] - b[1]
        want = roof.get("ridge") if roof["style"] == "gable" else None
        if want not in ("x", "y"):
            lean = [_touch(b, o["box"]) for o in rects if o is not r and o["storeys"] == r["storeys"] and area(o["box"]) > area(b)]
            lean = [s for s in lean if s]
            want = ("y" if lean[0] in "NS" else "x") if lean else ("x" if w > h else "y")
        even = {"x": h % 2 == 0, "y": w % 2 == 0}
        if not even[want]:
            want = "y" if want == "x" else "x"
        if not even[want]:
            raise ValueError(f"a pitched roof over {w}x{h} needs one even side: stock's ridge is one tile wide")
        roof["style"], roof["ridge"] = "gable", want
    return desc


def groups(desc):
    """Pitched rects that share eave height, material and a wall, as [(material key, eave z, [wings])]."""
    z0, step = desc.get("floor_z", 7), desc.get("storey_height", 20)
    todo = [r for r in desc["rects"] if (r.get("roof") or {}).get("style") == "gable"]
    out = []
    while todo:
        g = [todo.pop(0)]
        key = lambda r: (r["storeys"], r["roof"].get("material", desc["materials"].get("roof")))
        grew = True
        while grew:
            grew = False
            for r in list(todo):
                if key(r) == key(g[0]) and any(_touch(r["box"], q["box"]) for q in g):
                    g.append(r)
                    todo.remove(r)
                    grew = True
        out.append((key(g[0])[1], z0 + g[0]["storeys"] * step, [{"box": wall_box(r["box"]), "ridge": r["roof"]["ridge"]} for r in g]))
    return out


def fit_wings(cells):
    """The fewest gable wings that explain a stock roof {(x, y): z}: (wings with box, ridge, base; cells left over)."""
    x0, y0, b0 = min(x for x, _ in cells), min(y for _, y in cells), min(cells.values())
    S = np.full((max(y for _, y in cells) - y0 + 1, max(x for x, _ in cells) - x0 + 1), -1)
    for (x, y), z in cells.items():
        S[y - y0, x - x0] = (z - b0) // STEP
    cand, masks = [], []
    for ax in (0, 1):
        A = S if ax == 0 else S.T
        h, w = A.shape
        for a in range(w):
            for b in range(a + 2, w):
                D = A[:, a:b + 1] - np.minimum(np.arange(b - a + 1), np.arange(b - a, -1, -1))
                for base in range(int(A.max()) + 1):
                    ok = (D >= base).all(1)
                    if not ok.any():
                        break
                    edges = np.flatnonzero(np.diff(np.concatenate([[0], ok.view(np.int8), [0]])))
                    for y, e in zip(edges[::2], edges[1::2]):
                        eq = D[y:e] == base
                        if eq.sum() < 3:
                            continue
                        m = np.zeros_like(S, bool)
                        if ax == 0:
                            m[y:e, a:b + 1] = eq
                            box = [a, y, b, e - 1]
                        else:
                            m[a:b + 1, y:e] = eq.T
                            box = [y, a, e - 1, b]
                        cand.append({"box": [int(box[0]) + x0, int(box[1]) + y0, int(box[2]) + x0, int(box[3]) + y0], "ridge": "y" if ax == 0 else "x", "base": base})
                        masks.append(m)
    left, used = S >= 0, []
    while left.any() and masks:
        g = [int((m & left).sum()) for m in masks]
        k = int(np.argmax(g))
        if g[k] < 3:
            break
        used.append(cand[k])
        left = left & ~masks[k]
    return used, int(left.sum())


def rebuild(comp, table=None):
    """Rebuild one stock roof from its wings alone and compare it piece by piece; None when two roofs share a cell."""
    zs = {(x, y): (z, r) for x, y, z, r in comp}
    if len(zs) != len(comp):
        return None
    base = min(z for z, _ in zs.values())
    wings, _left = fit_wings({c: z for c, (z, _r) in zs.items()})
    hs = {}
    for w in wings:
        for c, k in wing_cells(w).items():
            if c in zs:
                hs[c] = max(hs.get(c, 0), k + w["base"])
    zmap = {c: base + STEP * k for c, k in hs.items()}
    ours = {c: (z, piece(pattern(zmap, *c, z), table)[0]) for c, z in zmap.items()}
    miss_z = sorted(c for c in zs if c not in ours or ours[c][0] != zs[c][0])
    miss_p = sorted(c for c in zs if c in ours and ours[c][0] == zs[c][0] and ours[c][1] != zs[c][1])
    return {"cells": len(zs), "wings": wings, "height_misses": miss_z, "piece_misses": miss_p, "ours": ours, "stock": zs}


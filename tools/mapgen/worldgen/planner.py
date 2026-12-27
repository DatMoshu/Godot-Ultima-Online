"""Road network planner: settlement graph, terrain-hugging routes, smooth centre lines, axis-aligned bridge crossings.

Reads terrain arrays and stopping places and returns the centre lines, links and bridge spans; roads.py turns them into
the world's networks.

Pieces
  rng_pairs         Relative Neighbourhood Graph of a point set (Euclidean metric)
  Terrain           cost surface, hard blocks, river crossing mask
  route / route_to  minimum cost routes (skimage MCP) inside a search window
  fix_crossings     every wet run becomes a straight, axis-aligned span between dry banks with pinned approaches
  smooth            Laplacian relaxation: no 90 degree elbows, pinned cells (existing roads, bridges) stay put
  plan              the whole network (highway > road > trail), loops, detour pruning, sea lanes
"""
import math

import numpy as np
from scipy import ndimage
from skimage.draw import line as _line
from skimage.graph import MCP_Geometric

TIER_NAMES = {1: "trail", 2: "road", 3: "highway"}
TIER_OF = {v: k for k, v in TIER_NAMES.items()}
ELBOW_DEG = 72.0      # a turn this sharp between 4-tile chords is an elbow: a 90 degree corner on the tile grid measures 75, a corner rounded with radius 4 measures 57
RANK = {"city": 4, "town": 3, "village": 2, "hamlet": 1}
TIER_WIDTH = {"highway": 3, "road": 2, "trail": 1}
NB8 = ((-1, -1), (0, -1), (1, -1), (-1, 0), (1, 0), (-1, 1), (0, 1), (1, 1))

DEFAULTS = {
    "max_slope": 12, "slope_cost": 3.0, "forest_cost": 1.2, "mountain_cost": 12.0, "swamp_cost": 5.0,
    "river_cost": 22.0, "max_span": 12, "bank_pad": 8, "bank_dz": 3, "reuse": 0.28, "max_detour": 1.6,
    "window": 110, "clearance": 7.0, "clearance_cost": 4.0, "smooth_iters": 90, "far_detour": 3.5,
}


# ----------------------------------------------------------------------------------------------- graph helpers
def rng_pairs(pts):
    """Relative Neighbourhood Graph edges (i, j), i < j, of the (n, 2) points."""
    pts = np.asarray(pts, float)
    n = len(pts)
    if n < 2:
        return []
    d = np.hypot(pts[:, None, 0] - pts[None, :, 0], pts[:, None, 1] - pts[None, :, 1])
    out = []
    for i in range(n):
        for j in range(i + 1, n):
            m = np.maximum(d[i], d[j])
            m[i] = m[j] = np.inf
            if not (m < d[i, j]).any():
                out.append((i, j))
    return out


def gabriel_pairs(pts):
    """Gabriel graph edges (i, j), i < j: no other point inside the circle on the segment as diameter (a superset of
    the RNG, with more loops)."""
    pts = np.asarray(pts, float)
    n = len(pts)
    out = []
    for i in range(n):
        for j in range(i + 1, n):
            m = 0.5 * (pts[i] + pts[j])
            r2 = 0.25 * float(((pts[i] - pts[j]) ** 2).sum())
            d2 = ((pts - m) ** 2).sum(1)
            d2[i] = d2[j] = np.inf
            if not (d2 < r2 * 0.999).any():
                out.append((i, j))
    return out


def components(n, pairs):
    parent = list(range(n))

    def find(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i
    for a, b in pairs:
        parent[find(a)] = find(b)
    return [find(i) for i in range(n)]


def turn_angles(path, chord=4):
    """Turn angle (degrees) at every vertex of a polyline resampled every half tile: the angle between the directions
    of the chords `chord` tiles back and `chord` tiles forward."""
    p = resample(np.asarray(path, float), 0.5)
    k = int(chord * 2)
    if len(p) < 2 * k + 1:
        return np.zeros(0)
    a = p[k:-k] - p[:-2 * k]
    b = p[2 * k:] - p[k:-k]
    return np.degrees(np.abs(np.arctan2(a[:, 0] * b[:, 1] - a[:, 1] * b[:, 0], (a * b).sum(1))))


def resample(p, step=1.0):
    if len(p) < 2:
        return p
    seg = np.hypot(*np.diff(p, axis=0).T)
    t = np.concatenate([[0], np.cumsum(seg)])
    if t[-1] < 1e-9:
        return p[:1]
    n = max(int(round(t[-1] / step)), 1)
    u = np.linspace(0, t[-1], n + 1)
    return np.stack([np.interp(u, t, p[:, 0]), np.interp(u, t, p[:, 1])], 1)


def to_cells(pts):
    """Float polyline -> contiguous list of integer (x, y) cells (8-connected, no repeats)."""
    out = []
    q = np.rint(np.asarray(pts, float)).astype(int)
    for a, b in zip(q[:-1], q[1:]):
        rr, cc = _line(int(a[1]), int(a[0]), int(b[1]), int(b[0]))
        for y, x in zip(rr, cc):
            c = (int(x), int(y))
            if not out or out[-1] != c:
                out.append(c)
    if not out and len(q):
        out = [(int(q[0][0]), int(q[0][1]))]
    return out


# ----------------------------------------------------------------------------------------------- terrain
ROAD_FRAME = 12  # cells between a road and the map border


class Terrain:
    """Everything the router needs, built from plain arrays.

    wet      water a road cannot cross except by bridge (ocean, lake, river)
    river    the part of `wet` a road may bridge when narrow
    slope    per cell gradient raster (any unit; cfg max_slope is in the same unit)
    biome    array of biome names per cell (object/str array) or None
    """

    def __init__(self, wet, river, slope, height, biome=None, cfg=None):
        self.cfg = {**DEFAULTS, **(cfg or {})}
        c = self.cfg
        self.shape = wet.shape
        self.wet, self.river = wet.astype(bool), (river & wet).astype(bool)
        self.slope = slope.astype(np.float32)
        self.height = height.astype(np.float32)
        base = 1.0 + c["slope_cost"] * np.minimum(self.slope, 20) / 4.0
        if biome is not None:
            names = np.asarray(biome).astype(str)
            for name, extra in (("dense_forest", c["forest_cost"] * 2), ("forest", c["forest_cost"]),
                                ("jungle", c["forest_cost"] * 2.5), ("high_mountain", c["mountain_cost"] * 2),
                                ("mountain", c["mountain_cost"]), ("swamp", c["swamp_cost"]),
                                ("wetland", c["swamp_cost"]), ("snow", 1e3), ("lava", 1e3)):
                m = names == name
                base = np.where(m, base + extra, base)
        self.base = base.astype(np.float64)
        dry = ~self.wet
        self.steep = self.slope > c["max_slope"]
        snow_summit = np.zeros(self.shape, dtype=bool)
        if biome is not None:
            snow_summit = (np.asarray(biome).astype(str) == "snow") & (self.height >= c.get("snow_summit_z", 35))
        # a road shoulder must fit: block cells next to nothing, only steep ground, snow summits and non-bridgeable water
        halfw = ndimage.distance_transform_edt(self.river) if self.river.any() else np.zeros(self.shape)
        self.bridgeable = self.river & (halfw <= c["max_span"] / 2.0)
        self.blocked = (self.wet & ~self.bridgeable) | self.steep | snow_summit
        # land may run off the map; a road along its very edge could not be walked
        frame = np.ones(self.shape, dtype=bool)
        frame[ROAD_FRAME:-ROAD_FRAME, ROAD_FRAME:-ROAD_FRAME] = False
        self.blocked |= frame
        self.clearance = ndimage.distance_transform_edt(dry & ~self.steep)

    def cost_surface(self):
        c = self.base.copy()
        # keep clear of cliffs and shores: a route that hugs an obstacle cannot be rounded into a curve afterwards
        d = ndimage.distance_transform_edt(~self.blocked)
        c += self.cfg["clearance_cost"] * np.clip(self.cfg["clearance"] - d, 0, None) / self.cfg["clearance"]
        c[self.bridgeable] = self.cfg["river_cost"] + self.base[self.bridgeable]
        c[self.blocked] = np.inf
        return c

    def walkable(self, x, y):
        h, w = self.shape
        return 0 <= x < w and 0 <= y < h and not self.blocked[y, x]


# ----------------------------------------------------------------------------------------------- routing
def _window(shape, a, b, margin):
    h, w = shape
    if margin is None:
        return 0, 0, w, h
    x0, x1 = min(a[0], b[0]) - margin, max(a[0], b[0]) + margin + 1
    y0, y1 = min(a[1], b[1]) - margin, max(a[1], b[1]) + margin + 1
    return max(x0, 0), max(y0, 0), min(x1, w), min(y1, h)


def route(cost, a, b, margin=110):
    """Least cost 8-connected path a -> b (x, y) cells, or None. Widens the window once if the first fails."""
    for m in ([margin, None] if margin is not None else [None]):
        x0, y0, x1, y1 = _window(cost.shape, a, b, m)
        sub = cost[y0:y1, x0:x1]
        sa, sb = (a[1] - y0, a[0] - x0), (b[1] - y0, b[0] - x0)
        if not (np.isfinite(sub[sa]) and np.isfinite(sub[sb])):
            return None
        mcp = MCP_Geometric(sub, fully_connected=True)
        costs, _ = mcp.find_costs([sa], [sb])
        if np.isfinite(costs[sb]):
            return [(int(x) + x0, int(y) + y0) for y, x in mcp.traceback(sb)]
    return None


def route_to(cost, a, goal_mask, margin=140):
    """Least cost path from a to the nearest cell of goal_mask; returns the path or None."""
    h, w = cost.shape
    ys, xs = np.nonzero(goal_mask)
    if not len(xs):
        return None
    d = np.hypot(xs - a[0], ys - a[1])
    near = float(d.min())
    for m in (int(near) + margin, None):
        if m is None:
            x0, y0, x1, y1 = 0, 0, w, h
        else:
            x0, x1, y0, y1 = max(a[0] - m, 0), min(a[0] + m + 1, w), max(a[1] - m, 0), min(a[1] + m + 1, h)
        sub, gm = cost[y0:y1, x0:x1], goal_mask[y0:y1, x0:x1]
        if not gm.any() or not np.isfinite(sub[a[1] - y0, a[0] - x0]):
            continue
        mcp = MCP_Geometric(sub, fully_connected=True)
        costs, _ = mcp.find_costs([(a[1] - y0, a[0] - x0)])
        g = np.where(gm & np.isfinite(costs), costs, np.inf)
        if np.isfinite(g).any():
            end = np.unravel_index(int(np.argmin(g)), g.shape)
            return [(int(x) + x0, int(y) + y0) for y, x in mcp.traceback(end)]
    return None


# ----------------------------------------------------------------------------------------------- crossings
def _run(mask, x, y, dx, dy, limit):
    """Cells of the wet run through (x, y) along (dx, dy) in `mask`: (first_wet, last_wet) or None."""
    h, w = mask.shape
    if not mask[y, x]:
        return None
    x0, y0 = x, y
    for _ in range(limit):
        nx, ny = x0 - dx, y0 - dy
        if 0 <= nx < w and 0 <= ny < h and mask[ny, nx]:
            x0, y0 = nx, ny
        else:
            break
    x1, y1 = x, y
    for _ in range(limit):
        nx, ny = x1 + dx, y1 + dy
        if 0 <= nx < w and 0 <= ny < h and mask[ny, nx]:
            x1, y1 = nx, ny
        else:
            break
    return (x0, y0), (x1, y1)


def find_span(terr, mx, my, shifts=range(0, 4)):
    """Best straight axis-aligned span over the river near (mx, my).

    Returns dict(axis, wet=[cells], a, b, pre, post) with a, b the first dry cells beyond the water and pre/post the
    straight approach cells (bank_pad each side) or None. Axis 'x' runs east-west along a row, 'y' north-south."""
    c = terr.cfg
    h, w = terr.shape
    wet = terr.wet
    best = None
    pad = c["bank_pad"]
    for t in sorted({s * k for s in (1, -1) for k in shifts}, key=abs):
        for axis, (dx, dy) in (("x", (1, 0)), ("y", (0, 1))):
            x, y = (mx, my + t) if axis == "x" else (mx + t, my)
            if not (0 <= x < w and 0 <= y < h):
                continue
            if not wet[y, x]:
                # nudge to the nearest wet cell along the axis (the shift may fall on a bank)
                for k in range(1, 7):
                    for s in (1, -1):
                        px, py = x + s * k * dx, y + s * k * dy
                        if 0 <= px < w and 0 <= py < h and wet[py, px]:
                            x, y = px, py
                            break
                    else:
                        continue
                    break
                else:
                    continue
            r = _run(wet, x, y, dx, dy, c["max_span"] + 4)
            if r is None:
                continue
            (x0, y0), (x1, y1) = r
            n = abs(x1 - x0) + abs(y1 - y0) + 1
            if n > c["max_span"] or not (terr.river[y0, x0] and terr.river[y1, x1]):
                continue
            ax_, ay_ = x0 - dx, y0 - dy      # dry bank cells
            bx_, by_ = x1 + dx, y1 + dy
            ok = True
            pre, post = [], []
            for k in range(pad + 1):
                px, py = ax_ - k * dx, ay_ - k * dy
                qx, qy = bx_ + k * dx, by_ + k * dy
                if not (0 <= px < w and 0 <= py < h and 0 <= qx < w and 0 <= qy < h) or terr.blocked[py, px] or terr.blocked[qy, qx] or wet[py, px] or wet[qy, qx]:
                    ok = False
                    break
                pre.append((px, py)); post.append((qx, qy))
            if not ok:
                continue
            dz = abs(float(terr.height[ay_, ax_]) - float(terr.height[by_, bx_]))
            if dz > c["bank_dz"]:
                continue
            # the cells beside the deck must not be steep either: a level deck over a gorge is fine, a cliff end is not
            score = n + 0.6 * abs(t) + dz
            if best is None or score < best[0]:
                cells = [(x0 + k * dx, y0 + k * dy) for k in range(n)]
                best = (score, {"axis": axis, "wet": cells, "a": (ax_, ay_), "b": (bx_, by_), "pre": pre[::-1], "post": post,
                                "length": n})
        if best is not None and best[0] < 6 + abs(t) * 0.6 and abs(t) >= 2:
            break
    return best[1] if best else None


def _bezier(terr, p0, t0, p1, t1, factors=(0.45, 0.35, 0.25, 0.15)):
    """Cells of a cubic Bezier from p0 (leaving along t0) to p1 (arriving along t1): the road curves into and out of a
    straight span with no corner. Handles shrink until the curve stays on dry, unblocked ground; None if none does."""
    p0, p1 = np.asarray(p0, float), np.asarray(p1, float)
    t0, t1 = np.asarray(t0, float), np.asarray(t1, float)
    t0 = t0 / max(np.linalg.norm(t0), 1e-9)
    t1 = t1 / max(np.linalg.norm(t1), 1e-9)
    dist = float(np.linalg.norm(p1 - p0))
    if dist < 2:
        return to_cells([p0, p1])
    h, w = terr.shape
    bad = terr.blocked | terr.wet
    for f in factors:
        c1, c2 = p0 + t0 * dist * f, p1 - t1 * dist * f
        u = np.linspace(0, 1, int(dist * 2) + 3)[:, None]
        pts = (1 - u) ** 3 * p0 + 3 * (1 - u) ** 2 * u * c1 + 3 * (1 - u) * u ** 2 * c2 + u ** 3 * p1
        cells = to_cells(pts)
        xs, ys = np.array(cells).T
        if xs.min() >= 0 and ys.min() >= 0 and xs.max() < w and ys.max() < h and not bad[ys, xs].any():
            return cells
    return None


def _curve(terr, p0, t0, seq, limit=52.0):
    """Curve from p0 into the span cells seq (seq[0] .. seq[-1], a straight run): the longest straight pad whose joining
    Bezier turns no more than `limit` degrees. Returns (connector cells or None, first seq index used)."""
    pad_cells = len(seq)
    best = None
    for start in range(0, max(pad_cells // 2, 1), 2):
        t1 = np.subtract(seq[min(start + 3, pad_cells - 1)], seq[start]).astype(float)
        conn = _bezier(terr, p0, t0, seq[start], t1)
        if conn is None:
            continue
        ang = turn_angles(conn + [seq[start]] + list(seq[start + 1:start + 10]), 3)
        worst = float(ang.max()) if len(ang) else 0.0
        if best is None or worst < best[0]:
            best = (worst, conn, start)
        if worst <= limit:
            return conn, start
    return (best[1], best[2]) if best else (None, 0)


def _curve_out(terr, seq, target, tB, limit=52.0):
    """Curve out of the span cells seq (a straight run, travelled seq[0] -> seq[-1]) to `target`: the longest straight pad
    whose Bezier turns no more than `limit` degrees. Returns (connector cells or None, number of seq cells kept)."""
    best = None
    n = len(seq)
    for cut in range(0, max(n // 2, 1), 2):
        q = seq[n - 1 - cut]
        t0 = np.subtract(q, seq[max(n - 1 - cut - 3, 0)]).astype(float)
        conn = _bezier(terr, q, t0, target, tB)
        if conn is None:
            continue
        ang = turn_angles(list(seq[max(n - 1 - cut - 9, 0):n - cut]) + conn, 3)
        worst = float(ang.max()) if len(ang) else 0.0
        if best is None or worst < best[0]:
            best = (worst, conn, n - cut)
        if worst <= limit:
            return conn, n - cut
    return (best[1], best[2]) if best else (None, n)


def fix_crossings(terr, path, committed=None, fail=None):
    """Replace every wet run of a cell path by a straight axis-aligned span. Returns (path, pinned, crossings) or None.

    pinned[i] marks path cells that smoothing must not move (the span and its bank approaches); `committed` is a bool
    raster of existing road cells: a wet run that is already a committed bridge is kept as it is."""
    wet = terr.wet
    path = list(path)
    pinned = [False] * len(path)
    out, pin, crossings = [], [], []
    i = 0
    n = len(path)
    while i < n:
        x, y = path[i]
        if not wet[y, x]:
            out.append(path[i]); pin.append(pinned[i]); i += 1
            continue
        j = i
        while j < n and wet[path[j][1], path[j][0]]:
            j += 1
        if committed is not None and committed[y, x]:
            for k in range(i, j):
                out.append(path[k]); pin.append(True)
            i = j
            continue
        run = path[i:j]
        mx, my = (int(round(np.mean([p[0] for p in run]))), int(round(np.mean([p[1] for p in run]))))
        span = find_span(terr, mx, my)
        if span is None:
            if fail is not None:
                fail.append((mx, my))
            return None
        # a road that runs along the river instead of at it cannot be turned onto a perpendicular bridge without an
        # elbow: refuse the crossing and let the router find another place
        axv = np.array([1.0, 0.0]) if span["axis"] == "x" else np.array([0.0, 1.0])
        for dv in (np.subtract(path[max(i - 1, 0)], path[max(i - 8, 0)]), np.subtract(path[min(j + 7, n - 1)], path[min(j, n - 1)])):
            dv = np.asarray(dv, float)
            if np.linalg.norm(dv) > 1e-9 and abs(float(dv @ axv)) / np.linalg.norm(dv) < terr.cfg.get("cross_cos", 0.62):
                if fail is not None:
                    fail.append((mx, my))
                return None
        # the span is walked from the side the path arrives on
        seq = span["pre"] + [span["a"]] + span["wet"] + [span["b"]] + span["post"]
        last = out[-1] if out else path[max(i - 1, 0)]
        if math.dist(last, seq[0]) > math.dist(last, seq[-1]):
            seq = seq[::-1]
        d_run = np.subtract(seq[min(len(seq) - 1, 3)], seq[0]).astype(float)
        # drop the approach cells the span replaces (those within 10 tiles of its start)
        keep = len(out)
        while keep > 0 and math.dist(out[keep - 1], seq[0]) < 10 and not pin[keep - 1] and len(out) - keep < 14:
            keep -= 1
        out, pin = out[:keep], pin[:keep]
        if out:
            best = None
            for cut in range(0, 33, 3):               # also try joining further back: a V in the approach is cut out
                k0 = len(out) - 1 - cut
                if k0 < 6 or (cut and pin[k0 + 1]):
                    break
                tA = np.subtract(out[k0], out[k0 - 5])
                if abs(tA[0]) + abs(tA[1]) == 0:
                    tA = np.subtract(seq[0], out[k0])
                conn, st = _curve(terr, out[k0], tA, seq)
                if conn is None and cut:
                    continue
                trial = out[max(k0 - 9, 0):k0 + 1] + (conn or [])[1:] + list(seq[st:st + 10])
                ang = turn_angles(trial, 3)
                worst = float(ang.max()) if len(ang) else 0.0
                score = worst + 0.15 * cut
                if best is None or score < best[0]:
                    best = (score, k0, conn, st)
                if worst <= 45:
                    break
            _sc, k0, conn, st = best if best else (0, len(out) - 1, None, 0)
            out, pin = out[:k0 + 1], pin[:k0 + 1]
            seq = seq[st:]
            for c_ in (conn if conn is not None else to_cells([out[-1], seq[0]]))[1:-1]:
                out.append(c_); pin.append(conn is not None)
        # skip original cells within 10 tiles of the span's far end, then curve out to the first one beyond
        k = j
        while k < n and k - j < 16 and math.dist(path[k], seq[-1]) < 10:
            k += 1
        conn, keep_n = None, len(seq)
        if k < n:
            tB = np.subtract(path[min(k + 3, n - 1)], path[k])
            if abs(tB[0]) + abs(tB[1]) == 0:
                tB = np.subtract(path[k], seq[-1])
            conn, keep_n = _curve_out(terr, seq, path[k], tB)
        seq = seq[:keep_n]
        for c_ in seq:
            out.append(c_); pin.append(True)
        crossings.append({"kind": "bridge", "axis": span["axis"], "cells": [list(c_) for c_ in span["wet"]],
                          "a": list(span["a"]), "b": list(span["b"]), "length": span["length"]})
        i = k
        if k < n:
            for c_ in (conn if conn is not None else to_cells([seq[-1], path[k]]))[1:-1]:
                out.append(c_); pin.append(conn is not None)
    # remove immediate backtracks (A, B, A) and consecutive duplicates; keep the pinned flag
    clean, cp = [], []
    for c_, p_ in zip(out, pin):
        if clean and clean[-1] == c_:
            cp[-1] = cp[-1] or p_
            continue
        if len(clean) >= 2 and clean[-2] == c_:
            clean.pop(); cp.pop()
            continue
        clean.append(c_); cp.append(p_)
    return clean, cp, crossings


def routed_path(terr, cost, a, b=None, goal_mask=None, committed=None, margin=110, tries=6, pre=None):
    """Route a -> b (or to the nearest cell of goal_mask), make every wet run a legal span. When a crossing has no
    legal site, forbid the neighbourhood and route again. Returns (cells, pinned, crossings) or None."""
    cost = cost.copy()
    h, w = cost.shape
    sites = []
    for _ in range(tries):
        raw = route(cost, a, b, margin) if b is not None else route_to(cost, a, goal_mask, margin + 30)
        if raw is None:
            return None
        if pre is not None:
            raw = pre(raw)
        fail = []
        fx = fix_crossings(terr, raw, committed, fail)
        if fx is not None:
            return fx
        if not fail:
            return None
        mx, my = fail[0]
        sites.append((mx, my))
        r = 9
        cost[max(my - r, 0):my + r + 1, max(mx - r, 0):mx + r + 1][terr.wet[max(my - r, 0):my + r + 1, max(mx - r, 0):mx + r + 1]] = np.inf
    for site in sites if b is not None else ():
        found = _route_by_way_of(terr, cost, a, b, site, committed, margin)
        if found is not None:
            return found
    return None


def _route_by_way_of(terr, cost, a, b, site, committed, margin):
    """a -> the straight span at `site` -> b, for a road that otherwise only runs along the river; None if it cannot."""
    span = find_span(terr, *site)
    if span is None:
        return None
    seq = span["pre"] + [span["a"]] + span["wet"] + [span["b"]] + span["post"]
    if math.dist(a, seq[0]) + math.dist(seq[-1], b) > math.dist(a, seq[-1]) + math.dist(seq[0], b):
        seq = seq[::-1]
    parts = []
    for p, q in ((a, seq[0]), (seq[-1], b)):
        raw = route(cost, p, q, margin)
        fixed = fix_crossings(terr, raw, committed) if raw is not None else None
        if fixed is None:
            return None
        parts.append(fixed)
    (c1, p1, x1), (c2, p2, x2) = parts
    crossing = {"kind": "bridge", "axis": span["axis"], "cells": [list(c) for c in span["wet"]], "a": list(span["a"]), "b": list(span["b"]), "length": span["length"]}
    middle = seq[1:-1]
    return c1 + middle + c2, p1 + [True] * len(middle) + p2, x1 + [crossing] + x2


# ----------------------------------------------------------------------------------------------- smoothing
def smooth(terr, cells, pinned, iters=90):
    """Relax a cell path into a smooth centre line. Pinned cells stay; no moved vertex may enter blocked ground or
    water. Returns the dense integer cell path (endpoints unchanged)."""
    if len(cells) < 4:
        return list(cells)
    p = np.asarray(cells, float)
    pin = np.asarray(pinned, bool)
    pin[0] = pin[-1] = True
    h, w = terr.shape
    blocked = terr.blocked | terr.wet

    def free_at(q):
        xi = np.clip(np.rint(q[:, 0]).astype(int), 0, w - 1)
        yi = np.clip(np.rint(q[:, 1]).astype(int), 0, h - 1)
        return ~blocked[yi, xi]

    for it in range(iters):
        nxt = p.copy()
        mid = 0.5 * (p[:-2] + p[2:])
        lam = 0.55
        cur = p[1:-1]
        taken = np.zeros(len(cur), bool)
        for f in (1.0, 0.5, 0.25):            # a vertex that cannot take the full step takes a part of it
            cand = cur + (lam * f) * (mid - cur)
            ok = free_at(cand) & ~pin[1:-1] & ~taken
            nxt[1:-1][ok] = cand[ok]
            taken |= ok
        p = nxt
    # distance-limited: the relaxed polyline can sag between pinned runs; resample, then check dry cells
    q = resample(p, 1.0)
    q[0], q[-1] = p[0], p[-1]
    out = to_cells(q)
    xs, ys = np.array(out).T
    if blocked[ys, xs].any():
        bad = blocked[ys, xs]
        # fall back, vertex by vertex, to the unsmoothed path where a smoothed cell is not allowed
        orig = to_cells(cells)
        if blocked[np.array(orig)[:, 1], np.array(orig)[:, 0]].all() or True:
            keep_q = q.copy()
            for _ in range(8):
                xs, ys = np.rint(keep_q[:, 0]).astype(int), np.rint(keep_q[:, 1]).astype(int)
                bad = blocked[np.clip(ys, 0, h - 1), np.clip(xs, 0, w - 1)]
                if not bad.any():
                    break
                keep_q = _heal(keep_q, bad, np.asarray(cells, float))
            out = to_cells(keep_q)
    return out


def _heal(q, bad, orig):
    """Move bad vertices of q onto the nearest original path point."""
    from scipy.spatial import cKDTree
    t = cKDTree(orig)
    _, idx = t.query(q[bad])
    q = q.copy()
    q[bad] = orig[idx]
    return q


def _quad_fillet(terr, p0, apex, p2):
    """Quadratic Bezier from p0 through control point apex to p2; returns integer cells if all dry & unblocked."""
    p0, apex, p2 = np.asarray(p0, float), np.asarray(apex, float), np.asarray(p2, float)
    n = max(int(math.dist(p0, apex) + math.dist(apex, p2)) * 2, 8)
    ts = np.linspace(0.0, 1.0, n)[:, None]
    pts = (1 - ts) ** 2 * p0 + 2 * ts * (1 - ts) * apex + ts ** 2 * p2
    cells = to_cells(pts)
    h, w = terr.shape
    blocked = terr.blocked | terr.wet
    for x, y in cells:
        if not (0 <= x < w and 0 <= y < h) or blocked[y, x]:
            return None
    return cells


def round_elbows(terr, cells, pinned, passes=12):
    """Replace every remaining elbow (turn >= ELBOW_DEG over 4-tile chords) with a Bezier fillet through the cells
    around it, never touching pinned cells. Returns the cell list."""
    cells = list(cells)
    pinned = list(pinned)
    for _ in range(passes):
        ang = turn_angles(cells, 4)
        if not len(ang) or ang.max() < ELBOW_DEG:
            break
        p = resample(np.asarray(cells, float), 0.5)
        arr = np.asarray(cells, float)
        bad_idx = np.argsort(-ang)
        done = False
        for bi in bad_idx[:6]:
            if ang[bi] < ELBOW_DEG:
                break
            m_f = int(bi) + 8
            q = p[min(m_f, len(p) - 1)]
            m = int(np.argmin(np.hypot(arr[:, 0] - q[0], arr[:, 1] - q[1])))
            for R in (12, 10, 8, 6, 5, 4, 3):
                lo, hi = m - R, m + R
                if lo < 2 or hi > len(cells) - 3 or any(pinned[lo:hi + 1]):
                    continue
                t0 = np.subtract(cells[lo], cells[max(lo - 4, 0)]).astype(float)
                t1 = np.subtract(cells[min(hi + 4, len(cells) - 1)], cells[hi]).astype(float)
                conn = _bezier(terr, cells[lo], t0, cells[hi], t1, (0.45, 0.6, 0.8, 0.35, 0.25, 0.15))
                cands = [conn] if conn is not None else []
                mid = 0.5 * (np.asarray(cells[lo], float) + np.asarray(cells[hi], float))
                out_dir = np.asarray(cells[m], float) - mid
                norm = float(np.hypot(out_dir[0], out_dir[1])) or 1.0
                u = out_dir / norm
                for push in (0.0, 2.0, -2.0, 3.5, -3.5, 5.0, -5.0):
                    qf = _quad_fillet(terr, cells[lo], np.asarray(cells[m], float) + u * push, cells[hi])
                    if qf is not None:
                        cands.append(qf)
                for cand in cands:
                    new = cells[:lo] + cand + cells[hi + 1:]
                    a2 = turn_angles(new, 4)
                    if len(a2) and a2.max() < ang.max() - 1:
                        pinned = pinned[:lo] + [False] * len(cand) + pinned[hi + 1:]
                        cells = new
                        done = True
                        break
                if done:
                    break
            if done:
                break
        if not done:
            break
    return cells


# ----------------------------------------------------------------------------------------------- the network
class Net:
    """Committed centre lines: tier raster, cell adjacency, bridges."""

    def __init__(self, shape):
        self.tier = np.zeros(shape, np.uint8)
        self.mask = np.zeros(shape, bool)    # tier > 0
        self.adj = {}
        self.pair_tier = {}
        self.bridges = []           # crossing dicts
        self.bridge_cells = set()
        self.links = []

    def commit(self, cells, tier, crossings=()):
        for x, y in cells:
            self.tier[y, x] = max(self.tier[y, x], tier)
            self.mask[y, x] = True
        for a, b in zip(cells, cells[1:]):
            if a == b:
                continue
            self.adj.setdefault(a, set()).add(b)
            self.adj.setdefault(b, set()).add(a)
            k = (a, b) if a <= b else (b, a)
            self.pair_tier[k] = max(self.pair_tier.get(k, 0), tier)
        known = {tuple(map(tuple, c["cells"])) for c in self.bridges}
        for c in crossings:
            key = tuple(map(tuple, c["cells"]))
            if key not in known:
                self.bridges.append(c)
                known.add(key)
            self.bridge_cells.update(map(tuple, c["cells"]))

    def snap(self, cells):
        """Pull a raw route onto committed cells it brushes: returns (cells, pinned)."""
        if not self.adj:
            return list(cells), [False] * len(cells)
        mask = self.mask
        h, w = mask.shape
        out, pin = [], []
        for x, y in cells:
            if mask[y, x]:
                out.append((x, y)); pin.append(True); continue
            hit = None
            for dx, dy in NB8:
                nx, ny = x + dx, y + dy
                if 0 <= nx < w and 0 <= ny < h and mask[ny, nx]:
                    hit = (nx, ny)
                    break
            if hit:
                out.append(hit); pin.append(True)
            else:
                out.append((x, y)); pin.append(False)
        # join consecutive committed cells along the committed graph when they are not adjacent
        res, rp = [], []
        for c_, p_ in zip(out, pin):
            if res and res[-1] != c_:
                a = res[-1]
                if rp[-1] and p_ and max(abs(a[0] - c_[0]), abs(a[1] - c_[1])) > 1:
                    seg = self._walk(a, c_)
                    for s in seg[1:-1]:
                        res.append(s); rp.append(True)
                elif max(abs(a[0] - c_[0]), abs(a[1] - c_[1])) > 1:
                    for s in to_cells([a, c_])[1:-1]:
                        res.append(s); rp.append(False)
            if not res or res[-1] != c_:
                res.append(c_); rp.append(p_)
        # backtracks
        cl, cp = [], []
        for c_, p_ in zip(res, rp):
            if len(cl) >= 2 and cl[-2] == c_:
                cl.pop(); cp.pop(); continue
            cl.append(c_); cp.append(p_)
        return cl, cp

    def _walk(self, a, b, limit=40):
        """Shortest walk a -> b along committed adjacency (BFS), straight line when not connected nearby."""
        from collections import deque
        prev = {a: None}
        dq = deque([a])
        while dq:
            u = dq.popleft()
            if u == b:
                break
            if len(prev) > 4000:
                break
            for v in self.adj.get(u, ()):
                if v not in prev and math.dist(v, a) <= limit:
                    prev[v] = u
                    dq.append(v)
        if b not in prev:
            return to_cells([a, b])
        path = [b]
        while prev[path[-1]] is not None:
            path.append(prev[path[-1]])
        return path[::-1]

    def skeleton(self, anchors=(), hole=90):
        """The committed centre lines as a one cell wide skeleton. Roads that run within two cells of each other are
        one road, and the small lens-shaped loops left where a second route rejoins the first (holes of up to `hole`
        cells) are closed first; anchors and bridge cells stay."""
        from skimage.morphology import thin
        m = ndimage.binary_dilation(self.mask, np.ones((3, 3), bool))
        holes, n = ndimage.label(~m)
        if n:
            size = np.bincount(holes.ravel())
            small = size <= hole
            small[0] = False
            border = set(np.unique(np.concatenate([holes[0], holes[-1], holes[:, 0], holes[:, -1]])).tolist())
            fill = small[holes] & ~np.isin(holes, list(border))
            m |= fill
        mask = thin(m)
        # bridges are straight, pinned spans: put them back exactly, and trim any thinning stub beside them
        for x, y in self.bridge_cells:
            mask[y, x] = True
        for x, y in anchors:
            if not mask[y, x]:
                ys, xs = np.nonzero(mask[max(y - 4, 0):y + 5, max(x - 4, 0):x + 5])
                if len(xs):
                    k = int(np.argmin(np.hypot(xs + max(x - 4, 0) - x, ys + max(y - 4, 0) - y)))
                    for cx, cy in to_cells([(x, y), (int(xs[k] + max(x - 4, 0)), int(ys[k] + max(y - 4, 0)))]):
                        mask[cy, cx] = True
                else:
                    mask[y, x] = True
        return mask

    def graph(self, anchors):
        """Split the committed centre lines at anchors, junctions and tier changes. Returns (nodes_cells, edges)
        with edges (cells, tier). Works on the thinned raster, so parallel or staircase duplicates of merged roads
        do not make junctions."""
        anchors = set(anchors)
        mask = self.skeleton(anchors)
        h, w = mask.shape
        adj = {}
        ys, xs = np.nonzero(mask)
        for y, x in zip(ys.tolist(), xs.tolist()):
            ns = set()
            for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)):
                nx, ny = x + dx, y + dy
                if 0 <= nx < w and 0 <= ny < h and mask[ny, nx]:
                    ns.add((nx, ny))
            for dx, dy in ((1, 1), (1, -1), (-1, 1), (-1, -1)):
                nx, ny = x + dx, y + dy
                if 0 <= nx < w and 0 <= ny < h and mask[ny, nx] and not mask[y, nx] and not mask[ny, x]:
                    ns.add((nx, ny))
            adj[(x, y)] = ns
        tier = ndimage.maximum_filter(self.tier, size=5)   # the skeleton sits up to 2 cells off the committed line

        def tier_of(a, b):
            return int(min(tier[a[1], a[0]], tier[b[1], b[0]])) or 1
        nodes = set(anchors)
        for c_, ns in adj.items():
            if len(ns) != 2:
                nodes.add(c_)
            else:
                t = {tier_of(c_, n_) for n_ in ns}
                if len(t) > 1:
                    nodes.add(c_)
        seen, edges = set(), []
        for s in sorted(nodes):
            for n0 in sorted(adj.get(s, ())):
                k = (s, n0) if s <= n0 else (n0, s)
                if k in seen:
                    continue
                seen.add(k)
                path = [s, n0]
                while path[-1] not in nodes:
                    nxt = [q for q in adj[path[-1]] if q != path[-2]]
                    if not nxt:
                        break
                    q = nxt[0]
                    k2 = (path[-1], q) if path[-1] <= q else (q, path[-1])
                    if k2 in seen:
                        break
                    seen.add(k2)
                    path.append(q)
                tiers = [tier_of(a, b) for a, b in zip(path, path[1:])]
                edges.append((path, max(tiers)))
        return nodes, edges


def path_length(cells):
    return float(sum(math.dist(a, b) for a, b in zip(cells, cells[1:])))


def plan(terr, settlements, seed=0, cfg=None, sea=None):
    """Plan the network.

    settlements: list of dicts {id, x, y, rank ('city'|'town'|'village'|'hamlet'), port (bool)}
    sea:         bool raster of open water a ferry may cross (ocean / big lake), or None
    Returns dict(net=Net, links=[...], settlements=[...], ferries=[...], dropped=[ids])."""
    c = {**DEFAULTS, **(cfg or {})}
    h, w = terr.shape
    cost = terr.cost_surface()
    base_cost = cost.copy()
    region = ndimage.label(np.isfinite(cost), np.ones((3, 3), int))[0]      # no road leads from one to another
    net = Net((h, w))
    S = settlements
    pos = np.array([[s["x"], s["y"]] for s in S], float)
    rank = np.array([RANK[s["rank"]] for s in S])
    links, done = [], {}

    def straight(i, j):
        return float(math.dist(pos[i], pos[j]))

    def try_link(i, j, tier, limit=c["max_detour"], window=c["window"]):
        key = (min(i, j), max(i, j))
        if limit > c["max_detour"]:
            if done.get(key) is not None and not done[key]["kept"]:
                return lay(done[key], limit)
            done.pop(key, None)
        if key in done:
            if done[key] is not None and tier > done[key]["tier"]:   # promoted to a higher tier
                done[key]["tier"] = tier
                net.commit(done[key]["cells"], tier)
            return done[key]
        a, b = (int(pos[i][0]), int(pos[i][1])), (int(pos[j][0]), int(pos[j][1]))
        if region[a[1], a[0]] != region[b[1], b[0]]:
            done[key] = None
            return None
        res = None
        local = cost
        best_turn = 1e9
        for attempt in range(4):
            fx = routed_path(terr, local, a, b, None, net.mask, window, 4, pre=lambda r: net.snap(r)[0])
            if fx is None:
                break
            cells, pinned, crossings = fx
            pinned = [bool(p) for p in pinned]
            cells = smooth(terr, cells, pinned, c["smooth_iters"])
            own_pins = {tuple(q) for cr in crossings for q in cr["cells"] + [cr["a"], cr["b"]]}
            cells = round_elbows(terr, cells, [bool(net.mask[y_, x_]) or (x_, y_) in own_pins for x_, y_ in cells])
            # the smoothed path may brush committed cells: pull them in so shared stretches stay shared
            cells, _ = net.snap(cells)
            if not (cells[0] == a and cells[-1] == b):
                break
            cells = round_elbows(terr, cells, [bool(net.mask[y_, x_]) or (x_, y_) in own_pins for x_, y_ in cells])
            ang = turn_angles(cells, 4)
            worst = float(ang.max()) if len(ang) else 0.0
            length = path_length(cells)
            cand = {"i": i, "j": j, "tier": tier, "cells": cells, "crossings": crossings, "length": length,
                    "straight": straight(i, j), "detour": length / max(straight(i, j), 1.0)}
            if worst < best_turn and (res is None or cand["detour"] <= c["max_detour"] or res["detour"] > c["max_detour"]):
                res, best_turn = cand, worst
            if worst < ELBOW_DEG or attempt == 3:
                break
            # an elbow is left: forbid the ground round it (and the crossing site when it is beside a bridge) and route again
            bad = np.nonzero(ang >= ELBOW_DEG)[0]
            local = local.copy()
            xy_ = resample(np.asarray(cells, float), 0.5)
            for k in bad[::4][:3]:
                qx, qy = xy_[min(int(k) + 8, len(xy_) - 1)]
                qx, qy = int(round(qx)), int(round(qy))
                r = 5
                sl = (slice(max(qy - r, 0), qy + r + 1), slice(max(qx - r, 0), qx + r + 1))
                keep = np.zeros(local[sl].shape, bool)
                for ax_, ay_ in (a, b):          # never close a settlement's own cell
                    if sl[0].start <= ay_ < sl[0].stop and sl[1].start <= ax_ < sl[1].stop:
                        keep[ay_ - sl[0].start, ax_ - sl[1].start] = True
                blk = ~keep & ~net.mask[sl]
                local[sl][blk] = np.inf
            for cr in crossings:
                if any(math.dist(cells[min(int(k) + 8, len(cells) - 1)], cr["a"]) < 20 for k in bad):
                    mx, my = cr["a"]
                    r = 10
                    sl = (slice(max(my - r, 0), my + r + 1), slice(max(mx - r, 0), mx + r + 1))
                    local[sl][terr.wet[sl]] = np.inf
        done[key] = res
        return lay(res, limit) if res is not None else None

    def lay(res, limit):
        """Lay the road when its detour is acceptable."""
        res["kept"] = res["detour"] <= limit
        if res["kept"]:
            net.commit(res["cells"], res["tier"], res["crossings"])
            # everything below only touches ground near the new road
            xs, ys = zip(*res["cells"], *(q for cr in res["crossings"] for q in cr["cells"]))
            box = (slice(max(min(ys) - 6, 0), max(ys) + 7), slice(max(min(xs) - 6, 0), max(xs) + 7))
            near = ndimage.binary_dilation(net.mask[box], iterations=1) & np.isfinite(base_cost[box])
            cost[box][near] = np.minimum(cost[box][near], base_cost[box][near] * c["reuse"])
            links.append(res)
            # nothing may join a bridge from the side: the water beside a span is closed to later routes
            span = np.zeros(cost[box].shape, bool)
            for cr in res["crossings"]:
                for x_, y_ in cr["cells"]:
                    span[y_ - box[0].start, x_ - box[1].start] = True
            cost[box][ndimage.binary_dilation(span, np.ones((3, 3), bool)) & ~span & terr.wet[box]] = np.inf
        return res

    # tiers: highway between the highest ranks, road among village+, trail among everyone
    for tier, thr in ((3, 3), (2, 2), (1, 1)):
        idx = [k for k in range(len(S)) if rank[k] >= thr]
        if len(idx) < 2:
            continue
        pairs = (rng_pairs if tier == 3 else gabriel_pairs)(pos[idx])
        pairs.sort(key=lambda ij: math.dist(pos[idx[ij[0]]], pos[idx[ij[1]]]))
        for a, b in pairs:
            i, j = idx[a], idx[b]
            link_tier = tier
            try_link(i, j, link_tier)
    # components after the tiers; join what is left by a land link (any pair), then by ferry
    def comps():
        return components(len(S), [(l["i"], l["j"]) for l in links])

    for _round in range(len(S)):
        comp = comps()
        groups = {}
        for k, g in enumerate(comp):
            groups.setdefault(g, []).append(k)
        if len(groups) <= 1:
            break
        cand = []
        gl = list(groups.values())
        for ia in range(len(gl)):
            for ib in range(ia + 1, len(gl)):
                for i in gl[ia]:
                    for j in gl[ib]:
                        cand.append((straight(i, j), i, j))
        cand.sort()
        joined = False
        for _d, i, j in cand[:24]:
            key = (min(i, j), max(i, j))
            if key in done and done[key] is not None and not done[key].get("kept"):
                continue
            if key in done and done[key] is None:
                continue
            r = try_link(i, j, max(1, min(rank[i], rank[j]) - 1 if min(rank[i], rank[j]) > 1 else 1))
            if r is not None and r.get("kept"):
                joined = True
                break
        if not joined:
            break
    # places on one piece of land that are still apart: a long way round is better than a boat
    landmass = ndimage.label(~terr.wet | terr.river, np.ones((3, 3), int))[0]
    on = [int(landmass[int(p[1]), int(p[0])]) for p in pos]
    tried = set()
    while True:
        comp = comps()
        apart = sorted((straight(i, j), i, j) for i in range(len(S)) for j in range(i + 1, len(S))
                       if comp[i] != comp[j] and on[i] == on[j] and (i, j) not in tried)
        if not apart:
            break
        _d, i, j = apart[0]
        tried.add((i, j))
        if sum(comp[a] == comp[i] and comp[b] == comp[j] or comp[a] == comp[j] and comp[b] == comp[i] for a, b in tried) <= 6:
            try_link(i, j, max(1, min(rank[i], rank[j]) - 1), c["far_detour"], 2 * c["window"])
    # a land component of four or more settlements that is still a tree gets a chord: the pair whose road distance is
    # longest compared with its straight distance, linked on its own route
    anchor_idx = {(int(pos[k][0]), int(pos[k][1])): k for k in range(len(S))}

    def geometric_loops():
        """Independent cycles of the drawn road graph, per component, keyed by the component's lowest settlement."""
        nodes_, edges_ = net.graph(set(anchor_idx))
        par = {}

        def f(u):
            while par.setdefault(u, u) != u:
                par[u] = par[par[u]]
                u = par[u]
            return u
        for path, _t in edges_:
            par[f(path[0])] = f(path[-1])
        ecount, vcount = {}, {}
        for path, _t in edges_:
            r_ = f(path[0])
            ecount[r_] = ecount.get(r_, 0) + 1
        for u in list(par):
            vcount[f(u)] = vcount.get(f(u), 0) + 1
        out = {}
        for cell, k in anchor_idx.items():
            if cell in par:
                r_ = f(cell)
                out[k] = ecount.get(r_, 0) - vcount.get(r_, 0) + 1
        return out

    for _round in range(6):
        land = [l for l in links if l["tier"] > 0]
        comp = components(len(S), [(l["i"], l["j"]) for l in land])
        geo = geometric_loops()
        added = False
        for g in sorted(set(comp)):
            members = [k for k in range(len(S)) if comp[k] == g]
            if len(members) < 4:
                continue
            ls = [l for l in land if comp[l["i"]] == g]
            if geo.get(members[0], 0) > 0:
                continue                                    # already has a loop
            adj = {}
            for l in ls:
                adj.setdefault(l["i"], []).append((l["j"], l["length"]))
                adj.setdefault(l["j"], []).append((l["i"], l["length"]))
            import heapq

            def gd(src):
                dist, hp = {src: 0.0}, [(0.0, src)]
                while hp:
                    d, u = heapq.heappop(hp)
                    if d > dist[u]:
                        continue
                    for v, ln in adj.get(u, ()):
                        if d + ln < dist.get(v, 1e18):
                            dist[v] = d + ln
                            heapq.heappush(hp, (d + ln, v))
                return dist
            cands = []
            for i in members:
                di = gd(i)
                for j in members:
                    if j <= i or (i, j) in done:
                        continue
                    st = straight(i, j)
                    if st < 40 or st > 360:
                        continue
                    cands.append((di.get(j, 1e9) / st, i, j))
            cands.sort(reverse=True)
            for ratio, i, j in cands[:10]:
                if ratio < 1.8:
                    break
                r = try_link(i, j, max(1, min(rank[i], rank[j]) - 1))
                if r is not None and r.get("kept"):
                    added = True
                    break
        if not added:
            break
    # ferries
    ferries = []
    if sea is not None:
        ports = [k for k, s in enumerate(S) if s.get("port")]
        sea_c = sea
        wc = {}

        def land_dist(i):
            import heapq
            adj = {}
            for l in links:
                adj.setdefault(l["i"], []).append((l["j"], l["length"]))
                adj.setdefault(l["j"], []).append((l["i"], l["length"]))
            dist = {i: 0.0}
            hp = [(0.0, i)]
            while hp:
                d, u = heapq.heappop(hp)
                if d > dist.get(u, 1e18):
                    continue
                for v, ln in adj.get(u, ()):
                    if d + ln < dist.get(v, 1e18):
                        dist[v] = d + ln
                        heapq.heappush(hp, (d + ln, v))
            return dist

        def add_ferry(i, j):
            wa, wb = nearest_water(sea_c, pos[i]), nearest_water(sea_c, pos[j])
            if wa is None or wb is None:
                return None
            lane = sea_route(sea_c, wa, wb)
            if lane is None:
                return None
            full = to_cells([(int(pos[i][0]), int(pos[i][1])), lane[0]])[:-1] + lane + to_cells([lane[-1], (int(pos[j][0]), int(pos[j][1]))])[1:]
            ferries.append({"i": i, "j": j, "cells": full, "length": path_length(full), "straight": straight(i, j)})
            return ferries[-1]

        # a component with no port gets its most coastal settlement as one
        comp = comps()
        for g in sorted(set(comp)):
            members = [k for k in range(len(S)) if comp[k] == g]
            if any(S[k].get("port") for k in members):
                continue
            best = None
            for k in members:
                nw = nearest_water(sea_c, pos[k], 60)
                if nw is not None:
                    d = math.dist(nw, pos[k])
                    if best is None or d < best[0]:
                        best = (d, k)
            if best:
                S[best[1]]["port"] = True
        ports = [k for k, s in enumerate(S) if s.get("port")]
        pairs = [(ports[a], ports[b]) for a, b in rng_pairs(pos[ports])] if len(ports) >= 2 else []
        pairs.sort(key=lambda ij: straight(*ij))
        for i, j in pairs:
            comp = comps()
            if comp[i] == comp[j] and (on[i] == on[j] or land_dist(i).get(j, math.inf) < 2.2 * straight(i, j)):
                continue
            f = add_ferry(i, j)
            if f is not None:
                links.append({"i": i, "j": j, "tier": 0, "cells": f["cells"], "crossings": [], "length": f["length"],
                              "straight": f["straight"], "detour": f["length"] / max(f["straight"], 1.0), "kept": True, "ferry": True})
        # still apart? chain the components by their nearest ports
        for _ in range(len(S)):
            comp = comps()
            if len(set(comp)) <= 1 or len(ports) < 2:
                break
            best = None
            for i in ports:
                for j in ports:
                    if comp[i] != comp[j] and (best is None or straight(i, j) < best[0]):
                        best = (straight(i, j), i, j)
            if best is None:
                break
            f = add_ferry(best[1], best[2])
            if f is None:
                # try the other candidates between the two components before giving up
                ok = False
                for i in ports:
                    for j in ports:
                        if comp[i] == comp[best[1]] and comp[j] == comp[best[2]] and (i, j) != (best[1], best[2]):
                            f = add_ferry(i, j)
                            if f is not None:
                                ok = True
                                best = (0, i, j)
                                break
                    if ok:
                        break
                if not ok:
                    break
            links.append({"i": best[1], "j": best[2], "tier": 0, "cells": f["cells"], "crossings": [], "length": f["length"],
                          "straight": f["straight"], "detour": f["length"] / max(f["straight"], 1.0), "kept": True, "ferry": True})
    comp = components(len(S), [(l["i"], l["j"]) for l in links])
    main = max(set(comp), key=comp.count) if comp else 0
    dropped = [S[k]["id"] for k in range(len(S)) if comp[k] != main]
    return {"net": net, "links": links, "tried": done, "dropped": dropped, "ferries": ferries}


# ----------------------------------------------------------------------------------------------- sea lanes
def sea_route(sea, a, b, margin=200):
    """Open-water route between two water cells (8-connected, smoothed by a light Laplacian). None if not connected."""
    cost = np.where(sea, 1.0, np.inf)
    # prefer the open middle: cost grows near land
    d = ndimage.distance_transform_edt(sea)
    cost = np.where(sea, 1.0 + 6.0 / (1.0 + d), np.inf)
    raw = route(cost, a, b, margin)
    if raw is None:
        return None
    p = np.asarray(raw, float)
    h, w = sea.shape
    for _ in range(40):
        mid = 0.5 * (p[:-2] + p[2:])
        cand = p[1:-1] + 0.5 * (mid - p[1:-1])
        xi, yi = np.clip(np.rint(cand[:, 0]).astype(int), 0, w - 1), np.clip(np.rint(cand[:, 1]).astype(int), 0, h - 1)
        ok = sea[yi, xi]
        p[1:-1][ok] = cand[ok]
    return to_cells(resample(p, 1.0))


def nearest_water(sea, xy, limit=40):
    """Nearest cell of `sea` to xy, or None."""
    x, y = int(xy[0]), int(xy[1])
    h, w = sea.shape
    x0, x1, y0, y1 = max(x - limit, 0), min(x + limit + 1, w), max(y - limit, 0), min(y + limit + 1, h)
    sub = sea[y0:y1, x0:x1]
    if not sub.any():
        return None
    ys, xs = np.nonzero(sub)
    k = int(np.argmin(np.hypot(xs + x0 - x, ys + y0 - y)))
    return int(xs[k] + x0), int(ys[k] + y0)

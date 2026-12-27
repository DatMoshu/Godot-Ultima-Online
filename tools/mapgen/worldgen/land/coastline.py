"""Tile-scale coast features: narrow inlets (rias, sounds) cut into land and thin headlands pushed into the sea.

The region-level coast is a smooth blob (mesh spacing ~ 20 tiles). Long narrow water arms and thin
land arms are drawn here as tapered random walks from the coast so the shore reads as bays, inlets,
peninsulas and headlands.
"""
import math

import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

from .. import grid
from . import noise


def _walk(rng, p, heading, length, w0, w1, wander, step=3.0):
    pts = [p]
    ws = [w0]
    x, y = p
    n = max(int(length / step), 2)
    drift = 0.0
    for i in range(n):
        drift = 0.8 * drift + rng.normal(0, wander)
        heading += drift
        x += math.cos(heading) * step
        y += math.sin(heading) * step
        pts.append((x, y))
        ws.append(w0 + (w1 - w0) * (i + 1) / n)
    return pts, ws


def _draw(img, pts, ws):
    d = ImageDraw.Draw(img)
    for (a, b), wa, wb in zip(zip(pts[:-1], pts[1:]), ws[:-1], ws[1:]):
        wm = 0.5 * (wa + wb)
        d.line([a, b], fill=255, width=max(int(round(wm)), 1))
        r = wm / 2
        d.ellipse([b[0] - r, b[1] - r, b[0] + r, b[1] + r], fill=255)


def _pick(rng, xs, ys, n, spacing):
    chosen = []
    for i in rng.permutation(len(xs)):
        c = int(xs[i]), int(ys[i])
        if all((c[0] - q[0]) ** 2 + (c[1] - q[1]) ** 2 >= spacing * spacing for q in chosen):
            chosen.append(c)
            if len(chosen) >= n:
                break
    return chosen


def _around(box, by, w, h):
    """The window of a picture's (left, top, right, bottom), `by` cells larger on every side."""
    left, top, right, bottom = box
    return np.s_[max(0, top - by):min(h, bottom + by), max(0, left - by):min(w, right + by)]


def _inland(land, x, y):
    """The way inland at a cell: the slope (down, right) of the smoothed land."""
    h, w = land.shape
    rows, cols = _around((x, y, x + 1, y + 1), 30, w, h)     # as far as the filter and the slope look
    gy, gx = np.gradient(ndimage.gaussian_filter(land[rows, cols].astype(np.float32), 7.0))
    return gy[y - rows.start, x - cols.start], gx[y - rows.start, x - cols.start]


def shape_coast(m, cfg, seed, chains):
    """Carves river-fed estuary inlets (chains: river geometry) and adds headlands: changes m.land and m.hf, marks m.arm."""
    h, w = m.h, m.w
    scale = h * w / 1048576.0  # counts are per 1024x1024 map
    n_in, n_arm = int(round(cfg["inlet_count"] * scale)), int(round(cfg["arm_count"] * scale))
    if n_in + n_arm == 0:
        return
    rng = noise.child_rng(seed, "coastline")
    margin = int(cfg["coast_feature_margin"])
    zmax = float(cfg["inlet_zmax"])
    carve = Image.new("L", (w, h), 0)
    # inlets are river-fed estuaries only: a funnel cut along the last stretch of a river that reaches the sea, wide at
    # the sea and narrowing to the river's own width at its head, where the river carries on. No inlet starts from a
    # lake shore or from bare coast, so none can end in land.
    cand = []
    for ch in (chains or ()):
        if ch.get("end") != "mouth":
            continue
        xi = np.clip(np.rint(ch["x"]).astype(np.int64), 0, w - 1)
        yi = np.clip(np.rint(ch["y"]).astype(np.int64), 0, h - 1)
        hit = np.flatnonzero(~m.land[yi, xi] & ~m.lake[yi, xi])
        if not len(hit) or hit[0] < 12:
            continue
        cand.append((float(np.max(ch["width"])), ch, xi, yi, int(hit[0])))
    cand.sort(key=lambda t: -t[0])
    picked = []
    min_rw = float(cfg["inlet_min_river_width"])
    for wmax, ch, xi, yi, k in cand:
        if len(picked) >= n_in:
            break
        if wmax < min_rw:
            continue
        mx, my = float(xi[k]), float(yi[k])
        if any((mx - q[0]) ** 2 + (my - q[1]) ** 2 < float(cfg["inlet_spacing"]) ** 2 for q in picked):
            continue
        if not (margin <= mx < w - margin and margin <= my < h - margin):
            continue
        L = rng.uniform(*cfg["inlet_length"])
        arc = np.concatenate([[0.0], np.cumsum(np.hypot(np.diff(xi[:k + 1].astype(float)), np.diff(yi[:k + 1].astype(float))))])
        k0 = int(np.searchsorted(arc, arc[-1] - L))
        k0 = min(k0, k - 8)
        # stop short of high ground: the head is where the river has already left the mountains
        while k0 < k - 8 and m.hf[yi[k0], xi[k0]] > zmax:
            k0 += 1
        if k - k0 < 8:
            continue
        w_sea = rng.uniform(*cfg["inlet_width"])
        w_head = max(float(ch["width"][min(k0, len(ch["width"]) - 1)]), 2.0)
        px = xi[k0:k + 1].astype(float).tolist()
        py = yi[k0:k + 1].astype(float).tolist()
        hx, hy = px[-1] - px[max(len(px) - 6, 0)], py[-1] - py[max(len(py) - 6, 0)]
        hl = max(math.hypot(hx, hy), 1e-9)
        for j in range(1, 5):  # run the funnel a few tiles past the shore so it opens into the sea
            px.append(px[-1] + hx / hl)
            py.append(py[-1] + hy / hl)
        t = np.linspace(0.0, 1.0, len(px))
        ws = (w_head + (w_sea - w_head) * t ** float(cfg["inlet_flare"])).tolist()
        _draw(carve, list(zip(px, py)), ws)
        picked.append((mx, my))
    ext = Image.new("L", (w, h), 0)
    # headlands: rooted inside the land at the shore, grown seaward as fat rounded capes (never thinner than
    # 2 * land_min_radius + 2 tiles), then fused to the land by the distance-field smoothing below
    min_w = 2.0 * float(cfg.get("land_min_radius", 7)) + 2.0
    rr = int(min_w)
    thick = grid.opened(np.pad(m.land, rr + 1, mode="edge"), grid.disc(rr * rr))[rr + 1:-(rr + 1), rr + 1:-(rr + 1)]
    root_ok = thick & grid.near(~m.land, grid.diamond(6))  # roots only where the land is thick enough to carry a cape
    ys, xs = np.nonzero(root_ok[margin:h - margin, margin:w - margin])
    for (x, y) in _pick(rng, xs + margin, ys + margin, n_arm, float(cfg["arm_spacing"])):
        gy, gx = _inland(m.land, x, y)
        heading = math.atan2(-gy, -gx) + rng.normal(0, 0.35)
        L = rng.uniform(*cfg["arm_length"])
        w0 = max(rng.uniform(*cfg["arm_width"]), min_w)
        root = (x - math.cos(heading) * w0 * 0.4, y - math.sin(heading) * w0 * 0.4)
        pts, ws = _walk(rng, root, heading, L, w0, max(w0 * float(cfg["arm_taper"]), min_w), float(cfg["arm_wander"]))
        keep = 1
        for k, (px, py) in enumerate(pts):
            if not (margin <= px < w - margin and margin <= py < h - margin):
                break
            keep = k + 1
        if keep >= 8:
            _draw(ext, pts[:keep], ws[:keep])
    inlets, capes = carve.getbbox(), ext.getbbox()
    m.carve = np.asarray(carve) > 0
    s = float(cfg.get("headland_smooth", 3.0))
    if capes:
        at = _around(capes, 2 * int(4 * s) + 4, w, h)
        before = m.land[at].copy()
    if inlets:
        box = _around(inlets, 0, w, h)
        m.hf[box][m.carve[box] & m.land[box]] = -1.0
        m.land[box] &= ~m.carve[box]
    if capes:
        land, hf, cut, cape = m.land[at], m.hf[at], m.carve[at], np.asarray(ext)[at] > 0
        hf[cape & ~before & ~cut] = 0.3
        land |= cape & ~cut
        # distance-field smoothing of the union: round the joins, fill the notches between cape and shore
        if s > 0:
            smooth = ndimage.gaussian_filter(land.astype(np.float32), s) > 0.5
            land[:] = np.where(grid.near(cape, grid.diamond(int(4 * s))) & ~cut, smooth, land)
            cape &= land
        # a cape must stay one piece with the coast: drop any piece the later opening could detach
        new = cape & ~before
        if new.any():
            lab, n = ndimage.label(new, structure=np.ones((3, 3)))
            touch = np.unique(lab[grid.near(before, grid.diamond(2)) & new])
            stray = new & ~np.isin(lab, touch[touch > 0])
            land &= ~stray
            cape &= ~stray
        m.arm[at] = cape & ~cut

    def heights(s):
        s.hf[s.land & ~(s.hf >= 0)] = 0.3
        s.hf[~s.land & (s.hf >= 0) & ~s.carve] = -0.3
    m.rows(heights)
    del m.carve

"""Stage 8: tile rasters from regions.

Heights are interpolated over the Delaunay triangles (barycentric, never flat cells). The coast is the
zero line of that surface plus multi-octave noise, so no mesh edge survives as a straight coast. Rivers
are drawn from smooth curves, 4-connected from source to mouth, cut where they meet open water.
"""
import math

import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

from .. import grid
from . import noise

OCEAN, LAKE, RIVER, SHORE = 1, 2, 3, 4


def triangle_ids(mesh, w, h):
    """Rasterise triangle ids with PIL polygon fills; fill rare gaps from neighbours."""
    img = Image.new("I", (w, h), -1)
    d = ImageDraw.Draw(img)
    pts = np.rint(mesh.point).astype(np.int64)
    flat = pts[mesh.triangle.astype(np.int64)].reshape(len(mesh.triangle), 6).tolist()
    poly = d.polygon
    for t, c in enumerate(flat):
        poly(c, fill=t)
    arr = np.asarray(img).astype(np.int32)
    holes = arr < 0
    for _ in range(4):
        if not holes.any():
            break
        grown = ndimage.maximum_filter(arr, size=3)
        arr = np.where(holes, grown, arr)
        holes = arr < 0
    return np.maximum(arr, 0)


def bary_coefficients(mesh):
    p = mesh.point.astype(np.float64)
    t = mesh.triangle.astype(np.int64)
    a, b, c = p[t[:, 0]], p[t[:, 1]], p[t[:, 2]]
    det = (b[:, 0] - a[:, 0]) * (c[:, 1] - a[:, 1]) - (b[:, 1] - a[:, 1]) * (c[:, 0] - a[:, 0])
    det = np.where(np.abs(det) < 1e-9, 1e-9, det)
    cy, cx = c[:, 1] - a[:, 1], c[:, 0] - a[:, 0]
    by, bx = b[:, 1] - a[:, 1], b[:, 0] - a[:, 0]
    co = np.empty((len(t), 6))
    co[:, 1] = cy / det
    co[:, 2] = -cx / det
    co[:, 0] = (-a[:, 0] * cy + a[:, 1] * cx) / det
    co[:, 4] = -by / det
    co[:, 5] = bx / det
    co[:, 3] = (a[:, 0] * by - a[:, 1] * bx) / det
    return co


def distance(mask, stride, limit):
    """Distance (tiles) from each cell to the nearest set one, inf or at least `limit` when that is further; coarse for
    large worlds."""
    if stride <= 1:
        return grid.distance(mask, limit)
    h, w = mask.shape
    reach = limit // stride + 4     # so that no value below the limit is blended with a cut-off one
    coarse = grid.distance(mask[::stride, ::stride], reach) * np.float32(stride)
    return grid.enlarge(np.minimum(coarse, np.float32((reach + 1) * stride)), w, h)


class Fields:
    """Per-region fields to interpolate onto tiles."""

    def __init__(self, **arrays):
        self.names = list(arrays)
        self.arrays = {k: np.asarray(v, dtype=np.float32) for k, v in arrays.items()}


def interpolate(mesh, fields, cfg, seed, w, h):
    """Pass 1: height, lakes and climate per tile."""
    of = triangle_ids(mesh, w, h)
    coef = bary_coefficients(mesh).T.copy()
    corner = mesh.triangle.astype(np.int64)
    at_corner = {key: f[corner].T.copy() for key, f in fields.arrays.items()}
    coast = noise.Fbm(noise.child_rng(seed, "t-coast"), w, h, cfg["coast_tile_cell"], cfg["coast_tile_octaves"], gain=cfg["coast_tile_gain"])
    rough = noise.Fbm(noise.child_rng(seed, "t-rough"), w, h, cfg["rough_cell"], 4, gain=0.55)
    char = noise.Fbm(noise.child_rng(seed, "t-char"), w, h, cfg["coast_char_cell"], 2)
    roll = noise.Fbm(noise.child_rng(seed, "t-roll"), w, h, cfg["hill_tile_cell"], 3, gain=0.5)
    micro = noise.Fbm(noise.child_rng(seed, "t-micro"), w, h, 7.0, 2)
    lakeN = noise.Fbm(noise.child_rng(seed, "t-lake"), w, h, 22.0, 3)
    m = grid.Layers(w, h, of=of, **{k: np.empty((h, w), dtype=np.float32) for k in ("hf", "lk", "ll", "sk", "rn", "tp", "wt")})
    xs = np.arange(w, dtype=np.float64)
    zs = float(cfg["coast_zscale"])

    def strip(s):
        ys, Y = s.ys, s.ys[:, None]
        c = [np.take(k, s.of) for k in coef]
        l1 = c[0] + c[1] * xs + c[2] * Y
        l2 = c[3] + c[4] * xs + c[5] * Y
        l0 = np.clip(1.0 - l1 - l2, 0, None)
        l1, l2 = np.clip(l1, 0, None), np.clip(l2, 0, None)
        total = l0 + l1 + l2
        total[total == 0] = 1
        l0, l1, l2 = l0 / total, l1 / total, l2 / total

        def blend(key):
            f0, f1, f2 = at_corner[key]
            return l0 * np.take(f0, s.of) + l1 * np.take(f1, s.of) + l2 * np.take(f2, s.of)

        z = blend("z").astype(np.float32)
        for key in ("lk", "ll", "sk", "rn", "tp", "wt"):
            getattr(s, key)[:] = blend(key)
        s.ll[:] /= np.maximum(s.lk, 0.05)
        n1 = coast.grid(ys, xs)
        n2 = rough.grid(ys, xs)
        n3 = micro.grid(ys, xs)
        wgt = np.exp(-(z / zs) ** 2)
        cv = np.clip(0.5 + 1.4 * char.grid(ys, xs), 0, 1)
        mult = cfg["coast_char_min"] + (cfg["coast_char_max"] - cfg["coast_char_min"]) * cv
        hf = z + np.float32(cfg["coast_tile_amp"]) * 2.0 * wgt * n1 * mult.astype(np.float32)
        hf += np.float32(cfg["rough_amp"]) * 2.0 * n2 * np.clip(z / 25.0, 0, 1.6)
        hf += np.float32(cfg["hill_tile_amp"]) * 2.0 * roll.grid(ys, xs) * np.clip(z / 4.0, 0, 1) * np.clip(1.2 - z / 45.0, 0, 1)
        hf += np.float32(cfg["lowland_noise"]) * n3 * np.clip(z / 3.0, 0, 1)
        s.hf[:] = hf
        s.lk[:] += np.float32(cfg["lake_noise"]) * lakeN.grid(ys, xs) * (s.lk > 0.02)

    m.rows(strip)
    del m.of
    return m


def land_masks(m, cfg, seed, chains):
    """What is land, lake and ocean on the interpolated map (m.land, m.lake, m.ocean): ponds, islets and slivers cleaned."""
    from .coastline import shape_coast
    m.new(land=bool, lake=bool, ocean=bool, arm=bool)

    def first(s):
        s.lake[:] = (s.lk > 0.5) & (s.hf >= -1.0)
        s.land[:] = (s.hf >= 0) & ~s.lake
    m.rows(first)
    if seed:
        shape_coast(m, cfg, seed, chains)
    r = int(cfg["coast_open_radius"])
    if r > 0:  # take the 1-5 tile raggedness off the shore: open then close with a disc
        disc = grid.disc(r * r + 1)
        m.smooth = grid.closed(grid.opened(np.pad(m.land, r + 1, mode="edge"), disc), disc)[r + 1:-(r + 1), r + 1:-(r + 1)]

        def shore(s):
            s.hf[s.smooth & ~s.land] = 0.3
            s.hf[~s.smooth & s.land] = -0.3
            s.land[:] = (s.hf >= 0) & ~s.lake
        m.rows(shore)
        del m.smooth
    # minimum land width (mapgen2 / Azgaar practice: drop features thinner than the grid can show): an opening with
    # a disc of radius land_min_radius removes worm-shaped spits, slivers and thin islets; the original ragged
    # shore is kept within 2 tiles of what survives
    rm = int(cfg.get("land_min_radius", 0))
    if rm > 0:
        opened = grid.opened(np.pad(m.land, rm + 1, mode="edge"), grid.disc(rm * rm + 1))[rm + 1:-(rm + 1), rm + 1:-(rm + 1)]
        m.keep = grid.near(opened, grid.diamond(2))

        def slivers(s):
            s.hf[s.land & ~s.keep] = -0.5
            s.land &= s.keep
        m.rows(slivers)
        del m.keep
    np.logical_not(m.land | m.lake, out=m.ocean)
    # ponds: enclosed ocean components that never touch the frame and are small become land
    m.piece, cells = grid.pieces(m.ocean)
    if len(cells) > 1:
        bad = cells < cfg["pond_min"]
        width = float(cfg["pond_min_width"])
        if width > 0:  # a narrow enclosed pond (a C or S shaped crack) reads as a snake channel
            wide = np.zeros(len(cells), bool)
            wide[m.piece[~grid.near(~m.ocean, grid.disc(math.ceil(width * width / 4) - 1))]] = True
            bad |= ~wide
        bad[0] = False
        bad[np.concatenate([m.piece[0], m.piece[-1], m.piece[:, 0], m.piece[:, -1]])] = False

        def ponds(s):
            pond = bad[s.piece]
            s.hf[pond] = 0.2
            s.ocean &= ~pond
        if bad.any():
            m.rows(ponds)
    # islets: land specks smaller than islet_min become sea
    m.piece, cells = grid.pieces(~m.ocean)
    small = cells < cfg["islet_min"]
    small[0] = False

    def islets(s):
        speck = small[s.piece]
        sunk = speck & ~s.lake
        s.ocean |= sunk
        s.hf[sunk] = -1.0
        s.lake &= ~speck
        s.land[:] = ~s.ocean & ~s.lake
    m.rows(islets)
    del m.piece


def stamp_offsets(r):
    n = int(np.ceil(r))
    dy, dx = np.mgrid[-n:n + 1, -n:n + 1]
    m = dx * dx + dy * dy <= r * r + 0.01
    return dx[m], dy[m]


def connect4(xi, yi):
    """Insert corner cells so consecutive cells are 4-neighbours; drop repeats."""
    keep = np.ones(len(xi), dtype=bool)
    keep[1:] = (xi[1:] != xi[:-1]) | (yi[1:] != yi[:-1])
    xi, yi = xi[keep], yi[keep]
    wid_idx = np.flatnonzero(keep)
    dx = np.diff(xi)
    dy = np.diff(yi)
    diag = (np.abs(dx) == 1) & (np.abs(dy) == 1)
    big = (np.abs(dx) > 1) | (np.abs(dy) > 1)
    if big.any():  # steps of the dense path are about one tile; fill rare larger gaps linearly
        xs, ys, ws = [], [], []
        for i in range(len(xi)):
            xs.append(xi[i]); ys.append(yi[i]); ws.append(wid_idx[i])
            if i < len(xi) - 1 and (abs(dx[i]) > 1 or abs(dy[i]) > 1):
                n = int(max(abs(dx[i]), abs(dy[i])))
                for k in range(1, n):
                    xs.append(int(round(xi[i] + dx[i] * k / n))); ys.append(int(round(yi[i] + dy[i] * k / n))); ws.append(wid_idx[i])
        xi, yi, wid_idx = np.asarray(xs), np.asarray(ys), np.asarray(ws)
        dx, dy = np.diff(xi), np.diff(yi)
        diag = (np.abs(dx) == 1) & (np.abs(dy) == 1)
    if diag.any():
        ins = np.flatnonzero(diag)
        cx = xi[ins] + dx[ins]
        cy = yi[ins]
        xi = np.insert(xi, ins + 1, cx)
        yi = np.insert(yi, ins + 1, cy)
        wid_idx = np.insert(wid_idx, ins + 1, wid_idx[ins])
    return xi, yi, wid_idx


def draw_rivers(chains, land, ocean, cfg, w, h):
    """Rasterise river chains. Returns the river cells and each river's path from its source down."""
    wet = np.zeros((h, w), dtype=bool)
    paths = []
    pending = []
    for ch in chains:
        xi = np.rint(ch["x"]).astype(np.int64)
        yi = np.rint(ch["y"]).astype(np.int64)
        ok = (xi >= 0) & (xi < w) & (yi >= 0) & (yi < h)
        xi = np.clip(xi, 0, w - 1)
        yi = np.clip(yi, 0, h - 1)
        xi, yi, widx = connect4(xi, yi)
        wid = ch["width"][np.minimum(widx, len(ch["width"]) - 1)]
        isl = land[yi, xi]
        isocean = ocean[yi, xi]
        n = len(xi)
        i = 0
        if n and isocean[0]:
            continue  # the river upstream of this chain already met the sea: what follows is a coast re-entry
        while i < n:
            if not isl[i]:
                i += 1
                continue
            j = i
            while j < n and isl[j]:
                j += 1
            run = (i, j)
            i = j
            if run[1] - run[0] < 2:
                continue
            a, b = run
            start_kind = ch["start"] if a == 0 else "source"
            if b < n:
                end_kind = "mouth" if isocean[b] else "end"
            else:
                end_kind = ch["end"]
                if end_kind == "mouth":
                    # extend along the last heading until open water (river reaching the sea)
                    hx = xi[b - 1] - xi[max(b - 6, a)]
                    hy = yi[b - 1] - yi[max(b - 6, a)]
                    L = max(np.hypot(hx, hy), 1e-9)
                    hx, hy = hx / L, hy / L
                    ex, ey, ext, leaves = [], [], 0, False
                    cx, cy = float(xi[b - 1]), float(yi[b - 1])
                    found = False
                    while ext < 80:
                        cx += hx; cy += hy; ext += 1
                        px, py = int(round(cx)), int(round(cy))
                        if not (0 <= px < w and 0 <= py < h):
                            leaves = True
                            break
                        if not land[py, px]:
                            found = True
                            break
                        ex.append(px); ey.append(py)
                    if (found or leaves) and ex:  # reaches the sea, or runs on to the map frame (drains off the map)
                        if leaves:
                            end_kind = "end"
                        exi, eyi, _ = connect4(np.concatenate([[xi[b - 1]], ex]), np.concatenate([[yi[b - 1]], ey]))
                        exi, eyi = exi[1:], eyi[1:]
                        xi = np.concatenate([xi[:b], exi]); yi = np.concatenate([yi[:b], eyi])
                        wid = np.concatenate([wid[:b], np.full(len(exi), wid[b - 1])])
                        isl = np.concatenate([isl[:b], np.ones(len(exi), dtype=bool)])
                        isocean = np.concatenate([isocean[:b], np.zeros(len(exi), dtype=bool)])
                        b += len(exi)
                        n = len(xi)
                    elif not found:
                        end_kind = "end" if (leaves or xi[b - 1] in (0, w - 1) or yi[b - 1] in (0, h - 1)) else "dangling"
                    else:
                        pass
            cells = (xi[a:b], yi[a:b], wid[a:b])
            # a short tributary that wandered into a bay is dropped; a long run that reaches open water is a real
            # mouth into that water body (the coast was reshaped after hydrology), kept as its own river
            if not (end_kind == "mouth" and ch["end"] == "confluence" and (b - a) < int(cfg["river_bay_min_run"])):
                pending.append((ch, cells, start_kind, end_kind))
            if end_kind == "mouth":
                break  # the river has reached the sea; later land runs are coast re-entries, not new mouths
    items = []
    for ch, (cx, cy, cw), start_kind, end_kind in pending:
        step = 3
        idx = list(range(0, len(cx), step))
        if idx[-1] != len(cx) - 1:
            idx.append(len(cx) - 1)
        path = [[int(cx[k]), int(cy[k])] for k in idx]
        if end_kind in ("mouth", "end") and len(cx) >= 3:
            # run the edge a few tiles into the open water so a compiler's river reaches it
            hx, hy = float(cx[-1] - cx[max(len(cx) - 6, 0)]), float(cy[-1] - cy[max(len(cx) - 6, 0)])
            L = max(np.hypot(hx, hy), 1e-9)
            ex = [int(round(cx[-1] + hx / L * k)) for k in range(1, int(cfg["river_mouth_reach"]) + 1)]
            ey = [int(round(cy[-1] + hy / L * k)) for k in range(1, int(cfg["river_mouth_reach"]) + 1)]
            if all(0 <= a < w and 0 <= b < h for a, b in zip(ex, ey)):
                path += [[a, b] for a, b in zip(ex, ey)]
        if len(path) < 2:
            continue
        items.append({"ch": ch, "cx": cx, "cy": cy, "cw": cw, "sk": start_kind, "ek": end_kind, "path": path,
                      "start": tuple(path[0]), "end": tuple(path[-1])})
    # every edge must reach the sea or a lake: drop edges that end dangling or at a confluence with no
    # continuing edge, repeating because dropping a downstream edge can orphan its tributaries
    while True:
        starts = {it["start"] for it in items}
        ends = {it["end"] for it in items}
        # a segment that starts at a confluence needs a tributary that really arrives there (no channel without an
        # upstream source); one that ends at a confluence needs the river it joins
        keep = [it for it in items if (it["ek"] in ("mouth", "end") or (it["ek"] == "confluence" and it["end"] in starts))
                and (it["sk"] != "confluence" or it["start"] in ends)]
        if len(keep) == len(items):
            break
        items = keep
    for it in items:
        cx, cy, cw = it["cx"], it["cy"], it["cw"]
        for lo, hi, r in ((0, 1.8, 0.0), (1.8, 2.7, 1.0), (2.7, 3.5, 1.5), (3.5, 4.6, 2.1), (4.6, 6.2, 2.8), (6.2, 8.0, 3.6), (8.0, 10.5, 4.6), (10.5, 99, 6.0)):
            sel = (cw >= lo) & (cw < hi)
            if not sel.any():
                continue
            dx, dy = stamp_offsets(r)
            px = (cx[sel][:, None] + dx[None, :]).ravel()
            py = (cy[sel][:, None] + dy[None, :]).ravel()
            m = (px >= 0) & (px < w) & (py >= 0) & (py < h)
            wet[py[m], px[m]] = True
        paths.append(np.asarray(it["path"], dtype=np.int64))
    return wet & land, paths

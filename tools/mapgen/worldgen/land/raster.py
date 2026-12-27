"""Stage 8: tile rasters from regions.

Heights are interpolated over the Delaunay triangles (barycentric, never flat cells). The coast is the
zero line of that surface plus multi-octave noise, so no mesh edge survives as a straight coast. Rivers
are drawn from smooth curves, 4-connected from source to mouth, cut where they meet open water.
"""
import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

from . import biomes as biomes_mod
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


def edt(mask, stride, w, h):
    """Distance (tiles) from each True cell to the nearest False cell; coarse for large worlds."""
    if stride <= 1:
        return ndimage.distance_transform_edt(mask).astype(np.float32)
    small = mask[::stride, ::stride]
    d = ndimage.distance_transform_edt(small) * stride
    zoom = (h / small.shape[0], w / small.shape[1])
    full = ndimage.zoom(d.astype(np.float32), zoom, order=1)[:h, :w]
    if full.shape != (h, w):
        full = np.pad(full, ((0, h - full.shape[0]), (0, w - full.shape[1])), mode="edge")
    return full


class Fields:
    """Per-region fields to interpolate onto tiles."""

    def __init__(self, **arrays):
        self.names = list(arrays)
        self.arrays = {k: np.asarray(v, dtype=np.float32) for k, v in arrays.items()}


def interpolate(mesh, fields, cfg, seed, w, h, log=None):
    """Pass 1: height, lakes, climate and region id per tile, by horizontal strips."""
    tri_img = triangle_ids(mesh, w, h)
    coef = bary_coefficients(mesh)
    tri = mesh.triangle.astype(np.int64)
    ch = int(cfg["raster_chunk"])
    coast = noise.Fbm(noise.child_rng(seed, "t-coast"), w, h, cfg["coast_tile_cell"], cfg["coast_tile_octaves"], gain=cfg["coast_tile_gain"])
    rough = noise.Fbm(noise.child_rng(seed, "t-rough"), w, h, cfg["rough_cell"], 4, gain=0.55)
    char = noise.Fbm(noise.child_rng(seed, "t-char"), w, h, cfg["coast_char_cell"], 2)
    roll = noise.Fbm(noise.child_rng(seed, "t-roll"), w, h, cfg["hill_tile_cell"], 3, gain=0.5)
    micro = noise.Fbm(noise.child_rng(seed, "t-micro"), w, h, 7.0, 2)
    lakeN = noise.Fbm(noise.child_rng(seed, "t-lake"), w, h, 22.0, 3)
    regN = noise.Fbm(noise.child_rng(seed, "t-reg"), w, h, 9.0, 2)
    out = {k: np.empty((h, w), dtype=np.float32) for k in ("hf", "lk", "ll", "sk", "rn", "tp", "wt")}
    out["reg"] = np.empty((h, w), dtype=np.uint32)
    xs = np.arange(w, dtype=np.float64)
    zs = float(cfg["coast_zscale"])
    def strip(y0):
        y1 = min(h, y0 + ch)
        ys = np.arange(y0, y1, dtype=np.float64)
        T = tri_img[y0:y1]
        c = coef[T]
        X = xs[None, :]
        Y = ys[:, None]
        l1 = c[..., 0] + c[..., 1] * X + c[..., 2] * Y
        l2 = c[..., 3] + c[..., 4] * X + c[..., 5] * Y
        l0 = 1.0 - l1 - l2
        l0, l1, l2 = (np.clip(v, 0, None) for v in (l0, l1, l2))
        s = l0 + l1 + l2
        s[s == 0] = 1
        l0, l1, l2 = (v / s for v in (l0, l1, l2))
        i0, i1, i2 = tri[T, 0], tri[T, 1], tri[T, 2]
        for key in ("z", "lk", "ll", "sk", "rn", "tp", "wt"):
            f = fields.arrays[key]
            v = (l0 * f[i0] + l1 * f[i1] + l2 * f[i2]).astype(np.float32)
            if key == "z":
                z = v
            else:
                out[key][y0:y1] = v
        out["ll"][y0:y1] /= np.maximum(out["lk"][y0:y1], 0.05)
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
        out["hf"][y0:y1] = hf
        out["lk"][y0:y1] += np.float32(cfg["lake_noise"]) * lakeN.grid(ys, xs) * (out["lk"][y0:y1] > 0.02)
        nr = regN.grid(ys, xs)
        k = np.float32(cfg["region_noise"])
        w0, w1_, w2 = l0 + k * nr, l1 - 0.5 * k * nr, l2 - 0.5 * k * nr
        pick = np.where((w0 >= w1_) & (w0 >= w2), i0, np.where(w1_ >= w2, i1, i2))
        out["reg"][y0:y1] = pick.astype(np.uint32)

    from concurrent.futures import ThreadPoolExecutor
    import os
    with ThreadPoolExecutor(max_workers=min(8, os.cpu_count() or 1)) as ex:
        list(ex.map(strip, range(0, h, ch)))
    return out


def land_masks(out, mesh, cfg, w, h, seed=0, chains=None):
    """Water classification of pass-1 output: ocean, lakes, ponds and islets cleaned."""
    hf = out["hf"]
    lakemask = (out["lk"] > 0.5) & (hf >= -1.0)
    land = (hf >= 0) & ~lakemask
    if seed:
        from .coastline import shape_coast
        land, hf, out["arm"] = shape_coast(land, hf, cfg, seed, chains, lakemask)
        out["hf"] = hf
    r = int(cfg["coast_open_radius"])
    if r > 0:  # take the 1-5 tile raggedness off the shore: open then close with a disc
        yy, xx = np.ogrid[-r:r + 1, -r:r + 1]
        disc = (yy * yy + xx * xx) <= r * r + 1
        pad = np.pad(land, r + 1, mode="edge")
        sm = ndimage.binary_closing(ndimage.binary_opening(pad, disc), disc)[r + 1:-(r + 1), r + 1:-(r + 1)]
        hf = np.where(sm & ~land, np.float32(0.3), np.where(~sm & land, np.float32(-0.3), hf))
        land = (hf >= 0) & ~lakemask
    # minimum land width (mapgen2 / Azgaar practice: drop features thinner than the grid can show): an opening with
    # a disc of radius land_min_radius removes worm-shaped spits, slivers and thin islets; the original ragged
    # shore is kept within 2 tiles of what survives
    rm = int(cfg.get("land_min_radius", 0))
    if rm > 0:
        yy, xx = np.ogrid[-rm:rm + 1, -rm:rm + 1]
        disc = (yy * yy + xx * xx) <= rm * rm + 1
        pad = np.pad(land, rm + 1, mode="edge")
        opened = ndimage.binary_opening(pad, disc)[rm + 1:-(rm + 1), rm + 1:-(rm + 1)]
        keep = land & ndimage.binary_dilation(opened, iterations=2)
        hf = np.where(land & ~keep, np.float32(-0.5), hf)
        land = keep
    ocean = ~land & ~lakemask
    # ponds: enclosed ocean components that never touch the frame and are small become land
    lab, n = ndimage.label(ocean)
    if n:
        sizes = np.bincount(lab.ravel(), minlength=n + 1)
        edge = np.unique(np.concatenate([lab[0], lab[-1], lab[:, 0], lab[:, -1]]))
        bad = sizes < cfg["pond_min"]
        if float(cfg["pond_min_width"]) > 0:  # a narrow enclosed pond (a C or S shaped crack) reads as a snake channel
            wmax = 2.0 * np.asarray(ndimage.maximum(ndimage.distance_transform_edt(ocean), lab, np.arange(n + 1)))
            bad |= wmax < float(cfg["pond_min_width"])
        bad[0] = False
        bad[edge] = False
        pond = bad[lab]
        hf = np.where(pond, np.float32(0.2), hf)
        ocean &= ~pond
    # islets: land specks smaller than islet_min become sea
    solid = ~ocean
    lab, n = ndimage.label(solid)
    if n:
        sizes = np.bincount(lab.ravel(), minlength=n + 1)
        small = sizes < cfg["islet_min"]
        small[0] = False
        sp = small[lab] & ~lakemask
        ocean |= sp
        hf = np.where(sp, np.float32(-1.0), hf)
        lakemask &= ~small[lab]
    land = ~ocean & ~lakemask
    out["hf"] = hf
    return land, lakemask, ocean


def ocean_height(ocean, out, cfg, w, h, stride):
    d = edt(ocean, stride, w, h)
    deep = np.clip(out["sk"], 0, 1)
    depth = cfg["shelf_base"] + cfg["shelf_k"] * np.sqrt(np.maximum(d - 0.5, 0)) + cfg["shelf_sketch"] * deep
    return -np.minimum(depth, cfg["ocean_max_depth"]), d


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


def draw_rivers(chains, land, lakemask, ocean, cfg, w, h):
    """Rasterise river chains. Returns (net class raster u1, edges, nodes, stats)."""
    net = np.zeros((h, w), dtype=np.uint8)
    wmask = np.zeros((h, w), dtype=np.float32)
    edges, nodes = [], {}
    dead = 0

    def node(xy, kind):
        rank = {"source": 0, "end": 1, "mouth": 2, "confluence": 3}
        cur = nodes.get(xy)
        if cur is None or rank[kind] > rank[cur]:
            nodes[xy] = kind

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
        dead += len(items) - len(keep)
        items = keep
    for it in items:
        cx, cy, cw = it["cx"], it["cy"], it["cw"]
        wmax = float(cw.max())
        for lo, hi, r in ((0, 1.8, 0.0), (1.8, 2.7, 1.0), (2.7, 3.5, 1.5), (3.5, 4.6, 2.1), (4.6, 6.2, 2.8), (6.2, 8.0, 3.6), (8.0, 10.5, 4.6), (10.5, 99, 6.0)):
            sel = (cw >= lo) & (cw < hi)
            if not sel.any():
                continue
            dx, dy = stamp_offsets(r)
            px = (cx[sel][:, None] + dx[None, :]).ravel()
            py = (cy[sel][:, None] + dy[None, :]).ravel()
            ww = np.repeat(cw[sel], len(dx))
            m = (px >= 0) & (px < w) & (py >= 0) & (py < h)
            px, py, ww = px[m], py[m], ww[m]
            m = land[py, px]
            px, py, ww = px[m], py[m], ww[m]
            wmask[py, px] = np.maximum(wmask[py, px], ww)
        node(it["start"], it["sk"] if it["sk"] in ("source", "confluence") else "source")
        node(it["end"], it["ek"])
        edges.append({"path": it["path"], "width": round(wmax, 2), "flow": it["ch"]["flow"], "end_kind": it["ek"],
                      "start": it["start"], "end": it["end"]})
    cls = np.where(wmask >= cfg["river_stream_width"], 1, 2).astype(np.uint8)  # 1 river, 2 stream
    net = np.where(wmask > 0, cls, 0).astype(np.uint8)
    return net, edges, nodes, {"dangling": dead}

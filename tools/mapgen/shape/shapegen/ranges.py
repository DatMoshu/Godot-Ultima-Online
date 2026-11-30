"""Mountain ranges: seeded (or template-placed) ridge polylines with passes and foothills.

A range is a curved polyline roughly following the sketch's contours (so ranges run parallel to
coasts or form a spine). Crest height varies along the ridge and dips at passes (saddles). Elevation
falls off from the crest with distance, with a wide gentle foothill skirt.
"""
import math

import numpy as np
from scipy import ndimage
from scipy.spatial import cKDTree

from . import noise


def _walk(rng, start, heading, length, step, sample, w, h, e_min):
    pts = [np.asarray(start, dtype=np.float64)]
    pos = pts[0].copy()
    done = 0.0
    bearing = heading
    while done < length:
        e, gx, gy = sample(pos[0], pos[1])
        gang = math.atan2(gy, gx)  # uphill direction
        # contour tangent closest to the current heading
        t1, t2 = gang + math.pi / 2, gang - math.pi / 2
        d1 = math.atan2(math.sin(t1 - heading), math.cos(t1 - heading))
        d2 = math.atan2(math.sin(t2 - heading), math.cos(t2 - heading))
        tang = d1 if abs(d1) < abs(d2) else d2
        heading += 0.2 * tang + rng.normal(0, 0.3)
        if e < 0.3:  # drift inland when near the coast
            dd = math.atan2(math.sin(gang - heading), math.cos(gang - heading))
            heading += 0.35 * dd
        # A contour may close around a hill. Keep forward progress along the
        # range axis so it cannot coil repeatedly into the same massif.
        turn = math.atan2(math.sin(heading - bearing), math.cos(heading - bearing))
        heading = bearing + float(np.clip(turn, -1.05, 1.05))
        pos = pos + step * np.array([math.cos(heading), math.sin(heading)])
        if not (step < pos[0] < w - 1 - step and step < pos[1] < h - 1 - step) or e < e_min:
            break
        pts.append(pos.copy())
        done += step
    return np.asarray(pts)


def seed_ranges(F, w, h, e_regions, mesh, cfg, seed, template=None, orient_k=0, frame=None):
    """Return a list of dicts: path (N,2), height, width."""
    rng = noise.child_rng(seed, "ranges")
    scale = 1.0  # feature sizes are tile counts, independent of map size
    out = []
    for rg in (template or {}).get("ranges", []):
        p = np.asarray(rg["path"], dtype=np.float64)
        u, v = p[:, 0].copy(), p[:, 1].copy()
        if orient_k >= 4:
            u = 1.0 - u
        for _ in range(orient_k % 4):
            u, v = 1.0 - v, u
        ww, wh, x0, y0 = frame if frame else (w, h, 0, 0)
        path = np.stack([u * (ww - 1) - x0, v * (wh - 1) - y0], 1)
        inside = (path[:, 0] > -0.3 * w) & (path[:, 0] < 1.3 * w) & (path[:, 1] > -0.3 * h) & (path[:, 1] < 1.3 * h)
        if inside.sum() < 2:
            continue
        i0, i1 = np.flatnonzero(inside)[[0, -1]]
        path = path[i0:i1 + 1]
        for _ in range(2):
            q = 0.75 * path[:-1] + 0.25 * path[1:]
            r = 0.25 * path[:-1] + 0.75 * path[1:]
            path = np.vstack([path[:1], np.stack([q, r], 1).reshape(-1, 2), path[-1:]])
        out.append({"path": path, "height": float(rg.get("height", 0.85)), "width": float(rg.get("width_tiles", np.clip(float(rg.get("width", 0.045)) * min(w, h), *cfg["range_width"])))})
    Fs = ndimage.gaussian_filter(F.astype(np.float64), 3)
    gy, gx = np.gradient(Fs)
    gh, gw = F.shape

    def sample(x, y):
        c = [[y / (h - 1) * (gh - 1)], [x / (w - 1) * (gw - 1)]]
        return (float(ndimage.map_coordinates(Fs, c, order=1, mode="nearest")[0]),
                float(ndimage.map_coordinates(gx, c, order=1, mode="nearest")[0]),
                float(ndimage.map_coordinates(gy, c, order=1, mode="nearest")[0]))

    land_regions = np.flatnonzero(e_regions > 0.3)
    land_share = float((F > 0).mean())
    n = int(round(cfg["range_per_mpx"] * (2.0 / cfg["feature_scale"]) ** 2 * w * h / 1e6 * land_share / 0.5))
    n = max(n, 1 if len(land_regions) else 0)
    remaining = n
    tries = 0
    while remaining > 0 and tries < 80 and len(land_regions):
        tries += 1
        s = land_regions[int(rng.integers(len(land_regions)))]
        x0, y0 = float(mesh.point[s, 0]), float(mesh.point[s, 1])
        e0, gx0, gy0 = sample(x0, y0)
        base = math.atan2(gy0, gx0) + math.pi / 2 + (math.pi if rng.random() < 0.5 else 0)
        if rng.random() < cfg["range_short_share"]:
            L = float(rng.uniform(*cfg["range_short_length"])) * scale
        else:
            L = float(rng.uniform(*cfg["range_length"])) * scale
        step = 10.0 * scale
        a = _walk(rng, (x0, y0), base, L * 0.5, step, sample, w, h, 0.12)
        b = _walk(rng, (x0, y0), base + math.pi, L * 0.5, step, sample, w, h, 0.12)
        path = np.vstack([b[::-1], a[1:]]) if len(b) > 1 else a
        if len(path) * step < 50 * scale:
            continue
        main = {"path": path, "height": float(rng.uniform(0.6, 1.0)),
                "width": float(rng.uniform(*cfg["range_width"])) * scale}
        out.append(main)
        remaining -= 1
        # side spurs branching off at angles, with valleys between them
        seg = np.hypot(*(path[1:] - path[:-1]).T)
        total = float(seg.sum())
        n_spur = int(total // (cfg["range_spur_spacing"] * scale)) if total > 120 * scale else 0
        for _ in range(min(n_spur, 5)):
            k = int(rng.integers(2, max(3, len(path) - 2)))
            tang = path[min(k + 1, len(path) - 1)] - path[max(k - 1, 0)]
            ang = math.atan2(tang[1], tang[0]) + (1 if rng.random() < 0.5 else -1) * math.radians(rng.uniform(35, 80))
            Ls = float(rng.uniform(*cfg["range_spur_length"])) * scale
            sp = _walk(rng, path[k], ang, Ls, step, sample, w, h, 0.1)
            if len(sp) * step < 30 * scale:
                continue
            out.append({"path": sp, "height": main["height"] * float(rng.uniform(0.45, 0.7)),
                        "width": main["width"] * float(rng.uniform(0.45, 0.7)), "spur": True})
    return out


def build_field(ranges, mesh, e, cfg, seed, w, h):
    """Per-region elevation contribution of all ranges, plus metadata (lengths, passes)."""
    n = mesh.n
    if not ranges:
        return np.zeros(n, dtype=np.float32), [], None
    rng = noise.child_rng(seed, "range-profile")
    scale = 1.0  # feature sizes are tile counts, independent of map size
    dense, meta, pass_list, ridge_passes = [], [], [], []
    for i, r in enumerate(ranges):
        p = np.asarray(r["path"], dtype=np.float64)
        seg = np.hypot(*(p[1:] - p[:-1]).T)
        cum = np.concatenate([[0], np.cumsum(seg)])
        total = float(cum[-1])
        s = np.arange(0, total, 4.0 * scale)
        xs, ys = np.interp(s, cum, p[:, 0]), np.interp(s, cum, p[:, 1])
        # snake: low-frequency lateral wander of the whole ridge (wavelength 200-450 tiles)
        dxs, dys = np.gradient(xs), np.gradient(ys)
        nl = np.maximum(np.hypot(dxs, dys), 1e-9)
        nxs, nys = -dys / nl, dxs / nl
        w1, w2 = rng.uniform(220, 450), rng.uniform(90, 170)
        p1, p2 = rng.uniform(0, 6.28, 2)
        a1 = min(cfg["range_snake_amp"], 0.08 * total) * rng.uniform(0.7, 1.2)
        off = a1 * (np.sin(2 * np.pi * s / w1 + p1) + 0.35 * np.sin(2 * np.pi * s / w2 + p2)) * np.minimum(1.0, np.minimum(s, total - s) / 40.0)
        xs, ys = xs + nxs * off, ys + nys * off
        # crest profile along the ridge: slow variation plus passes
        ph = rng.uniform(0, 6.28, 3)
        crest = 0.72 + 0.16 * np.sin(s / (90 * scale) + ph[0]) + 0.12 * np.sin(s / (37 * scale) + ph[1])
        n_pass = int(total // (cfg["range_pass_spacing"] * scale))
        passes = []
        for k in range(n_pass):
            sp = (k + rng.uniform(0.25, 0.75)) * total / max(n_pass, 1)
            wd = 14.0 * scale
            crest = crest * (1 - cfg["range_pass_depth"] * np.exp(-((s - sp) / wd) ** 2))
            passes.append([round(float(np.interp(sp, cum, p[:, 0])), 1), round(float(np.interp(sp, cum, p[:, 1])), 1)])
            pass_list.append((i, sp))
        ph2 = rng.uniform(0, 6.28, 2)
        swell = 0.85 + 0.55 * np.sin(s / (30 * scale) + ph2[0]) + 0.25 * np.sin(s / (13 * scale) + ph2[1])
        for _m in range(int(rng.integers(0, 3)) if not r.get("spur") else 0):  # massifs: swell and rise
            sm = rng.uniform(0.2, 0.8) * total
            bump = np.exp(-((s - sm) / (35 * scale)) ** 2)
            swell = swell + 0.6 * bump
            crest = crest + 0.18 * bump
        dip = 1 - crest / max(crest.max(), 1e-9)  # pinch at passes
        wid = r["width"] * np.clip(swell, 0.45, 1.6) * (1 - 0.35 * np.clip(dip * 2, 0, 1))
        dense.append(np.stack([xs, ys, crest * r["height"], wid], 1))
        for (ri, sp) in [pp for pp in pass_list if pp[0] == i]:
            k = int(np.clip(round(sp / 4.0), 1, len(xs) - 2))
            tx, ty = xs[k + 1] - xs[k - 1], ys[k + 1] - ys[k - 1]
            tl = max(np.hypot(tx, ty), 1e-9)
            ridge_passes.append((float(xs[k]), float(ys[k]), tx / tl, ty / tl, float(wid[k])))
        meta.append({"length": round(total, 1), "passes": passes, "height": r["height"], "width": round(r["width"], 1),
                     "crest_min": round(float(crest.min() * r["height"]), 3), "crest_max": round(float(crest.max() * r["height"]), 3)})
    D = np.vstack(dense)
    tree = cKDTree(D[:, :2])
    d, idx = tree.query(mesh.point.astype(np.float64))
    crest_h = D[idx, 2]
    wr = D[idx, 3]
    jag = noise.Fbm(noise.child_rng(seed, "range-jag"), w, h, 40 * scale, 3).points(mesh.point[:, 0], mesh.point[:, 1])
    dd = d * (1.0 + 0.3 * jag)
    fj = 0.6 + 0.8 * (noise.Fbm(noise.child_rng(seed, "range-foot"), w, h, 26 * scale, 3).points(mesh.point[:, 0], mesh.point[:, 1]) + 0.5)
    prof = np.clip(1 - dd / wr, 0, 1) ** cfg["range_pow"] + cfg["range_foothill"] * np.clip(1 - dd / (4.0 * wr), 0, 1) * fj
    taper = np.clip(e / 0.12, 0, 1)
    ridge = {"D": D, "passes": ridge_passes}
    return (cfg["range_height"] * crest_h * prof * taper).astype(np.float32), meta, ridge


def tile_band(ridge, w, h, cfg, seed, workers=8):
    """Tile-level mountain band from the ridge skeleton and ridged noise.

    Returns (score, crest, valley): score > 0 is rock, > core_min is the high core; crest is the local
    crest height; valley marks dirt-floored passes cut across the band.
    """
    from PIL import Image, ImageDraw
    from concurrent.futures import ThreadPoolExecutor
    D = ridge["D"]
    st = 2 if w * h <= 4_500_000 else 4
    cw, chh = -(-w // st), -(-h // st)
    pad = float(D[:, 3].max()) * 2.2 + 30
    x0, x1 = max(0, int((D[:, 0].min() - pad) // st)), min(cw, int((D[:, 0].max() + pad) // st) + 1)
    y0, y1 = max(0, int((D[:, 1].min() - pad) // st)), min(chh, int((D[:, 1].max() + pad) // st) + 1)
    gx, gy = np.meshgrid(np.arange(x0, x1) * st, np.arange(y0, y1) * st)
    pts = np.stack([gx.ravel(), gy.ravel()], 1).astype(np.float64)
    tree = cKDTree(D[:, :2])
    d, idx = tree.query(pts, distance_upper_bound=pad)
    ok = np.isfinite(d)
    idx = np.where(ok, idx, 0)
    u0 = np.where(ok, d / np.maximum(D[idx, 3], 1.0), 9.0).reshape(gx.shape).astype(np.float32)
    h0 = np.where(ok, D[idx, 2], 0.0).reshape(gx.shape).astype(np.float32)
    U = np.full((chh, cw), 9.0, dtype=np.float32)
    H = np.zeros((chh, cw), dtype=np.float32)
    U[y0:y1, x0:x1], H[y0:y1, x0:x1] = u0, h0
    from scipy import ndimage as ndi
    U = ndi.zoom(U, st, order=1)[:h, :w]
    H = ndi.zoom(H, st, order=1)[:h, :w]
    if U.shape != (h, w):
        U = np.pad(U, ((0, h - U.shape[0]), (0, w - U.shape[1])), mode="edge")
        H = np.pad(H, ((0, h - H.shape[0]), (0, w - H.shape[1])), mode="edge")
    n1 = noise.Fbm(noise.child_rng(seed, "band-edge"), w, h, cfg["band_edge_cell"], 3, gain=0.6)
    tg = noise.Fbm(noise.child_rng(seed, "band-tongue"), w, h, cfg["band_tongue_cell"], 2, gain=0.5)
    score = np.zeros((h, w), dtype=np.float32)
    ch = 128
    xs = np.arange(w, dtype=np.float64)

    def strip(y0_):
        y1_ = min(h, y0_ + ch)
        u = U[y0_:y1_]
        if u.min() > 1.9:
            score[y0_:y1_] = -1.0
            return
        ys = np.arange(y0_, y1_, dtype=np.float64)
        e1 = n1.grid(ys, xs) * 2.0
        t = np.clip(tg.grid(ys, xs) * 3.0, 0, 1) ** 1.4
        score[y0_:y1_] = 1.0 - u + cfg["band_edge_amp"] * e1 + cfg["band_tongue_amp"] * t - 0.08
    with ThreadPoolExecutor(max_workers=workers) as ex:
        list(ex.map(strip, range(0, h, ch)))
    # passes: dirt corridors cut across the band, a little crooked
    rng = noise.child_rng(seed, "band-pass")
    img = Image.new("L", (w, h), 0)
    dr = ImageDraw.Draw(img)
    for (px, py, tx, ty, wl) in ridge["passes"]:
        nx, ny = -ty, tx
        L = 1.25 * wl + 10
        pw = int(rng.integers(cfg["band_pass_width"][0], cfg["band_pass_width"][1] + 1))
        tt = np.linspace(-L, L, 9)
        wob = np.cumsum(rng.normal(0, 2.2, 9))
        wob -= wob.mean()
        poly = [(px + nx * t_ + tx * o, py + ny * t_ + ty * o) for t_, o in zip(tt, wob)]
        dr.line(poly, fill=255, width=pw)
    valley = (np.asarray(img) > 0) & (score > 0)
    return score, H, valley

"""Stage 2: the outline field, drawn from a land shape (shapes/*.json): blobs, ridges, bays, chains and scattered islets.

The field is -1..1 over the map; above 0 is land. """
import json
import math
from pathlib import Path

import numpy as np
from PIL import Image
from scipy import ndimage

from . import noise

SHAPE_DIR = Path(__file__).resolve().parent / "shapes"
EDGES = {"n": (None, 0.0), "s": (None, 1.0), "w": (0.0, None), "e": (1.0, None)}


def shape_names():
    return sorted(p.stem for p in SHAPE_DIR.glob("*.json"))


def load_shape(name):
    path = SHAPE_DIR / f"{name}.json"
    if not path.exists():
        raise ValueError(f"unknown land shape {name!r}; there are {shape_names()}")
    return json.loads(path.read_text(encoding="utf-8"))


def smoothstep(x):
    x = np.clip(x, 0.0, 1.0)
    return x * x * (3 - 2 * x)


class Recipe:
    """Evaluates a land shape on a grid of normalised coordinates."""

    def __init__(self, tpl, rng, gw, gh):
        self.tpl, self.rng, self.gw, self.gh = tpl, rng, gw, gh
        self.centres = {}
        self.paths = {}
        self.resolved = []
        u = (np.arange(gw) + 0.5) / gw
        v = (np.arange(gh) + 0.5) / gh
        self.U, self.V = np.meshgrid(u, v)

    # --- random spec helpers -------------------------------------------------
    def num(self, spec):
        if isinstance(spec, (list, tuple)):
            return float(self.rng.uniform(spec[0], spec[1]))
        return float(spec)

    def pt(self, spec):
        """Resolve a point spec to (x, y, tangent_angle_or_None) in normalised coordinates."""
        if isinstance(spec, str):
            x, y = self.centres[spec.lstrip("@")]
            return x, y, None
        if isinstance(spec, list):
            return self.num(spec[0]), self.num(spec[1]), None
        if "edge" in spec:
            name = spec["edge"][int(self.rng.integers(len(spec["edge"])))]
            along = self.num(spec.get("along", [0.15, 0.85]))
            fx, fy = EDGES[name]
            return (along if fx is None else fx), (along if fy is None else fy), None
        if "on" in spec:
            path = self.paths[spec["on"]]
            t = self.num(spec.get("t", [0.3, 0.7]))
            x, y, ang = path_point(path, t)
            return x, y, ang
        if "from" in spec:
            x0, y0, ang0 = self.pt(spec["from"])
            if "rel" in spec and ang0 is not None:
                side = 1 if self.rng.random() < 0.5 else -1
                ang = ang0 + side * math.radians(self.num(spec["rel"]))
            else:
                ang = math.radians(self.num(spec.get("angle", [0, 360])))
            d = self.num(spec.get("dist", [0.1, 0.2]))
            return x0 + d * math.cos(ang), y0 + d * math.sin(ang), ang
        raise ValueError(f"bad point spec {spec}")

    def route(self, prim):
        """Control polyline for a path primitive: waypoints, optional bends, Chaikin-rounded."""
        if "branch" in prim:
            b = prim["branch"]
            x, y, ang = self.pt({"on": b["on"], "t": b.get("t", [0.3, 0.7])})
            side = 1 if self.rng.random() < 0.5 else -1
            ang = ang + side * math.radians(self.num(b.get("rel", [30, 70])))
            d = self.num(b.get("dist", [0.1, 0.2]))
            pts = [(x, y), (x + d * math.cos(ang), y + d * math.sin(ang))]
        else:
            pts = [self.pt(s)[:2] for s in prim["path"]]
        bends = int(prim.get("bends", 0))
        wig = prim.get("wiggle", 0.0)
        if bends and len(pts) == 2:
            a, b = np.asarray(pts[0]), np.asarray(pts[1])
            d = b - a
            n = np.array([-d[1], d[0]])
            mids = []
            sign = 1.0
            for k in range(1, bends + 1):
                t = k / (bends + 1)
                off = sign * self.num([0.4, 1.0]) * wig
                mids.append(tuple(a + d * t + n * off))
                sign = -sign if self.rng.random() < 0.8 else sign
            pts = [pts[0]] + mids + [pts[1]]
        p = np.asarray(pts, dtype=np.float64)
        for _ in range(int(prim.get("smooth", 2))):
            q = 0.75 * p[:-1] + 0.25 * p[1:]
            r = 0.25 * p[:-1] + 0.75 * p[1:]
            p = np.vstack([p[:1], np.stack([q, r], 1).reshape(-1, 2), p[-1:]])
        return p

    # --- shape evaluators ----------------------------------------------------
    def blob_profile(self, cx, cy, rx, ry, rot, lobes):
        ca, sa = math.cos(math.radians(rot)), math.sin(math.radians(rot))
        dx, dy = self.U - cx, self.V - cy
        a = (dx * ca + dy * sa) / rx
        b = (-dx * sa + dy * ca) / ry
        rho = np.hypot(a, b)
        theta = np.arctan2(b, a)
        mod = np.ones_like(rho)
        for k in range(2, 7):
            mod += (lobes / math.sqrt(k)) * self.rng.uniform(-1, 1) * np.cos(k * theta + self.rng.uniform(0, 6.283))
        return 1.0 - (rho / np.maximum(mod, 0.35)) ** 2

    def path_profile(self, p, w0, w1, wn=0.0):
        """1 - (d/w)^2 around a polyline whose half-width tapers from w0 to w1 along its length."""
        best = np.full(self.U.shape, np.inf, dtype=np.float64)
        bestt = np.zeros(self.U.shape)
        seg = np.hypot(*(p[1:] - p[:-1]).T)
        cum = np.concatenate([[0], np.cumsum(seg)])
        total = max(cum[-1], 1e-9)
        for i in range(len(p) - 1):
            a, b = p[i], p[i + 1]
            ab = b - a
            L2 = max(float(ab @ ab), 1e-12)
            t = np.clip(((self.U - a[0]) * ab[0] + (self.V - a[1]) * ab[1]) / L2, 0, 1)
            d = np.hypot(self.U - (a[0] + t * ab[0]), self.V - (a[1] + t * ab[1]))
            closer = d < best
            best = np.where(closer, d, best)
            bestt = np.where(closer, (cum[i] + t * seg[i]) / total, bestt)
        w = w0 + (w1 - w0) * bestt
        if wn:
            f1, f2 = self.rng.uniform(3, 6), self.rng.uniform(7, 12)
            p1, p2 = self.rng.uniform(0, 6.283, 2)
            w = w * np.clip(1 + wn * (0.65 * np.sin(2 * math.pi * f1 * bestt + p1) + 0.35 * np.sin(2 * math.pi * f2 * bestt + p2)), 0.25, None)
        return 1.0 - (best / np.maximum(w, 1e-4)) ** 2

    def run(self):
        F = np.full(self.U.shape, -1.0)
        for prim in self.tpl["primitives"]:
            kind = prim["type"]
            pid = prim.get("id")
            if kind == "blob" or kind == "bay":
                x, y, _ = self.pt(prim["at"])
                prof = self.blob_profile(x, y, self.num(prim["rx"]), self.num(prim["ry"]),
                                         self.num(prim.get("rot", [0, 180])), self.num(prim.get("lobes", 0.15)))
                if pid:
                    self.centres[pid] = (x, y)
                F = self.apply(F, prof, kind == "bay", prim)
            elif kind in ("ridge", "trough"):
                p = self.route(prim)
                w = prim.get("width", [0.03, 0.05])
                w0 = self.num(w)
                w1 = w0 * self.num(prim.get("taper", 1.0))
                prof = self.path_profile(p, w0, w1, float(prim.get("width_noise", 0.35 if kind == "ridge" else 0.12)))
                if pid:
                    self.paths[pid] = p
                    self.centres[pid] = tuple(p[len(p) // 2])
                F = self.apply(F, prof, kind == "trough", prim)
            elif kind == "scatter":
                F = self.scatter(F, prim)
            elif kind == "chain":
                F = self.chain(F, prim)
            else:
                raise ValueError(f"unknown primitive type {kind}")
            self.resolved.append({"id": pid, "type": kind})
        return F

    def apply(self, F, prof, carve, prim):
        if carve:
            s = smoothstep(prof * float(prim.get("strength", 1.6)))
            return F * (1 - s) - s
        return np.maximum(F, np.clip(prof, -1, 1) * float(prim.get("amp", 1.0)))

    def scatter(self, F, prim):
        n = int(self.num(prim["count"]))
        bx, by = prim.get("x", [0.05, 0.95]), prim.get("y", [0.05, 0.95])
        centre = self.pt(prim["around"])[:2] if "around" in prim else None
        rad = prim.get("radius", [0.015, 0.04])
        mind = prim.get("min_dist", 0.0)
        placed = []
        tries = 0
        while len(placed) < n and tries < n * 40:
            tries += 1
            if centre is not None:
                ang = self.rng.uniform(0, 6.283)
                d = prim.get("spread", 0.15) * math.sqrt(self.rng.random())
                x, y = centre[0] + d * math.cos(ang), centre[1] + d * math.sin(ang)
            else:
                x, y = self.num(bx), self.num(by)
            r = self.num(rad)
            if any(math.hypot(x - px, y - py) < mind + r + pr for px, py, pr in placed):
                continue
            placed.append((x, y, r))
        for x, y, r in placed:
            prof = self.blob_profile(x, y, r * self.num([0.8, 1.3]), r * self.num([0.8, 1.3]),
                                     self.num([0, 180]), self.num(prim.get("lobes", [0.15, 0.3])))
            F = np.maximum(F, np.clip(prof, -1, 1) * float(prim.get("amp", 0.9)))
        return F

    def chain(self, F, prim):
        p = self.route(prim)
        seg = np.hypot(*(p[1:] - p[:-1]).T)
        cum = np.concatenate([[0], np.cumsum(seg)])
        pos = self.num(prim.get("start_gap", 0.02))
        rad = prim.get("radius", [0.02, 0.06])
        while pos < cum[-1]:
            i = min(int(np.searchsorted(cum, pos) - 1), len(p) - 2)
            f = (pos - cum[i]) / max(seg[i], 1e-9)
            x, y = p[i] + f * (p[i + 1] - p[i])
            off = self.num([-1, 1]) * prim.get("scatter", 0.02)
            r = self.num(rad)
            prof = self.blob_profile(x + off, y - off, r * self.num([0.8, 1.6]), r * self.num([0.7, 1.2]),
                                     self.num([0, 180]), self.num([0.15, 0.3]))
            F = np.maximum(F, np.clip(prof, -1, 1) * float(prim.get("amp", 0.9)))
            pos += self.num(prim.get("spacing", [0.05, 0.09]))
        return F


def path_point(path, t):
    seg = np.hypot(*(path[1:] - path[:-1]).T)
    cum = np.concatenate([[0], np.cumsum(seg)])
    s = t * cum[-1]
    i = min(int(np.searchsorted(cum, s) - 1), len(path) - 2)
    i = max(i, 0)
    f = (s - cum[i]) / max(seg[i], 1e-9)
    x, y = path[i] + f * (path[i + 1] - path[i])
    d = path[i + 1] - path[i]
    return float(x), float(y), math.atan2(d[1], d[0])


def orient(U, V, k):
    """Dihedral transform k in 0..7 of unit-square coordinates."""
    for _ in range(k % 4):
        U, V = V, 1.0 - U
    if k >= 4:
        U = 1.0 - U
    return U, V


def border_runs(land):
    """Perimeter land mask as a ring list, plus indices of the ring."""
    top = land[0, :]
    right = land[:, -1]
    bottom = land[-1, ::-1]
    left = land[::-1, 0]
    return np.concatenate([top, right[1:], bottom[1:], left[1:-1]])


def carve_border(F, border_sea_min, rng, cell_tiles):
    """Cut sea bays into the frame until at least `border_sea_min` of the border is sea."""
    gh, gw = F.shape
    yy, xx = np.mgrid[0:gh, 0:gw]
    for _ in range(40):
        ring = border_runs(F > 0)
        if (~ring).mean() >= border_sea_min:
            break
        n = len(ring)
        # longest circular run of land along the border
        land = ring.astype(np.int8)
        doubled = np.concatenate([land, land])
        best, best_start, run, start = 0, 0, 0, 0
        for i, v in enumerate(doubled):
            if v:
                if run == 0:
                    start = i
                run += 1
                if run > best and run <= n:
                    best, best_start = run, start
            else:
                run = 0
        mid = (best_start + best // 2 + int(rng.integers(-best // 6 - 1, best // 6 + 2))) % n
        # ring position -> grid coordinate
        if mid < gw:
            cx, cy = mid, 0
        elif mid < gw + gh - 1:
            cx, cy = gw - 1, mid - gw + 1
        elif mid < 2 * gw + gh - 2:
            cx, cy = gw - 1 - (mid - (gw + gh - 2)), gh - 1
        else:
            cx, cy = 0, gh - 1 - (mid - (2 * gw + gh - 3))
        sigma = max(best * 0.38, 6.0)
        depth = sigma * float(rng.uniform(1.0, 1.6))
        d2 = ((xx - cx) ** 2 + ((yy - cy) * 1.0) ** 2) / (sigma * sigma)
        F = np.minimum(F, 1.0 - 2.2 * np.exp(-d2 * (sigma / depth)))
        F = F - 0.0
    return F


def build(rng, w, h, cfg, tpl):
    """Return the field: (gh, gw) float32 in -1..1 over the world frame; tpl is a land shape."""
    cell = max(float(cfg["sketch_cell"]), max(w, h) / float(cfg["sketch_max_grid"]))
    gw, gh = max(32, int(round(w / cell))), max(32, int(round(h / cell)))
    rec = Recipe(tpl, rng, gw, gh)
    # domain warp: bays and headlands at several scales, then a random dihedral orientation
    wa = tpl.get("warp", cfg["sketch_warp"])
    wx = noise.Fbm(rng, gw, gh, gw * 0.4, 4)
    wy = noise.Fbm(rng, gw, gh, gw * 0.4, 4)
    ys, xs = np.arange(gh), np.arange(gw)
    U0, V0 = rec.U.copy(), rec.V.copy()
    U1 = U0 + wa * 2.0 * wx.grid(ys, xs)
    V1 = V0 + wa * 2.0 * wy.grid(ys, xs)
    k = int(rng.integers(8)) if tpl.get("orient", True) else 0
    rec.U, rec.V = orient(U1, V1, k)
    F = rec.run()
    # shelf and islet noise at the sketch scale
    na = tpl.get("noise", cfg["sketch_noise"])
    nz = noise.Fbm(rng, gw, gh, gw * 0.22, 6, gain=0.55)
    F = F + na * 2.2 * nz.grid(ys, xs)
    F = ndimage.gaussian_filter(F, 0.8)
    share = min(0.92, max(0.05, rec.num(tpl.get("land_share", cfg["land_share"])) * cfg["land_amount"]))
    t = float(np.quantile(F, 1.0 - share))
    F = F - t
    pos, neg = F > 0, F <= 0
    hi = max(float(np.quantile(F[pos], 0.995)), 1e-6) if pos.any() else 1.0
    lo = max(float(-np.quantile(F[neg], 0.005)), 1e-6) if neg.any() else 1.0
    F = np.where(pos, F / hi, F / lo)
    F = np.clip(F, -1, 1)
    bsm = tpl.get("border_sea_min", cfg["border_sea_min"])
    if cfg["edge"] == "open":
        bsm = 0.0
    elif cfg["land_amount"] > 1:  # more land was asked for: cut fewer bays back out of it
        bsm *= max(0.0, 1 - (cfg["land_amount"] - 1) / 0.6)
    F = carve_border(F, bsm, rng, cell)
    F = np.clip(F, -1, 1)
    return F.astype(np.float32)


def from_picture(path, w, h, cfg):
    """The field of a drawing: light is land, dark is sea. It is stretched to the map; the coast detail comes later."""
    cell = max(float(cfg["sketch_cell"]), max(w, h) / float(cfg["sketch_max_grid"]))
    gw, gh = max(32, int(round(w / cell))), max(32, int(round(h / cell)))
    try:
        with Image.open(path) as picture:
            picture = picture.convert("RGBA")
            sheet = Image.new("RGBA", picture.size, (0, 0, 0, 255))
            sheet.alpha_composite(picture)
            light = np.asarray(sheet.convert("L").resize((gw, gh), Image.BILINEAR), dtype=np.float32)
    except (OSError, ValueError, Image.DecompressionBombError) as error:
        raise ValueError(f"the drawing could not be read: {error}") from None
    land = ndimage.gaussian_filter(light, 0.8) > 127
    if not 0.01 < land.mean() < 0.99:
        raise ValueError("the drawing needs both light land and dark sea")
    # Distance to the coast, so a two-colour drawing still slopes from deep sea to inland. It is a share of the
    # short side: a drawing gives the same slopes at every size.
    reach = 0.2 * min(gw, gh)
    inside, outside = (ndimage.distance_transform_edt(side) - 0.5 for side in (land, ~land))
    return np.clip(np.where(land, inside, -outside) / reach, -1, 1).astype(np.float32)


def sample(F, w, h, points):
    """Bilinear sample of the sketch at region points (tile coordinates)."""
    gh, gw = F.shape
    gx = points[:, 0] / max(w - 1, 1) * (gw - 1)
    gy = points[:, 1] / max(h - 1, 1) * (gh - 1)
    return ndimage.map_coordinates(F, [gy, gx], order=1, mode="nearest").astype(np.float32)


def world_dims(w, h, cfg):
    """Size of the larger world a map is a window onto."""
    wf, cap = float(cfg["world_fraction"]), int(cfg["world_max"])
    return max(w, min(int(round(w * wf)), cap)), max(h, min(int(round(h * wf)), cap))


def pick_window(F, ww, wh, w, h, cell, rng, target_land=0.55):
    """Choose the window (x0, y0) of a w x h map onto the world field F that shows an interesting region:
    a good mix of land and sea and a lot of coast, away from the forced-sea world border."""
    gh, gw = F.shape
    sx, sy = gw / ww, gh / wh
    ww_g, wh_g = max(8, int(round(w * sx))), max(8, int(round(h * sy)))
    if ww_g >= gw and wh_g >= gh:
        return 0, 0
    land = (F > 0).astype(np.float64)
    coast = (ndimage.maximum_filter(land, 3) != ndimage.minimum_filter(land, 3)).astype(np.float64)
    def integral(a):
        return np.pad(a.cumsum(0).cumsum(1), ((1, 0), (1, 0)))
    IL, IC = integral(land), integral(coast)
    def box(I, x, y, bw, bh):
        return I[y + bh, x + bw] - I[y, x + bw] - I[y + bh, x] + I[y, x]
    xs = np.arange(0, max(gw - ww_g, 0) + 1, max(1, ww_g // 8))
    ys = np.arange(0, max(gh - wh_g, 0) + 1, max(1, wh_g // 8))
    best, bs = (0, 0), -1e9
    area = float(ww_g * wh_g)
    for y in ys:
        for x in xs:
            lf = box(IL, x, y, ww_g, wh_g) / area
            cd = box(IC, x, y, ww_g, wh_g) / area / max(sx, 1e-9) / max(sy, 1e-9) ** 0  # coast cells per area
            cd = cd * (1.0 / cell)
            sc = -3.0 * abs(lf - target_land) + 6.0 * min(cd, 0.04) + float(rng.random()) * 0.05
            if sc > bs:
                bs, best = sc, (int(x), int(y))
    return int(round(best[0] / sx)), int(round(best[1] / sy))


def crop(F, ww, wh, x0, y0, w, h, cell):
    """Resample the window [x0, x0+w) x [y0, y0+h) of the world field onto its own sketch grid."""
    gh, gw = F.shape
    ngw, ngh = max(32, int(round(w / cell))), max(32, int(round(h / cell)))
    xs = (x0 + (np.arange(ngw) + 0.5) * (w / ngw)) / ww * gw - 0.5
    ys = (y0 + (np.arange(ngh) + 0.5) * (h / ngh)) / wh * gh - 0.5
    X, Y = np.meshgrid(xs, ys)
    return ndimage.map_coordinates(F, [Y, X], order=1, mode="nearest").astype(np.float32)

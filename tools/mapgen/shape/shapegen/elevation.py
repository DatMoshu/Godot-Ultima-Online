"""Stage 3: elevation, after mapgen4's blend.

Coast noise scaled by 1 - e^4, hills from low-frequency noise, mountains from the distance to seeded
peak regions (graph distance with jagged edge increments) weighted by e^2. Ocean depth from the sketch.
Heights are in steps (UO Z when compiled).
"""
import numpy as np
from scipy import sparse
from scipy.sparse import csgraph

from . import noise


def run(mesh, sk, cfg, rng_seed, w, h, F=None, template=None, orient_k=0, frame=None):
    x, y = mesh.point[:, 0], mesh.point[:, 1]
    rng = noise.child_rng(rng_seed, "elevation")
    n = mesh.n
    coast = noise.Fbm(noise.child_rng(rng_seed, "elev-coast"), w, h, cfg["coast_cell"], cfg["coast_octaves"], gain=0.6)
    e = np.clip(sk + cfg["coast_noise"] * 2.0 * coast.points(x, y) * (1 - sk ** 4), -1, 1)

    hill_fb = noise.Fbm(noise.child_rng(rng_seed, "elev-hill"), w, h, cfg["hill_cell"], 3)
    hn = np.clip(hill_fb.points(x, y) * 1.6 * 0.5 + 0.5, 0, 1)

    land = e > 0
    # seeded peaks: probability grows with sketch elevation
    pk_rng = noise.child_rng(rng_seed, "peaks")
    prob = cfg["peak_prob"] * np.where(land, e, 0.0) ** cfg["peak_pow"]
    peaks = np.flatnonzero(pk_rng.random(n) < prob)
    # breadth-first distance with jagged increments over the region graph
    wts = 1.0 + cfg["mountain_jag"] * (pk_rng.random(len(mesh.nbr_idx)) - 0.5) * 2.0
    wts = np.clip(wts, 0.25, None)
    g = sparse.csr_matrix((wts, mesh.nbr_idx, mesh.nbr_ptr), shape=(n, n))
    radius = cfg["mountain_radius"]
    if len(peaks):
        dist = csgraph.dijkstra(g, directed=True, indices=peaks, min_only=True, limit=radius * 1.001)
        dist = np.where(np.isfinite(dist), dist, radius)
    else:
        dist = np.full(n, radius)
    m = np.clip(1.0 - dist / radius, 0, 1)

    el = np.clip(e, 0, 1)
    base = cfg["base_height"] * el ** cfg["base_pow"]
    hills = cfg["hill_height"] * hn * np.minimum(1.0, el / 0.3)
    mount = cfg["mountain_height"] * m ** cfg["mountain_pow"] * el ** cfg["mountain_e_pow"]
    step = cfg["coast_step"]
    ramp = lambda v: np.clip(v / 0.1, 0, 1) ** 2 * (3 - 2 * np.clip(v / 0.1, 0, 1))
    from . import ranges as rg
    rlist = rg.seed_ranges(F, w, h, e, mesh, cfg, rng_seed, template, orient_k, frame) if F is not None else []
    rfield, rmeta, ridge = rg.build_field(rlist, mesh, e, cfg, rng_seed, w, h)
    # keep the share of mountain ground steady across seeds: rescale the range contribution toward the target
    rf_scale = 1.0
    lm = land
    for _ in range(3):
        zl = base + hills + mount + rfield * rf_scale + step * ramp(e)
        share = float((zl[lm] > cfg["mountain_elev"]).mean()) if lm.any() else 0.0
        if share <= 0:
            rf_scale = min(rf_scale * 1.5, 2.0)
            continue
        rf_scale = float(np.clip(rf_scale * (cfg["mountain_target"] / share) ** 0.7, 0.4, 2.0))
    rfield = rfield * rf_scale
    if ridge is not None:
        ridge["scale"] = rf_scale
    zland = base + hills + mount + rfield + step * ramp(e)
    zsea = -cfg["ocean_depth"] * np.clip(-e, 0, 1) ** cfg["ocean_pow"] - step * ramp(-e)
    z = np.where(land, zland, zsea).astype(np.float32)
    return z, e.astype(np.float32), peaks, rmeta, rfield, ridge

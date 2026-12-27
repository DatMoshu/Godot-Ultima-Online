"""Stage 4: drainage. mapgen4's tree grown from the sea by a priority queue on elevation, plus lakes.

mapgen4 has no lakes. Here the priority flood doubles as depression finding: a region whose filled
elevation exceeds its raw elevation sits in a depression; large ones become lakes (surface at the
spill level), small ones are filled so every land region still drains to the sea.
"""
import heapq

import numpy as np
from scipy import sparse
from scipy.sparse import csgraph


def settle_inland_seas(mesh, z, cfg):
    """Enclosed ocean components that never reach the border and are small become low land."""
    ocean = z < 0
    sub = mesh.graph()
    keep = ocean[mesh.nbr_src] & ocean[mesh.nbr_idx]
    g = sparse.csr_matrix((np.ones(keep.sum()), (mesh.nbr_src[keep], mesh.nbr_idx[keep])), shape=(mesh.n, mesh.n))
    _, lab = csgraph.connected_components(g, directed=False)
    lab = np.where(ocean, lab, -1)
    touch = np.zeros(lab.max() + 2, dtype=bool)
    touch[lab[(mesh.boundary > 0) & ocean]] = True
    size = np.bincount(lab[ocean], minlength=lab.max() + 1)
    small = ocean & ~touch[lab] & (size[lab] < cfg["inland_sea_min_regions"])
    z = z.copy()
    z[small] = 0.6
    return z, int(small.sum())


def priority_flood(mesh, z, ocean, eps, exits=None, exit_penalty=6.0):
    n = mesh.n
    ptr = mesh.nbr_ptr.tolist()
    idx = mesh.nbr_idx.tolist()
    zl = z.tolist()
    filled = list(zl)
    parent = [-1] * n
    seen = bytearray(n)
    heap = []
    for r in np.flatnonzero(ocean).tolist():
        seen[r] = 1
        heap.append((zl[r], r))
    if exits is not None:  # land on the frame drains off the map, but only when the sea is not an easier way out
        for r in np.flatnonzero(exits & ~ocean).tolist():
            seen[r] = 1
            heap.append((zl[r] + exit_penalty, r))
    heapq.heapify(heap)
    order = []
    push, pop = heapq.heappush, heapq.heappop
    while heap:
        _, r = pop(heap)
        f = filled[r]
        order.append(r)
        for k in range(ptr[r], ptr[r + 1]):
            nb = idx[k]
            if not seen[nb]:
                seen[nb] = 1
                parent[nb] = r
                fn = zl[nb]
                if fn < f + eps:
                    fn = f + eps
                filled[nb] = fn
                push(heap, (fn, nb))
    return np.asarray(parent, dtype=np.int32), np.asarray(filled, dtype=np.float32), np.asarray(order, dtype=np.int64)


def carve_basins(mesh, z, rfield, cfg, w, h, seed):
    """Dig a few basins (range valleys and lowland hollows) so lakes sit where lakes should; the
    priority flood then fills each to its spill level, which gives it an outlet."""
    from . import noise
    rng = noise.child_rng(seed, "basins")
    n = int(round(cfg["basin_per_mpx"] * w * h / 1e6))
    if rfield is None:
        rfield = np.zeros(mesh.n)
    land = z > 2
    rmax = float(rfield.max()) if rfield.size else 0.0
    valley = np.flatnonzero(land & (rfield > 0.12 * rmax) & (rfield < 0.45 * rmax)) if rmax > 5 else np.array([], dtype=int)
    low = np.flatnonzero(land & (z > 3) & (z < 22) & (rfield < 3))
    z = z.copy()
    for i in range(n):
        pool = valley if (i % 2 == 0 and len(valley)) else low
        if not len(pool):
            continue
        c = int(pool[int(rng.integers(len(pool)))])
        hops = int(rng.choice([0, 1, 1, 2, 2, 3]))
        ball = {c}
        frontier = {c}
        for _ in range(hops):
            nxt = set()
            for r in frontier:
                nxt.update(mesh.nbr_idx[mesh.nbr_ptr[r]:mesh.nbr_ptr[r + 1]].tolist())
            ball |= nxt
            frontier = nxt
        ball = np.fromiter(ball, dtype=int)
        ball = ball[z[ball] > 1]
        z[ball] = np.minimum(z[ball], z[c] - float(rng.uniform(2.5, 6.0)))
    return z


def run(mesh, z, cfg, w, h, rfield=None, seed=0):
    """Return dict: elevation (settled), flow_to, order, water (0 none, 1 ocean, 2 lake), lake_level, lake_id."""
    z = carve_basins(mesh, z, rfield, cfg, w, h, seed)
    z, filled_in = settle_inland_seas(mesh, z, cfg)
    ocean = z < 0
    parent, filled, order = priority_flood(mesh, z, ocean, cfg["flood_eps"], mesh.boundary > 0, cfg["exit_penalty"])
    land = ~ocean
    depth = filled - z
    dep = land & (depth > cfg["lake_min_depth"])
    keep = dep[mesh.nbr_src] & dep[mesh.nbr_idx]
    g = sparse.csr_matrix((np.ones(keep.sum()), (mesh.nbr_src[keep], mesh.nbr_idx[keep])), shape=(mesh.n, mesh.n))
    ncomp, lab = csgraph.connected_components(g, directed=False)
    lab = np.where(dep, lab, -1)
    area = np.bincount(lab[dep], weights=mesh.area[dep], minlength=ncomp)
    count = np.bincount(lab[dep], minlength=ncomp)
    land_area = float(mesh.area[land].sum())
    # candidate lakes by area; keep the biggest up to the count and area caps
    cand = np.flatnonzero((area >= cfg["lake_min_area"]) & (count >= cfg["lake_min_regions"]))
    cand = cand[np.argsort(-area[cand], kind="stable")]
    # a lake is a compact water body: an elongated depression (a drowned valley floor) would read as a wide snake channel
    amax = float(cfg["lake_max_aspect"])
    if amax > 0 and len(cand):
        def aspect(c):
            p = mesh.point[lab == c].astype(np.float64)
            if len(p) < 3:
                return 1.0
            ev = np.linalg.eigvalsh(np.cov(p.T) + 1e-9 * np.eye(2))
            return float(np.sqrt(ev[1] / max(ev[0], 1e-9)))
        cand = np.asarray([c for c in cand if aspect(c) <= amax], dtype=cand.dtype)
    max_lakes = int(round(cfg["lake_max_per_mpx"] * w * h / 1e6))
    chosen, total = [], 0.0
    for c in cand:
        if len(chosen) >= max_lakes:
            break
        if (total + area[c]) > cfg["lake_area_cap"] * land_area:
            continue
        if area[c] > float(cfg.get("lake_max_share", 1.0)) * land_area:
            continue
        chosen.append(int(c))
        total += float(area[c])
    water = np.where(ocean, 1, 0).astype(np.uint8)
    out = filled.copy()
    out[ocean] = z[ocean]
    lake_level = np.zeros(mesh.n, dtype=np.float32)
    lake_id = np.full(mesh.n, -1, dtype=np.int32)
    for i, c in enumerate(chosen):
        members = lab == c
        level = float(filled[members].max())
        water[members] = 2
        out[members] = level
        lake_level[members] = level
        lake_id[members] = i
    return {"elevation": out.astype(np.float32), "flow_to": parent, "order": order, "water": water,
            "lake_level": lake_level, "lake_id": lake_id, "inland_filled": filled_in,
            "depressions": int(len(cand)), "lakes": len(chosen)}

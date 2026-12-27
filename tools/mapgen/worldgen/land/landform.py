"""Stage 4b: land sculpted on its own drainage tree (land_model "drainage").

mapgen4 grows the river tree from the sea and never lets the ground disagree with it. This stage goes one step
further, after Cordonnier et al. 2016 ("Large Scale Terrain Generation from Tectonic Uplift and Fluvial Erosion"):
with the drainage tree known, the steady state of the stream-power law  dz/dt = U - K A^m S  has the closed form

    slope(r) = U(r) / (K * A(r)^m)          z(r) = z(downstream(r)) + slope(r) * distance

so a region's height is the height of the region it drains to plus a rise that is steep where the uplift U is high
(the seeded range skeletons) and where little water has gathered (A small: ridges, valley heads), and nearly flat on
the trunk rivers. Integrating that up the tree from the sea and re-routing the flow on the result a few times gives
branching ridgelines with foothills, valleys that are the rivers, and lowlands that rise gently inland. Every land
region drains to the sea or a lake by construction, and no river ever runs uphill.

Lakes found by the first priority flood stay flat at their outlet level. Ocean regions keep their depth.
Pure numpy plus one Python loop per pass; deterministic.
"""
import numpy as np

from . import drainage, noise


def _accumulate(order, parent, area):
    acc = area.astype(np.float64).tolist()
    par = parent.tolist()
    for r in reversed(order.tolist()):
        p = par[r]
        if p >= 0:
            acc[p] += acc[r]
    return np.asarray(acc)


def _integrate(order, parent, base, rise, flat):
    """z = z[parent] + rise, walking the flood order (downstream first). Roots keep `base`."""
    z = base.astype(np.float64).tolist()
    par = parent.tolist()
    rs = rise.tolist()
    fl = flat.tolist()
    for r in order.tolist():
        p = par[r]
        if p < 0:
            continue
        z[r] = z[p] if (fl[r] and fl[p]) else z[p] + rs[r]
    return np.asarray(z)


def sculpt(mesh, dr, guide, rfield, cfg, seed, w, h):
    """Return a copy of the drainage result `dr` whose elevation, flow_to and order follow the sculpted land."""
    n = mesh.n
    water = dr["water"]
    ocean = water == 1
    lake = water == 2
    land = ~ocean
    if not land.any():
        return dr
    x, y = mesh.point[:, 0].astype(np.float64), mesh.point[:, 1].astype(np.float64)
    parent, order = dr["flow_to"].copy(), dr["order"].copy()

    # uplift: a low background everywhere (rolling lowland, stronger where the hill noise says so) plus the range
    # skeletons at full strength
    crest = max(float(cfg["range_height"]), 1.0)
    rf = np.clip(np.asarray(rfield, dtype=np.float64) / crest, 0, None) if rfield is not None else np.zeros(n)
    hills = noise.Fbm(noise.child_rng(seed, "land-uplift"), w, h, float(cfg["land_hill_cell"]), 4, gain=0.55).points(x, y)
    hills = np.clip(0.5 + 1.6 * hills, 0.0, 1.0)
    low = float(cfg["land_uplift_low"]) * (0.35 + 1.3 * hills ** 1.5)
    uplift = low + rf ** float(cfg["land_range_pow"])
    # erodibility varies a little so neighbouring valleys are not copies of each other
    kn = noise.Fbm(noise.child_rng(seed, "land-erod"), w, h, float(cfg["land_erod_cell"]), 3, gain=0.5).points(x, y)
    uplift = uplift * np.exp(float(cfg["land_erod_var"]) * 2.0 * kn)

    a0 = float(np.median(mesh.area[land])) or 1.0
    m = float(cfg["land_area_exp"])
    cap = float(cfg["land_max_rise"])
    exits = (mesh.boundary > 0)
    base = np.where(ocean, 0.0, np.minimum(np.clip(guide, 0.3, None), float(cfg["land_exit_height"])))
    z = np.asarray(guide, dtype=np.float64).copy()
    scale = None
    # each lake with the regions around it, for the spill rule below
    lid = dr["lake_id"]
    lakes = []
    for i in np.unique(lid[lid >= 0]).tolist():
        mem = np.flatnonzero(lid == i)
        nb = np.unique(np.concatenate([mesh.nbr_idx[mesh.nbr_ptr[r]:mesh.nbr_ptr[r + 1]] for r in mem.tolist()]))
        lakes.append((mem, nb[lid[nb] != i]))
    for it in range(max(int(cfg["land_iterations"]), 1)):
        area = _accumulate(order, parent, np.where(land, mesh.area, 0.0))
        par_safe = np.where(parent >= 0, parent, np.arange(n))
        dist = np.hypot(x - x[par_safe], y - y[par_safe])
        slope = uplift / np.maximum(area / a0, 1.0) ** m
        rise = slope * dist
        if scale is None:
            # one scale for the whole run, set on the first tree so the crests reach the configured height
            z0 = _integrate(order, parent, base, rise, lake)
            top = float(np.quantile(z0[land], 0.998))
            scale = float(cfg["land_crest_share"]) * crest / max(top, 1e-6) if rf.max() > 0.05 else \
                float(cfg["land_plain_top"]) / max(top, 1e-6)
        rise = np.minimum(rise * scale, cap * dist / max(float(cfg["mesh_spacing"]), 1.0)) + float(cfg["flood_eps"])
        z = _integrate(order, parent, base, rise, lake)
        z = np.where(ocean, guide, z)
        if it + 1 < int(cfg["land_iterations"]):
            # the ground has changed: water takes the steepest way down the new surface. A lake stays a lake: its
            # surface is put just above the lowest ground on its rim (the spill point), so it has exactly one outlet
            # and everything else around it drains in
            zf = z.copy()
            for mem, nb in lakes:
                dry = nb[~ocean[nb]]
                if len(dry):
                    dz = np.sort(zf[dry])
                    lvl = float(dz[0])
                    lvl2 = float(dz[1]) if len(dz) >= 2 else lvl + 1e-3
                else:
                    lvl = 0.5
                    lvl2 = 0.5 + 1e-3
                if len(dry) < len(nb):
                    lvl = min(lvl, 0.5)
                base_lvl = max(lvl, 0.3)
                gap = lvl2 - base_lvl
                eps = min(1e-3, 0.5 * gap) if gap > 0 else 0.0
                zf[mem] = np.float32(base_lvl + eps) if eps > 0 else np.float32(base_lvl)
            parent, _filled, order = drainage.priority_flood(mesh, zf.astype(np.float32), ocean, 0.0, exits,
                                                            cfg["exit_penalty"])
    out = dict(dr)
    elev = z.astype(np.float32)
    out["elevation"] = elev
    out["flow_to"] = parent
    out["order"] = order
    lvl = dr["lake_level"].copy()
    for i in np.unique(lid[lid >= 0]):   # a lake's surface is the height its (flat) regions ended at
        mem = lid == i
        level = float(elev[mem].max())
        elev[mem] = level
        lvl[mem] = level
    out["lake_level"] = lvl
    out["catchment"] = _accumulate(order, parent, np.where(land, mesh.area, 0.0)).astype(np.float32)
    return out

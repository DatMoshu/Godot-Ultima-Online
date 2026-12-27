"""The land in order: mesh, outline, heights, drainage, rain, rivers, ground, tiles."""
import numpy as np

from . import biomes as bm, drainage, elevation, landform, mesh as mesh_mod, noise, rain, rivers, sketch, tiles
from .raster import Fields


def _outline(size, seed, shape, cfg):
    """The land and sea field of the map."""
    w, h = size
    if "picture" in shape:
        return _close(sketch.from_picture(shape["picture"], w, h, cfg), size, seed, shape, cfg)
    ww, wh = sketch.world_dims(w, h, cfg) if shape.get("window", True) else (w, h)
    F = sketch.build(noise.child_rng(seed, "sketch"), ww, wh, cfg, shape)
    if (ww, wh) != (w, h):
        x0, y0 = sketch.pick_window(F, ww, wh, w, h, cfg["sketch_cell"], noise.child_rng(seed, "window"), float(shape.get("window_land", 0.55)))
        x0, y0 = int(np.clip(x0, 0, ww - w)), int(np.clip(y0, 0, wh - h))
        F = sketch.crop(F, ww, wh, x0, y0, w, h, cfg["sketch_cell"])
    return _close(F, size, seed, shape, cfg)


def _close(F, size, seed, shape, cfg):
    """Closes the sea round the map border, unless land may run off the map."""
    if cfg["edge"] == "open":
        return F
    w, h = size
    # Taper before the drainage runs, so the rivers meet the new coast.
    xs, ys = np.linspace(0, w - 1, F.shape[1]), np.linspace(0, h - 1, F.shape[0])
    distance = np.minimum(np.minimum(xs, w - 1 - xs)[None, :], np.minimum(ys, h - 1 - ys)[:, None])
    margin = max(1.0, min(w, h) * float(shape.get("margin", 0.14)))
    bends = noise.Fbm(noise.child_rng(seed, "island-margin"), w, h, max(4, margin), 3).grid(ys, xs)
    F = np.minimum(F, distance / margin - 1.0 + bends * 0.5).astype(np.float32)
    return F


def generate(size, seed, shape, cfg, log=lambda message: None):
    """The rasters and rivers of one map. `shape` is a land shape (shapes/*.json), `cfg` settings.load()."""
    w, h = size
    cfg = {**cfg, **shape.get("settings", {})}
    # The outline stretches with the map and the noise does not, so the same noise breaks up more of a big map's coast.
    cfg["coast_noise"] *= cfg["coast_amount"] * min(1.0, cfg["coast_calm_size"] / max(w, h))
    cfg["coast_tile_amp"] *= 0.25 + 0.75 * cfg["coast_amount"]
    if not shape.get("desert"):
        cfg["desert_region_radius"] = 0
    log("Drawing the coast")
    mesh = mesh_mod.build(noise.child_rng(seed, "mesh"), w, h, cfg)
    F = _outline(size, seed, shape, cfg)
    sk = sketch.sample(F, w, h, mesh.point)
    log("Raising mountains")
    z, e, _, _, rfield, ridge = elevation.run(mesh, sk, cfg, seed, w, h, F=F)
    dr = drainage.run(mesh, z, cfg, w, h, rfield, seed)
    dr = landform.sculpt(mesh, dr, dr["elevation"], rfield, cfg, seed, w, h)
    elev, water = dr["elevation"], dr["water"]
    log("Running rivers")
    climate = rain.run(mesh, elev, water, cfg, seed, w, h)
    flow = rivers.accumulate(mesh, dr["flow_to"], dr["order"], climate["rainfall"], water)
    chosen, _ = rivers.select(mesh, dr["flow_to"], flow, water, cfg)
    chains = rivers.chains(mesh, dr["flow_to"], flow, water, chosen, cfg, climate["rainfall"], w * h)
    courses = rivers.geometry(mesh, chains, flow, water, cfg, seed, elev)

    land = water != 1
    wet = bm.region_wetness(mesh, dr["flow_to"], flow, elev, water)
    fill = _land_neighbour_mean(mesh, climate["rainfall"], land)
    rainfall = np.where(land, climate["rainfall"], np.where(np.isnan(fill), 0.5, fill))
    lake = (water == 2).astype(np.float32)
    fields = Fields(z=elev, lk=lake, ll=dr["lake_level"] * lake, sk=np.clip(-e, 0, 1), rn=rainfall, tp=climate["temperature"], wt=np.where(land, wet, 0.0))
    log("Laying the ground")
    return tiles.build(mesh, fields, courses, cfg, seed, w, h, bm.load_table(), ridge)


def _land_neighbour_mean(mesh, values, land):
    m = land[mesh.nbr_idx]
    num = np.bincount(mesh.nbr_src[m], weights=values[mesh.nbr_idx[m]], minlength=mesh.n)
    den = np.bincount(mesh.nbr_src[m], minlength=mesh.n)
    return np.where(den > 0, num / np.maximum(den, 1), np.nan)

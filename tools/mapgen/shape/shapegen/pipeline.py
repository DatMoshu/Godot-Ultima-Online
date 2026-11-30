"""The shape pipeline: mesh, sketch, elevation, drainage, rain, rivers, biomes, rasterise, write."""
import json
import time
from hashlib import sha256
from pathlib import Path

import numpy as np

from . import VERSION, biomes as bm, drainage, elevation, mesh as mesh_mod, metrics, noise, rain, rivers, settings, sketch, tiles
from . import world_io


class Timer:
    def __init__(self):
        self.stages = []

    def run(self, name, reads, writes, fn):
        t = time.perf_counter()
        out = fn()
        ms = (time.perf_counter() - t) * 1000
        self.stages.append({"name": name, "version": VERSION, "reads": reads, "writes": writes, "ms": round(ms, 1)})
        return out


def land_neighbour_mean(mesh, values, land):
    """Mean of `values` over land neighbours of each region (for filling ocean regions)."""
    m = land[mesh.nbr_idx]
    num = np.bincount(mesh.nbr_src[m], weights=values[mesh.nbr_idx[m]], minlength=mesh.n)
    den = np.bincount(mesh.nbr_src[m], minlength=mesh.n)
    return np.where(den > 0, num / np.maximum(den, 1), np.nan)


def generate(size, seed, template=None, sketch_file=None, cfg=None, name=None, log=print,
             world=None, window=None, fit="region"):
    w, h = size
    cfg = cfg or settings.load()
    seed = int(seed)
    if template:  # a template may carry setting overrides (e.g. rougher coasts for islands)
        cfg = {**cfg, **sketch.load_template(template).get("settings", {})}
    T = Timer()
    G = {}

    def do_mesh():
        return mesh_mod.build(noise.child_rng(seed, "mesh"), w, h, cfg)
    mesh = T.run("mesh", [], ["regions.point", "regions.triangle", "regions.halfedge", "regions.boundary"], do_mesh)
    log(f"mesh: {mesh.n} regions, {len(mesh.triangle)} triangles")

    def do_sketch():
        ww, wh = sketch.world_dims(w, h, cfg, world, fit)
        F, meta = sketch.build(noise.child_rng(seed, "sketch"), ww, wh, cfg, template=template, sketch=sketch_file)
        if (ww, wh) != (w, h):
            tpl0 = sketch.load_template(template) if template else {}
            if window is None:
                x0, y0 = sketch.pick_window(F, ww, wh, w, h, cfg["sketch_cell"], noise.child_rng(seed, "window"),
                                            float(tpl0.get("window_land", 0.55)))
            else:
                x0, y0 = window
            x0 = int(np.clip(x0, 0, max(ww - w, 0)))
            y0 = int(np.clip(y0, 0, max(wh - h, 0)))
            F = sketch.crop(F, ww, wh, x0, y0, w, h, cfg["sketch_cell"])
        else:
            x0 = y0 = 0
        if fit == "island":
            # Taper the sketch before drainage so rivers meet the new coast.
            xs = np.linspace(0, w - 1, F.shape[1])
            ys = np.linspace(0, h - 1, F.shape[0])
            distance = np.minimum(np.minimum(xs, w - 1 - xs)[None, :],
                                  np.minimum(ys, h - 1 - ys)[:, None])
            width = min(w, h) * 0.14
            bends = noise.Fbm(noise.child_rng(seed, "island-margin"), w, h, max(4, width), 3).grid(ys, xs)
            ceiling = distance / max(width, 1) - 0.8 + bends * 0.65
            F = np.minimum(F, ceiling).astype(np.float32)
        meta.update(world=[ww, wh], window=[x0, y0], fit=fit)
        return F, meta
    F, smeta = T.run("sketch", ["regions.point"], [], do_sketch)
    sk = sketch.sample(F, w, h, mesh.point)

    def do_elev():
        tpl = sketch.load_template(template) if template else None
        return elevation.run(mesh, sk, cfg, seed, w, h, F=F, template=tpl, orient_k=smeta.get("orientation", 0),
                             frame=(*smeta["world"], *smeta["window"]))
    z, e, peaks, rmeta, rfield, ridge = T.run("elevation", ["regions.point"], ["regions.elevation"], do_elev)

    dr = T.run("drainage", ["regions.elevation"], ["regions.flow_to", "regions.water", "regions.elevation"],
               lambda: drainage.run(mesh, z, cfg, w, h, rfield, seed))
    elev = dr["elevation"]
    water = dr["water"]
    rn = T.run("rain", ["regions.elevation", "regions.water"], ["regions.rainfall", "regions.temperature"],
               lambda: rain.run(mesh, elev, water, cfg, seed, w, h))

    def do_rivers():
        flow = rivers.accumulate(mesh, dr["flow_to"], dr["order"], rn["rainfall"], water)
        sel, thr = rivers.select(mesh, dr["flow_to"], flow, water, cfg)
        chs = rivers.chains(mesh, dr["flow_to"], flow, water, sel, cfg, rn["rainfall"], w * h)
        geo = rivers.geometry(mesh, chs, flow, water, cfg, seed, elev)
        return flow, sel, thr, geo
    flow, sel, thr, geo = T.run("rivers", ["regions.flow_to", "regions.rainfall"], ["regions.flow", "networks"], do_rivers)
    water_r = water.copy()
    water_r[sel & (water == 0)] = 3

    table = bm.load_table()

    def do_biomes():
        wet = bm.region_wetness(mesh, dr["flow_to"], flow, elev, water)
        down = np.where(dr["flow_to"] >= 0, dr["flow_to"], np.arange(mesh.n))
        slope = np.abs(elev - elev[down]) / cfg["mesh_spacing"] * 1.5
        b = bm.classify(table, elev, rn["rainfall"], rn["temperature"], wet, slope)
        b = np.where(water == 1, np.where(-elev <= cfg["shallow_max_depth"], 2, 1), b)
        b = np.where(water == 2, bm.ENGINE_BIOMES.index("river"), b).astype(np.uint8)
        return wet, b
    wet, rbiome = T.run("biomes", ["regions.rainfall", "regions.temperature", "regions.flow"], ["regions.biome"], do_biomes)

    # per-region fields for the tile stage
    rn_i = rn["rainfall"].copy()
    land = water != 1
    fill = land_neighbour_mean(mesh, rn_i, land)
    rn_i = np.where(land, rn_i, np.where(np.isnan(fill), 0.5, fill))
    tp_i = rn["temperature"]
    from .raster import Fields
    lk = (water == 2).astype(np.float32)
    fields = Fields(z=elev, lk=lk, ll=dr["lake_level"] * lk, sk=np.clip(-e, 0, 1), rn=rn_i, tp=tp_i,
                    wt=np.where(land, wet, 0.0))
    res = T.run("rasterise", ["regions.*"], ["rasters.*", "networks"],
                lambda: tiles.build(mesh, fields, geo, cfg, seed, w, h, table, ridge))
    edges_out = res["_edges"]
    mt = T.run("metrics", ["rasters.*"], [], lambda: metrics.compute(res, edges_out, res["_nodes"], bm.ENGINE_BIOMES))
    return {
        "mesh": mesh, "cfg": cfg, "seed": seed, "size": (w, h), "template": template, "sketch_meta": smeta,
        "sketch": F, "elevation": elev, "z_raw": z, "water": water_r, "flow_to": dr["flow_to"], "flow": flow,
        "rain": rn, "rbiome": rbiome, "res": res, "metrics": mt, "stages": T.stages, "drain": dr,
        "ranges": rmeta, "river_regions": int(sel.sum()), "river_threshold": thr, "peaks": len(peaks), "name": name,
    }

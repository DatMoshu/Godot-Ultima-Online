"""Stage 8 driver: every tile raster from the region fields and river chains."""
import numpy as np
from scipy import ndimage

from . import biomes as bm
from . import noise, raster

B = {n: i for i, n in enumerate(bm.ENGINE_BIOMES)}


def slope_raster(h):
    hh = h.astype(np.int32)
    s = np.zeros(hh.shape, dtype=np.int32)
    d = np.abs(hh[:, 1:] - hh[:, :-1])
    s[:, 1:] = np.maximum(s[:, 1:], d)
    s[:, :-1] = np.maximum(s[:, :-1], d)
    d = np.abs(hh[1:] - hh[:-1])
    s[1:] = np.maximum(s[1:], d)
    s[:-1] = np.maximum(s[:-1], d)
    return np.minimum(s, 255).astype(np.uint8)


def shift_any(mask):
    """True where a 4-neighbour of the cell is set."""
    r = np.zeros_like(mask)
    r[1:] |= mask[:-1]
    r[:-1] |= mask[1:]
    r[:, 1:] |= mask[:, :-1]
    r[:, :-1] |= mask[:, 1:]
    return r


def build(mesh, fields, chains, cfg, seed, w, h, table, ridge=None):
    big = w * h > cfg["edt_exact_max_px"]
    stride = int(cfg["edt_stride"]) if big else 1
    out = raster.interpolate(mesh, fields, cfg, seed, w, h)
    land, lakemask, ocean = raster.land_masks(out, mesh, cfg, w, h)
    band = np.full((h, w), -1.0, dtype=np.float32)
    valley = np.zeros((h, w), dtype=bool)
    if ridge is not None:
        from . import ranges as rg
        band, hc, valley = rg.tile_band(ridge, w, h, cfg, seed)
        bump = cfg["range_height"] * ridge.get("scale", 1.0) * hc * np.clip(band, 0, 1.15) ** 1.2 * np.where(valley, 0.45, 1.0)
        out["hf"] = np.where((band > 0) & land, np.maximum(out["hf"], bump), out["hf"]).astype(np.float32)
        del hc, bump
    rock = (band > 0) & land & ~ndimage.binary_erosion(valley)
    core = (band > cfg["band_core"]) & rock
    hf = out["hf"]
    bed, d_ocean = raster.ocean_height(ocean, out, cfg, w, h, stride)
    height = np.where(land, np.clip(np.rint(hf), 0, 127), 0).astype(np.int16)
    height = np.where(ocean, np.rint(bed), height).astype(np.int16)
    depth_lake = 1.0 + 3.0 * np.clip((out["lk"] - 0.5) * 2.0, 0, 1)
    lake_h = np.rint(out["ll"] - depth_lake)
    height = np.where(lakemask, np.clip(lake_h, -128, 127), height).astype(np.int16)

    net, edges, nodes, rstats = raster.draw_rivers(chains, land, lakemask, ocean, cfg, w, h)
    rivermask = net > 0
    # water layer
    water = np.zeros((h, w), dtype=np.uint8)
    water[ocean] = raster.OCEAN
    water[lakemask] = raster.LAKE
    water[rivermask & land] = raster.RIVER
    wdepth = np.zeros((h, w), dtype=np.uint8)
    wdepth[ocean] = np.clip(-height[ocean], 0, 255)
    wdepth[lakemask] = np.clip(np.rint(depth_lake[lakemask]), 1, 255).astype(np.uint8)
    wdepth[rivermask & land] = 1
    slope = slope_raster(height)

    # biomes by strips (needs noise per strip), beach from distance to the ocean
    d_land = raster.edt(~ocean, stride, w, h)  # distance from land to the nearest ocean tile
    cell = float(cfg["biome_noise_cell"])
    rn_n = noise.Fbm(noise.child_rng(seed, "b-rain"), w, h, cell, 3, gain=0.5)
    rn_m = noise.Fbm(noise.child_rng(seed, "b-rain-m"), w, h, cell / 3.0, 2, gain=0.5)
    rn_s = noise.Fbm(noise.child_rng(seed, "b-rain-s"), w, h, 14.0, 2, gain=0.5)
    pt_n = noise.Fbm(noise.child_rng(seed, "b-patch"), w, h, 55.0, 3, gain=0.55)
    ocean_frac = ndimage.uniform_filter(ocean.astype(np.float32), 31)
    slope_s = ndimage.uniform_filter(slope.astype(np.float32), 7)
    tp_n = noise.Fbm(noise.child_rng(seed, "b-temp"), w, h, 2 * cell, 2)
    wt_n = noise.Fbm(noise.child_rng(seed, "b-wet"), w, h, cell / 3, 3, gain=0.6)
    bc_n = noise.Fbm(noise.child_rng(seed, "b-beach"), w, h, 80.0, 3)
    def dist_to(feature):
        if not feature.any():
            return np.full((h, w), 1e4, dtype=np.float32)
        return raster.edt(~feature, stride, w, h)
    d_river = dist_to(rivermask | lakemask)
    biome = np.zeros((h, w), dtype=np.uint8)
    rain_u = np.zeros((h, w), dtype=np.uint8)
    temp_u = np.zeros((h, w), dtype=np.uint8)
    wet_t = np.zeros((h, w), dtype=np.float32)
    ch = int(cfg["raster_chunk"])
    xs = np.arange(w, dtype=np.float64)
    beach_all = np.zeros((h, w), dtype=bool)
    def bstrip(y0):
        y1 = min(h, y0 + ch)
        ys = np.arange(y0, y1, dtype=np.float64)
        rn = out["rn"][y0:y1] + cfg["biome_rain_noise"] * 2 * rn_n.grid(ys, xs) + 0.10 * 2 * rn_m.grid(ys, xs) + 0.06 * 2 * rn_s.grid(ys, xs)
        rn = np.clip(np.maximum(rn - cfg["coast_dry"] * np.exp(-d_land[y0:y1] / cfg["coast_dry_scale"]), np.minimum(rn, 0.32)), 0, 1)
        patch = np.clip(pt_n.grid(ys, xs) * 1.6 + 0.5, 0, 1)
        tp = np.clip(out["tp"][y0:y1] + cfg["biome_temp_noise"] * 2 * tp_n.grid(ys, xs), 0, 1)
        wt = np.clip(out["wt"][y0:y1] * (1 + cfg["biome_wet_noise"] * 2 * wt_n.grid(ys, xs)), 0, 1)
        e = height[y0:y1].astype(np.float32)
        sl = slope[y0:y1].astype(np.float32)
        b = bm.classify(table, e, rn, tp, wt, sl, patch)
        if not cfg["snow"]:
            b = np.where(b == B["snow"], B["high_mountain"], b)
        # woods are placed below from patch noise and feature bands, not from rainfall alone
        b = np.where((b == B["forest"]) | (b == B["dense_forest"]), B["grassland"], b)
        # mountains come from the tile-level band (skeleton + ridged noise), not from an elevation threshold
        mt = (b == B["mountain"]) | (b == B["high_mountain"]) | (b == B["snow"])
        b = np.where(mt & ~rock[y0:y1], B["grassland"], b)
        b = np.where(rock[y0:y1], np.where(core[y0:y1], B["high_mountain"], B["mountain"]), b)
        # beach: broad sandy bays on sheltered, low, gentle coast; none under cliffs and on headlands
        bn = bc_n.grid(ys, xs) * 0.5 + 0.5
        shelter = np.clip((ocean_frac[y0:y1] - 0.3) / 0.25, 0, 1)
        gentle = np.clip(2.8 - slope_s[y0:y1], 0, 1)
        taper = np.clip((bn - cfg["beach_gate"]) / 0.12, 0, 1)  # tapers to nothing at the ends of a beach
        width = cfg["beach_width"] * (0.3 + 1.0 * taper) * (0.2 + 0.8 * shelter) * gentle * np.clip(1.3 - 0.4 * sl, 0, 1.3)
        beach = (d_land[y0:y1] <= width) & (taper > 0) & (e <= cfg["beach_max_h"]) & (sl <= cfg["beach_max_slope"]) & (width > 0.8) & (d_river[y0:y1] > cfg["beach_river_clear"])
        b = np.where(beach, B["beach"], b)
        beach_all[y0:y1] = beach
        biome[y0:y1] = b
        wet_t[y0:y1] = wt * (rn > 0.35) * (tp > 0.4) * (sl <= 1) * (e <= 5)
        rain_u[y0:y1] = np.rint(rn * 255)
        temp_u[y0:y1] = np.rint(tp * 255)

    from concurrent.futures import ThreadPoolExecutor
    import os
    with ThreadPoolExecutor(max_workers=min(8, os.cpu_count() or 1)) as ex:
        list(ex.map(bstrip, range(0, h, ch)))
    # desert only in a real dry core: cap its share, the wettest desert becomes savanna
    des = biome == B["desert"]
    cap = int(cfg["desert_max_share"] * max(int(land.sum()), 1))
    if des.sum() > cap:
        vals = np.sort(rain_u[des])
        thr = vals[cap]
        biome = np.where(des & (rain_u >= thr), B["savanna"], biome).astype(np.uint8)
    # Break up the hard climate contour with a dry-grass margin. Modulate its
    # depth with the same seeded patch field used for the surrounding grass.
    des = biome == B["desert"]
    if des.any():
        depth = ndimage.distance_transform_edt(des)
        for y0 in range(0, h, ch):
            y1 = min(h, y0 + ch)
            margin = 3 + 12 * np.clip(0.5 + 2 * pt_n.grid(np.arange(y0, y1), xs), 0, 1)
            edge = des[y0:y1] & (depth[y0:y1] <= margin)
            biome[y0:y1][edge] = B["savanna"]
    sav = biome == B["savanna"]
    cap = int(cfg["savanna_max_share"] * max(int(land.sum()), 1))
    if sav.sum() > cap:
        vals = np.sort(rain_u[sav])
        thr = vals[cap]
        biome = np.where(sav & (rain_u >= thr), B["grassland"], biome).astype(np.uint8)
    waterish = ocean | lakemask | (rivermask & land)
    landonly = land & ~rivermask
    # woods: irregular patches (noise) plus bands at mountain feet and along rivers; no coast-distance trend
    mtn = np.isin(biome, [B["mountain"], B["high_mountain"], B["snow"]])
    d_foot = dist_to(mtn)
    rn_full = rain_u.astype(np.float32) / 255.0
    dl = np.minimum(d_land, 150).astype(np.int32)
    lm = land
    cnt = np.bincount(dl[lm], minlength=151).astype(np.float64)
    sm_ = np.bincount(dl[lm], weights=rn_full[lm], minlength=151)
    trend = (sm_ / np.maximum(cnt, 1)).astype(np.float32)
    rn_d = rn_full - trend[dl] + float(rn_full[lm].mean() if lm.any() else 0)
    fn_n = noise.Fbm(noise.child_rng(seed, "b-forest"), w, h, float(cfg["forest_cell"]), 3, gain=0.55)
    fb_n = noise.Fbm(noise.child_rng(seed, "b-forest-band"), w, h, 26.0, 2, gain=0.5)
    score = np.zeros((h, w), dtype=np.float32)
    foot = np.zeros((h, w), dtype=np.float32)
    def fstrip(y0):
        y1 = min(h, y0 + ch)
        ys = np.arange(y0, y1, dtype=np.float64)
        fb = fb_n.grid(ys, xs) * 2.0
        zn = fn_n.grid(ys, xs) * 4.0
        ft = np.clip(1 - d_foot[y0:y1] / (cfg["forest_foot_band"] * np.clip(0.8 + 0.6 * fb, 0.3, 1.5)), 0, 1)
        rv = np.clip(1 - d_river[y0:y1] / (cfg["forest_river_band"] * np.clip(0.9 + 1.2 * fb, 0.2, 2.0)), 0, 1) * (fb > -0.15)
        foot[y0:y1] = ft
        score[y0:y1] = (cfg["forest_w_noise"] * zn + cfg["forest_w_rain"] * 3.0 * (rn_d[y0:y1] - 0.5)
                        + 3.0 * (cfg["forest_w_foot"] * ft + cfg["forest_w_river"] * rv))
    with ThreadPoolExecutor(max_workers=min(8, os.cpu_count() or 1)) as ex:
        list(ex.map(fstrip, range(0, h, ch)))
    elig = (biome == B["grassland"]) & landonly & (d_river > 0) & (rn_full > 0.3)
    want = int(cfg["forest_share"] * max(int(land.sum()), 1))
    if elig.any():
        vals = np.sort(score[elig])[::-1]
        thr = vals[min(want, len(vals) - 1)]
        wood = elig & ((score >= thr) | (foot > 0.25))
        dthr = np.quantile(score[wood], 0.65) if wood.any() else 1e9
        dense = wood & ((score >= dthr) | (foot > 0.08))
        biome = np.where(wood, B["forest"], biome)
        biome = np.where(dense & (foot > 0.2) | (dense & (rn_full > 0.78)), B["dense_forest"], biome).astype(np.uint8)
    # coherent woods: majority-smooth forest and dense forest, drop specks and fill holes
    for names, minsz in (((B["forest"], B["dense_forest"]), cfg["forest_min_tiles"]),):
        f = np.isin(biome, names).astype(np.float32)
        sm = ndimage.uniform_filter(f, 5) > 0.5
        grow = sm & (biome == B["grassland"]) & landonly
        shrink = (f > 0) & ~sm
        biome = np.where(grow, B["forest"], biome)
        biome = np.where(shrink, B["grassland"], biome).astype(np.uint8)
        dn = ndimage.uniform_filter((biome == B["dense_forest"]).astype(np.float32), 5) > 0.5
        biome = np.where((biome == B["dense_forest"]) & ~dn, B["forest"], biome).astype(np.uint8)
    # swamp and wetland: flat, low, wet ground near river mouths and lake shores; grass buffer by construction
    cand = landonly & (wet_t > 0.02)
    swamp = np.zeros((h, w), dtype=bool)
    n_land = int(land.sum())
    if cand.any() and n_land:
        want = cfg["swamp_share"] * n_land
        vals = wet_t[cand]
        if len(vals) > want:
            thr = np.partition(vals, len(vals) - int(want))[len(vals) - int(want)]
        else:
            thr = 0.0
        swamp = cand & (wet_t >= thr)
        swamp = ndimage.binary_opening(swamp, iterations=1)
        lab, n = ndimage.label(swamp)
        if n:
            sizes = np.bincount(lab.ravel(), minlength=n + 1)
            keep = sizes >= cfg["swamp_min_tiles"]
            keep[0] = False
            swamp = keep[lab]
    if swamp.any():
        ring = ndimage.binary_dilation(swamp, iterations=3) & ~swamp & landonly
        biome = np.where(ring, B["grassland"], biome)
        wetter = rain_u > 160
        biome = np.where(swamp, np.where(wetter, B["swamp"], B["wetland"]), biome).astype(np.uint8)
    shallow = (-height <= cfg["shallow_max_depth"])
    biome = np.where(ocean, np.where(shallow, B["shallow_water"], B["deep_water"]), biome)
    biome = np.where(lakemask | (rivermask & land), B["river"], biome).astype(np.uint8)
    beach_all &= land & ~rivermask & (biome == B["beach"])
    shore = beach_all & shift_any(ocean | lakemask)
    water[shore & (water == 0)] = raster.SHORE
    rain_u[ocean] = 255
    material = bm.materials_lut()[biome]
    dirt = bm.BASE_VOCAB["material"].index("dirt")
    material = np.where(valley & landonly, dirt, material).astype(material.dtype)
    network = net
    return {
        "height": height, "water": water, "water_depth": wdepth, "biome": biome, "material": material,
        "slope": slope, "region": out["reg"], "network": network, "rainfall": rain_u, "temperature": temp_u,
        "_land": land, "_lake": lakemask, "_ocean": ocean, "_edges": edges, "_nodes": nodes, "_rstats": rstats,
    }

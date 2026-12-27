"""Stage 8 driver: every tile raster from the region fields and river chains."""
import numpy as np
from scipy import ndimage

from . import biomes as bm
from . import landrelief, noise, rain, raster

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


def drop_small(mask, min_tiles):
    """Remove 8-connected components of `mask` smaller than min_tiles."""
    if min_tiles <= 1 or not mask.any():
        return mask
    lab, n = ndimage.label(mask, structure=np.ones((3, 3)))
    sizes = np.bincount(lab.ravel(), minlength=n + 1)
    keep = sizes >= min_tiles
    keep[0] = False
    return keep[lab]


SMOOTH_BIOMES = ("grassland", "savanna", "forest", "dense_forest", "jungle", "desert", "tundra")


def smooth_biomes(biome, cfg, eligible):
    """Coherent climate regions: majority filter over the land biomes, then merge small patches into the
    surrounding biome. Rock, beach, swamp, water and rivers are left alone (`eligible` excludes them)."""
    ids = [B[n] for n in SMOOTH_BIOMES]
    el = eligible & np.isin(biome, ids)
    k = int(cfg["biome_smooth"])
    if k >= 3 and el.any():
        best = np.full(biome.shape, -1.0, dtype=np.float32)
        lab = biome.copy()
        for i in ids:
            sc = ndimage.uniform_filter(((biome == i) & el).astype(np.float32), k)
            sc = sc + (biome == i) * np.float32(0.02)  # ties keep the current biome
            up = sc > best
            best = np.where(up, sc, best)
            lab = np.where(up, np.uint8(i), lab)
        biome = np.where(el, lab, biome).astype(np.uint8)
    mp = int(cfg["biome_min_patch"])
    if mp > 1:
        for i in ids:
            m = (biome == i) & eligible
            if not m.any():
                continue
            l4, n = ndimage.label(m)
            sizes = np.bincount(l4.ravel(), minlength=n + 1)
            small = (sizes < mp)
            small[0] = False
            sm = small[l4]
            if not sm.any():
                continue
            donor = eligible & np.isin(biome, ids) & ~sm
            if not donor.any():
                continue
            idx = ndimage.distance_transform_edt(~donor, return_distances=False, return_indices=True)
            biome = np.where(sm, biome[idx[0], idx[1]], biome).astype(np.uint8)
    return biome


def _fill_unfed_water_arms(ocean, lakemask, land, hf, rivermask, arm_open_r=8, near=4, min_arm_area=150, min_arm_len=55):
    """Fill narrow dead-end ocean/lake arms that have no river feeding them (dual of pond_min_width)."""
    if not (ocean.any() or lakemask.any()):
        return ocean, lakemask, land, hf
    from skimage.morphology import skeletonize
    h, w = ocean.shape
    sink = ocean | lakemask
    pad = arm_open_r + 2
    S = np.pad(sink, pad, constant_values=False)
    yy, xx = np.ogrid[-arm_open_r:arm_open_r + 1, -arm_open_r:arm_open_r + 1]
    disk_r = (yy * yy + xx * xx) <= arm_open_r * arm_open_r
    yy2, xx2 = np.ogrid[-2:3, -2:3]
    disk_2 = (yy2 * yy2 + xx2 * xx2) <= 4
    big = ndimage.binary_opening(S, structure=disk_r)
    arm = S & ~ndimage.binary_dilation(big, structure=disk_2)
    arm = ndimage.binary_opening(arm, structure=disk_2)[pad:-pad, pad:-pad]
    big = big[pad:-pad, pad:-pad]
    lab, k = ndimage.label(arm, structure=np.ones((3, 3)))
    if not k:
        return ocean, lakemask, land, hf
    yyn, xxn = np.ogrid[-near:near + 1, -near:near + 1]
    disk_n = (yyn * yyn + xxn * xxn) <= near * near
    near_river = ndimage.binary_dilation(rivermask, structure=disk_n)
    d_big = ndimage.distance_transform_edt(~big) if big.any() else np.full((h, w), 1e4)
    fill = np.zeros((h, w), dtype=bool)
    for j, sl in enumerate(ndimage.find_objects(lab), 1):
        comp = lab[sl] == j
        if comp.sum() < min_arm_area:
            continue
        if sl[0].start <= 2 or sl[1].start <= 2 or sl[0].stop >= h - 2 or sl[1].stop >= w - 2:
            continue
        sk = skeletonize(np.pad(comp, 1))[1:-1, 1:-1]
        if sk.sum() < min_arm_len or comp.sum() / max(float(sk.sum()), 1.0) < 6.0:
            continue
        nb = ndimage.convolve(sk.astype(np.uint8), np.ones((3, 3), dtype=np.uint8), mode="constant")
        tips = np.argwhere(sk & (nb == 2))
        if not len(tips):
            continue
        dtip = d_big[tips[:, 0] + sl[0].start, tips[:, 1] + sl[1].start]
        if dtip.max() < min_arm_len * 0.4:
            continue
        if not (near_river[sl] & ndimage.binary_dilation(comp, structure=disk_n)).any():
            fill[sl] |= comp & sink[sl]
    if fill.any():
        fill = fill | (ndimage.binary_dilation(fill, structure=disk_2) & sink & ~big)
        ocean = ocean & ~fill
        lakemask = lakemask & ~fill
        land = land | fill
        hf = np.where(fill, np.float32(0.2), hf)
    return ocean, lakemask, land, hf


def build(mesh, fields, chains, cfg, seed, w, h, table, ridge=None):
    big = w * h > cfg["edt_exact_max_px"]
    stride = int(cfg["edt_stride"]) if big else 1
    out = raster.interpolate(mesh, fields, cfg, seed, w, h)
    land, lakemask, ocean = raster.land_masks(out, mesh, cfg, w, h, seed, chains)
    d_land = raster.edt(~ocean, stride, w, h)  # distance from land to the nearest ocean tile
    # coastal flats: land stays at height 0 near the shore, the edge wandering with noise
    fsc = float(cfg["land_flat_scale"])
    fw = float(cfg["flat_width"]) * fsc
    flat_t = None
    if fw > 0:
        fn = noise.Fbm(noise.child_rng(seed, "coast-flat"), w, h, float(cfg["flat_cell"]), 3, gain=0.55)
        wob = np.empty((h, w), dtype=np.float32)
        xs_f = np.arange(w, dtype=np.float64)
        for y0 in range(0, h, 128):
            wob[y0:y0 + 128] = fn.grid(np.arange(y0, min(h, y0 + 128), dtype=np.float64), xs_f)
        edge = fw + float(cfg["flat_var"]) * fsc * np.clip(0.5 + 1.6 * wob, 0, 1)
        t = np.clip((d_land - edge) / (float(cfg["flat_ramp"]) * fsc), 0, 1)
        flat_t = (t * t * (3 - 2 * t)).astype(np.float32)
        out["hf"] = np.where(land, out["hf"] * flat_t, out["hf"]).astype(np.float32)
        del wob, edge, t
    band, valley = landrelief.rock_band(out, land, cfg, seed, w, h, ridge)
    rock = (band > 0) & land & ~valley
    core = (band > cfg["band_core"]) & rock
    # rock meets the sea only on chosen cliff headlands: elsewhere a grass fringe with a sand strip lies between
    d_sea = d_land
    cliff_n = noise.Fbm(noise.child_rng(seed, "cliff"), w, h, float(cfg["cliff_cell"]), 2)
    cliff = cliff_n.grid(np.arange(h, dtype=np.float64), np.arange(w, dtype=np.float64)) > float(cfg["cliff_gate"])
    fr_n = noise.Fbm(noise.child_rng(seed, "fringe"), w, h, 18.0, 2)
    fr_w = float(cfg["rock_fringe"]) * (1.0 + 0.5 * fr_n.grid(np.arange(h, dtype=np.float64), np.arange(w, dtype=np.float64)))
    rock_near = ndimage.distance_transform_edt(~rock) <= 14
    fringe = land & ~cliff & (d_sea <= fr_w) & rock_near
    sand_strip = fringe & (d_sea <= float(cfg["fringe_sand"]) * (1.0 + 0.5 * fr_n.grid(np.arange(h, dtype=np.float64), np.arange(w, dtype=np.float64))))
    arm = out.get("arm")
    arm_sand = (arm & (d_land <= 2.2)) if arm is not None else np.zeros((h, w), dtype=bool)
    rock = rock & ~fringe
    core = core & rock
    rock = drop_small(rock, int(cfg["rock_min_tiles"]))  # no scattered grey ovals: only real ridge bodies stay
    core = drop_small(core & rock, int(cfg["core_min_tiles"]))
    del rock_near
    hf = out["hf"]
    net, edges, nodes, rstats = raster.draw_rivers(chains, land, lakemask, ocean, cfg, w, h)
    rivermask = net > 0
    ocean, lakemask, land, hf = _fill_unfed_water_arms(ocean, lakemask, land, hf, rivermask & land)
    bed, _ = raster.ocean_height(ocean, out, cfg, w, h, stride)
    depth_lake = 1.0 + 3.0 * np.clip((out["lk"] - 0.5) * 2.0, 0, 1)
    height = np.where(land, np.clip(np.rint(hf), 0, 127), 0).astype(np.int16)
    height = np.where(ocean, np.rint(bed), height).astype(np.int16)
    lake_h = np.rint(out["ll"] - depth_lake)
    height = np.where(lakemask, np.clip(lake_h, -128, 127), height).astype(np.int16)

    # monotone rivers: the bed never rises downstream. Along each edge (source to mouth) the height is capped at the
    # running minimum, applied to the river cells around each path point.
    if cfg.get("river_monotone", True) and edges:
        for _pass in range(32):  # edges share cells at confluences: repeat until nothing changes
            changed = False
            for e in edges:
                p = np.asarray(e["path"], dtype=np.int64)
                px, py = np.clip(p[:, 0], 0, w - 1), np.clip(p[:, 1], 0, h - 1)
                zc = height[py, px].astype(np.int32)
                on_ocean = ocean[py, px]
                zc_land = np.where(on_ocean, 127, zc)
                tz = np.maximum(np.minimum.accumulate(zc_land), 0)
                for k in np.flatnonzero((tz < zc) & ~on_ocean):
                    changed = True
                    y0_, y1_, x0_, x1_ = max(py[k] - 2, 0), min(py[k] + 3, h), max(px[k] - 2, 0), min(px[k] + 3, w)
                    sl = (slice(y0_, y1_), slice(x0_, x1_))
                    m = rivermask[sl] & land[sl]
                    height[sl] = np.where(m, np.minimum(height[sl], tz[k]), height[sl]).astype(height.dtype)
            if not changed:
                break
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
        beach = beach | sand_strip[y0:y1] | arm_sand[y0:y1]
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
    if beach_all.any():
        height = np.where(beach_all & land, 0, height).astype(np.int16)
        slope = slope_raster(height)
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
    # one desert region
    reg_n = noise.Fbm(noise.child_rng(seed, "regions"), w, h, 40.0, 2).grid(np.arange(h, dtype=np.float64), xs)
    yy_, xx_ = np.mgrid[0:h, 0:w]
    rd = float(cfg["desert_region_radius"])
    if rd > 0:
        okd = (land & ~rivermask) & ((biome == B["grassland"]) | (biome == B["savanna"])) & (d_land > 30)
        okd &= ndimage.distance_transform_edt(~np.isin(biome, [B["mountain"], B["high_mountain"], B["snow"]])) > 25
        if okd.sum() > 4000:
            score_d = ndimage.gaussian_filter(okd.astype(np.float32), rd * 0.5)
            cy, cx = np.unravel_index(int(score_d.argmax()), score_d.shape)
            dist = np.hypot(yy_ - cy, xx_ - cx) / (1.0 + 0.8 * reg_n)
            biome = np.where(okd & (dist < rd), B["desert"], biome).astype(np.uint8)
            rim = (land & ~rivermask) & (dist >= rd) & (dist < rd + 14) & np.isin(biome, [B["grassland"], B["forest"]])
            biome = np.where(rim, B["savanna"], biome).astype(np.uint8)
    if cfg["snow"]:
        # Climate-gated snow, as on a real continent: a rock peak is white only where the air is cold enough
        # (latitude; lapse rate: height is cold) or where it is simply very high. Tundra covers the
        # cold lowland. Same temperature model as rain.py, evaluated per tile.
        tile_t = (float(cfg["temp_south"]) - float(cfg["temp_lat_range"]) * (1.0 - rain.warm_share(np.arange(h, dtype=np.float32), h, cfg["cold"]))[:, None]
                  - float(cfg["temp_lapse"]) * np.clip(height, 0, None).astype(np.float32) / 100.0)
        rock_b = (biome == B["high_mountain"]) | (biome == B["mountain"])
        cold = (tile_t < float(cfg["snow_temp_max"])) & (height >= float(cfg["snow_min_z"]))
        alpine = height >= float(cfg["snow_alpine_z"])
        hc = rock_b & (cold | alpine)
        gate = cold | alpine
        hc = (ndimage.gaussian_filter(hc.astype(np.float32), 2.5) > 0.5) & rock_b & gate
        hc = drop_small(hc, int(cfg["snow_min_tiles"]))
        # no snow donuts: bare rock enclosed by a cap is snowed over if it is cold (the height floor only decides where a cap starts)
        hc = ndimage.binary_fill_holes(ndimage.binary_closing(hc, structure=np.ones((3, 3)), iterations=2)) & rock_b & ((tile_t < float(cfg["snow_temp_max"]) + float(cfg["snow_hole_margin"])) | alpine)
        if hc.any():
            biome = np.where(hc, B["snow"], biome).astype(np.uint8)
            skirt = (land & ~rivermask) & (raster.edt(~hc, stride, w, h) <= 8) & np.isin(biome, [B["grassland"], B["forest"], B["savanna"]])
            biome = np.where(skirt, B["tundra"], biome).astype(np.uint8)
    else:
        tile_t = None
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
    mouth = np.zeros((h, w), dtype=bool)
    if ridge is not None and ridge.get("mouths"):
        from PIL import Image, ImageDraw
        mi = Image.new("L", (w, h), 0)
        md = ImageDraw.Draw(mi)
        r_m = float(cfg["pass_mouth_radius"])
        for (mx, my) in ridge["mouths"]:
            md.ellipse([mx - r_m, my - r_m, mx + r_m, my + r_m], fill=255)
        mouth = np.asarray(mi) > 0
    want = int(cfg["forest_share"] * max(int(land.sum()), 1))
    if elig.any():
        vals = np.sort(score[elig])[::-1]
        thr = vals[min(want, len(vals) - 1)]
        wood = elig & ((score >= thr) | (foot > 0.25) | (mouth & (score > thr - 2.0)))
        dthr = np.quantile(score[wood], float(cfg["dense_quantile"])) if wood.any() else 1e9
        dense = wood & ((score >= dthr) | (foot > 0.08))
        biome = np.where(wood, B["forest"], biome)
        biome = np.where(dense & (foot > 0.2) | (dense & (rn_full > 0.78)), B["dense_forest"], biome).astype(np.uint8)
    # jungle pockets: the warmest dense woods
    if cfg["jungle_share"] > 0:
        dn_ = biome == B["dense_forest"]
        if dn_.any():
            jn = noise.Fbm(noise.child_rng(seed, "jungle"), w, h, 70.0, 2).grid(np.arange(h, dtype=np.float64), xs)
            js = temp_u.astype(np.float32) / 255.0 + 0.5 * jn
            k_ = int(cfg["jungle_share"] * max(int(land.sum()), 1))
            if k_ > 0 and dn_.sum() > k_:
                thr_j = np.sort(js[dn_])[::-1][k_]
                biome = np.where(dn_ & (js >= thr_j), B["jungle"], biome).astype(np.uint8)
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
    if tile_t is not None:  # cold lowland is tundra (north of the tundra line); after the woods so they keep their share
        # the tundra line is a temperature contour, not a latitude: broad + fine noise on the temperature makes it wander
        # (a pure latitude function ends the belt in a dead-straight edge)
        tn_amp = float(cfg.get("tundra_edge_noise", 0.0))
        if tn_amp > 0:
            tn_c = float(cfg.get("tundra_edge_cell", 90.0))
            xs_t = np.arange(w, dtype=np.float64)
            ys_t = np.arange(h, dtype=np.float64)
            tn = (0.7 * noise.Fbm(noise.child_rng(seed, "b-tundra"), w, h, tn_c, 3, gain=0.55).grid(ys_t, xs_t)
                  + 0.3 * noise.Fbm(noise.child_rng(seed, "b-tundra-f"), w, h, tn_c / 4.0, 2, gain=0.5).grid(ys_t, xs_t))
            tn = (tn - tn.mean()) / max(float(tn.std()), 1e-6)
            tile_t = tile_t + (np.clip(tn, -2.0, 2.0) * 0.5 * tn_amp).astype(np.float32)
        tun = landonly & ~swamp & ((tile_t + float(cfg["temp_lapse"]) * (np.clip(height, 0, None) - np.minimum(np.clip(height, 0, None), 8)).astype(np.float32) / 100.0) < float(cfg["tundra_temp_max"])) & np.isin(biome, [B["grassland"], B["savanna"], B["forest"], B["dense_forest"], B["jungle"]])
        biome = np.where(tun, B["tundra"], biome).astype(np.uint8)
        del tile_t
    biome = smooth_biomes(biome, cfg, landonly & ~swamp)
    shallow = (-height <= cfg["shallow_max_depth"])
    biome = np.where(ocean, np.where(shallow, B["shallow_water"], B["deep_water"]), biome)
    biome = np.where(lakemask | (rivermask & land), B["river"], biome).astype(np.uint8)
    sn = biome == B["snow"]
    if sn.any():  # rivers and lakes may have cut a snow cap into specks: those go back to bare rock
        keep = drop_small(sn, int(cfg["snow_min_tiles"]))
        biome = np.where(sn & ~keep, B["high_mountain"], biome).astype(np.uint8)
    beach_all &= land & ~rivermask & (biome == B["beach"])
    shore = beach_all & shift_any(ocean | lakemask)
    water[shore & (water == 0)] = raster.SHORE
    rain_u[ocean] = 255
    network = net
    return {
        "height": height, "water": water, "water_depth": wdepth, "biome": biome,
        "slope": slope, "region": out["reg"], "network": network, "rainfall": rain_u, "temperature": temp_u,
        "_land": land, "_lake": lakemask, "_ocean": ocean, "_edges": edges, "_nodes": nodes, "_rstats": rstats,
    }

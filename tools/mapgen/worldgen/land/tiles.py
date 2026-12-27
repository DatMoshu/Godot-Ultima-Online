"""Stage 8 driver: every tile raster from the region fields and river chains."""
import numpy as np
from PIL import Image, ImageDraw
from scipy import ndimage

from .. import grid
from . import biomes as bm
from . import landrelief, noise, rain, raster

B = {n: i for i, n in enumerate(bm.ENGINE_BIOMES)}
_ROCK = ("mountain", "high_mountain", "snow")


def _is(biome, names):
    """Where the ground is one of these."""
    out = biome == B[names[0]]
    for name in names[1:]:
        out |= biome == B[name]
    return out


def slope_raster(height):
    """The largest step to a side neighbour, 255 at most."""
    h, w = height.shape
    out = np.zeros((h, w), np.uint8)

    def work(y0, y1):
        top = max(0, y0 - 1)
        z = height[top:y1 + 1].astype(np.int32)
        s = np.zeros(z.shape, np.int32)
        for d, a, b in ((np.abs(z[:, 1:] - z[:, :-1]), s[:, 1:], s[:, :-1]), (np.abs(z[1:] - z[:-1]), s[1:], s[:-1])):
            np.maximum(a, d, out=a)
            np.maximum(b, d, out=b)
        out[y0:y1] = np.minimum(s[y0 - top:y1 - top], 255)
    grid.strips(w, h, work)
    return out


SMOOTH_BIOMES = ("grassland", "savanna", "forest", "dense_forest", "jungle", "desert", "tundra")


def smooth_biomes(m, cfg):
    """Coherent climate regions: majority filter over the land biomes, then merge small patches into the
    surrounding biome. Rock, beach, swamp, water and rivers are left alone (m.open leaves them out)."""
    k = int(cfg["biome_smooth"])
    if k >= 3:
        before = m.biome.copy()

        def majority(s):
            y0, y1 = max(0, s.y0 - k // 2), min(m.h, s.y1 + k // 2)     # the filter reads beyond the strip
            around, open_ = before[y0:y1], _is(before[y0:y1], SMOOTH_BIOMES) & m.open[y0:y1]
            mine = np.s_[s.y0 - y0:s.y1 - y0]
            if not open_[mine].any():
                return
            best = np.full(s.biome.shape, -1.0, dtype=np.float32)
            lab = s.biome.copy()
            for i in (B[name] for name in SMOOTH_BIOMES):
                here = around == i
                if not here.any():
                    continue
                sc = ndimage.uniform_filter((here & open_).astype(np.float32), k)[mine]
                sc = sc + here[mine] * np.float32(0.02)  # ties keep the current biome
                up = sc > best
                best[up] = sc[up]
                lab[up] = i
            s.biome[:] = np.where(open_[mine], lab, s.biome)
        m.rows(majority)
    if int(cfg["biome_min_patch"]) > 1:
        for name in SMOOTH_BIOMES:
            _merge_patches(m, name, int(cfg["biome_min_patch"]))


def _merge_patches(m, name, least):
    """Every piece of this ground smaller than `least` cells takes the nearest other ground."""
    m.new(mine=bool)

    def pick(s):
        s.mine[:] = (s.biome == B[name]) & s.open
    m.rows(pick)
    m.piece, cells = grid.pieces(m.mine)
    small = cells < least
    small[0] = False
    if small.any():
        patches = []

        def others(s):
            patch = small[s.piece]
            y, x = np.nonzero(patch)
            patches.append((y + s.y0, x))
            s.mine[:] = _is(s.biome, SMOOTH_BIOMES) & s.open & ~patch

        def take(patch):
            m.biome[patch] = m.biome[grid.nearest(m.mine, *patch)]
        m.rows(others)
        if m.mine.any():
            grid.each(patches, take)
    del m.mine, m.piece


def _fill_unfed_water_arms(m, arm_open_r=8, near=4, min_arm_area=150, min_arm_len=55):
    """Fill narrow dead-end ocean/lake arms that have no river feeding them (dual of pond_min_width)."""
    h, w = m.h, m.w
    sink = m.ocean | m.lake
    if not sink.any():
        return
    pad = arm_open_r + 2
    S = np.pad(sink, pad, constant_values=False)
    big = grid.opened(S, grid.disc(arm_open_r * arm_open_r))
    arm = grid.opened(S & ~grid.near(big, grid.disc(4)), grid.disc(4))[pad:-pad, pad:-pad]
    big = big[pad:-pad, pad:-pad]
    lab, sizes = grid.pieces(arm, corners=True)
    fill = np.zeros((h, w), dtype=bool)
    for j, sl in enumerate(ndimage.find_objects(lab), 1):
        if sizes[j] < min_arm_area:
            continue
        if sl[0].start <= 2 or sl[1].start <= 2 or sl[0].stop >= h - 2 or sl[1].stop >= w - 2:
            continue
        from skimage.morphology import skeletonize     # slow to load, and most maps have no such arm
        comp = lab[sl] == j
        sk = skeletonize(np.pad(comp, 1))[1:-1, 1:-1]
        if sk.sum() < min_arm_len or comp.sum() / max(float(sk.sum()), 1.0) < 6.0:
            continue
        nb = ndimage.convolve(sk.astype(np.uint8), np.ones((3, 3), dtype=np.uint8), mode="constant")
        tips = np.argwhere(sk & (nb == 2))
        if not len(tips):
            continue
        if all(_nearer(big, y + sl[0].start, x + sl[1].start, min_arm_len * 0.4) for y, x in tips.tolist()):
            continue
        (y0, y1), (x0, x1) = ((max(0, c.start - near), c.stop + near) for c in sl)
        river = grid.near(m.river[y0:y1, x0:x1] & m.land[y0:y1, x0:x1], grid.disc(near * near))
        fed = river[sl[0].start - y0:sl[0].stop - y0, sl[1].start - x0:sl[1].stop - x0] & grid.near(comp, grid.disc(near * near))
        if not fed.any():
            fill[sl] |= comp & sink[sl]
    if fill.any():
        at = np.nonzero(fill | (grid.near(fill, grid.disc(4)) & sink & ~big))
        m.ocean[at] = m.lake[at] = False
        m.land[at] = True
        m.hf[at] = 0.2


def _nearer(mask, y, x, reach):
    """Whether a set cell lies nearer than `reach` cells."""
    r = int(np.ceil(reach))
    top, left = max(0, y - r), max(0, x - r)
    ys, xs = np.nonzero(mask[top:y + r + 1, left:x + r + 1])
    return bool(((ys + top - y) ** 2 + (xs + left - x) ** 2 < reach * reach).any())


def _downhill(m, paths):
    """Rivers whose bed never rises downstream: along each path the height is capped at the lowest so far, on the river cells
    around each path point."""
    w, h = m.w, m.h
    points = []
    for p in paths:
        x, y = np.clip(p[:, 0], 0, w - 1), np.clip(p[:, 1], 0, h - 1)
        points.append((x, y, m.ocean[y, x]))
    for _ in range(32):  # rivers share cells where they meet: repeat until nothing changes
        changed = False
        for x, y, sea in points:
            z = m.height[y, x].astype(np.int32)
            low = np.maximum(np.minimum.accumulate(np.where(sea, 127, z)), 0)
            for k in np.flatnonzero((low < z) & ~sea):
                at = np.s_[max(y[k] - 2, 0):y[k] + 3, max(x[k] - 2, 0):x[k] + 3]
                high = m.river[at] & m.land[at] & (m.height[at] > low[k])
                if high.any():
                    changed = True
                    m.height[at][high] = low[k]
        if not changed:
            break


def _top(values, count):
    """The value that `count` of the others are at or above: np.sort(values)[::-1][count]."""
    k = len(values) - 1 - count
    return np.partition(values, k)[k]


def _drier(m, ground, cells, instead):
    """Leaves `ground` on `cells` cells at most: the wettest rest becomes `instead`."""
    parts = []
    m.rows(lambda s: parts.append(np.bincount(s.rain[s.biome == B[ground]], minlength=256)))
    wet = np.cumsum(sum(parts))
    if wet[-1] > cells:
        limit = np.searchsorted(wet, cells, side="right")

        def work(s):
            s.biome[(s.biome == B[ground]) & (s.rain >= limit)] = B[instead]
        m.rows(work)


def _one_desert(m, radius, wobble):
    """One round desert where open grassland is widest, with a rim of savanna."""
    m.dry = ~grid.near(_is(m.biome, _ROCK), grid.disc(25 * 25))

    def eligible(s):
        s.dry &= s.open & ((s.biome == B["grassland"]) | (s.biome == B["savanna"])) & (s.d_sea > 30)
    m.rows(eligible)
    if np.count_nonzero(m.dry) > 4000:
        cy, cx = np.unravel_index(int(grid.gaussian(m.dry.astype(np.float32), radius * 0.5).argmax()), m.dry.shape)
        r = int(np.ceil((radius + 14) * 1.8)) + 1       # the wobble stretches the radius by 1.8 at most
        at = np.s_[max(0, cy - r):cy + r, max(0, cx - r):cx + r]
        ys, xs = np.arange(at[0].start, min(m.h, at[0].stop)), np.arange(at[1].start, min(m.w, at[1].stop))
        dist = np.hypot(ys[:, None] - cy, xs - cx) / (1.0 + 0.8 * wobble.grid(ys, xs))
        biome = m.biome[at]
        biome[m.dry[at] & (dist < radius)] = B["desert"]
        biome[m.open[at] & (dist >= radius) & (dist < radius + 14) & _is(biome, ("grassland", "forest"))] = B["savanna"]
    del m.dry


def _snow(m, cfg, stride):
    """Climate-gated snow, as on a real continent: a rock peak is white only where the air is cold enough (latitude; lapse
    rate: height is cold) or where it is simply very high. Adds m.air, the temperature model of rain.py per tile."""
    h = m.h
    south = float(cfg["temp_south"]) - float(cfg["temp_lat_range"]) * (1.0 - rain.warm_share(np.arange(h, dtype=np.float32), h, cfg["cold"]))[:, None]
    m.new(air=np.float32, cap=bool, holes=bool)

    def cold(s):
        s.air[:] = south[s.y0:s.y1] - float(cfg["temp_lapse"]) * np.clip(s.height, 0, None).astype(np.float32) / 100.0
        rock = (s.biome == B["high_mountain"]) | (s.biome == B["mountain"])
        alpine = s.height >= float(cfg["snow_alpine_z"])
        s.cap[:] = rock & ((s.air < float(cfg["snow_temp_max"])) & (s.height >= float(cfg["snow_min_z"])) | alpine)
        # no snow donuts: bare rock enclosed by a cap is snowed over if it is cold (the height floor only decides where a cap starts)
        s.holes[:] = rock & ((s.air < float(cfg["snow_temp_max"]) + float(cfg["snow_hole_margin"])) | alpine)
    m.rows(cold)
    if m.cap.any():
        cap = (grid.gaussian(m.cap.astype(np.float32), 2.5) > 0.5) & m.cap
        cap = grid.drop_small(cap, int(cfg["snow_min_tiles"]))
        m.cap = grid.filled(grid.closed(cap, grid.box(2))) & m.holes
    if m.cap.any():
        m.away = raster.distance(m.cap, stride, 9)

        def lay(s):
            s.biome[s.cap] = B["snow"]
            s.biome[s.open & (s.away <= 8) & _is(s.biome, ("grassland", "forest", "savanna"))] = B["tundra"]
        m.rows(lay)
        del m.away
    del m.cap, m.holes


def _woods(m, cfg, fbm, ridge, stride, n_land):
    """Woods: irregular patches (noise) plus bands at mountain feet and along rivers; no coast-distance trend. The densest are
    dense forest, the warmest of those jungle."""
    w, h = m.w, m.h
    xs = np.arange(w, dtype=np.float64)
    m.d_foot = raster.distance(_is(m.biome, _ROCK), stride, int(cfg["forest_foot_band"] * 1.5) + 1)
    share = np.arange(256, dtype=np.float32) / 255          # of the most rain
    counts = []

    def count(s):
        near = np.minimum(s.d_sea[s.land], 150).astype(np.int64)
        counts.append(np.bincount(near * 256 + s.rain[s.land], minlength=151 * 256))
    m.rows(count)
    counts = sum(counts).reshape(151, 256)
    trend = ((counts * share.astype(np.float64)).sum(1) / np.maximum(counts.sum(1), 1)).astype(np.float32)
    usual = float(share[m.rain[m.land]].mean() if n_land else 0)
    fn_n, fb_n = fbm("b-forest", cfg["forest_cell"], 3, 0.55), fbm("b-forest-band", 26.0, 2)
    m.new(score=np.float32, foot=np.float32, eligible=bool, mouth=bool)
    if ridge is not None and ridge.get("mouths"):
        image = Image.new("L", (w, h), 0)
        draw = ImageDraw.Draw(image)
        r = float(cfg["pass_mouth_radius"])
        for (x, y) in ridge["mouths"]:
            draw.ellipse([x - r, y - r, x + r, y + r], fill=255)
        m.mouth = np.asarray(image) > 0

    def rate(s):
        fb = fb_n.grid(s.ys, xs) * 2.0
        zn = fn_n.grid(s.ys, xs) * 4.0
        s.foot[:] = np.clip(1 - s.d_foot / (cfg["forest_foot_band"] * np.clip(0.8 + 0.6 * fb, 0.3, 1.5)), 0, 1)
        rv = np.clip(1 - s.d_river / (cfg["forest_river_band"] * np.clip(0.9 + 1.2 * fb, 0.2, 2.0)), 0, 1) * (fb > -0.15)
        wet = share[s.rain]
        dry = wet - trend[np.minimum(s.d_sea, 150).astype(np.int32)] + usual
        s.score[:] = (cfg["forest_w_noise"] * zn + cfg["forest_w_rain"] * 3.0 * (dry - 0.5)
                      + 3.0 * (cfg["forest_w_foot"] * s.foot + cfg["forest_w_river"] * rv))
        s.eligible[:] = (s.biome == B["grassland"]) & s.open & (s.d_river > 0) & (wet > 0.3)
    m.rows(rate)
    del m.d_foot
    scores = m.score[m.eligible]
    if len(scores):
        thr = _top(scores, min(int(cfg["forest_share"] * n_land), len(scores) - 1))
        m.wood = m.eligible

        def pick(s):
            s.wood &= (s.score >= thr) | (s.foot > 0.25) | (s.mouth & (s.score > thr - 2.0))
        m.rows(pick)
        dthr = np.quantile(m.score[m.wood], float(cfg["dense_quantile"])) if m.wood.any() else 1e9

        def plant(s):
            s.biome[s.wood] = B["forest"]
            dense = s.wood & ((s.score >= dthr) | (s.foot > 0.08))
            s.biome[dense & ((s.foot > 0.2) | (share[s.rain] > 0.78))] = B["dense_forest"]
        m.rows(plant)
        del m.wood
    del m.eligible, m.mouth, m.foot
    # jungle pockets: the warmest dense woods
    most = int(cfg["jungle_share"] * n_land)
    if cfg["jungle_share"] > 0 and most > 0 and np.count_nonzero(m.biome == B["dense_forest"]) > most:
        jungle_n = fbm("jungle", 70.0, 2)

        def heat(s):
            s.score[:] = s.warm.astype(np.float32) / 255.0 + 0.5 * jungle_n.grid(s.ys, xs)
        m.rows(heat)
        thr = _top(m.score[m.biome == B["dense_forest"]], most)

        def grow(s):
            s.biome[(s.biome == B["dense_forest"]) & (s.score >= thr)] = B["jungle"]
        m.rows(grow)
    del m.score
    # coherent woods: majority-smooth forest and dense forest
    before = m.biome.copy()

    def smooth(s):
        wood, most = _mostly(before, s, ("forest", "dense_forest"))
        s.biome[most & (s.biome == B["grassland"]) & s.open] = B["forest"]
        s.biome[wood & ~most] = B["grassland"]
    m.rows(smooth)
    np.copyto(before, m.biome)

    def thin(s):
        dense, most = _mostly(before, s, ("dense_forest",))
        s.biome[dense & ~most] = B["forest"]
    m.rows(thin)


def _mostly(biome, s, names):
    """The strip's cells of these grounds, and the cells where they cover more than half of the 5 x 5 cells around."""
    top = max(0, s.y0 - 2)
    here = _is(biome[top:s.y1 + 2], names)
    mine = np.s_[s.y0 - top:s.y1 - top]
    return here[mine], (ndimage.uniform_filter(here.astype(np.float32), 5) > 0.5)[mine]


def _swamps(m, cfg, n_land):
    """Swamp and wetland: flat, low, wet ground near river mouths and lake shores; grass buffer by construction."""
    m.swamp = m.open & (m.wet > 0.02)
    vals = m.wet[m.swamp]
    if len(vals):
        want = cfg["swamp_share"] * n_land
        if len(vals) > want:
            m.swamp &= m.wet >= np.partition(vals, len(vals) - int(want))[len(vals) - int(want)]
        m.swamp = grid.opened(m.swamp, grid.diamond(1))
        labels, cells = grid.pieces(m.swamp)
        keep = cells >= cfg["swamp_min_tiles"]
        keep[0] = False
        m.swamp = keep[labels]
    if m.swamp.any():
        m.ring = grid.near(m.swamp, grid.diamond(3))

        def lay(s):
            s.biome[s.ring & ~s.swamp & s.open] = B["grassland"]
            s.biome[s.swamp] = np.where(s.rain[s.swamp] > 160, B["swamp"], B["wetland"])
        m.rows(lay)
        del m.ring
    del m.wet


def _tundra(m, cfg, fbm):
    """Cold lowland is tundra (north of the tundra line); after the woods so they keep their share. The tundra line is a
    temperature contour, not a latitude: broad + fine noise on the temperature makes it wander (a pure latitude function
    ends the belt in a dead-straight edge)."""
    xs = np.arange(m.w, dtype=np.float64)
    amp = float(cfg.get("tundra_edge_noise", 0.0))
    m.wander = np.zeros((m.h, m.w), np.float32)
    middle, spread = 0.0, 1.0
    if amp > 0:
        cell = float(cfg.get("tundra_edge_cell", 90.0))
        broad, fine = fbm("b-tundra", cell, 3, 0.55), fbm("b-tundra-f", cell / 4.0, 2)

        def edge(s):
            s.wander[:] = 0.7 * broad.grid(s.ys, xs) + 0.3 * fine.grid(s.ys, xs)
        m.rows(edge)
        middle, spread = m.wander.mean(), max(float(m.wander.std()), 1e-6)

    def freeze(s):
        up = np.clip(s.height, 0, None)
        air = s.air + (np.clip((s.wander - middle) / spread, -2.0, 2.0) * 0.5 * amp).astype(np.float32)
        cold = air + float(cfg["temp_lapse"]) * (up - np.minimum(up, 8)).astype(np.float32) / 100.0 < float(cfg["tundra_temp_max"])
        s.biome[s.open & ~s.swamp & cold & _is(s.biome, ("grassland", "savanna", "forest", "dense_forest", "jungle"))] = B["tundra"]
    m.rows(freeze)
    del m.wander, m.air


def build(mesh, fields, chains, cfg, seed, w, h, table, ridge=None):
    """The height, ground and water of every tile."""
    stride = int(cfg["edt_stride"]) if w * h > cfg["edt_exact_max_px"] else 1
    xs = np.arange(w, dtype=np.float64)

    def fbm(name, cell, octaves, gain=0.5):
        return noise.Fbm(noise.child_rng(seed, name), w, h, float(cell), octaves, gain=gain)

    m = raster.interpolate(mesh, fields, cfg, seed, w, h)
    raster.land_masks(m, cfg, seed, chains)
    # from land to the nearest ocean tile, as far as anything below asks
    m.d_sea = raster.distance(m.ocean, stride, max(150, int(18 * cfg["coast_dry_scale"]) if cfg["coast_dry"] else 0))
    # coastal flats: land stays at height 0 near the shore, the edge wandering with noise
    fsc = float(cfg["land_flat_scale"])
    fw = float(cfg["flat_width"]) * fsc
    if fw > 0:
        fn = fbm("coast-flat", cfg["flat_cell"], 3, 0.55)

        def flats(s):
            edge = fw + float(cfg["flat_var"]) * fsc * np.clip(0.5 + 1.6 * fn.grid(s.ys, xs), 0, 1)
            t = np.clip((s.d_sea - edge) / (float(cfg["flat_ramp"]) * fsc), 0, 1)
            s.hf[:] = np.where(s.land, s.hf * (t * t * (3 - 2 * t)), s.hf)
        m.rows(flats)
    landrelief.rock_band(m, cfg, seed, ridge)
    # rock meets the sea only on chosen cliff headlands: elsewhere a grass fringe with a sand strip lies between
    cliff_n, fringe_n = fbm("cliff", cfg["cliff_cell"], 2), fbm("fringe", 18.0, 2)
    m.new(core=bool, sand=bool)
    m.by_rock = grid.near(m.rock, grid.disc(14 * 14))

    def cliffs(s):
        spread = 1.0 + 0.5 * fringe_n.grid(s.ys, xs)
        fringe = s.land & (cliff_n.grid(s.ys, xs) <= float(cfg["cliff_gate"])) & (s.d_sea <= float(cfg["rock_fringe"]) * spread) & s.by_rock
        s.sand[:] = fringe & (s.d_sea <= float(cfg["fringe_sand"]) * spread) | s.arm & (s.d_sea <= 2.2)
        s.rock &= ~fringe
        s.core[:] = (s.band > cfg["band_core"]) & s.rock
    m.rows(cliffs)
    del m.by_rock, m.band, m.arm
    m.rock = grid.drop_small(m.rock, int(cfg["rock_min_tiles"]))  # no scattered grey ovals: only real ridge bodies stay
    m.core = grid.drop_small(m.core & m.rock, int(cfg["core_min_tiles"]))
    m.river, paths = raster.draw_rivers(chains, m.land, m.ocean, cfg, w, h)
    _fill_unfed_water_arms(m)
    n_land = max(int(np.count_nonzero(m.land)), 1)

    m.d_shore = raster.distance(~m.ocean, stride, int(((cfg["ocean_max_depth"] - cfg["shelf_base"]) / cfg["shelf_k"]) ** 2) + 2)
    m.new(height=np.int16)

    def heights(s):
        depth = cfg["shelf_base"] + cfg["shelf_k"] * np.sqrt(np.maximum(s.d_shore - 0.5, 0)) + cfg["shelf_sketch"] * np.clip(s.sk, 0, 1)
        lake = np.rint(s.ll - (1.0 + 3.0 * np.clip((s.lk - 0.5) * 2.0, 0, 1)))
        z = np.where(s.land, np.clip(np.rint(s.hf), 0, 127), 0)
        z = np.where(s.ocean, np.rint(-np.minimum(depth, cfg["ocean_max_depth"])), z)
        s.height[:] = np.where(s.lake, np.clip(lake, -128, 127), z)
    m.rows(heights)
    del m.d_shore, m.sk, m.ll, m.lk, m.hf
    if cfg.get("river_monotone", True):
        _downhill(m, paths)

    # biomes by strips (needs noise per strip), beach from distance to the ocean
    cell = float(cfg["biome_noise_cell"])
    rn_n, rn_m, rn_s = fbm("b-rain", cell, 3), fbm("b-rain-m", cell / 3.0, 2), fbm("b-rain-s", 14.0, 2)
    pt_n, tp_n = fbm("b-patch", 55.0, 3, 0.55), fbm("b-temp", 2 * cell, 2)
    wt_n, bc_n = fbm("b-wet", cell / 3, 3, 0.6), fbm("b-beach", 80.0, 3)
    m.slope = slope_raster(m.height)
    m.sea_share, m.steep = grid.mean(m.ocean.astype(np.float32), 31), grid.mean(m.slope.astype(np.float32), 7)
    m.d_river = raster.distance(m.river | m.lake, stride, int(max(cfg["beach_river_clear"], 2 * cfg["forest_river_band"])) + 1)
    m.new(biome=np.uint8, rain=np.uint8, warm=np.uint8, wet=np.float32, beach=bool)

    def ground(s):
        ys = s.ys
        rn = s.rn + cfg["biome_rain_noise"] * 2 * rn_n.grid(ys, xs) + 0.10 * 2 * rn_m.grid(ys, xs) + 0.06 * 2 * rn_s.grid(ys, xs)
        rn = np.clip(np.maximum(rn - cfg["coast_dry"] * np.exp(-s.d_sea / cfg["coast_dry_scale"]), np.minimum(rn, 0.32)), 0, 1)
        patch = np.clip(pt_n.grid(ys, xs) * 1.6 + 0.5, 0, 1)
        tp = np.clip(s.tp + cfg["biome_temp_noise"] * 2 * tp_n.grid(ys, xs), 0, 1)
        wt = np.clip(s.wt * (1 + cfg["biome_wet_noise"] * 2 * wt_n.grid(ys, xs)), 0, 1)
        e = s.height.astype(np.float32)
        sl = s.slope.astype(np.float32)
        b = bm.classify(table, e, rn, tp, wt, sl, patch)
        if not cfg["snow"]:
            b[b == B["snow"]] = B["high_mountain"]
        # woods are placed below from patch noise and feature bands, not from rainfall alone
        b[(b == B["forest"]) | (b == B["dense_forest"])] = B["grassland"]
        # mountains come from the tile-level band (skeleton + ridged noise), not from an elevation threshold
        b[_is(b, _ROCK)] = B["grassland"]
        b[s.rock] = B["mountain"]
        b[s.core] = B["high_mountain"]
        # beach: broad sandy bays on sheltered, low, gentle coast; none under cliffs and on headlands
        bn = bc_n.grid(ys, xs) * 0.5 + 0.5
        shelter = np.clip((s.sea_share - 0.3) / 0.25, 0, 1)
        gentle = np.clip(2.8 - s.steep, 0, 1)
        taper = np.clip((bn - cfg["beach_gate"]) / 0.12, 0, 1)  # tapers to nothing at the ends of a beach
        width = cfg["beach_width"] * (0.3 + 1.0 * taper) * (0.2 + 0.8 * shelter) * gentle * np.clip(1.3 - 0.4 * sl, 0, 1.3)
        beach = (s.d_sea <= width) & (taper > 0) & (e <= cfg["beach_max_h"]) & (sl <= cfg["beach_max_slope"]) & (width > 0.8) & (s.d_river > cfg["beach_river_clear"])
        s.beach[:] = beach | s.sand
        b[s.beach] = B["beach"]
        s.biome[:] = b
        s.wet[:] = wt * (rn > 0.35) * (tp > 0.4) * (sl <= 1) * (e <= 5)
        s.rain[:] = np.rint(rn * 255)
        s.warm[:] = np.rint(tp * 255)
        s.height[s.beach & s.land] = 0
    m.rows(ground)
    del m.rn, m.tp, m.wt, m.slope, m.sea_share, m.steep, m.sand, m.rock, m.core
    m.open = m.land & ~m.river

    # desert only in a real dry core: cap its share, the wettest desert becomes savanna
    _drier(m, "desert", int(cfg["desert_max_share"] * n_land), "savanna")
    # Break up the hard climate contour with a dry-grass margin. Modulate its
    # depth with the same seeded patch field used for the surrounding grass.
    m.desert = m.biome == B["desert"]
    if m.desert.any():
        m.depth = grid.distance(~m.desert, 15, np.float64)

        def margin(s):
            if s.desert.any():
                s.biome[s.desert & (s.depth <= 3 + 12 * np.clip(0.5 + 2 * pt_n.grid(s.ys, xs), 0, 1))] = B["savanna"]
        m.rows(margin)
        del m.depth
    del m.desert
    rd = float(cfg["desert_region_radius"])
    if rd > 0:
        _one_desert(m, rd, fbm("regions", 40.0, 2))
    if cfg["snow"]:
        _snow(m, cfg, stride)
    _drier(m, "savanna", int(cfg["savanna_max_share"] * n_land), "grassland")

    _woods(m, cfg, fbm, ridge, stride, n_land)
    del m.d_sea, m.d_river, m.warm
    _swamps(m, cfg, n_land)
    if cfg["snow"]:
        _tundra(m, cfg, fbm)
    m.open &= ~m.swamp
    smooth_biomes(m, cfg)
    m.new(water=np.uint8)

    def waters(s):
        s.biome[s.ocean] = np.where(-s.height[s.ocean] <= cfg["shallow_max_depth"], B["shallow_water"], B["deep_water"])
        s.biome[s.lake | s.river & s.land] = B["river"]
        s.water[s.ocean] = raster.OCEAN
        s.water[s.lake] = raster.LAKE
        s.water[s.river & s.land] = raster.RIVER
    m.rows(waters)
    m.cap = m.biome == B["snow"]
    if m.cap.any():  # rivers and lakes may have cut a snow cap into specks: those go back to bare rock
        m.biome[m.cap & ~grid.drop_small(m.cap, int(cfg["snow_min_tiles"]))] = B["high_mountain"]
    beside = grid.near(m.ocean | m.lake, grid.diamond(1))
    m.water[m.beach & m.land & ~m.river & (m.biome == B["beach"]) & beside] = raster.SHORE
    return {"height": m.height, "water": m.water, "biome": m.biome}

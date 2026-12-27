"""Tile-scale finish of the sculpted land.

The region stage already holds the mountains, so nothing is stamped here. This adds the detail a 9-tile mesh cannot
carry (creased crests on the high ground, nothing on the lowland) and derives the rock band from the ground itself:
rock is where the land stands above `rock_elev`, high rock above `core_elev`. Valleys cut by the drainage tree stay
below that and are the passes.
"""
import numpy as np

from .. import grid
from . import noise


def limit_steps(m, max_step, passes=8):
    """Relax m.hf on land so no 4-neighbour step exceeds max_step (steps/Z); the sea counts as 0 there and keeps its height."""
    w, h = m.w, m.h
    m.flat = np.empty((h, w), np.float32)

    def start(s):
        s.flat[:] = np.where(s.land, np.maximum(s.hf, 0), 0)
    m.rows(start)
    F = m.flat.ravel()
    # The first cells of the steps down (w) and right (1) that may be too steep: after one look at the whole map, only
    # those that touch a changed cell.
    maybe = {w: [], 1: []}

    def look(y0, y1):
        part = m.flat[y0:y1 + 1]
        for step, d in ((w, part[1:] - part[:-1]), (1, part[:y1 - y0, 1:] - part[:y1 - y0, :-1])):
            y, x = np.nonzero(np.abs(d) > max_step)
            maybe[step].append((y + y0) * w + x)
    grid.strips(w, h, look)
    for _ in range(passes):
        calm = True
        for step in (w, 1):
            at = np.unique(np.concatenate(maybe[step]))
            d = F[at + step] - F[at]
            high, low = at[d > max_step], at[d < -max_step]
            maybe[step] = [at[:0]]
            if len(high) or len(low):
                calm = False
                F[high + step] = F[high] + max_step
                F[low] = F[low + step] + max_step
                c = np.concatenate([high + step, low])
                maybe[w] += [c[c >= w] - w, c[c < len(F) - w]]
                maybe[1] += [c[c % w > 0] - 1, c[c % w < w - 1]]
        if calm:
            break

    def finish(s):
        s.hf[:] = np.where(s.land, s.flat, s.hf)
    m.rows(finish)
    del m.flat


def rock_band(m, cfg, seed, ridge=None):
    """Finishes m.hf and adds m.rock, where rock is, and m.band, the rock score per tile. The passes through it are dirt."""
    w, h = m.w, m.h
    rock_e, core_e = float(cfg["rock_elev"]), float(cfg["core_elev"])
    xs = np.arange(w, dtype=np.float64)

    def smoothed(sigma):
        """The land's heights, the sea as 0, without detail finer than sigma."""
        m.flat = np.empty((h, w), np.float32)

        def level(s):
            s.flat[:] = np.where(s.land, s.hf, 0)
        m.rows(level)
        return grid.gaussian(vars(m).pop("flat"), sigma)

    # the mesh facets are smoothed away before detail goes on
    sm = float(cfg["land_tile_smooth"])
    if sm > 0:
        m.soft = smoothed(sm)
    rn = noise.Fbm(noise.child_rng(seed, "land-crest"), w, h, float(cfg["land_crest_cell"]), 4, gain=0.55)
    mn = noise.Fbm(noise.child_rng(seed, "land-mid"), w, h, float(cfg["uplift_mid_cell"]), 2, gain=0.5)
    cn = noise.Fbm(noise.child_rng(seed, "land-micro"), w, h, 2.0, 1)
    m.new(crest=np.float32, mid=np.float32, valley=bool, band=np.float32)

    def detail(s):
        hf = np.where(s.land, s.soft, s.hf) if sm > 0 else s.hf
        high = np.clip((hf - 0.6 * rock_e) / max(core_e - 0.6 * rock_e, 1e-6), 0, 1.5)
        s.crest[:] = 1.0 - np.abs(rn.grid(s.ys, xs) * 2.0)
        hf = hf + float(cfg["land_crest_amp"]) * (s.crest - 0.6) * high * s.land
        # crags: rock is rough at the scale of a few tiles; the mesh
        # cannot carry that, so mid ridges and tile bumps go on wherever the ground is rock
        rocky = np.clip((hf - rock_e) / 6.0, 0, 1) * s.land
        s.mid[:] = 1.0 - np.abs(mn.grid(s.ys, xs) * 2.0)
        s.hf[:] = hf + rocky * (float(cfg["land_crag_mid"]) * (s.mid - 0.55) + float(cfg["land_crag_micro"]) * (cn.grid(s.ys, xs) * 2.0))
    m.rows(detail)
    if ridge is not None and ridge.get("passes"):
        from . import ranges as rg
        m.valley = rg.pass_corridors(ridge, w, h, cfg, seed) & m.land
        # a pass is a notch: the floor is brought down to walking ground and its sides eased
        m.near = grid.near(m.valley, grid.diamond(4))
        m.soft = np.empty((h, w), np.float32)

        def floor(s):
            s.soft[:] = np.where(s.valley, np.minimum(s.hf, rock_e - 2.0), s.hf)
        m.rows(floor)
        m.eased = grid.gaussian(m.soft, 2.5)

        def ease(s):
            s.hf[:] = np.where(s.valley, s.soft, np.where(s.near, np.minimum(s.hf, s.eased + 3.0), s.hf))
        m.rows(ease)
        del m.near, m.eased
    m.soft = None
    if cfg["max_step"] > 0:
        limit_steps(m, float(cfg["max_step"]))

    rs = float(cfg["rock_smooth"])
    m.soft = smoothed(rs) if rs > 0 else m.hf
    m.new(rock=bool)

    def score(s):
        s.band[:] = np.where(s.land, cfg["band_core"] * (s.soft - rock_e) / max(core_e - rock_e, 1e-6), -1.0)
        s.rock[:] = (s.band > 0) & s.land & ~s.valley
    m.rows(score)
    if m.rock.any():
        m.edge = grid.distance(~m.rock, 5)
        m.beside = grid.distance(m.valley, 4)
        m.gate = np.zeros((h, w), np.float32)

        def peaks(s):
            if not s.rock.any():
                return
            # Steep first cliff run just inside the rock edge (2.2..5.0 cells in rises ~12 Z, leaving the first 2 cells as foothills)
            cliff_ramp = np.clip((s.edge - 2.2) / 2.8, 0.0, 1.0)
            valley_ease = np.clip(s.beside / 3.5, 0.0, 1.0)
            hf = s.hf + 12.0 * cliff_ramp * valley_ease * s.rock

            # Sharp jagged ridges and peaks building upward from the base cliff
            crest_sharp = np.clip(s.crest, 0.0, 1.0) ** 1.5
            mid_sharp = np.clip(s.mid, 0.0, 1.0) ** 1.3
            core_factor = np.clip(s.band / max(float(cfg["band_core"]), 1e-6), 0.0, 1.5)
            peak_spine = 8.0 * (core_factor ** 1.2) * (0.35 + 0.65 * crest_sharp)
            ridge_detail = (
                float(cfg["land_crest_amp"]) * (crest_sharp - 0.35) * np.clip(0.4 + core_factor, 0.0, 1.4)
                + float(cfg["land_crag_mid"]) * 0.7 * (mid_sharp - 0.4)
            )
            s.hf[:] = hf + (peak_spine + ridge_detail) * cliff_ramp * valley_ease * s.rock
            s.gate[:] = cliff_ramp * valley_ease * s.rock
        m.rows(peaks)
        m.soft = grid.gaussian(m.hf, 2.0)

        def sharpen(s):
            # Unsharp-mask ridge sharpening inside the rock body for crisp knife-edge crests
            hf = np.maximum(s.hf + 0.35 * s.gate * (s.hf - s.soft), 0.0)
            # Soft ceiling so sharp peaks stay near 74 and below snow_alpine_z (76)
            over = np.maximum(hf - 60.0, 0.0)
            s.hf[:] = np.where(hf > 60.0, 60.0 + over / (1.0 + over / 14.0), hf)
        m.rows(sharpen)
        del m.edge, m.beside, m.gate
        m.soft = None
        if cfg["max_step"] > 0:
            limit_steps(m, float(cfg["max_step"]))
    del m.crest, m.mid, m.valley, m.soft

"""Tile-scale finish of the sculpted land.

The region stage already holds the mountains, so nothing is stamped here. This adds the detail a 9-tile mesh cannot
carry (creased crests on the high ground, nothing on the lowland) and derives the rock band from the ground itself:
rock is where the land stands above `rock_elev`, high rock above `core_elev`. Valleys cut by the drainage tree stay
below that and are the passes.
"""
import numpy as np
from scipy import ndimage

from . import noise


def limit_steps(F, max_step, passes=8):
    """Integer-quantisation guard: relax cells so no 4-neighbour step exceeds max_step (steps/Z)."""
    F = F.copy()
    for _ in range(passes):
        changed = False
        for ax in (0, 1):
            a = np.moveaxis(F, ax, 0)
            d = a[1:] - a[:-1]
            hi = d > max_step
            lo = d < -max_step
            if hi.any() or lo.any():
                changed = True
                a[1:][hi] = a[:-1][hi] + max_step
                a[:-1][lo] = a[1:][lo] + max_step
        if not changed:
            break
    return F


def rock_band(out, land, cfg, seed, w, h, ridge=None):
    """Returns (band, valley): the rock score per tile and the mask of dirt-floored passes through the rock."""
    hf = out["hf"]
    rock_e, core_e = float(cfg["rock_elev"]), float(cfg["core_elev"])
    # the mesh facets are smoothed away before detail goes on
    sm = float(cfg["land_tile_smooth"])
    if sm > 0:
        hf = np.where(land, ndimage.gaussian_filter(np.where(land, hf, 0.0), sm), hf).astype(np.float32)
    high = np.clip((hf - 0.6 * rock_e) / max(core_e - 0.6 * rock_e, 1e-6), 0, 1.5)
    ys, xs = np.arange(h, dtype=np.float64), np.arange(w, dtype=np.float64)
    crest = np.empty((h, w), dtype=np.float32)
    rn = noise.Fbm(noise.child_rng(seed, "land-crest"), w, h, float(cfg["land_crest_cell"]), 4, gain=0.55)
    for y0 in range(0, h, 128):
        crest[y0:y0 + 128] = 1.0 - np.abs(rn.grid(ys[y0:y0 + 128], xs) * 2.0)
    hf = hf + float(cfg["land_crest_amp"]) * (crest - 0.6) * high * land
    # crags: rock is rough at the scale of a few tiles; the mesh
    # cannot carry that, so mid ridges and tile bumps go on wherever the ground is rock
    rocky = np.clip((hf - rock_e) / 6.0, 0, 1) * land
    mid = np.empty((h, w), dtype=np.float32)
    mic = np.empty((h, w), dtype=np.float32)
    mn = noise.Fbm(noise.child_rng(seed, "land-mid"), w, h, float(cfg["uplift_mid_cell"]), 2, gain=0.5)
    cn = noise.Fbm(noise.child_rng(seed, "land-micro"), w, h, 2.0, 1)
    for y0 in range(0, h, 128):
        mid[y0:y0 + 128] = 1.0 - np.abs(mn.grid(ys[y0:y0 + 128], xs) * 2.0)
        mic[y0:y0 + 128] = cn.grid(ys[y0:y0 + 128], xs) * 2.0
    hf = hf + rocky * (float(cfg["land_crag_mid"]) * (mid - 0.55) + float(cfg["land_crag_micro"]) * mic)
    valley = np.zeros((h, w), dtype=bool)
    if ridge is not None and ridge.get("passes"):
        from . import ranges as rg
        valley = rg.pass_corridors(ridge, w, h, cfg, seed) & land
        # a pass is a notch: the floor is brought down to walking ground and its sides eased
        near = ndimage.binary_dilation(valley, iterations=4)
        floor = np.minimum(hf, rock_e - 2.0)
        eased = ndimage.gaussian_filter(np.where(valley, floor, hf), 2.5)
        hf = np.where(valley, floor, np.where(near, np.minimum(hf, eased + 3.0), hf))
    if cfg["max_step"] > 0:
        lim = limit_steps(np.where(land, np.maximum(hf, 0), 0).astype(np.float32), float(cfg["max_step"]))
        hf = np.where(land, lim, hf)

    rs = float(cfg["rock_smooth"])
    rb = ndimage.gaussian_filter(np.where(land, hf, 0.0), rs) if rs > 0 else hf
    band = np.where(land, cfg["band_core"] * (rb - rock_e) / max(core_e - rock_e, 1e-6), -1.0).astype(np.float32)

    rock_mask = (band > 0) & land & ~valley
    if rock_mask.any():
        d_edge = ndimage.distance_transform_edt(rock_mask).astype(np.float32)
        valley_ease = np.clip(ndimage.distance_transform_edt(~valley).astype(np.float32) / 3.5, 0.0, 1.0) if valley.any() else 1.0

        # Steep first cliff run just inside the rock edge (d_edge 2.2..5.0 rises ~12 Z, leaving d_edge <= 2 foothills intact)
        cliff_ramp = np.clip((d_edge - 2.2) / 2.8, 0.0, 1.0)
        hf = hf + 12.0 * cliff_ramp * valley_ease * rock_mask

        # Sharp jagged ridges and peaks building upward from the base cliff
        crest_sharp = np.clip(crest, 0.0, 1.0) ** 1.5
        mid_sharp = np.clip(mid, 0.0, 1.0) ** 1.3
        core_factor = np.clip(band / max(float(cfg["band_core"]), 1e-6), 0.0, 1.5)
        peak_spine = 8.0 * (core_factor ** 1.2) * (0.35 + 0.65 * crest_sharp)
        ridge_detail = (
            float(cfg["land_crest_amp"]) * (crest_sharp - 0.35) * np.clip(0.4 + core_factor, 0.0, 1.4)
            + float(cfg["land_crag_mid"]) * 0.7 * (mid_sharp - 0.4)
        )
        hf = hf + (peak_spine + ridge_detail) * cliff_ramp * valley_ease * rock_mask

        # Unsharp-mask ridge sharpening inside the rock body for crisp knife-edge crests
        gate = cliff_ramp * valley_ease * rock_mask
        hf = np.maximum(hf + 0.35 * gate * (hf - ndimage.gaussian_filter(hf, 2.0)), 0.0).astype(np.float32)

        # Soft ceiling so sharp peaks stay near 74 and below snow_alpine_z (76)
        over = np.maximum(hf - 60.0, 0.0)
        hf = np.where(hf > 60.0, 60.0 + over / (1.0 + over / 14.0), hf).astype(np.float32)

        if cfg["max_step"] > 0:
            lim = limit_steps(np.where(land, np.maximum(hf, 0), 0).astype(np.float32), float(cfg["max_step"]))
            hf = np.where(land, lim, hf)

    out["hf"] = hf.astype(np.float32)
    return band, valley & (ndimage.maximum_filter(band, 9) > 0)

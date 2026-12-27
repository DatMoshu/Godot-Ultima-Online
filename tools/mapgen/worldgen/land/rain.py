"""Stage 5: wind, rain and temperature, after mapgen4's wind sweep.

Regions are ordered along the wind; humidity is the mean of the upwind neighbours, rises over water
(evaporation), and falls as rain: a base fraction plus orographic rain where humidity exceeds what the
elevation can hold (mapgen4's `rain_shadow * (humidity - (1 - elevation))`), so lee sides are dry.
"""
import numpy as np

from . import noise


def warm_share(y, h, cold):
    """0 at the cold end of the map, 1 at the warm end."""
    south = np.asarray(y) / max(h - 1, 1)
    if cold == "none":
        return np.ones_like(south)
    if cold == "both":
        return 1 - np.abs(2 * south - 1)
    return 1 - south if cold == "south" else south


def run(mesh, elevation, water, cfg, rng_seed, w, h):
    rng = noise.child_rng(rng_seed, "wind")
    ang = cfg["wind_angle"]
    if ang is None:
        ang = float(rng.uniform(-50, 50)) + float(rng.choice([0.0, 180.0]) if cfg["wind_flip"] else 0.0)
    a = np.radians(ang)
    wx, wy = np.cos(a), np.sin(a)
    x, y = mesh.point[:, 0].astype(np.float64), mesh.point[:, 1].astype(np.float64)
    p = x * wx + y * wy
    n = mesh.n
    # upwind neighbours: only those within about 60 degrees of straight upwind, weighted by alignment,
    # so humidity travels along the wind instead of leaking sideways from every ocean-adjacent region
    dx = x[mesh.nbr_src] - x[mesh.nbr_idx]
    dy = y[mesh.nbr_src] - y[mesh.nbr_idx]
    cosang = (dx * wx + dy * wy) / np.maximum(np.hypot(dx, dy), 1e-9)
    up_edge = cosang > 0.5
    best = np.full(n, -2.0)
    np.maximum.at(best, mesh.nbr_src, cosang)
    up_edge |= (cosang >= best[mesh.nbr_src] - 1e-12) & (cosang > 0.0)
    src = mesh.nbr_src[up_edge]
    dst = mesh.nbr_idx[up_edge]
    wgt = np.maximum(cosang[up_edge], 0.05)
    uptr = np.concatenate([[0], np.cumsum(np.bincount(src, minlength=n))]).tolist()
    upidx = dst.tolist()
    upw = wgt.tolist()
    land = water != 1
    top = max(float(elevation[land].max()), 1.0) if land.any() else 1.0
    e01 = np.where(land, np.clip(elevation / top, 0, 1), 0.0).tolist()
    isocean = (water == 1).tolist()
    evap, rainy, shadow = cfg["evaporation"], cfg["raininess"], cfg["rain_shadow"]
    recharge, inflow = cfg["land_recharge"], cfg["inflow"]
    hum = [0.0] * n
    rain = [0.0] * n
    for r in np.argsort(p, kind="stable").tolist():
        a0, a1 = uptr[r], uptr[r + 1]
        if a1 == a0:
            hin = inflow
        else:
            s = 0.0
            ws = 0.0
            for k in range(a0, a1):
                s += hum[upidx[k]] * upw[k]
                ws += upw[k]
            hin = s / ws
        if isocean[r]:
            hum[r] = min(1.0, hin + evap)
        else:
            capacity = 1.0 - e01[r]
            excess = hin - capacity
            rn = rainy * hin + (shadow * excess if excess > 0 else 0.0)
            if rn > hin:
                rn = hin
            rain[r] = rn
            hum[r] = hin - rn + recharge * (1.0 - hin)
    rain = np.asarray(rain, dtype=np.float64)
    # normalise: blend of the physical amount and its rank among land regions, so biome thresholds
    # keep their meaning whatever the world's size or wind
    lr = np.flatnonzero(land)
    rank = np.zeros(n)
    if len(lr):
        order = np.argsort(rain[lr], kind="stable")
        rk = np.empty(len(lr))
        rk[order] = np.linspace(0, 1, len(lr))
        rank[lr] = rk
        hi = max(float(np.quantile(rain[lr], 0.97)), 1e-9)
        phys = np.clip(rain / hi, 0, 1)
    else:
        phys = np.zeros(n)
    rainfall = np.where(land, cfg["rain_rank_mix"] * rank + (1 - cfg["rain_rank_mix"]) * phys, 1.0)
    # temperature: latitude (which end is cold is a setting) and a lapse rate with elevation, plus slow noise
    tn = noise.Fbm(noise.child_rng(rng_seed, "temp"), w, h, cfg["temp_noise_cell"], 3).points(x, y)
    lat = warm_share(y, h, cfg["cold"])
    temp = cfg["temp_south"] - cfg["temp_lat_range"] * (1 - lat) - cfg["temp_lapse"] * np.clip(elevation, 0, None) / 100.0
    temp = np.clip(temp + cfg["temp_noise"] * tn, 0, 1)
    return {"rainfall": np.clip(rainfall, 0, 1).astype(np.float32), "temperature": temp.astype(np.float32),
            "wind_angle": float(ang), "humidity": np.asarray(hum, dtype=np.float32), "raw_rain": rain.astype(np.float32)}

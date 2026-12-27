"""Stage 6: flow accumulation and river geometry.

Flow = rainfall squared accumulated down the drainage tree. Regions above a flow threshold carry a
river. Chains of such regions run from a source (or confluence) to the next confluence or the mouth;
each chain becomes a smooth curve (Chaikin through region centres plus a seeded meander) with a width
that grows with flow. The tile stage draws them and cuts them where they meet open water.
"""
import numpy as np

from . import noise


def accumulate(mesh, parent, order, rainfall, water):
    q = np.where(water == 1, 0.0, rainfall.astype(np.float64) ** 2).tolist()
    par = parent.tolist()
    for r in reversed(order.tolist()):
        p = par[r]
        if p >= 0:
            q[p] += q[r]
    return np.asarray(q, dtype=np.float32)


def select(mesh, parent, flow, water, cfg):
    land = water != 1
    thr = float(np.quantile(flow[land], cfg["river_quantile"])) if land.any() else np.inf
    sel = land & (flow >= thr)
    n = mesh.n
    for _ in range(4):
        up = np.zeros(n, dtype=np.int32)
        idx = np.flatnonzero(sel & (parent >= 0))
        np.add.at(up, parent[idx], 1)
        # length of source stubs up to the first confluence
        changed = False
        for s in np.flatnonzero(sel & (up == 0)):
            length, cur = 0, int(s)
            while True:
                length += 1
                nxt = int(parent[cur])
                if nxt < 0 or not sel[nxt] or up[nxt] >= 2:
                    break
                cur = nxt
            joins = nxt >= 0 and sel[nxt] and up[nxt] >= 2
            if joins and length < cfg["river_min_tributary"]:
                c = int(s)
                for _k in range(length):
                    sel[c] = False
                    c = int(parent[c])
                changed = True
        if not changed:
            break
    # every mapped lake gets an outlet river: mark its downstream chain
    lake = np.flatnonzero(water == 2)
    inner = np.zeros(len(water), dtype=bool)  # lake regions that drain into another lake region
    for r0 in lake:
        if parent[r0] >= 0 and water[parent[r0]] == 2:
            inner[r0] = True
            continue
        if not sel[r0]:
            sel[r0] = True
        cur, k = int(r0), 0
        while parent[cur] >= 0 and k < 8 and water[cur] != 1:
            nxt = int(parent[cur])
            if sel[nxt] and water[nxt] != 2:
                break
            sel[nxt] = water[nxt] != 1
            cur, k = nxt, k + 1
            if water[cur] == 1:
                break
    sel &= ~inner  # one outlet per lake: no stubs from every lake region
    # rivers start as thin streams well upstream: extend each source up the wettest tributary path
    order = np.argsort(parent, kind="stable")
    sp = parent[order]
    up = np.zeros(n, dtype=np.int32)
    idx = np.flatnonzero(sel & (parent >= 0))
    np.add.at(up, parent[idx], 1)
    for s0 in np.flatnonzero(sel & (up == 0)):
        cur = int(s0)
        for _ in range(int(cfg["river_source_extend"])):
            lo, hi = np.searchsorted(sp, cur), np.searchsorted(sp, cur, side="right")
            kids = order[lo:hi]
            kids = kids[(water[kids] != 1) & ~sel[kids]]
            if not len(kids):
                break
            cur = int(kids[np.argmax(flow[kids])])
            sel[cur] = True
    return sel, thr


def chains(mesh, parent, flow, water, sel, cfg, rainfall=None, area=1e6):
    """Region chains source/confluence -> next confluence or mouth."""
    n = mesh.n
    up = np.zeros(n, dtype=np.int32)
    idx = np.flatnonzero(sel & (parent >= 0))
    np.add.at(up, parent[idx], 1)
    starts = np.flatnonzero(sel & (up != 1))
    out = []
    for s in starts.tolist():
        path = [s]
        cur = s
        end = "mouth"
        while True:
            nxt = int(parent[cur])
            if nxt < 0:
                break
            path.append(nxt)
            if water[nxt] == 1:
                end = "mouth"
                break
            if up[nxt] >= 2:
                end = "confluence"
                break
            cur = nxt
        out.append({"regions": path, "end": end, "start": "source" if up[s] == 0 else "confluence"})
    # drop systems that are too small
    for c in out:
        cur = c["regions"][-1]
        while water[cur] != 1 and parent[cur] >= 0:
            cur = int(parent[cur])
        c["mouth"] = cur
    count = {}
    for c in out:
        count[c["mouth"]] = count.get(c["mouth"], 0) + len(c["regions"]) - 1
    # mapped rivers need a real catchment; small ones stay only as short coastal streams where it rains a lot
    from scipy import sparse as _sp
    from scipy.sparse import csgraph as _cg
    lm = water != 1
    ek = lm[mesh.nbr_src] & lm[mesh.nbr_idx]
    g_ = _sp.csr_matrix((np.ones(ek.sum()), (mesh.nbr_src[ek], mesh.nbr_idx[ek])), shape=(mesh.n, mesh.n))
    _, comp = _cg.connected_components(g_, directed=False)
    carea = np.bincount(comp[lm], weights=mesh.area[lm], minlength=comp.max() + 1)

    def island_river(c):  # a short river on a large enough island or coast mass
        return count[c["mouth"]] >= 4 and carea[comp[c["regions"][0]]] >= cfg["island_river_min_area"]

    def keep(c):
        n = count[c["mouth"]]
        if n >= cfg["river_min_system"] or island_river(c):
            return True
        wet = rainfall is not None and float(rainfall[c["regions"][0]]) > cfg["river_stream_rain"]
        return wet and n >= 4
    if not cfg.get("rivers", True):
        return []
    out = [c for c in out if keep(c)]
    # keep the strongest systems (lake systems first), at least river_mouth_spacing apart; the rest are dropped
    pts = mesh.point
    sysflow = {}
    for c in out:
        m = c["mouth"]
        sysflow[m] = max(sysflow.get(m, 0.0), float(flow[c["regions"][-2] if len(c["regions"]) > 1 else c["regions"][0]]))
    haslake = {c["mouth"] for c in out if any(water[r] == 2 for r in c["regions"])}
    order = sorted(sysflow, key=lambda m: (m not in haslake, -sysflow[m]))
    cap = max(1, int(round(cfg["river_max_per_mpx"] * area / 1e6)))
    gap = cfg["river_mouth_spacing"] * cfg["feature_scale"]
    kept = []
    big = {c["mouth"] for c in out if count[c["mouth"]] >= cfg["river_min_system"]} | haslake
    for m in order:
        if m not in big:
            continue
        if m not in haslake:
            if len(kept) >= cap:
                break
            if not all(np.hypot(*(pts[m] - pts[k])) >= gap for k in kept):
                continue
        kept.append(m)
    # island rivers: the strongest short river on each large island that has none, a few per map
    have = {comp[c["regions"][0]] for c in out if c["mouth"] in set(kept)}
    extra = 0
    for m in order:
        if m in big or extra >= cfg["island_river_max"]:
            continue
        cc = next(c for c in out if c["mouth"] == m)
        if comp[cc["regions"][0]] in have:
            continue
        kept.append(m)
        have.add(comp[cc["regions"][0]])
        extra += 1
    keep = set(kept)
    out = [c for c in out if c["mouth"] in keep]
    return out


def chaikin(p, iters):
    for _ in range(iters):
        q = 0.75 * p[:-1] + 0.25 * p[1:]
        r = 0.25 * p[:-1] + 0.75 * p[1:]
        p = np.vstack([p[:1], np.stack([q, r], 1).reshape(-1, 2), p[-1:]])
    return p


def geometry(mesh, chs, flow, water, cfg, rng_seed, elevation=None):
    rng = noise.child_rng(rng_seed, "river-geom")
    pts = mesh.point.astype(np.float64)
    land_flow = flow[water != 1]
    fmax = float(land_flow.max()) if len(land_flow) else 1.0
    thr = max(float(np.quantile(land_flow, cfg["river_quantile"])), 1e-9) if len(land_flow) else 1.0
    out = []
    for c in chs:
        regs = c["regions"]
        p = pts[regs]
        if water[regs[-1]] == 1:
            pass  # ends at the ocean region centre; the tile stage cuts it at the shore
        sm = chaikin(p, cfg["river_smooth"])
        seg = np.hypot(*(sm[1:] - sm[:-1]).T)
        cum = np.concatenate([[0], np.cumsum(seg)])
        total = cum[-1]
        if total < 2:
            continue
        step = 1.0
        s = np.arange(0, total + 1e-9, step)
        if s[-1] < total:
            s = np.append(s, total)
        x = np.interp(s, cum, sm[:, 0])
        y = np.interp(s, cum, sm[:, 1])
        dx, dy = np.gradient(x), np.gradient(y)
        norm = np.hypot(dx, dy) + 1e-9
        nx, ny = -dy / norm, dx / norm
        # width grows with flow along the chain, saturating so several trunks reach full width
        rf = np.maximum(flow[regs].astype(np.float64), thr)
        rpos = np.concatenate([[0], np.cumsum(np.hypot(*(p[1:] - p[:-1]).T))])
        rpos = rpos / max(rpos[-1], 1e-9)
        fl = np.interp(s / total, rpos, np.log(rf))
        sat = cfg["river_width_sat"]
        t = np.clip((fl - np.log(thr)) / max((np.log(fmax) - np.log(thr)) * sat, 1e-9), 0, 1)
        wid = 1.0 + (cfg["river_width_max"] - 1.0) * t ** cfg["river_width_pow"]
        if float(cfg.get("river_width_flow", 0)) > 0:
            # absolute rule (mapgen4: width follows the square root of the flow): the same catchment gives the same
            # river on a 512 map and on a full-size map, and headwaters are one tile wide
            fa = np.interp(s / total, rpos, flow[regs].astype(np.float64))
            wid = np.minimum(1.0 + (cfg["river_width_max"] - 1.0) * np.sqrt(fa / float(cfg["river_width_flow"])),
                             float(cfg["river_width_max"]))
        # meanders: tight in flat lowlands and on big rivers, nearly straight in the mountains
        if elevation is not None:
            el = np.interp(s / total, rpos, elevation[regs].astype(np.float64))
        else:
            el = np.zeros_like(s)
        flat = np.clip(1.4 - el / 25.0, 0.2, 1.3)
        # wavelength and amplitude follow the channel width (about 12 widths per swing), with irregularity
        wl = np.maximum(cfg["river_meander_widths"] * np.maximum(wid, 1.8), cfg["river_meander_min_wl"])
        irr = 1.0 + 0.3 * np.sin(2 * np.pi * s / (rng.uniform(150, 260)) + rng.uniform(0, 6.28))
        phase = np.cumsum(1.0 / (wl * irr)) * 2 * np.pi + rng.uniform(0, 6.28)
        phase2 = np.cumsum(1.0 / (wl * irr * 2.7)) * 2 * np.pi + rng.uniform(0, 6.28)
        amp = cfg["river_meander_amp_widths"] * np.maximum(wid, 1.8) * flat * (0.75 + 0.5 * np.sin(2 * np.pi * s / rng.uniform(120, 220) + rng.uniform(0, 6.28)))
        taper = np.minimum(1.0, np.minimum(s, total - s) / 12.0)
        off = amp * (0.8 * np.sin(phase) + 0.35 * np.sin(phase2)) * taper
        x = x + nx * off
        y = y + ny * off
        # estuary: a river that reaches the sea widens over its last stretch
        if c["end"] == "mouth" and wid[-1] >= 2.2:
            L = cfg["river_estuary_len"]
            ramp = np.clip((s - (total - L)) / L, 0, 1)
            wid = np.minimum(wid * (1.0 + cfg["river_estuary_widen"] * ramp ** 1.5), cfg["river_width_max"] + float(cfg["river_estuary_extra"]))
        if c["start"] == "source" and water[regs[0]] != 2 and total > 0:
            wid = 1.0 + (wid - 1.0) * np.clip(s / min(24.0, max(total * 0.4, 1.0)), 0.0, 1.0)
        wid = np.maximum.accumulate(wid)  # a river never narrows downstream
        out.append({**c, "x": x, "y": y, "width": wid, "z": np.minimum.accumulate(el), "flow": float(rf.max())})
    return out

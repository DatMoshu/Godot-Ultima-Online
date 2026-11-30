"""Metrics written to shape.json."""
import math

import numpy as np
from scipy import ndimage

from . import biomes as bm


def perimeter(land, scale):
    lengths = []
    for off in sorted({0, scale // 2}):
        for other in sorted({0, scale // 2}):
            g = land[off::scale, other::scale]
            card = np.count_nonzero(g[:-1] != g[1:]) + np.count_nonzero(g[:, :-1] != g[:, 1:])
            diag = np.count_nonzero(g[:-1, :-1] != g[1:, 1:]) + np.count_nonzero(g[1:, :-1] != g[:-1, 1:])
            lengths.append(scale * math.pi / 8 * (card + diag / math.sqrt(2)))
    return float(np.mean(lengths))


def longest_run(edge):
    """Longest run of consecutive True along axis 1 of a 2-D bool array."""
    if not edge.any():
        return 0
    pad = np.zeros((edge.shape[0], 1), dtype=np.int8)
    d = np.diff(np.concatenate([pad, edge.astype(np.int8), pad], axis=1), axis=1)
    r, c = np.nonzero(d == 1)
    r2, c2 = np.nonzero(d == -1)
    return int((c2 - c).max())


def straight_coast(land):
    """Longest axis-aligned run of coast edges lying on one grid line."""
    horiz = land[1:, :] != land[:-1, :]  # edges on the line between rows
    vert = land[:, 1:] != land[:, :-1]
    # a straight run must also keep the same polarity (land on the same side)
    hp = horiz & land[1:, :]
    hn = horiz & ~land[1:, :]
    vp = vert & land[:, 1:]
    vn = vert & ~land[:, 1:]
    return max(longest_run(hp), longest_run(hn), longest_run(vp.T), longest_run(vn.T))


def border_land(land):
    ring = np.concatenate([land[0, :], land[-1, :], land[1:-1, 0], land[1:-1, -1]])
    return float(ring.mean())


def river_stats(edges, nodes):
    """Systems and the share of river heads whose downstream chain ends at the sea or a lake."""
    starts = {}
    for e in edges:
        starts.setdefault(e["start"], []).append(e)
    ends = {e["end"] for e in edges}
    heads = [e for e in edges if e["start"] not in ends]
    proper = 0
    mouths = set()
    for h in heads:
        cur, seen = h, 0
        good = False
        while seen < 10000:
            seen += 1
            if cur["end_kind"] in ("mouth", "end"):
                good = True
                if cur["end_kind"] == "mouth":
                    mouths.add(cur["end"])
                break
            nxt = starts.get(cur["end"])
            if not nxt:
                break
            cur = nxt[0]
        proper += good
    # edges that stop at a confluence with no continuing edge also count against the total
    broken = sum(1 for e in edges if e["end_kind"] == "confluence" and e["end"] not in starts)
    broken += sum(1 for e in edges if e["end_kind"] == "dangling")
    return {"edges": len(edges), "systems": len(mouths), "heads": len(heads),
            "heads_ending_properly": proper, "edges_broken_end": broken}


def compute(res, edges, nodes, table_names):
    ocean = res["_ocean"]
    land = ~ocean
    lake = res["_lake"]
    h, w = land.shape
    total_land = int(land.sum())
    lab, n = ndimage.label(land)
    sizes = np.bincount(lab.ravel())[1:] if n else np.array([0])
    big = sizes[sizes > 500]
    p1, p8 = perimeter(land, 1), perimeter(land, 8)
    llab, ln = ndimage.label(lake)
    lsz = np.bincount(llab.ravel())[1:] if ln else np.array([0])
    height = res["height"].astype(np.int32)
    both = land[:, 1:] & land[:, :-1]
    dz = np.abs(height[:, 1:] - height[:, :-1])
    both2 = land[1:] & land[:-1]
    dz2 = np.abs(height[1:] - height[:-1])
    pairs = both.sum() + both2.sum()
    biome = res["biome"]
    counts = np.bincount(biome.ravel(), minlength=len(table_names))
    lc = np.bincount(biome[land].ravel(), minlength=len(table_names))
    rs = river_stats(edges, res["_nodes"])
    rs["share_ending_properly"] = round(rs["heads_ending_properly"] / max(rs["heads"], 1), 4) if rs["heads"] else 1.0
    return {
        "land_share": round(total_land / (w * h), 4),
        "land_masses_over_500": int(len(big)),
        "largest_mass_share": round(float(sizes.max() / max(total_land, 1)), 4),
        "coast_length_ratio_1_over_8": round(p1 / max(p8, 1), 4),
        "longest_straight_coast_run": int(straight_coast(land)),
        "border_land_share": round(border_land(land), 4),
        "rivers": rs,
        "lakes": {"count": int((lsz >= 20).sum()), "area_tiles": int(lake.sum()),
                  "share_of_land": round(float(lake.sum() / max(total_land, 1)), 4)},
        "steps": {"over_4": round(float(((dz > 4) & both).sum() + ((dz2 > 4) & both2).sum()) / max(pairs, 1), 4),
                  "over_16": round(float(((dz > 16) & both).sum() + ((dz2 > 16) & both2).sum()) / max(pairs, 1), 4)},
        "biome_share_of_world": {n: round(float(c) / (w * h), 4) for n, c in zip(table_names, counts) if c},
        "biome_share_of_land": {n: round(float(c) / max(total_land, 1), 4) for n, c in zip(table_names, lc) if c},
    }

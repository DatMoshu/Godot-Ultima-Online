"""Roads: stopping places on the land, a looped network of roads and trails between them, bridge spans and sea lanes.

plan(world, density) adds nodes and edges to world.networks. planner.py finds the routes.
"""
import json
import math
from pathlib import Path

import numpy as np
from scipy import ndimage

from . import planner
from .land.biomes import ENGINE_BIOMES, WATER
from .land.tiles import slope_raster

DEFAULTS = json.loads(Path(__file__).with_name("roads.json").read_text(encoding="utf-8"))


def plan(world, density=1.0):
    """Lay the roads. density 1 is normal, 2 twice as many stopping places, 0 none. Returns a summary."""
    cfg = dict(DEFAULTS)
    terrain, sea = _terrain(world, cfg)
    land = int((~terrain.wet).sum())
    places = _places(terrain, sea, world.seed, cfg, land, density) if density > 0 else []
    if len(places) < 2:
        return {"places": 0, "roads": 0, "bridges": 0, "ferries": 0}
    result = planner.plan(terrain, places, world.seed % 2**32, cfg, sea=sea)
    _emit(world.networks, result, places, terrain)
    edges = [e for e in world.networks["edges"] if e["class"] in ("road", "trail")]
    return {"places": len(places) - len(result["dropped"]), "roads": len(edges), "bridges": len(result["net"].bridges),
            "ferries": sum(e["class"] == "ferry" for e in world.networks["edges"])}


def _terrain(world, cfg):
    water, height = world.rasters["water"], world.rasters["height"]
    ocean, lake, river = (water == WATER.index(name) for name in ("ocean", "lake", "river"))
    ground = np.array(ENGINE_BIOMES, dtype=str)[world.rasters["biome"]]
    terrain = planner.Terrain(ocean | lake | river, river, slope_raster(height), height, ground, cfg)
    label, n = ndimage.label(ocean | lake)
    size = np.bincount(label.ravel(), minlength=n + 1)
    size[0] = 0
    return terrain, (size >= cfg["sea_min_cells"])[label]


def _places(terrain, sea, seed, cfg, land, density):
    """Well spaced, flat, open spots; the coast and river banks are preferred. The best ones rank highest."""
    h, w = terrain.shape
    rng = np.random.default_rng(seed % 2**64)
    want = int(np.clip(round(density * land / cfg["land_per_place"]), 2, cfg["max_places"]))
    spacing = max(cfg["min_spacing"], 0.8 * math.sqrt(land / want))
    far = np.full((h, w), 1e6)
    to_sea = ndimage.distance_transform_edt(~sea) if sea.any() else far
    to_river = ndimage.distance_transform_edt(~terrain.river) if terrain.river.any() else far
    clear, edge = terrain.clearance, cfg["place_clearance"]
    # how much of the ground around a spot a town could build on; the roomiest places become the largest towns
    room = ndimage.uniform_filter((~terrain.wet & ~terrain.blocked & (terrain.slope <= 8)).astype("f4"), cfg["room_size"], mode="constant")
    spots = []
    for y in range(edge, h - edge, cfg["place_stride"]):
        for x in range(edge, w - edge, cfg["place_stride"]):
            if clear[y, x] < edge or terrain.blocked[y, x] or terrain.slope[y, x] > cfg["place_max_slope"]:
                continue
            coast = to_sea[y, x] <= 16
            score = rng.uniform(0, 10) + 18 * coast + 10 * (to_river[y, x] < 60) + min(clear[y, x], 60) * 0.1 + cfg["room_score"] * float(room[y, x])
            spots.append((-score, x, y, bool(coast)))
    spots.sort()
    chosen = []
    for relax in (1.0, 0.8, 0.65, 0.5):
        for _, x, y, coast in spots:
            if len(chosen) < want and all(math.dist((x, y), c[:2]) >= spacing * relax for c in chosen):
                chosen.append((x, y, coast))
    n = len(chosen)
    chosen.sort(key=lambda c: -float(room[c[1], c[0]]))
    towns, villages = max(2, round(n * cfg["town_share"])), max(2, round(n * cfg["village_share"]))
    rank = ["town"] * towns + ["village"] * villages + ["hamlet"] * n
    if n > 12:
        rank = ["city"] * max(1, round(n * cfg["city_share"])) + rank
    return [{"id": f"place:{k}", "x": x, "y": y, "rank": rank[k], "port": coast} for k, (x, y, coast) in enumerate(chosen)]


def _emit(networks, result, places, terrain):
    net, dropped = result["net"], set(result["dropped"])
    kept = [k for k, place in enumerate(places) if place["id"] not in dropped]
    anchor = {(places[k]["x"], places[k]["y"]): places[k] for k in kept}
    joints, routes = net.graph(set(anchor))
    routes = [(_keep_dry(terrain, _polish(terrain, path, net.bridges), planner.TIER_WIDTH[planner.TIER_NAMES[tier]], net.bridges), tier) for path, tier in routes]
    lanes = [link for link in result["links"] if link.get("ferry") and not {places[link["i"]]["id"], places[link["j"]]["id"]} & dropped]
    joints = set(joints) | set(anchor) | {end for path, _ in routes for end in (path[0], path[-1])}
    ends = {end for path, _ in routes for end in (path[0], path[-1])} | {tuple(end) for lane in lanes for end in (lane["cells"][0], lane["cells"][-1])}
    ports = {places[k]["id"] for lane in lanes for k in (lane["i"], lane["j"])}
    ids = {}
    for cell in sorted((joints & ends) | set(anchor) | ends):
        ids[cell] = f"junction:{len(ids)}"
        node = {"id": ids[cell], "x": cell[0], "y": cell[1], "kind": "junction"}
        if cell in anchor:
            place = anchor[cell]
            node.update(kind="port" if place["id"] in ports else "place", rank=place["rank"])
        networks["nodes"].append(node)
    span = {tuple(cell): bridge for bridge in net.bridges for cell in bridge["cells"]}
    for k, (path, tier) in enumerate(routes):
        name = planner.TIER_NAMES[tier]
        edge = {"id": f"road:{k}", "class": "trail" if name == "trail" else "road", "tier": name, "width": planner.TIER_WIDTH[name],
                "from": ids[path[0]], "to": ids[path[-1]], "path": [list(p) for p in path]}
        crossed = {id(b): b for b in (span.get(tuple(p)) for p in path) if b is not None}
        if crossed:
            edge["bridges"] = [{key: b[key] for key in ("axis", "a", "b", "cells")} for b in crossed.values()]
        networks["edges"].append(edge)
    for k, lane in enumerate(lanes):
        cells = [tuple(c) for c in lane["cells"]]
        networks["edges"].append({"id": f"ferry:{k}", "class": "ferry", "width": 1, "from": ids[cells[0]], "to": ids[cells[-1]], "path": [list(c) for c in cells]})


def _polish(terrain, path, bridges):
    """Relax one road with its ends and bridge spans held, so that a merge or a snap leaves no sharp corner. A relaxed
    road that would run into more water is dropped for the planned one."""
    if len(path) < 9:
        return path
    spans = {tuple(cell) for b in bridges for cell in b["cells"]}

    def in_water(cells):
        return sum(bool(terrain.wet[y, x]) and (x, y) not in spans for x, y in cells)

    planned = path
    for relaxed in _relaxed(terrain, path, bridges):
        if in_water(relaxed) <= in_water(planned):
            path = relaxed
    return path


_JOIN = 20      # how far along a road may be taken up again beyond a bridge


def _keep_dry(terrain, path, width, bridges):
    """Where a road still touches water without a bridge, step round it, or bridge it when the way round is long."""
    spans = {tuple(cell) for b in bridges for cell in b["cells"]}
    dry = np.where(terrain.wet, -1.0, 1.0)
    k = 0
    while k < len(path):
        x, y = path[k]
        if not terrain.wet[y, x] or tuple(path[k]) in spans or k == 0:
            k += 1
            continue
        end = k
        while end < len(path) and terrain.wet[path[end][1], path[end][0]] and tuple(path[end]) not in spans:
            end += 1
        if end == len(path):
            break
        before, after = path[k - 1], path[end]
        way = planner.route(dry, before, after, margin=12)
        if way is None or len(way) > end - k + 10:
            span = _span(terrain.wet, before, after, width)
            if span is None:
                k = end
                continue
            bridges.append(span)
            spans.update(tuple(cell) for cell in span["cells"])
            a, b = span["a"], span["b"]
            if math.dist(before, b) < math.dist(before, a):
                a, b = b, a
            # leave the old road before the bridge and take it up again beyond it, or it would double back
            axis, sign = (0 if span["axis"] == "x" else 1), 1
            if b[axis] < a[axis]:
                sign = -1
            first, last = k - 1, end
            while first > max(0, k - 1 - _JOIN) and (path[first][axis] - a[axis]) * sign > -3 and tuple(path[first - 1]) not in spans:
                first -= 1
            while last < min(len(path) - 1, end + _JOIN) and (path[last][axis] - b[axis]) * sign < 3 and tuple(path[last + 1]) not in spans:
                last += 1
            into, out = planner.route(dry, path[first], tuple(a), margin=12), planner.route(dry, tuple(b), path[last], margin=12)
            if into is None or out is None or len(into) + len(out) > 3 * _JOIN:
                first, last = k - 1, end
                way = planner.to_cells([before, a, b, after])
            else:
                way = into[:-1] + planner.to_cells([a, b]) + out[1:]
            k, end = first + 1, last
        path = list(path[:k - 1]) + [tuple(int(v) for v in c) for c in way] + list(path[end + 1:])
        k += len(way) - 1
    held = {tuple(cell) for b in bridges for cell in [*b["cells"], b["a"], b["b"]]}
    rounded = planner.round_elbows(terrain, path, [tuple(p) in held for p in path])
    return path if any(terrain.wet[y, x] and (x, y) not in held for x, y in rounded) else rounded


def _span(wet, p, q, width, search=2, pad=2):
    """The shortest straight bridge span near the line from dry cell p to dry cell q, or None: {axis, a, b, cells}."""
    H, W = wet.shape
    p = np.array(p, int)
    q = np.array(q, int)
    d = q - p
    axis = "x" if abs(d[0]) >= abs(d[1]) else "y"
    ai = 0 if axis == "x" else 1
    li = 1 - ai
    mid = int(round(p[li] + (q[li] - p[li]) * 0.5))
    lo_t, hi_t = sorted((int(p[ai]), int(q[ai])))
    wd = width + pad
    half = wd // 2
    best = None
    for off in sorted(range(-search, search + 1), key=abs):
        lat = mid + off
        if not (0 <= lat < (H if axis == "x" else W)):
            continue
        row = [(t, bool(wet[(lat if axis == "x" else t), (t if axis == "x" else lat)])) for t in range(max(lo_t - 3, 0), min(hi_t + 4, (W if axis == "x" else H)))]
        wet_ts = [t for t, w in row if w]
        if not wet_ts:
            continue
        a_t, b_t = min(wet_ts) - 1, max(wet_ts) + 1

        def at(t, s):
            x, y = (t, s) if axis == "x" else (s, t)
            return (x, y)

        def dry_row(t):
            for s in range(lat - half, lat - half + wd):
                x, y = at(t, s)
                if not (0 <= x < W and 0 <= y < H) or wet[y, x]:
                    return False
            return True

        # on a diagonal crossing the neighbouring lanes meet the water later: walk each end out until the whole row is dry
        k = 0
        while not dry_row(a_t) and k < 9:
            a_t -= 1; k += 1
        k = 0
        while not dry_row(b_t) and k < 9:
            b_t += 1; k += 1
        if not (dry_row(a_t) and dry_row(b_t)):
            continue
        score = (b_t - a_t) + 0.6 * abs(off)
        if best is None or score < best[0]:
            best = (score, off, lat, a_t, b_t)
    if best is None:
        return None
    _, off, lat, a_t, b_t = best
    a = [a_t, lat] if axis == "x" else [lat, a_t]
    b = [b_t, lat] if axis == "x" else [lat, b_t]
    cells = [[t, lat] if axis == "x" else [lat, t] for t in range(a_t + 1, b_t)]
    return {"axis": axis, "a": a, "b": b, "cells": cells}


def _relaxed(terrain, path, bridges):

    def near(cells, reach):
        if not cells:
            return [False] * len(path)
        at, held = np.asarray(path, float), np.asarray(cells, float)
        return (np.hypot(at[:, None, 0] - held[None, :, 0], at[:, None, 1] - held[None, :, 1]).min(1) < reach).tolist()

    spans = [cell for b in bridges for cell in b["cells"]]
    path = planner.smooth(terrain, path, near(spans, 26), 60)
    path = planner.round_elbows(terrain, path, [False] * len(path))
    yield path
    turns = planner.turn_angles(path, 4)
    if len(turns) and turns.max() >= planner.ELBOW_DEG:
        path = planner.round_elbows(terrain, path, near(spans + [end for b in bridges for end in (b["a"], b["b"])], 1.5))
        yield path

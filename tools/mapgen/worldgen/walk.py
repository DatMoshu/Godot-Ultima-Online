"""Where a person can walk on a finished map, by the client's rules.

A walker is 16 high and stands on the average height of a land tile, or on a floor, bridge or stair whose base is at most
2 above it. A step may rise or fall by 2; onto a bridge or stair it may rise more. Diagonals need both straight steps.
"""
from collections import deque

import numpy as np

from .mapfiles import BRIDGE, DOOR, IMPASSABLE, STAIR, SURFACE, WET

WALKER = 16
STEP = 2
_ORTH = ((1, 0), (-1, 0), (0, 1), (0, -1))
_NEIGH = _ORTH + ((1, 1), (1, -1), (-1, 1), (-1, -1))


def _average_z(z: np.ndarray) -> np.ndarray:
    """Less-steep diagonal of the four corners."""
    height = np.asarray(z, dtype=np.int32)
    padded = np.pad(height, [(0, 1), (0, 1)], mode="edge")
    a = padded[:-1, :-1]
    b = padded[:-1, 1:]
    c = padded[1:, 1:]
    d = padded[1:, :-1]
    use_bd = np.abs(a - c) > np.abs(b - d)
    return np.where(use_bd, (b + d) // 2, (a + c) // 2).astype(np.int16)


def _void(tile: np.ndarray) -> np.ndarray:
    tile = tile.astype(np.int64) & 0x3FFF
    return (tile == 2) | ((tile >= 0x1AE) & (tile <= 0x1B5)) | (tile == 0x1DB) | (tile == 0x244)


def _statics(map):
    statics = map.statics
    if statics is None or len(statics) == 0:
        empty = np.empty(0, dtype=np.int32)
        return empty, empty, empty, empty
    sx = statics["x"].astype(np.int32, copy=False)
    sy = statics["y"].astype(np.int32, copy=False)
    inside = (sx >= 0) & (sx < map.width) & (sy >= 0) & (sy < map.height)
    if not inside.all():
        statics = statics[inside]
        sx = sx[inside]
        sy = sy[inside]
    return statics, sx, sy, statics["z"].astype(np.int32, copy=False)


def _grid(map, tiledata) -> dict:
    """Per-cell standing surface used by the step and region graph."""
    tile = np.asarray(map.tile)
    avg = _average_z(map.z)
    ids = tile.astype(np.int64) & 0x3FFF
    land_flags = tiledata.land_flags[ids]
    land_ok = ((land_flags & IMPASSABLE) == 0) & ((land_flags & WET) == 0) & ~_void(tile)
    stand = avg.copy()
    has = land_ok.copy()
    bridge = np.zeros(avg.shape, dtype=bool)
    base = avg.copy()
    item = np.full(avg.shape, -1, dtype=np.int32)

    statics, sx, sy, sz = _statics(map)
    if len(statics):
        sid = statics["id"].astype(np.int64)
        flags, height = tiledata.item_flags[sid], tiledata.item_height[sid]
        not_door = (flags & DOOR) == 0
        if not not_door.all():
            statics = statics[not_door]
            sx, sy, sz = sx[not_door], sy[not_door], sz[not_door]
            sid, flags, height = sid[not_door], flags[not_door], height[not_door]
    if len(statics):
        is_bridge = ((flags & BRIDGE) != 0) | ((flags & STAIR) != 0)
        is_surface = (
            (((flags & SURFACE) != 0) | is_bridge)
            & ((flags & IMPASSABLE) == 0)
            & ((flags & WET) == 0)
        )
        # an item resting on its cell's own land height is reachable even where the averaged corner z dips
        # (an abutment beside deep water averages in the bed)
        ref = np.maximum(avg[sy, sx].astype(np.int32), np.asarray(map.z)[sy, sx].astype(np.int32))
        # a deck over water (land flagged wet, or void) is reached from its neighbours, whatever the bed's depth
        over_water = ~land_ok[sy, sx]
        eligible = is_surface & ((sz <= ref + STEP) | over_water)
        item_stand = np.where(is_bridge, sz + height // 2, sz + height)
        cell_max = np.full(avg.shape, -999, dtype=np.int16)
        if np.any(eligible):
            np.maximum.at(cell_max, (sy[eligible], sx[eligible]), item_stand[eligible].astype(np.int16))
            won = eligible & (item_stand == cell_max[sy, sx])
            take = cell_max > -999
            higher = take & (~has | (cell_max.astype(np.int32) >= stand.astype(np.int32)))
            stand = np.where(higher, cell_max, stand)
            has = has | higher
            win_bridge = np.zeros(avg.shape, dtype=bool)
            win_base = np.zeros(avg.shape, dtype=np.int16)
            win_item = np.full(avg.shape, -1, dtype=np.int32)
            won_bridge = won & is_bridge
            # A plain surface writes first; a bridge or stair at the same height overwrites it.
            plain = won & ~is_bridge
            if np.any(plain):
                win_base[sy[plain], sx[plain]] = sz[plain].astype(np.int16)
                win_item[sy[plain], sx[plain]] = sid[plain].astype(np.int32)
            if np.any(won_bridge):
                win_bridge[sy[won_bridge], sx[won_bridge]] = True
                win_base[sy[won_bridge], sx[won_bridge]] = sz[won_bridge].astype(np.int16)
                win_item[sy[won_bridge], sx[won_bridge]] = sid[won_bridge].astype(np.int32)
            bridge = np.where(higher, win_bridge, bridge)
            base = np.where(higher, win_base, base)
            item = np.where(higher, win_item, item)
        is_imp = (flags & IMPASSABLE) != 0
        body = stand[sy, sx].astype(np.int32)
        volume = np.maximum(height, 1)
        overlap = is_imp & (sz < body + WALKER) & (sz + volume > body)
        if np.any(overlap):
            blocked_at = np.zeros(avg.shape, dtype=bool)
            blocked_at[sy[overlap], sx[overlap]] = True
            has = has & ~blocked_at

    blocked = ~has
    return {"z": stand, "blocked": blocked, "bridge": bridge, "base": base, "item": item, "avg": avg}


def _dir(z0, z1, b0, b1, br1, base1) -> np.ndarray:
    """A walker on cell 0 may step onto cell 1."""
    flat = np.abs(z1.astype(np.int32) - z0.astype(np.int32)) <= STEP
    onto = br1 & (base1.astype(np.int32) <= z0.astype(np.int32) + STEP)
    return ~b0 & ~b1 & (flat | onto)


def _links(grid) -> dict:
    """Two cells join when a walker can step either way between them; a diagonal needs both straight steps."""
    z, blocked, bridge, base = grid["z"], grid["blocked"], grid["bridge"], grid["base"]

    def step(sy0, sx0, sy1, sx1):
        return _dir(z[sy0, sx0], z[sy1, sx1], blocked[sy0, sx0], blocked[sy1, sx1], bridge[sy1, sx1], base[sy1, sx1])

    h, w = blocked.shape
    # east_f[y, x]: (y, x) -> (y, x + 1); east_b: the reverse. Same for south.
    east_f = step(slice(0, h), slice(0, w - 1), slice(0, h), slice(1, w))
    east_b = step(slice(0, h), slice(1, w), slice(0, h), slice(0, w - 1))
    south_f = step(slice(0, h - 1), slice(0, w), slice(1, h), slice(0, w))
    south_b = step(slice(1, h), slice(0, w), slice(0, h - 1), slice(0, w))
    se_f = step(slice(0, h - 1), slice(0, w - 1), slice(1, h), slice(1, w))   # A -> D
    se_b = step(slice(1, h), slice(1, w), slice(0, h - 1), slice(0, w - 1))   # D -> A
    sw_f = step(slice(0, h - 1), slice(1, w), slice(1, h), slice(0, w - 1))   # B -> C
    sw_b = step(slice(1, h), slice(0, w - 1), slice(0, h - 1), slice(1, w))   # C -> B
    # A=(y,x) B=(y,x+1) C=(y+1,x) D=(y+1,x+1)
    se = (se_f & east_f[:-1, :] & south_f[:, :-1]) | (se_b & south_b[:, 1:] & east_b[1:, :])
    sw = (sw_f & east_b[:-1, :] & south_f[:, 1:]) | (sw_b & south_b[:, :-1] & east_f[1:, :])
    return {"east": east_f | east_b, "south": south_f | south_b, "se": se, "sw": sw}


def _union(parent: np.ndarray, src: np.ndarray, dst: np.ndarray) -> np.ndarray:
    """Minimum-label union-find. ``src`` and ``dst`` are flat cell indexes."""
    if len(src) == 0:
        return parent
    src = src.astype(np.int32, copy=False)
    dst = dst.astype(np.int32, copy=False)
    for _ in range(128):
        parent = parent[parent]
        left = parent[src]
        right = parent[dst]
        live = left != right
        if not np.any(live):
            break
        left = left[live]
        right = right[live]
        lo = np.minimum(left, right)
        hi = np.maximum(left, right)
        order = np.argsort(hi, kind="mergesort")
        hi = hi[order]
        lo = lo[order]
        change = np.empty(len(hi), dtype=bool)
        change[0] = True
        change[1:] = hi[1:] != hi[:-1]
        starts = np.flatnonzero(change)
        parent[hi[starts]] = np.minimum(parent[hi[starts]], np.minimum.reduceat(lo, starts))
    else:
        raise RuntimeError("walk regions did not converge")
    while True:
        nxt = parent[parent]
        if np.array_equal(nxt, parent):
            return parent
        parent = nxt


def _edges(mask: np.ndarray, y_off: int, x_off: int, width: int):
    ys, xs = np.nonzero(mask)
    src = ys.astype(np.int32) * width + xs.astype(np.int32)
    dst = (ys.astype(np.int32) + y_off) * width + (xs.astype(np.int32) + x_off)
    return src, dst


def _label(grid) -> tuple[np.ndarray, np.ndarray]:
    height, width = grid["blocked"].shape
    parent = np.arange(height * width, dtype=np.int32)
    links = _links(grid)
    for mask, y_off, x_off in (
        (links["east"], 0, 1),
        (links["south"], 1, 0),
        (links["se"], 1, 1),
    ):
        src, dst = _edges(mask, y_off, x_off, width)
        parent = _union(parent, src, dst)
    # sw[y, x] joins (y, x + 1) to (y + 1, x).
    ys, xs = np.nonzero(links["sw"])
    if len(ys):
        src = ys.astype(np.int32) * width + xs.astype(np.int32) + 1
        dst = (ys.astype(np.int32) + 1) * width + xs.astype(np.int32)
        parent = _union(parent, src, dst)
    root = parent.reshape(height, width).copy()
    root[grid["blocked"]] = -1
    valid = root >= 0
    labels = np.zeros((height, width), dtype=np.int32)
    if not np.any(valid):
        return labels, np.zeros(1, dtype=np.int64)
    uniq, inverse = np.unique(root[valid], return_inverse=True)
    labels[valid] = inverse + 1
    sizes = np.bincount(inverse + 1).astype(np.int64)
    sizes[0] = 0
    del uniq
    return labels, sizes


def regions(map, tiledata):
    """Label the walkable regions: (labels, sizes), label 0 on blocked cells."""
    return _label(_grid(map, tiledata))


def blocked(map, tiledata):
    """Cells nobody can stand on."""
    return _grid(map, tiledata)["blocked"]


def route(map, tiledata, start, goal):
    """True when a person can walk from start (x, y) to goal, stepping only in that direction."""
    grid = _grid(map, tiledata)
    z, blocked, bridge, base = (grid[k].tolist() for k in ("z", "blocked", "bridge", "base"))
    height, width = grid["blocked"].shape

    def step(x, y, nx, ny):
        return not blocked[ny][nx] and (abs(z[ny][nx] - z[y][x]) <= STEP or bridge[ny][nx] and base[ny][nx] <= z[y][x] + STEP)

    start, goal = tuple(start), tuple(goal)
    if blocked[start[1]][start[0]] or blocked[goal[1]][goal[0]]:
        return False
    seen, queue = {start}, deque([start])
    while queue:
        x, y = queue.popleft()
        if (x, y) == goal:
            return True
        for dx, dy in _NEIGH:
            to = (x + dx, y + dy)
            if to in seen or not (0 <= to[0] < width and 0 <= to[1] < height) or not step(x, y, *to):
                continue
            if dx and dy and not (step(x, y, x + dx, y) and step(x, y, x, y + dy)):
                continue
            seen.add(to)
            queue.append(to)
    return False

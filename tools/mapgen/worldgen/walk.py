"""Where a person can walk on a finished map, by the client's rules.

A walker is 16 high and stands on the average height of a land tile, or on a floor, bridge or stair whose base is at most
2 above it. A step may rise or fall by 2; onto a bridge or stair it may rise more. Diagonals need both straight steps.
"""
from collections import deque

import numpy as np
from scipy import ndimage

from . import grid
from .mapfiles import BRIDGE, DOOR, IMPASSABLE, STAIR, SURFACE, WET

WALKER = 16
STEP = 2
_VOID = [2, *range(0x1AE, 0x1B6), 0x1DB, 0x244]
_NEIGH = ((1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1))


def _average_z(z, last):
    """The height a walker has on each land tile but the bottom row of `z`: the less steep diagonal of its four corners. The
    bottom row only lends its corners; `last`: it is the map's own last row, which counts twice."""
    z = np.pad(z.astype(np.int16), ((0, last), (0, 1)), mode="edge")
    a, b, c, d = z[:-1, :-1], z[:-1, 1:], z[1:, 1:], z[1:, :-1]
    return np.where(np.abs(a - c) > np.abs(b - d), (b + d) >> 1, (a + c) >> 1)


def ground(m, items):
    """What a walker stands on: z, the height; blocked, where nobody can stand; deck, where it is a bridge or stair, and base,
    the foot of that."""
    land = (items.land_flags & (IMPASSABLE | WET)) == 0
    land[_VOID] = False
    flags, tall = items.item_flags, items.item_height
    door = (flags & DOOR) != 0
    solid = ((flags & IMPASSABLE) != 0) & ~door
    deck = (flags & (BRIDGE | STAIR)) != 0
    floor = (((flags & SURFACE) != 0) | deck) & ((flags & (IMPASSABLE | WET)) == 0) & ~door
    top = np.where(deck, tall // 2, tall)       # where feet stand on it
    objects, row = m.by_row(solid | floor)
    out = grid.Layers(m.width, m.height)
    out.new(z=np.int16, base=np.int16, blocked=bool, deck=bool)

    def stand(s):
        z, base, on_deck = s.z.reshape(-1), s.base.reshape(-1), s.deck.reshape(-1)
        z[:] = base[:] = _average_z(m.z[s.y0:s.y1 + 1], s.y1 == m.height).ravel()
        dry = land[m.tile[s.y0:s.y1] & 0x3FFF].ravel()
        o = m.statics[objects[row[s.y0]:row[s.y1]]]
        cell, foot, k = (o["y"] - s.y0) * m.width + o["x"], o["z"].astype(np.int32), o["id"]
        # A floor counts when its foot is in reach. An object resting on its cell's own land height is, even where the averaged
        # corners dip (an abutment beside deep water averages in the bed), and so is a deck over water, from its neighbours.
        n = np.flatnonzero(floor[k])
        c = cell[n]
        n = n[(foot[n] <= np.maximum(z[c], m.z[s.y0:s.y1].reshape(-1)[c]) + STEP) | ~dry[c]]
        c, level = cell[n], foot[n] + top[k[n]]
        highest = np.full(len(z), -999, np.int16)
        np.maximum.at(highest, c, level.astype(np.int16))
        won = (level == highest[c]) & (~dry[c] | (highest[c] >= z[c]))
        n = n[won]
        n = n[np.argsort(deck[k[n]], kind="stable")]        # of two at one height the bridge or stair counts: it comes last
        c = cell[n]
        z[c], base[c], on_deck[c], dry[c] = highest[c], foot[n], deck[k[n]], True
        n = np.flatnonzero(solid[k])
        c = cell[n]
        dry[c[(foot[n] < z[c] + WALKER) & (foot[n] + np.maximum(tall[k[n]], 1) > z[c])]] = False
        s.blocked[:] = ~dry.reshape(s.blocked.shape)
    out.rows(stand)
    return out


def _step(g, a, b):
    """Where a walker on the cells `a` may step onto the cells `b`, two windows of g."""
    rise = g.z[b] - g.z[a]
    return ~g.blocked[a] & ~g.blocked[b] & ((np.abs(rise) <= STEP) | g.deck[b] & (g.base[b] <= g.z[a] + STEP))


def regions(g):
    """The number of each cell's walkable region, 0 on blocked cells, and the cells of each number. Two cells join when a
    walker can step either way between them; a diagonal needs both straight steps."""
    w, h = g.w, g.h
    # A picture of twice the size: the cells, and between them the steps. A step joins what it touches, by a corner too: a
    # diagonal one touches four cells, and its straight steps join the other two anyway.
    joins = np.zeros((2 * h, 2 * w), bool)

    def join(y0, y1):
        end = min(y1 + 1, h)        # one row more, for the steps down
        up, down, left, right = slice(y0, end - 1), slice(y0 + 1, end), slice(0, w - 1), slice(1, w)
        whole = slice(None)
        joins[2 * y0:2 * y1:2, ::2] = ~g.blocked[y0:y1]
        east, west = _step(g, (slice(y0, end), left), (slice(y0, end), right)), _step(g, (slice(y0, end), right), (slice(y0, end), left))
        joins[2 * y0:2 * y1:2, 1:-1:2] = (east | west)[:y1 - y0]
        south, north = _step(g, (up, whole), (down, whole)), _step(g, (down, whole), (up, whole))
        between = slice(2 * y0 + 1, 2 * end - 2, 2)
        joins[between, ::2] = south | north
        joins[between, 1:-1:2] = (_step(g, (up, left), (down, right)) & east[:-1] & south[:, :-1] | _step(g, (down, right), (up, left)) & west[1:] & north[:, 1:]
                                  | _step(g, (up, right), (down, left)) & west[:-1] & south[:, 1:] | _step(g, (down, left), (up, right)) & east[1:] & north[:, :-1])
    grid.strips(w, h, join)
    labels, count = grid.pieces(joins, corners=True)
    labels = labels[::2, ::2].copy()
    cells = sum(grid.strips(w, h, lambda y0, y1: np.bincount(labels[y0:y1].ravel(), minlength=len(count))))
    cells[0] = 0
    return labels, cells


def easy_way(g, start, goal, x0, y0, x1, y1):
    """Whether straight steps that can be taken both ways lead from start to goal without leaving the window. False decides
    nothing: `route` does then."""
    here = grid.Layers(x1 - x0, y1 - y0, **{name: getattr(g, name)[y0:y1, x0:x1] for name in ("z", "base", "blocked", "deck")})
    joins = np.zeros((2 * here.h, 2 * here.w), bool)
    joins[::2, ::2] = ~here.blocked
    for step, a, b in ((joins[::2, 1:-1:2], np.s_[:, :-1], np.s_[:, 1:]), (joins[1:-1:2, ::2], np.s_[:-1], np.s_[1:])):
        step[:] = _step(here, a, b) & _step(here, b, a)
    labels, _ = ndimage.label(joins)
    a, b = (labels[2 * (y - y0), 2 * (x - x0)] for x, y in (start, goal))
    return bool(a and a == b)


def route(m, items, start, goal):
    """True when a person can walk from start (x, y) to goal, stepping only in that direction."""
    g = ground(m, items)
    z, blocked, deck, base = (layer.tolist() for layer in (g.z, g.blocked, g.deck, g.base))

    def step(x, y, nx, ny):
        return not blocked[ny][nx] and (abs(z[ny][nx] - z[y][x]) <= STEP or deck[ny][nx] and base[ny][nx] <= z[y][x] + STEP)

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
            if to in seen or not (0 <= to[0] < g.w and 0 <= to[1] < g.h) or not step(x, y, *to):
                continue
            if dx and dy and not (step(x, y, x + dx, y) and step(x, y, x, y + dy)):
                continue
            seen.add(to)
            queue.append(to)
    return False

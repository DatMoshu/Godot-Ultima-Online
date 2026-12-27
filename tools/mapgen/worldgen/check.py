"""The last step on a finished map: repair broken road edges, then look for bad tiles, broken edges and unusable bridges."""
import numpy as np

from . import grid, planner, uotiles, walk
from .uotiles import GROUND

_EXAMPLES = 12
_ROADSIDE = ("grassland", "forest", "snow")     # the grounds with road edge tiles

# Where an edge tile's own ground must lie, by the side the road is on.
_BEHIND = {"N": (0, 1), "E": (-1, 0), "S": (0, -1), "W": (1, 0), "NE": (-1, 1), "SE": (-1, -1), "SW": (1, -1), "NW": (1, 1)}


def _lost(m, tiles, owners):
    """Road edge tiles of `owners` that lie against another ground and have none of their own within two cells; bridges
    and banks can cut them off. A strip along the water is fine. Returns (y, x)."""
    side, own = np.zeros((2, 0x4000), int), np.zeros(0x4000, "u1")
    for tile, (owner, _, shape) in tiles.shape.items():
        if owner in owners:
            side[:, tile], own[tile] = _BEHIND[shape.removeprefix("in_")], GROUND.index(owner)

    def edges(y0, y1):
        y, x = np.nonzero(own[m.tile[y0:y1]])
        return y + y0, x
    y, x = np.concatenate(grid.strips(m.width, m.height, edges), axis=1)

    def tile(dy, dx):
        """The tiles beside, and whether that is on the map."""
        at_y, at_x = y + dy, x + dx
        return m.tile[np.clip(at_y, 0, m.height - 1), np.clip(at_x, 0, m.width - 1)], (at_y >= 0) & (at_y < m.height) & (at_x >= 0) & (at_x < m.width)
    dx, dy = side[:, m.tile[y, x]]
    behind, inside = tile(dy, dx)
    bad = inside & (tiles.ground[behind] != own[m.tile[y, x]]) & (tiles.ground[behind] != GROUND.index("water"))
    y, x = y[bad], x[bad]
    mine = own[m.tile[y, x]]
    alone = np.ones(len(y), bool)
    for dy in range(-2, 3):
        for dx in range(-2, 3):
            near, inside = tile(dy, dx)
            alone &= ~(inside & (tiles.ground[near] == mine) & ~tiles.edge[near])
    return y[alone], x[alone]


def repair(m):
    """Give every cut-off road edge tile the same shape in the ground beside it, else that ground, else plain dirt.
    Returns the number changed."""
    tiles = uotiles.load()
    changed = 0
    natural = np.isin(tiles.ground, [GROUND.index(g) for g in ("beach", "grassland", "forest", "jungle", "snow", "mountain", "swamp")]) & ~tiles.edge
    plain = np.empty(m.tile.shape, bool)
    grid.strips(m.width, m.height, lambda y0, y1: np.take(natural, m.tile[y0:y1], out=plain[y0:y1], mode="clip"))
    for owner in _ROADSIDE:
        for _ in range(8):
            y, x = _lost(m, tiles, (owner,))
            if not len(y):
                break
            by, bx = grid.nearest(plain, y, x, limit=5)
            fix = by >= 0
            if fix.any():
                y, x = y[fix], x[fix]
                for y1, x1, beside in zip(y.tolist(), x.tolist(), m.tile[by[fix], bx[fix]]):
                    _, road, shape = tiles.shape[int(m.tile[y1, x1])]
                    same = tiles.pairs.get((GROUND[tiles.ground[beside]], road), {}).get(shape)
                    m.tile[y1, x1] = same[0] if same and GROUND[tiles.ground[beside]] != owner else beside
            else:
                m.tile[y, x] = tiles.table["ground"]["dirt_road"][0]
            plain[y, x] = natural[m.tile[y, x]]
            changed += len(y)
    return changed


def check(m, items, networks, bridges, water=None, settled=None):
    """`water` marks the world's sea, lakes and rivers. Returns
    {"ok", "problems": [{check, count, at}], "bridges"}; `at` holds the first few cells."""
    tiles = uotiles.load()
    problems = []

    def report(name, where):
        if len(where):
            problems.append({"check": name, "count": len(where), "at": [[int(x), int(y)] for x, y in where[:_EXAMPLES]]})

    # a building brings its own ground, which its maker has checked
    own = np.ones(m.tile.shape, bool)
    for town in (settled or {"towns": []})["towns"]:
        for b in town["buildings"]:
            own[max(0, b["y"] - 1):b["y"] + b["size"][1] + 1, max(0, b["x"] - 1):b["x"] + b["size"][0] + 1] = False
    unknown, seams, steep = (np.concatenate(found) for found in zip(*grid.strips(m.width, m.height, lambda y0, y1: _tiles(m, items, tiles, own, y0, y1))))
    report("land tile that is not in uo-tiles.json", unknown)
    odd = m.statics[m.statics["id"] >= items.known]
    report("object the client data does not know", np.stack([odd["x"], odd["y"]], 1))
    y, x = _lost(m, tiles, _ROADSIDE)
    report("road edge with no ground of its kind beside it", np.stack([x, y], 1)[own[y, x]])
    report("two grounds that meet without an edge", seams)
    report("cliff higher than a wall", steep)
    lines = [e["path"] for e in networks["edges"] if e["class"] in ("road", "trail")]
    road = np.concatenate([np.zeros((0, 2), int), *lines])
    x, y = road.T
    wet = items.land_wet[m.tile[y, x] & 0x3FFF] if water is None else water[y, x]
    decks = {tuple(c) for e in networks["edges"] for b in e.get("bridges", []) for c in b["cells"]}
    off = np.array([tuple(p) not in decks for p in road.tolist()], bool)
    ground = walk.ground(m, items)
    report("road that runs into water", road[wet & off])
    report("road you cannot walk", road[ground.blocked[y, x] & off & ~wet])
    report("road with a sharp corner", [path[len(path) // 2] for path in lines if len(a := planner.turn_angles(path, 4)) and a.max() >= 90])
    labels, cells = walk.regions(ground)
    built = _bridges(m, items, lines, bridges, ground, labels, cells >= 300)
    report("bridge that could not be built", [b["a"] for b in bridges if not b["ok"]])
    report("bridge you cannot cross", [b["a"] for b in built if not b["crossed"]])
    report("bridge with a gap in its rails", [b["a"] for b in built if not b["railed"]])
    if settled and settled["towns"]:
        report("building you cannot reach from its town", [b["step"] for t in settled["towns"] for b in t["buildings"] if not _joined(labels, b["step"], (t["x"], t["y"]))])
    return {"ok": not problems, "problems": problems, "bridges": {"built": len(built), "crossed": sum(b["crossed"] for b in built)}}


def _tiles(m, items, tiles, own, y0, y1):
    """The bad cells of a strip, each list as rows of (x, y): unknown land tiles; plain cells of a ground that touch another
    plain ground although the edge table has tiles for the two; cliffs."""
    top = max(0, y0 - 1)        # every cell is held against the one left of it and the one above
    tile, z, own = m.tile[top:y1], m.z[top:y1].astype(np.int16), own[top:y1]
    ground, plain = tiles.ground[tile], ~tiles.edge[tile]
    dry = ~items.land_wet[tile & 0x3FFF] & (ground != GROUND.index("water"))
    seam, steep = np.zeros(tile.shape, bool), np.zeros(tile.shape, bool)
    for here, there in ((np.s_[:, 1:], np.s_[:, :-1]), (np.s_[1:], np.s_[:-1])):
        seam[here] |= plain[here] & plain[there] & (ground[here] != ground[there]) & tiles.meets[ground[here], ground[there]]
        steep[here] |= (np.abs(z[here] - z[there]) > 40) & dry[here] & dry[there]

    def cells(mask):
        y, x = np.nonzero(mask[y0 - top:])
        return np.stack([x, y + y0], 1)
    return cells((ground == 0) & own), cells(seam & own), cells(steep)


def _joined(labels, step, middle):
    """Whether a person can walk between the two cells. tools/buildings checks the way from the step to every floor."""
    x, y = middle
    return labels[step[1], step[0]] == labels[y, x] and labels[y, x] > 0


def _bridges(m, items, lines, bridges, ground, labels, wide):
    """Walk every bridge both ways, from 20 road tiles before it to 20 after it. `wide` says which walkable regions are more
    than a spot."""
    built = [b for b in bridges if b["ok"]]
    if not built:
        return []
    railing = np.zeros(m.tile.shape, bool)
    for b in built:
        for x, y, _ in b["rails"]:
            railing[y, x] = True
    s = m.statics[railing[m.statics["y"], m.statics["x"]]]
    objects = set(zip(s["x"].tolist(), s["y"].tolist(), s["id"].tolist()))
    paths = [[tuple(p) for p in path] for path in lines]
    out = []
    for b in built:
        start, goal = _approach(paths, b, labels, wide)
        x0, x1 = sorted((start[0], goal[0]))
        y0, y1 = sorted((start[1], goal[1]))
        x0, y0, x1, y1 = max(0, x0 - 40), max(0, y0 - 40), min(m.width, x1 + 41), min(m.height, y1 + 41)
        crossed = walk.easy_way(ground, start, goal, x0, y0, x1, y1)
        if not crossed:
            near = m.window(x0, y0, x1, y1)
            s, g = (start[0] - x0, start[1] - y0), (goal[0] - x0, goal[1] - y0)
            crossed = walk.route(near, items, s, g) and walk.route(near, items, g, s)
        out.append({"a": b["a"], "crossed": crossed, "railed": all(tuple(r) in objects for r in b["rails"])})
    return out


def _approach(paths, b, labels, wide, steps=20):
    a, c = tuple(b["a"]), tuple(b["b"])
    path = next((p for p in paths if a in p and c in p), None)
    if path is None:   # the span lies on a stretch two roads share
        d = np.sign(np.subtract(c, a))
        n = int(np.abs(np.subtract(c, a)).sum())
        path = [tuple(int(v) for v in np.add(a, d * k)) for k in range(-steps, n + steps + 1)]
    i, j = sorted((path.index(a), path.index(c)))

    def pick(order):
        for x, y in order:
            if 0 <= x < labels.shape[1] and 0 <= y < labels.shape[0] and wide[labels[y, x]]:
                return x, y
        return order[-1]
    return pick(path[max(i - steps, 0):i] or [path[i]]), pick(path[j + 1:j + 1 + steps][::-1] or [path[j]])

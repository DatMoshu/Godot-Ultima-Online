"""The last step on a finished map: repair broken road edges, then look for bad tiles, broken edges and unusable bridges."""
import numpy as np
from scipy import ndimage

from . import planner, uotiles, walk
from .uotiles import GROUND

_NEAR = np.ones((3, 3), bool)
_EXAMPLES = 12


# Where an edge tile's own ground must lie, by the side the road is on.
_BEHIND = {"N": (0, 1), "E": (-1, 0), "S": (0, -1), "W": (1, 0), "NE": (-1, 1), "SE": (-1, -1), "SW": (1, -1), "NW": (1, 1)}


def _lost(m, tiles, owner):
    """Road edge tiles of `owner` that lie against another ground and have none of their own within two cells; bridges
    and banks can cut them off. A strip along the water is fine."""
    out = np.zeros(m.tile.shape, bool)
    ground = tiles.ground[m.tile]
    fits = np.pad((ground == GROUND.index(owner)) | (ground == GROUND.index("water")), 1, constant_values=True)
    for tile, (ground_of, _, shape) in tiles.shape.items():
        if ground_of == owner:
            dx, dy = _BEHIND[shape.removeprefix("in_")]
            h, w = out.shape
            out |= (m.tile == tile) & ~fits[1 + dy:1 + dy + h, 1 + dx:1 + dx + w]
    own = (ground == GROUND.index(owner)) & ~tiles.edge[m.tile]
    return out & ~ndimage.binary_dilation(own, _NEAR, iterations=2)


def repair(m):
    """Give every cut-off road edge tile the same shape in the ground beside it, else that ground, else plain dirt.
    Returns the number changed."""
    tiles = uotiles.load()
    changed = 0
    natural = [GROUND.index(g) for g in ("beach", "grassland", "forest", "jungle", "snow", "mountain", "swamp")]
    for owner in ("grassland", "forest", "snow"):
        for _ in range(8):
            lost = _lost(m, tiles, owner)
            if not lost.any():
                break
            plain = np.isin(tiles.ground[m.tile], natural) & ~tiles.edge[m.tile]
            fix = np.zeros_like(lost)
            if plain.any():
                far, (iy, ix) = ndimage.distance_transform_edt(~plain, return_indices=True)
                fix = lost & (far <= 5)
                for y, x in np.argwhere(fix):
                    beside = m.tile[iy[y, x], ix[y, x]]
                    _, road, shape = tiles.shape[int(m.tile[y, x])]
                    same = tiles.pairs.get((GROUND[tiles.ground[beside]], road), {}).get(shape)
                    m.tile[y, x] = same[0] if same and GROUND[tiles.ground[beside]] != owner else beside
            if not fix.any():
                dirt = tiles.table["ground"]["dirt_road"]
                m.tile[lost] = dirt[0]
                fix = lost
            changed += int(fix.sum())
    return changed


def check(m, items, networks, bridges, water=None, settled=None):
    """`water` marks the world's sea, lakes and rivers. Returns
    {"ok", "problems": [{check, count, at}], "bridges"}; `at` holds the first few cells."""
    tiles = uotiles.load()
    problems = []

    def report(name, where):
        if len(where):
            problems.append({"check": name, "count": len(where), "at": [[int(x), int(y)] for x, y in where[:_EXAMPLES]]})

    def cells(mask):
        ys, xs = np.nonzero(mask)
        return np.stack([xs, ys], 1)

    # a building brings its own ground, which its maker has checked
    own = np.ones(m.tile.shape, bool)
    for town in (settled or {"towns": []})["towns"]:
        for b in town["buildings"]:
            own[max(0, b["y"] - 1):b["y"] + b["size"][1] + 1, max(0, b["x"] - 1):b["x"] + b["size"][0] + 1] = False
    s = m.statics
    at = np.stack([s["x"], s["y"]], 1)
    report("land tile that is not in uo-tiles.json", cells((tiles.ground[m.tile] == 0) & own))
    report("object the client data does not know", at[s["id"] >= items.known])
    lost = np.zeros(m.tile.shape, bool)
    for owner in ("grassland", "forest", "snow"):
        lost |= _lost(m, tiles, owner)
    report("road edge with no ground of its kind beside it", cells(lost & own))
    report("two grounds that meet without an edge", cells(_bare_seams(m, tiles) & own))
    dry = ~items.land_wet[m.tile & 0x3FFF] & (tiles.ground[m.tile] != GROUND.index("water"))
    steep = np.zeros(m.tile.shape, bool)
    z = m.z.astype("i4")
    steep[:, 1:] |= (np.abs(np.diff(z, axis=1)) > 40) & dry[:, 1:] & dry[:, :-1]
    steep[1:] |= (np.abs(np.diff(z, axis=0)) > 40) & dry[1:] & dry[:-1]
    report("cliff higher than a wall", cells(steep))
    wet = items.land_wet[m.tile & 0x3FFF] if water is None else water
    decks = {tuple(c) for e in networks["edges"] for b in e.get("bridges", []) for c in b["cells"]}
    report("road that runs into water", np.array([p for e in networks["edges"] if e["class"] in ("road", "trail") for p in e["path"]
                                                  if wet[p[1], p[0]] and tuple(p) not in decks]).reshape(-1, 2))
    blocked = walk.blocked(m, items)
    report("road you cannot walk", np.array([p for e in networks["edges"] if e["class"] in ("road", "trail") for p in e["path"]
                                              if blocked[p[1], p[0]] and tuple(p) not in decks and not wet[p[1], p[0]]]).reshape(-1, 2))
    sharp = [e["path"][len(e["path"]) // 2] for e in networks["edges"] if e["class"] in ("road", "trail")
             and len(a := planner.turn_angles(e["path"], 4)) and a.max() >= 90]
    report("road with a sharp corner", np.array(sharp).reshape(-1, 2))
    built = _bridges(m, items, networks, bridges)
    report("bridge that could not be built", np.array([b["a"] for b in bridges if not b["ok"]]).reshape(-1, 2))
    report("bridge you cannot cross", np.array([b["a"] for b in built if not b["crossed"]]).reshape(-1, 2))
    report("bridge with a gap in its rails", np.array([b["a"] for b in built if not b["railed"]]).reshape(-1, 2))
    if settled and settled["towns"]:
        labels, _ = walk.regions(m, items)
        shut = [b["step"] for t in settled["towns"] for b in t["buildings"] if not _joined(labels, b["step"], (t["x"], t["y"]))]
        report("building you cannot reach from its town", np.array(shut).reshape(-1, 2))
    return {"ok": not problems, "problems": problems, "bridges": {"built": len(built), "crossed": sum(b["crossed"] for b in built)}}


def _joined(labels, step, middle):
    """Whether a person can walk between the two cells. tools/buildings checks the way from the step to every floor."""
    x, y = middle
    return labels[step[1], step[0]] == labels[y, x] and labels[y, x] > 0


def _bare_seams(m, tiles):
    """Plain cells of a ground that touch another plain ground although the edge table has tiles for the two."""
    ground, plain = tiles.ground[m.tile], ~tiles.edge[m.tile]
    meets = np.zeros((len(GROUND), len(GROUND)), bool)
    for (owner, other), shapes in tiles.pairs.items():
        if shapes and "water" not in (owner, other):
            a, b = GROUND.index(owner), GROUND.index(other)
            meets[a, b] = meets[b, a] = True
    out = np.zeros(ground.shape, bool)
    out[:, 1:] |= plain[:, 1:] & plain[:, :-1] & meets[ground[:, 1:], ground[:, :-1]]
    out[1:] |= plain[1:] & plain[:-1] & meets[ground[1:], ground[:-1]]
    return out


def _bridges(m, items, networks, bridges):
    """Walk every bridge both ways, from 20 road tiles before it to 20 after it."""
    built = [b for b in bridges if b["ok"]]
    if not built:
        return []
    labels, sizes = walk.regions(m, items)
    standing = sizes[labels] >= 300
    objects = set(zip(m.statics["x"].tolist(), m.statics["y"].tolist(), m.statics["id"].tolist()))
    paths = [[tuple(p) for p in e["path"]] for e in networks["edges"] if e["class"] in ("road", "trail")]
    out = []
    for b in built:
        start, goal = _approach(paths, b, standing)
        x0, x1 = sorted((start[0], goal[0]))
        y0, y1 = sorted((start[1], goal[1]))
        x0, y0, x1, y1 = max(0, x0 - 40), max(0, y0 - 40), min(m.width, x1 + 41), min(m.height, y1 + 41)
        near = m.window(x0, y0, x1, y1)
        s, g = (start[0] - x0, start[1] - y0), (goal[0] - x0, goal[1] - y0)
        out.append({"a": b["a"], "crossed": walk.route(near, items, s, g) and walk.route(near, items, g, s),
                    "railed": all(tuple(r) in objects for r in b["rails"])})
    return out


def _approach(paths, b, standing, steps=20):
    a, c = tuple(b["a"]), tuple(b["b"])
    path = next((p for p in paths if a in p and c in p), None)
    if path is None:   # the span lies on a stretch two roads share
        d = np.sign(np.subtract(c, a))
        n = int(np.abs(np.subtract(c, a)).sum())
        path = [tuple(int(v) for v in np.add(a, d * k)) for k in range(-steps, n + steps + 1)]
    i, j = sorted((path.index(a), path.index(c)))

    def pick(order):
        for x, y in order:
            if 0 <= x < standing.shape[1] and 0 <= y < standing.shape[0] and standing[y, x]:
                return x, y
        return order[-1]
    return pick(path[max(i - steps, 0):i] or [path[i]]), pick(path[j + 1:j + 1 + steps][::-1] or [path[j]])

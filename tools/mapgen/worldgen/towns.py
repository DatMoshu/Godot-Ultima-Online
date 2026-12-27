"""Towns: streets and buildings on the stopping places of a world.

plan(world, density, pieces) runs after the roads and before the tiles: it lays the streets, joins the roads to them, levels the
ground and picks a spot for every building. build(m, plan) runs on the finished tiles and writes the buildings. The buildings come
from tools/buildings; towns.json says what each size of town holds.
"""
import json
import sys
import uuid
from pathlib import Path

import numpy as np
from scipy import ndimage

from guo.formats import FACETS  # noqa: E402

from . import uotiles
from .land import noise
from .land.biomes import ENGINE_BIOMES, WATER
from .land.tiles import slope_raster
from .mapfiles import STATIC

DEFAULTS = json.loads(Path(__file__).with_name("towns.json").read_text(encoding="utf-8"))
SCHEMA = "guo.mapgen.settlements/1"
SIDES = {"S": (0, 1), "N": (0, -1), "E": (1, 0), "W": (-1, 0)}
_CLEARED = ("forest", "dense_forest", "jungle", "savanna")
_BUILDABLE = ("grassland", *_CLEARED, "tundra", "desert", "beach")
_REACH = 16         # cells over which levelled ground runs back into the land
_LAMP_EVERY = 16


class Pieces:
    """Buildings by (spec, facing), each made once."""

    def __init__(self):
        folder = str(Path(__file__).resolve().parents[2] / "buildings")
        if folder not in sys.path:
            sys.path.insert(0, folder)
        from buildgen import build, output, spec
        from buildgen.kit import Kit
        self._build, self._output, self._spec, self._kit, self._made = build, output, spec, Kit(), {}

    def __call__(self, name, facing):
        key = name, facing
        if key not in self._made:
            made = self._build.build({**self._spec.load(self._spec.find(name)), "facing": facing}, self._kit)
            self._made[key] = self._output.piece(made) if made["pass"] else None
        return self._made[key]


def plan(world, density, pieces, say=lambda text: None):
    """Lay every town. density 1 is normal, 0 none. Returns the plan; world's heights, ground and networks are changed."""
    out = {"schema": SCHEMA, "towns": []}
    if density <= 0:
        return out
    height, biome, water = (world.rasters[k] for k in ("height", "biome", "water"))
    ground = np.isin(biome, [ENGINE_BIOMES.index(n) for n in _BUILDABLE])
    good = ground & (water == WATER.index("none")) & (slope_raster(height) <= 8)
    good &= ndimage.distance_transform_edt(water == WATER.index("none")) > 5
    good[:16], good[-16:], good[:, :16], good[:, -16:] = False, False, False, False
    taken = np.zeros(height.shape, bool)
    names = _names(noise.child_rng(world.seed, "town names"))
    places = [n for n in world.networks["nodes"] if "rank" in n]
    order = {"city": 0, "town": 1, "village": 2, "hamlet": 3}
    for node in sorted(places, key=lambda n: (order[n["rank"]], n["id"])):
        say(f"Building {node['rank']} {len(out['towns']) + 1} of {len(places)}")
        town = _town(world, node, density, pieces, good & ~taken, taken)
        if town:
            out["towns"].append({"id": town.pop("id"), "name": next(names), **town})
    return out


def _names(rng):
    """Made-up place names, each once."""
    first, last = DEFAULTS["names"]["first"], DEFAULTS["names"]["last"]
    for k in rng.permutation(len(first) * len(last)):
        a, b = first[k // len(last)], last[k % len(last)]
        if a[-1] != b[0] and not (a[-1] in "aeiou" and b[0] in "aeiou"):
            yield a + b


def _town(world, node, density, pieces, good, taken):
    kind = DEFAULTS[node["rank"]]
    rng = noise.child_rng(world.seed, "town " + node["id"])
    reach = kind["radius"]
    x0, y0 = max(0, node["x"] - reach - 40), max(0, node["y"] - reach - 40)
    box = np.s_[y0:node["y"] + reach + 41, x0:node["x"] + reach + 41]
    px, py = node["x"] - x0, node["y"] - y0
    ok = good[box].copy()
    yy, xx = np.ogrid[:ok.shape[0], :ok.shape[1]]
    ok &= np.maximum(abs(xx - px), abs(yy - py)) <= reach
    # keep to ground near the height of the place, so that levelling digs no pits
    z0 = int(np.median(world.rasters["height"][box][max(0, py - 6):py + 7, max(0, px - 6):px + 7]))
    ok &= abs(world.rasters["height"][box].astype("i4") - z0) <= 10
    label, _ = ndimage.label(ndimage.binary_opening(ok, np.ones((5, 5), bool)))
    if not label[py, px]:
        return None
    ok = label == label[py, px]

    lines = _streets(ok, px, py, kind, rng)
    streets = np.zeros(ok.shape, bool)
    for line in lines:
        streets |= _surface(line, ok.shape)
    _join_roads(world, node, x0, y0, streets)
    old_roads = _roads(world, x0, y0, ok.shape)
    free = ok & ~streets & ~old_roads & ~taken[box]
    homes = []
    want = _wanted(kind, node, density, rng)
    seen = {}
    for name in want:
        spot = _spot(free, lines, px, py, name, pieces, rng, seen)
        if spot is None:
            continue
        facing, bx, by, piece = spot
        w, h = _size(piece)
        free[by:by + h, bx:bx + w] = False
        homes.append({"spec": name, "facing": facing, "x": int(bx + x0), "y": int(by + y0), "size": [w, h], "z": z0})
    if not homes:
        return None

    used = np.zeros(ok.shape, bool)
    for b in homes:
        used[b["y"] - y0:b["y"] - y0 + b["size"][1], b["x"] - x0:b["x"] - x0 + b["size"][0]] = True
    lines = _trim(lines, used, streets & old_roads, ok.shape, px, py)
    streets = np.zeros(ok.shape, bool)
    for line in lines:
        streets |= _surface(line, ok.shape)
    _add_streets(world, node, lines, kind, x0, y0)
    _add_yards(world, homes, pieces)
    _level(world, box, used | streets, z0)
    taken[box] |= ndimage.binary_dilation(used | streets, iterations=6)
    lamps = _lamps(lines, used, streets | old_roads, x0, y0) if kind["paved"] else []
    return {"id": node["id"].replace("place", "town"), "rank": node["rank"], "x": node["x"], "y": node["y"], "z": z0, "buildings": homes, "lamps": lamps}


def _streets(ok, px, py, kind, rng):
    """A main street each way through the place, then parallel ones that touch a main street. {cells, width, axis}"""
    wide, narrow = kind["main_width"], kind["side_width"]
    lines = []

    def run(axis, x, y, width):
        n = ok.shape[1] if axis == "x" else ok.shape[0]
        at = x if axis == "x" else y
        room = ok[y, :] if axis == "x" else ok[:, x]
        for off in range(-3, 4):    # a margin beside the street
            other = (y if axis == "x" else x) + off
            if not 0 <= other < (ok.shape[0] if axis == "x" else ok.shape[1]):
                return
            room = room & (ok[other, :] if axis == "x" else ok[:, other])
        if not room[at]:
            return
        lo = hi = at
        while lo > 0 and room[lo - 1]:
            lo -= 1
        while hi < n - 1 and room[hi + 1]:
            hi += 1
        if hi - lo >= 14:
            lines.append({"axis": axis, "at": y if axis == "x" else x, "lo": lo, "hi": hi, "width": width})

    run("x", px, py, wide)
    run("y", px, py, wide)
    if not lines:       # a spot too tight for a street with margins
        return lines
    every_y, every_x = kind["street_every"]
    if every_y:
        for k in range(1, 4):
            for sign in (1, -1):
                y = py + sign * (k * every_y + int(rng.integers(-3, 4)))
                x = px + sign * (k * every_x + int(rng.integers(-3, 4)))
                main_x = next((s for s in lines if s["axis"] == "x" and s["at"] == py), None)
                main_y = next((s for s in lines if s["axis"] == "y" and s["at"] == px), None)
                if main_y and main_y["lo"] <= y <= main_y["hi"]:
                    run("x", px, y, narrow)
                if main_x and main_x["lo"] <= x <= main_x["hi"]:
                    run("y", x, py, narrow)
    for k in range(-kind["plaza"], kind["plaza"] + 1):   # the square: broad lanes side by side
        half = 2 * kind["plaza"] + 2
        y = py + 3 * k
        if kind["plaza"] and all(0 <= v < ok.shape[0] for v in (y - 2, y + 2)) and ok[y - 2:y + 3, max(0, px - half):px + half + 1].all():
            lines.append({"axis": "x", "at": y, "lo": px - half, "hi": px + half, "width": 5, "square": True})
    return lines


def _surface(line, shape):
    """The cells a street covers; RoadPass lays the same ones."""
    out = np.zeros(shape, bool)
    lo = -((line["width"] - 1) // 2)
    side = slice(max(0, line["at"] + lo), line["at"] + lo + line["width"])
    along = slice(max(0, line["lo"] + lo), line["hi"] + lo + line["width"])
    if line["axis"] == "x":
        out[side, along] = True
    else:
        out[along, side] = True
    return out


def _roads(world, x0, y0, shape):
    out = np.zeros(shape, bool)
    for edge in world.networks["edges"]:
        if edge["class"] not in ("road", "trail") or edge.get("street"):
            continue
        p = np.asarray(edge["path"]) - (x0, y0)
        p = p[(p[:, 0] >= 0) & (p[:, 1] >= 0) & (p[:, 0] < shape[1]) & (p[:, 1] < shape[0])]
        out[p[:, 1], p[:, 0]] = True
    return ndimage.binary_dilation(out, iterations=3)


def _join_roads(world, node, x0, y0, streets):
    """A road that ends at the place now ends where it first meets a street. Its stretch inside the town goes, unless a bridge is on it."""
    h, w = streets.shape
    for edge in list(world.networks["edges"]):
        if edge["class"] not in ("road", "trail") or edge.get("street") or node["id"] not in (edge["from"], edge["to"]):
            continue
        path = edge["path"]
        at_end = edge["to"] == node["id"]
        walk = path if at_end else path[::-1]       # from outside toward the place
        k = next((k for k, (x, y) in enumerate(walk) if 0 <= x - x0 < w and 0 <= y - y0 < h and streets[y - y0, x - x0]), None)
        if k is None or k >= len(walk) - 1:
            continue
        gone = {tuple(c) for c in walk[k + 1:]}
        if any(tuple(c) in gone for b in edge.get("bridges", []) for c in b["cells"]):
            continue
        if k == 0:
            world.networks["edges"].remove(edge)
            continue
        x, y = walk[k]
        joint = {"id": f"junction:{edge['id']}", "x": int(x), "y": int(y), "kind": "junction"}
        world.networks["nodes"].append(joint)
        walk = [list(c) for c in walk[:k + 1]]
        edge["path"] = walk if at_end else walk[::-1]
        edge["to" if at_end else "from"] = joint["id"]


def _wanted(kind, node, density, rng):
    """Building names, the ones that should stand near the middle first."""
    count, pool = kind["some"]
    want = [*kind["must"], *rng.choice(pool, size=min(count, len(pool)), replace=False).tolist()]
    if node["kind"] == "port":
        want += DEFAULTS["port"][node["rank"]]
    if density < 1:
        want = want[:max(1, round(len(want) * density))]
    homes = DEFAULTS["houses"]["dense" if kind["paved"] else "open"]
    return want + rng.choice(homes, size=max(1, round(kind["houses"] * density))).tolist()


def _size(piece):
    x0, y0, x1, y1 = piece["bounds"]
    return x1 - x0 + 1, y1 - y0 + 1


def _spot(free, lines, px, py, name, pieces, rng, seen):
    """The free spot along a street nearest the middle: (facing, x, y, piece) with the building's front on the street, or None."""
    total = np.pad(free.astype("i4").cumsum(0).cumsum(1), ((1, 0), (1, 0)))
    best = None
    for line in lines:
        if line.get("square"):
            continue
        cover = _surface(line, free.shape)
        ys, xs = np.nonzero(cover)
        top, bottom, left, right = ys.min(), ys.max(), xs.min(), xs.max()
        for facing in ("S", "N") if line["axis"] == "x" else ("E", "W"):
            piece = pieces(name, facing)
            if piece is None:
                continue
            w, h = _size(piece)
            if line["axis"] == "x":
                x = np.arange(max(0, left - 2), min(free.shape[1] - w, right - w // 2))
                y = np.full(len(x), top - h if facing == "S" else bottom + 1)
            else:
                y = np.arange(max(0, top - 2), min(free.shape[0] - h, bottom - h // 2))
                x = np.full(len(y), left - w if facing == "E" else right + 1)
            fits = (x >= 0) & (y >= 0) & (x + w <= free.shape[1]) & (y + h <= free.shape[0])
            x, y = x[fits], y[fits]
            if not len(x):
                continue
            room = total[y + h, x + w] - total[y, x + w] - total[y + h, x] + total[y, x]
            x, y = x[room == w * h], y[room == w * h]
            if not len(x):
                continue
            far = np.hypot(x + w / 2 - px, y + h / 2 - py)
            # a player sees the south and east fronts, so those come first; the same building again stands elsewhere
            far = far + (12 if facing in "NW" else 0) + rng.uniform(0, 4) + sum(np.maximum(0, 40 - np.hypot(*q)) for q in ((x - a, y - b) for a, b in seen.get(name, [])))
            k = int(far.argmin())
            if best is None or far[k] < best[0]:
                best = far[k], facing, int(x[k]), int(y[k]), piece
    if best is None:
        return None
    seen.setdefault(name, []).append(best[2:4])
    return best[1:]


def _trim(lines, used, roads, shape, px, py):
    """Cut each street back to the last building, crossing or incoming road; drop one that serves nothing."""
    out = []
    for line in lines:
        if line.get("square"):
            out.append(line)
            continue
        near = np.zeros(shape, bool)
        for other in lines:
            if other is not line and other["axis"] != line["axis"]:
                near |= _surface(other, shape)
        beside = ndimage.binary_dilation(_surface(line, shape), np.ones((3, 3), bool))
        keep = beside & (used | near | roads)
        axis = 0 if line["axis"] == "x" else 1
        at = np.flatnonzero(keep.any(axis))
        houses = (beside & used).any()
        if not len(at) or not (houses or (beside & roads).any() or line["at"] == (py if line["axis"] == "x" else px)):
            continue
        out.append({**line, "lo": max(line["lo"], int(at[0])), "hi": min(line["hi"], int(at[-1]))})
    return out


def _add_streets(world, node, lines, kind, x0, y0):
    for k, line in enumerate(lines):
        a, b = ((line["lo"], line["at"]), (line["hi"], line["at"])) if line["axis"] == "x" else ((line["at"], line["lo"]), (line["at"], line["hi"]))
        ends = []
        for n, (x, y) in enumerate((a, b)):
            ends.append({"id": f"street:{node['id'].split(':')[-1]}:{k}:{n}", "x": int(x + x0), "y": int(y + y0), "kind": "junction"})
        world.networks["nodes"] += ends
        cells = [[int(a[0] + x0 + (t if line["axis"] == "x" else 0)), int(a[1] + y0 + (t if line["axis"] == "y" else 0))] for t in range(line["hi"] - line["lo"] + 1)]
        world.networks["edges"].append({"id": f"street:{node['id'].split(':')[-1]}:{k}", "class": "road" if kind["paved"] else "trail",
                                        "tier": "road" if kind["paved"] else "trail", "width": line["width"], "from": ends[0]["id"], "to": ends[1]["id"],
                                        "path": cells, "street": True})


def _add_yards(world, homes, pieces):
    """The bare ground round each building, as dirt the tile step edges like a trail: one row at a time, class yard."""
    for b in homes:
        piece = pieces(b["spec"], b["facing"])
        dx, dy = b["x"] - piece["bounds"][0], b["y"] - piece["bounds"][1]
        rows = {}
        for c in (*piece["ground"], *(s for s in piece["statics"] if s["z"] <= 0)):
            rows.setdefault(c["y"] + dy, set()).add(c["x"] + dx)
        for y, xs in sorted(rows.items()):
            for run in np.split(np.array(sorted(xs)), np.flatnonzero(np.diff(sorted(xs)) > 1) + 1):
                if len(run) > 1:
                    world.networks["edges"].append({"id": f"yard:{len(world.networks['edges'])}", "class": "yard", "width": 1,
                                                    "path": [[int(run[0]), int(y)], [int(run[-1]), int(y)]]})


def _level(world, box, built, z0):
    """Level ground under the town, with no slope over one step a cell around it; trees go."""
    height, biome, water = (world.rasters[k][box] for k in ("height", "biome", "water"))
    core = ndimage.binary_closing(np.pad(built, 8), np.ones((9, 9), bool))[8:-8, 8:-8] | ndimage.binary_dilation(built, iterations=3)
    away = ndimage.distance_transform_edt(~core)
    dry = water == WATER.index("none")
    rise = np.clip(height.astype("f4") - z0, -away, away)
    change = dry & (away <= _REACH)
    height[change] = np.rint(z0 + rise)[change].astype(height.dtype)
    wooded = np.isin(biome, [ENGINE_BIOMES.index(n) for n in _CLEARED])
    biome[wooded & ndimage.binary_dilation(core, iterations=2)] = ENGINE_BIOMES.index("grassland")


def _lamps(lines, used, streets, x0, y0):
    """A lamp every few cells just off the street, on alternate sides and never in front of a door."""
    out = []
    taken = used | streets
    for line in lines:
        if line.get("square"):
            continue
        cover = _surface(line, used.shape)
        ys, xs = np.nonzero(cover)
        for n, t in enumerate(range(line["lo"] + 5, line["hi"] - 3, _LAMP_EVERY)):
            for low in (n % 2 == 0, n % 2 == 1):
                x, y = (t, (ys.min() - 1 if low else ys.max() + 1)) if line["axis"] == "x" else ((xs.min() - 1 if low else xs.max() + 1), t)
                if 0 <= y < taken.shape[0] and 0 <= x < taken.shape[1] and not taken[y, x]:
                    out.append([int(x + x0), int(y + y0)])
                    break
    return out


def build(m, plan, pieces):
    """Write the planned buildings into map m. Returns the doors in map cells; the shard opens and closes those."""
    clear = np.zeros(m.tile.shape, bool)
    rows, doors = [], []
    lamp = uotiles.load().bridges["lamp"]
    for town in plan["towns"]:
        for b in town["buildings"]:
            piece = pieces(b["spec"], b["facing"])
            dx, dy, z = b["x"] - piece["bounds"][0], b["y"] - piece["bounds"][1], b["z"]
            w, h = b["size"]
            clear[b["y"]:b["y"] + h, b["x"]:b["x"] + w] = True
            b["people"] = _people(piece, b, dx, dy)
            m.z[b["y"]:b["y"] + h + 1, b["x"]:b["x"] + w + 1] = z       # the far corners belong to the next cells
            for t in piece["ground"]:
                m.tile[t["y"] + dy, t["x"] + dx] = int(t["id"], 16)
            rows += [(s["x"] + dx, s["y"] + dy, z + s["z"], int(s["id"], 16), int(s["hue"], 16)) for s in piece["statics"]]
            doors += [{**d, "x": d["x"] + dx, "y": d["y"] + dy, "z": d["z"] + z} for d in piece["doors"]]
            sx, sy = SIDES[b["facing"]]
            door = piece["front"]["door"][0] + dx, piece["front"]["door"][1] + dy
            b["door"] = list(door)
            # the cell before the building on the line of its front door
            b["step"] = [door[0] if sx == 0 else b["x"] - 1 if sx < 0 else b["x"] + w, door[1] if sy == 0 else b["y"] - 1 if sy < 0 else b["y"] + h]
        for x, y in town["lamps"]:
            clear[y, x] = True
            rows.append((x, y, int(m.z[y, x]), lamp, 0))
    s = m.statics
    m.statics = np.concatenate([s[~clear[s["y"], s["x"]]], np.array(rows, STATIC)])
    return doors


def _people(piece, b, dx, dy):
    """Who works in the building: [{kind, x, y, z}], a few cells in from the front door."""
    kinds = DEFAULTS["people"].get(b["spec"], [])
    sx, sy = SIDES[b["facing"]]
    x, y = piece["front"]["door"]
    floors = {(s["x"], s["y"]) for s in piece["statics"] if s["z"] == 7}
    x, y = x - 3 * sx, y - 3 * sy
    return [{"kind": k, "x": x + dx, "y": y + dy, "z": b["z"] + (7 if (x, y) in floors else 0)} for k in kinds]


def write_spawners(plan, path, facet=0):
    """The towns' people as ModernUO spawners."""
    out = []

    def add(kinds, x, y, z, name, reach, count):
        out.append({"$type": "Spawner", "guid": str(uuid.uuid5(uuid.NAMESPACE_URL, f"guo-mapgen/{facet}/{name}/{len(out)}")), "name": name, "location": [x, y, z],
                    "map": FACETS[facet], "count": count, "minDelay": "00:05:00", "maxDelay": "00:10:00", "team": 0, "group": False, "homeRange": reach,
                    "walkingRange": reach, "entries": [{"name": k, "maxCount": max(1, count // len(kinds)), "probability": 100} for k in kinds]})

    for town in plan["towns"]:
        for b in town["buildings"]:
            for p in b.get("people", []):
                add([p["kind"]], p["x"], p["y"], p["z"], f"{town['name']} {b['spec']}", 3, 1)
        if len(town["buildings"]) > 2:
            crowd = DEFAULTS["crowd"][town["rank"]]
            add(crowd, town["x"], town["y"], town["z"], f"{town['name']} square", 14, len(crowd))
    Path(path).write_text(json.dumps(out, indent=1) + "\n", encoding="utf-8", newline="\n")


def write_doors(doors, path):
    """The doors as a ModernUO decoration file."""
    groups = {}
    for d in doors:
        groups.setdefault((d["type"], d["item"], d["facing"]), []).append((d["x"], d["y"], d["z"]))
    lines = ["# The doors of this map's buildings"]
    for (kind, item, facing), cells in sorted(groups.items()):
        lines += [f"{kind} {item} (Facing={facing})", *(f"{x} {y} {z}" for x, y, z in sorted(cells)), ""]
    Path(path).write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")

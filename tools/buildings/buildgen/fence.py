"""Draw points, get a fence: `fence(set, lines, gates)` returns static pieces and ModernUO gate doors.

A point (x, y) is a cell. For `edge` sets the line passes through that cell's bottom (south) corner, the same convention as
GUO's wall boxes: a yard [[0,0],[W,0],[W,H],[0,H],[0,0]] has its west line on cell column 0 and its east line on column W.
"""
import json
from functools import lru_cache
from pathlib import Path

DATA = Path(__file__).with_name("data") / "fences.json"
STEP = {"N": (0, -1), "E": (1, 0), "S": (0, 1), "W": (-1, 0)}
FACINGS = ["WestCW", "EastCCW", "WestCCW", "EastCW", "SouthCW", "NorthCCW", "SouthCCW", "NorthCW"]
# ModernUO BaseDoor.m_Offsets: where the door item moves when it opens
OFFSETS = [(-1, 1), (1, 1), (-1, 0), (1, -1), (1, 1), (1, -1), (0, 0), (0, -1)]
# (axis, swing) -> facing of a lone gate, then of the first and second leaf of a pair (west/north first)
LEAVES = {("ew", "SE"): ("WestCW", "WestCW", "EastCCW"), ("ew", "NW"): ("WestCCW", "WestCCW", "EastCW"),
          ("ns", "SE"): ("SouthCW", "NorthCCW", "SouthCW"), ("ns", "NW"): ("NorthCW", "NorthCW", "SouthCCW")}


class FenceError(ValueError):
    pass


@lru_cache(maxsize=1)
def catalogue():
    raw = json.loads(DATA.read_text(encoding="utf-8"))
    for s in raw["sets"].values():
        for part in ("pieces", "after_gate", "borrow"):
            s[part] = {k: int(v, 16) for k, v in s[part].items()}
    raw["gates"] = {k: (int(v["base"], 16), v["type"]) for k, v in raw["gates"].items()}
    return raw


def _walk(line, diagonal):
    """The cells of a polyline, one step at a time."""
    pts = [(int(p[0]), int(p[1])) for p in line]
    if len(pts) < 2:
        raise FenceError("a fence line needs at least two points")
    cells = [pts[0]]
    for a, b in zip(pts, pts[1:]):
        dx, dy = b[0] - a[0], b[1] - a[1]
        if dx and dy and diagonal != "stair":
            raise FenceError(f"{a} to {b} is diagonal: UO fences run west-east or north-south only. Add a corner point, "
                             "or pass diagonal='stair' for steps")
        ix = iy = 0
        while ix < abs(dx) or iy < abs(dy):  # step the axis that is behind; a straight segment only has one
            if iy >= abs(dy) or (ix < abs(dx) and (2 * ix + 1) * abs(dy) <= (2 * iy + 1) * abs(dx)):
                ix += 1
            else:
                iy += 1
            cells.append((a[0] + (ix if dx > 0 else -ix), a[1] + (iy if dy > 0 else -iy)))
    return cells


def arms_of(lines, diagonal="error"):
    """{cell: set of N/E/S/W} for every cell the lines pass."""
    arms = {}
    for line in lines:
        cells = _walk(line, diagonal)
        for a, b in zip(cells, cells[1:]):
            d = next(k for k, v in STEP.items() if (a[0] + v[0], a[1] + v[1]) == b)
            back = {"N": "S", "S": "N", "E": "W", "W": "E"}[d]
            arms.setdefault(a, set()).add(d)
            arms.setdefault(b, set()).add(back)
    return arms


def _gate_cells(gate, arms, block):
    x, y = gate["at"]
    width = int(gate.get("width", 1))
    if width not in (1, 2):
        raise FenceError(f"gate at {(x, y)}: width is 1 (single) or 2 (double), not {width}")
    a = arms.get((x, y))
    if a is None:
        raise FenceError(f"gate at {(x, y)} is not on the fence line")
    axis = "ew" if "W" in a else "ns" if "N" in a else None
    if axis is None or {"W", "N"} <= a:
        raise FenceError(f"gate at {(x, y)} is on a joint: put it on a straight stretch")
    if block and a not in ({"W", "E"}, {"N", "S"}):
        raise FenceError(f"gate at {(x, y)}: a hedge gate needs hedge on both sides")
    cells = [(x + k, y) if axis == "ew" else (x, y + k) for k in range(width)]
    back, on = ("W", "E") if axis == "ew" else ("N", "S")
    for k, c in enumerate(cells):
        ac = arms.get(c, set())
        if back not in ac or ("N" if axis == "ew" else "W") in ac or (k < width - 1 and ac != {back, on}):
            raise FenceError(f"gate at {(x, y)}: cell {c} is not on a straight stretch of the fence")
    return axis, cells


def _spaced(cells, need, spacing):
    """Which cells of a run carry a post: the needed ones, and every `spacing` cells after each."""
    out, since = {}, 0
    for c in cells:
        since += 1
        post = c in need or since >= spacing
        out[c] = post
        if post:
            since = 0
    return out


def pieces_for(s, arms, gate_at=(), jamb=()):
    """[(cell, item)] for a catalogue set and {cell: arms}: the one place that turns joints into art."""
    p, kind, spacing, jamb = {**s["pieces"], **s["borrow"]}, s["kind"], s["spacing"], set(jamb)
    joint = {c for c, a in arms.items() if a not in ({"W", "E"}, {"N", "S"})}
    pieces = []

    def runs(back, step):
        """Stretches of cells with an arm to `back`, gates cut out, in order."""
        todo = {c for c, a in arms.items() if back in a and c not in gate_at}
        for c in sorted(todo):
            if (c[0] - step[0], c[1] - step[1]) in todo:
                continue
            run = []
            while c in todo:
                run.append(c)
                c = (c[0] + step[0], c[1] + step[1])
            yield run

    if kind == "edge":
        post_ew, post_ns = {}, {}
        for run in runs("W", (1, 0)):
            post_ew.update(_spaced(run, joint | jamb, spacing))
        for run in runs("N", (0, 1)):
            post_ns.update(_spaced(run, joint | jamb, spacing))
        for c, a in sorted(arms.items()):
            if c in gate_at:
                continue
            far = {k: s["after_gate"][k] for k, b, on in (("ew", (c[0] - 1, c[1]), post_ew), ("ns", (c[0], c[1] - 1), post_ns))
                   if c in on and b in gate_at and k in s["after_gate"]}
            if far:
                pieces += [(c, far.get(k, p[k])) for k, on in (("ns", post_ns), ("ew", post_ew)) if c in on]
            elif c in post_ew and c in post_ns:
                pieces += [(c, p["corner"])] if "corner" in p else [(c, p["ns"]), (c, p["ew"])]
            elif c in post_ew:
                pieces.append((c, p["ew"] if post_ew[c] else p.get("ew_rail", p["ew"])))
            elif c in post_ns:
                pieces.append((c, p["ns"] if post_ns[c] else p.get("ns_rail", p["ns"])))
            elif "post" in p and "".join(k for k in "NESW" if k in a) in s["post_at"]:
                pieces.append((c, p["post"]))
    elif kind == "lead":
        for back, on, step, run_id, rail, end in (("W", "E", (1, 0), "ew", "ew_rail", "end_ew"),
                                                  ("N", "S", (0, 1), "ns", "ns_rail", "end_ns")):
            for run in runs(back, step):
                since = 0
                for k, c in enumerate(run):
                    nxt = (c[0] + step[0], c[1] + step[1])
                    if on not in arms[c] or nxt in gate_at:  # the line stops here: close it with a bare post
                        pieces.append((c, p[end]))
                    elif k == 0 or since >= spacing or (c[0] - step[0], c[1] - step[1]) in joint:
                        pieces.append((c, p[run_id]))
                        since = 0
                    else:
                        pieces.append((c, p.get(rail, p[run_id])))
                    since += 1
    else:
        for c, a in sorted(arms.items()):
            if c not in gate_at:
                sig = "".join(k for k in "NESW" if k in a)
                pieces.append((c, p[s["block_at"][sig]]))
    return pieces


def _hinges(axis, cells, doors):
    """The corner each leaf turns on: a west or north leaf on its near corner, the other on its far one."""
    out = []
    for (x, y), d in zip(cells, doors):
        near = d["facing"].startswith(("West", "North"))
        out.append(((x - 1, y) if axis == "ew" else (x, y - 1)) if near else (x, y))
    return out


def fence(set_name, lines, gates=(), *, z=0, diagonal="error"):
    """Build a fence.

    set_name   a key of data/fences.json 
    lines      one polyline [[x, y], ...] or several; repeat the first point to close a yard. Where lines meet or cross
               the right T or crossing is made.
    gates      [{"at": [x, y], "width": 1 or 2, "swing": "auto" | "SE" | "NW"}]: `at` is the first (west or north) cell the
               gate stands in. SE opens south or east, NW opens north or west; auto picks a side clear of fence.
    z          a number, or a function (x, y) -> z for sloping ground
    Returns {"statics": [(x, y, z, item)], "doors": [...], "joints": {cell: arms}, "notes": [...]}.
    """
    cat = catalogue()
    if set_name not in cat["sets"]:
        raise FenceError(f"no fence set '{set_name}' (have {', '.join(sorted(cat['sets']))})")
    s = cat["sets"][set_name]
    kind = s["kind"]
    if lines and not hasattr(lines[0][0], "__len__"):
        lines = [lines]
    zf = z if callable(z) else (lambda x, y: z)
    arms = arms_of(lines, diagonal)
    gate_at, leaves = {}, []
    for g in gates:
        axis, cells = _gate_cells(g, arms, kind == "block")
        if any(c in gate_at for c in cells):
            raise FenceError(f"gate at {tuple(g['at'])} overlaps another gate")
        for c in cells:
            gate_at[c] = axis
        leaves.append((g, axis, cells))

    jamb = set()  # the corners a gate hangs between: its first cell's far corner
    for _g, axis, cells in leaves:
        x, y = cells[0]
        jamb.add((x - 1, y) if axis == "ew" else (x, y - 1))
    pieces = pieces_for(s, arms, gate_at, jamb)
    solid = {c for c, _i in pieces}
    doors, notes = [], []
    base, dtype = cat["gates"][s["gate"]]
    for g, axis, cells in leaves:
        want = g.get("swing", "auto")
        if want not in ("auto", "SE", "NW"):
            raise FenceError(f"gate at {tuple(g['at'])}: swing is auto, SE or NW")
        for swing in ("SE", "NW") if want == "auto" else (want,):
            one, first, second = LEAVES[axis, swing]
            made = []
            for c, facing in zip(cells, (one,) if len(cells) == 1 else (first, second)):
                k = FACINGS.index(facing)
                made.append({"type": dtype, "facing": facing, "item": base + 2 * k, "x": c[0], "y": c[1], "z": zf(*c),
                             "open": {"item": base + 2 * k + 1, "x": c[0] + OFFSETS[k][0], "y": c[1] + OFFSETS[k][1],
                                      "z": zf(*c)}})
            # an open leaf lies along the line from its hinge corner towards the swing side
            toward = {("ew", "SE"): "S", ("ew", "NW"): "N", ("ns", "SE"): "E", ("ns", "NW"): "W"}[axis, swing]
            hit = [h for h in _hinges(axis, cells, made) if toward in arms.get(h, ())]
            if not hit:
                break
        if hit:
            notes.append(f"gate at {tuple(g['at'])}: the open leaf lies along the fence at {hit}")
        shut = sorted((x + dx, y + dy) for x, y in cells for dx, dy in (((0, -1), (0, 1)) if axis == "ew" else ((-1, 0), (1, 0)))
                      if (x + dx, y + dy) in solid)
        if shut:
            notes.append(f"gate at {tuple(g['at'])}: fence right behind it at {shut} blocks the way")
        doors += made
    return {"set": set_name, "statics": [(x, y, zf(x, y), i) for (x, y), i in pieces], "doors": doors,
            "joints": {c: "".join(k for k in "NESW" if k in a) for c, a in arms.items()}, "notes": notes}


def with_doors(res, state="closed"):
    """The fence's statics plus its gates drawn closed or open: for renders only, a gate is never a static on a map."""
    d = [(q["x"], q["y"], q["z"], q["item"]) if state == "closed" else
         (q["open"]["x"], q["open"]["y"], q["open"]["z"], q["open"]["item"]) for q in res["doors"]]
    return res["statics"] + d

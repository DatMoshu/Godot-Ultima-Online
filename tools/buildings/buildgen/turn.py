"""Turn a building's layout (GUO description plus buildgen's rooms and marks) to face another way.

A layout is written facing south: the front door in the south wall, x east, y south, walls on the lines
x = 0..W and y = 0..H. One turn maps (x, y) -> (H - y, x): the south wall becomes the west wall. Turning the
description (not the built pieces) lets GUO pick every piece for its final orientation (GUO's `rotate` op
breaks gable ends and stairs:).
"""
import copy

TURNS = {"S": 0, "W": 1, "N": 2, "E": 3}
ONE = {"S": "W", "W": "N", "N": "E", "E": "S"}  # where a side goes in one turn


def side_after(side, facing):
    for _ in range(TURNS[facing]):
        side = ONE[side]
    return side


class Turner:
    """The point map for one facing, fixed by the layout's size (W, H) before turning."""

    def __init__(self, W, H, facing):
        self.W, self.H, self.facing = W, H, facing
        self.n = TURNS[facing]

    def pt(self, p):
        x, y = p[0], p[1]
        w, h = self.W, self.H
        for _ in range(self.n):
            x, y = h - y, x
            w, h = h, w
        return [x, y]

    def box(self, b):
        a, c = self.pt(b[:2]), self.pt(b[2:4])
        return [min(a[0], c[0]), min(a[1], c[1]), max(a[0], c[0]), max(a[1], c[1])]

    def side(self, s):
        return side_after(s, self.facing) if s in ONE else s

    def size(self):
        return (self.W, self.H) if self.n % 2 == 0 else (self.H, self.W)


def turn_desc(desc, t):
    """A GUO section-16 description turned by Turner t (rects, roof ridges, openings, partitions, stairs, porches)."""
    out = copy.deepcopy(desc)
    if "size" in out:
        W, H = out.pop("size")
        out["rects"] = [{"box": [0, 0, W, H], "storeys": len(out["storeys"]), "roof": out.pop("roof", None)}]
    swap = t.n % 2 == 1
    for r in out["rects"]:
        r["box"] = t.box(r["box"])
        roof = r.get("roof") or {}
        if swap and roof.get("ridge") in ("x", "y"):
            roof["ridge"] = "y" if roof["ridge"] == "x" else "x"
    for st in out.get("storeys", []):
        for o in st.get("openings", []):
            o["at"] = t.pt(o["at"])
        parts = []
        for p in st.get("partitions", []):
            if "x" in p:
                a, b = t.pt([p["x"], p["from"]]), t.pt([p["x"], p["to"]])
            else:
                a, b = t.pt([p["from"], p["y"]]), t.pt([p["to"], p["y"]])
            rest = {k: v for k, v in p.items() if k not in ("x", "y", "from", "to")}
            if a[0] == b[0]:
                parts.append({**rest, "x": a[0], "from": min(a[1], b[1]), "to": max(a[1], b[1])})
            else:
                parts.append({**rest, "y": a[1], "from": min(a[0], b[0]), "to": max(a[0], b[0])})
        st["partitions"] = parts
        st["floor_holes"] = [t.pt(c) for c in st.get("floor_holes", [])]
        for s in st.get("stairs", []):
            if s.get("width", 1) != 1:
                raise ValueError("buildgen lays single-width stairs; a wider flight is not turned")
            s["at"] = t.pt(s["at"])
            s["rise"] = t.side(s["rise"])
    for p in out.get("porches", []) or []:
        p["box"] = t.box(p["box"])
        if p.get("entry", {}).get("side"):
            p["entry"]["side"] = t.side(p["entry"]["side"])
        if p.get("entry", {}).get("at"):
            p["entry"]["at"] = t.pt(p["entry"]["at"])
    return out

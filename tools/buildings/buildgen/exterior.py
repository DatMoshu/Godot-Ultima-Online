"""Outside a building: chimney flues over its hearths, its sign and door dressing, gable windows, and its yard.

Works in the building frame after turning. The ground outside is z 0; the ground floor is at 7. A wall piece
in cell (x, y) stands on the cell's south (EW run) or east (NS run) edge, so the cells just outside a north or west
wall line are the wall cells themselves, and those outside a south or east wall are one further out.
"""
from .fence import fence

from . import parts
from .stock_walls import WINDOW

LAMP_POSTS = [0xB20, 0xB22]
POST = 0x12A          # a 20-high timber post (plaster set) a sign hangs from where no wall faces the street
BENCH_EW, BENCH_NS = 0xB2D, 0xB2C
OUT_PROPS = [0xE77, 0x154D, 0xE7F]
# street props a row further out, spec `front_props`: (art along an E-W front, art along a N-S front), each a list of
# pieces laid along the frontage (a trough is two cells)
FRONT_PROPS = {"hitch": ([0x14E8], [0x14E7]), "lamp": ([LAMP_POSTS[0]], [LAMP_POSTS[0]]), "keg": ([0x1AD7], [0x1AD7]),
               "barrel": ([0xE77], [0xE77]), "trough": ([0xB43, 0xB44], [0xB41, 0xB42]), "bench": ([BENCH_EW], [BENCH_NS]),
               "crate": ([0xE3C], [0xE3D]), "sack": ([0x1039], [0x1039])}
# spec `frontage: "cargo"` (a warehouse's default): goods under the front windows instead of flowers
CARGO = [0xE3C, 0xE3E, 0x9A9, 0x1039, 0xE77, 0xE3D, 0x9AA, 0x1E80]
TROUGH_EW, TROUGH_NS = (0xB41, 0xB42), (0xB43, 0xB44)


DIRT = [0x71, 0x72, 0x73, 0x74, 0x75, 0x76, 0x77, 0x78]
COBBLE = [0x3E9, 0x3EA, 0x3EB, 0x3EC]
APRONS = {"dirt": DIRT, "cobble": COBBLE}


class Exterior:
    def __init__(self, spec, desc, geo, statics, front, td):
        self.spec, self.desc, self.geo, self.td = spec, desc, geo, td
        self.front = front
        self.rows = []      # (x, y, z, item, kind)
        self.doors = []     # server items (gates)
        self.land = {}      # (x, y) -> land tile id
        self.notes = []
        self.flues = []
        self.sign_at = None
        self.by_cell = {}
        for x, y, z, item, kind in statics:
            self.by_cell.setdefault((x, y), []).append((z, item))
        self.fp = geo[0]["fp"]
        xs = [c[0] for c in self.fp]
        ys = [c[1] for c in self.fp]
        self.box = (min(xs), min(ys), max(xs), max(ys))
        self.taken = set()
        self.yard_at = None
        self.z0 = desc.get("floor_z", 7)
        self.raised = set()
        for p in desc.get("porches", []) or []:
            x0, y0, x1, y1 = p["box"]
            self.raised |= {(x, y) for x in range(x0, x1 + 1) for y in range(y0, y1 + 1)}

    def put(self, x, y, z, item, kind):
        self.rows.append((int(x), int(y), int(z), int(item), kind))

    def roof_top(self, c=None):
        cells = [c] if c else list(self.by_cell)
        zs = [z + int(self.td.item[i]["height"]) for cc in cells for z, i in self.by_cell.get(cc, [])
              if self.td.item[i]["roof"]]
        return max(zs) if zs else None

    # ------------------------------------------------------------------------------------------- chimneys
    def chimneys(self, hearths):
        """Flues stacked from the top of each fireplace until the stack stands over the ridge."""
        ridge = self.roof_top() or 0
        for h in hearths:
            spec = parts.HEARTHS[h["kind"]][h["side"]]
            need = ridge + 5                      # the probe: a flue stands at least 5 over the roof
            z = h["z"] + parts.HEARTH_HEIGHT
            n = 0
            while z < need and n < 8:
                for (item, dx, dy), c in zip(spec["flue"], h["cells"]):
                    self.put(c[0], c[1], z, item, "chimney")
                n += 1
                z += parts.FLUE_HEIGHT
            self.flues.append({"cells": [list(c) for c in h["cells"]], "top": z, "roof_top": ridge, "pieces": n})

    # ------------------------------------------------------------------------------------------- front
    def outside(self, along, side):
        """The cell just outside the front wall at position `along` (x for N/S fronts, y for E/W fronts)."""
        col = [c for c in self.fp if (c[0] if side in "NS" else c[1]) == along]
        x0, y0, x1, y1 = self.box
        if col:
            ys = [c[1] for c in col]
            xs = [c[0] for c in col]
            y0, y1, x0, x1 = min(ys), max(ys), min(xs), max(xs)
        return {"S": (along, y1 + 1), "N": (along, y0), "E": (x1 + 1, along), "W": (x0, along)}[side]

    def front_dressing(self):
        """Sign beside the door, lights either side of it, a bench, barrels, flowers under the front windows."""
        side = self.front["side"]
        doors = sorted(tuple(d) for d in self.front.get("doors", [self.front["door"]]))
        k = 0 if side in "NS" else 1
        lo, hi = doors[0][k], doors[-1][k]
        steps = set(range(lo - 1, hi + 2))
        self.taken |= {self.outside(a, side) for a in steps}
        # outward step for cells a row further out (N/W fronts: the wall cell is already outside)
        out = {"S": (0, 1), "N": (0, -1), "E": (1, 0), "W": (-1, 0)}[side]
        sg = self.spec.get("sign")
        if sg:
            kind = sg if isinstance(sg, str) else sg.get("kind")
            post = "wood" if isinstance(sg, str) else sg.get("post", "wood")
            ew_id, ns_id = parts.SIGNS[kind]
            ew_post, ns_post = parts.SIGN_POSTS[post]
            a = hi + 2
            c = self.outside(a, side)
            if side in "SE":
                item, bracket = (ew_id, ew_post) if side == "S" else (ns_id, ns_post)
                self.put(c[0], c[1], self.z0 - 7, bracket, "sign")
                self.put(c[0], c[1], self.z0 - 7, item, "sign")
                post_cell = None
            else:
                # no art hangs a sign off a north or west face: a timber post one cell out carries it instead
                item, bracket = (ew_id, ew_post) if side == "N" else (ns_id, ns_post)
                post_cell = (c[0] + out[0], c[1] + out[1])
                self.put(post_cell[0], post_cell[1], 0, POST, "sign")
                self.put(c[0], c[1], 0, bracket, "sign")
                self.put(c[0], c[1], 0, item, "sign")
                self.taken.add(post_cell)
            self.taken.add(c)
            self.sign_at = {"cell": list(c), "side": side, "item": item, "post": bracket,
                            "post_cell": list(post_cell) if post_cell else None, "door": list(doors[-1])}
        # lights: wall torches on south and east fronts, lamp posts one out on north and west fronts (none on an
        # open stall front: its posts carry no torches)
        for a in ((lo - 2, hi + 3) if not self.front.get("open") else ()):
            c = self.outside(a, side)
            if side in "SE":
                item, dz = parts.WALL_HUNG["torch"]["N" if side == "S" else "W"][0]
                self.put(c[0], c[1], self.z0 + dz, item, "dressing")
            else:
                p = (c[0] + out[0], c[1] + out[1])
                if p not in self.taken:
                    self.put(p[0], p[1], 0, LAMP_POSTS[0], "dressing")
                    self.taken.add(p)
        # a bench against the front wall, barrels at the corner, flowers under the windows
        bench = BENCH_EW if side in "NS" else BENCH_NS
        # barrels beside the steps on the side away from the sign, a bench past the sign: dressing by the door
        # (not on a portico: its floor is the colonnade's, kept clear)
        props = [] if self.raised else [(lo - 2, lo - 3), (hi + 3, hi + 4)]
        for i, a in enumerate(props[0] if props else ()):
            c = self.outside(a, side)
            if c not in self.taken and self.inside_front(a):
                self.put(c[0], c[1], self.gz(c), OUT_PROPS[i % len(OUT_PROPS)], "dressing")
                self.taken.add(c)
        for a in (props[1] if props else ()):
            c = self.outside(a, side)
            if c not in self.taken and self.inside_front(a):
                self.put(c[0], c[1], self.gz(c), bench, "dressing")
                self.taken.add(c)
        g = self.geo[0]
        for w in g["windows"]:
            a = w[k]
            on_front = (w[1] == self.box[3]) if side == "S" else (w[1] == self.box[1]) if side == "N" else \
                (w[0] == self.box[2]) if side == "E" else (w[0] == self.box[0])
            c = self.outside(a, side)
            if on_front and c not in self.taken:
                for j, d in enumerate((0, 1) if side in "NS" else (0, 1)):
                    pass
                under = CARGO if self.spec.get("frontage") == "cargo" else parts.FLOWERS
                self.put(c[0], c[1], self.gz(c) if under is CARGO else 0, under[a % len(under)], "dressing")
                self.taken.add(c)

    def street_props(self):
        """spec `front_props`: a row of street props one cell further out than the front dressing, spread evenly
        along the frontage and kept off the line from the door to the street (an inn's hitching posts and trough)."""
        names = self.spec.get("front_props") or []
        if not names:
            return
        side = self.front["side"]
        k = 0 if side in "NS" else 1
        doors = sorted(tuple(d) for d in self.front.get("doors", [self.front["door"]]))
        lo, hi = doors[0][k], doors[-1][k]
        out = {"S": (0, 1), "N": (0, -1), "E": (1, 0), "W": (-1, 0)}[side]
        x0, y0, x1, y1 = self.box
        a0, a1 = (x0, x1) if side in "NS" else (y0, y1)
        free = [a for a in range(a0 + 1, a1) if not lo - 1 <= a <= hi + 1]
        if not free:
            return
        step = max(2, len(free) // max(1, len(names)))
        slots = free[::step]
        for name, a in zip(names, slots):
            art = FRONT_PROPS[name][0 if side in "NS" else 1]
            cells = []
            for j, item in enumerate(art):
                c = self.outside(a + j, side)
                c = (c[0] + out[0], c[1] + out[1]) if k == 0 else (c[0] + out[0], c[1] + out[1])
                if a + j not in free or c in self.taken:
                    break
                cells.append((c, item))
            if len(cells) != len(art):
                continue
            for c, item in cells:
                self.put(c[0], c[1], 0, item, "dressing")
                self.taken.add(c)

    def gz(self, c):
        """Floor z of an outside cell: a porch stands at the ground floor's height, the street at 0."""
        return self.z0 if tuple(c) in self.raised else 0

    def colonnade(self, cells, kind="marble"):
        """Columns along a portico's open edges, from its paving up to the balcony over it."""
        item = parts.COLUMNS[kind]
        n = 0
        for c in cells:
            c = tuple(c)
            if any(self.td.item[i]["wall"] and self.z0 <= z < self.z0 + 19 for z, i in self.by_cell.get(c, [])):
                continue          # the kit's own corner post
            self.put(c[0], c[1], self.z0, item, "colonnade")
            self.taken.add(c)
            n += 1
        self.columns = n
        return n

    def inside_front(self, a):
        x0, y0, x1, y1 = self.box
        lo, hi = (x0, x1) if self.front["side"] in "NS" else (y0, y1)
        return lo + 1 <= a <= hi - 1

    # ------------------------------------------------------------------------------------------- gables
    def gable_windows(self, statics):
        """A window in each gable end the client shows (east or south), in the courses over the top storey, in
        place of the gable fill there — only when the roof ridge clears the full height of the window piece so it
        never pokes through the roof. Returns the fill pieces to drop."""
        drop = set()
        z0, step = self.desc.get("floor_z", 7), self.desc.get("storey_height", 20)
        for r in self.desc["rects"]:
            roof = r.get("roof") or {}
            if roof.get("style") != "gable" or r["storeys"] < 2:
                continue
            x0, y0, x1, y1 = r["box"]
            ridge = roof.get("ridge")
            if ridge not in ("x", "y"):
                ridge = "x" if (x1 - x0) >= (y1 - y0) else "y"
            if (y1 - y0 if ridge == "x" else x1 - x0) < 12:
                continue
            top = z0 + r["storeys"] * step
            cell = (x1, (y0 + y1) // 2) if ridge == "x" else ((x0 + x1) // 2, y1)
            item = next((WINDOW[i] for z, i in self.by_cell.get(cell, []) if z + 20 == top and i in WINDOW), None)
            if item is None:
                continue          # a wall with no window of its own in stock keeps a plain gable
            win_h = int(self.td.item[item]["height"])
            roof_zs = [z for z, i in self.by_cell.get(cell, []) if self.td.item[i]["roof"]]
            if not roof_zs or min(roof_zs) < top + win_h:
                continue          # a 20-tall window piece would poke above the pitched roof ridge
            for z, i in self.by_cell.get(cell, []):
                if top <= z < top + win_h and self.td.item[i]["wall"]:
                    drop.add((cell[0], cell[1], z, i))
            self.put(cell[0], cell[1], top, item, "gable")
        return drop

    # ------------------------------------------------------------------------------------------- yard
    def yard(self, y, t, walls):
        """A fenced yard from the layout's marks (south frame), turned by t: fence runs on wall-style lines with
        the house walls as their ends, a server gate, a vegetable patch on furrowed land, a woodpile, a barrel."""
        if not y:
            return
        lines = [[t.pt(p) for p in ln] for ln in y["fence"]]
        gate = tuple(t.pt(y["gate"]))
        cells = {(x, v) for a, b in lines for x in range(min(a[0], b[0]), max(a[0], b[0]) + 1)
                 for v in range(min(a[1], b[1]), max(a[1], b[1]) + 1)} - walls
        if lines:
            # the lines end in the house's own wall cells: the joint there is the wall, so no fence piece is laid in it
            res = fence(parts.FENCE_SETS.get(y.get("material", "wood"), y.get("material", "wood")), lines, [{"at": list(gate)}] if gate in cells else [])
            for x, yy, z, item in res["statics"]:
                if (x, yy) not in walls:
                    self.put(x, yy, z, item, "fence")
            self.doors += [{k: d[k] for k in ("type", "item", "facing", "x", "y", "z")} for d in res["doors"]]
        self.fence_cells = cells
        self.gate_at = gate
        x0, y0, x1, y1 = t.box(y["inside"])
        path = {tuple(t.pt(c)) for c in y["path"]}
        self.taken |= path | cells
        if y.get("ground") == "dirt":
            ix0, iy0, ix1, iy1 = t.box(y["inside"])
            for gx in range(min(ix0, ix1), max(ix0, ix1) + 1):
                for gy in range(min(iy0, iy1), max(iy0, iy1) + 1):
                    self.land[(gx, gy)] = DIRT[(gx * 5 + gy * 3) % len(DIRT)]
        garden = None
        if y.get("garden"):
            gx0, gy0, gx1, gy1 = garden = t.box(y["garden"])
            crops = list(parts.CROPS)
            k = 0
            for gx in range(gx0, gx1 + 1):
                for gy in range(gy0, gy1 + 1):
                    if (gx, gy) in self.taken or (gx - gx0) % 3 == 2:      # a path between every two beds
                        continue
                    self.land[(gx, gy)] = parts.FURROWS[k % len(parts.FURROWS)]
                    ids = parts.CROPS[crops[(gx // 3 + gy) % len(crops)]]
                    self.put(gx, gy, 0, ids[(gx * 7 + gy) % len(ids)], "garden")
                    self.taken.add((gx, gy))
                    k += 1
        for i, c in enumerate(y.get("woodpile", [])):
            c = tuple(t.pt(c))
            if c in self.taken:
                continue
            self.put(c[0], c[1], 0, parts.LOGS[i % len(parts.LOGS)], "yard")
            self.put(c[0], c[1], 3, parts.LOGS[(i + 2) % len(parts.LOGS)], "yard")
            self.taken.add(c)
        if y.get("barrel"):
            b = tuple(t.pt(y["barrel"]))
            if b not in self.taken:
                self.put(b[0], b[1], 0, 0x154D, "yard")
                self.taken.add(b)
        # freestanding props over the open yard, two cells apart, off the fence and the path
        free = [(x, yy) for x in range(x0 + 1, x1) for yy in range(y0 + 1, y1)
                if (x, yy) not in self.taken and (x, yy) not in path]
        import random
        rng = random.Random(len(free))
        rng.shuffle(free)
        used = []
        for name, k in y.get("props", []):
            for _ in range(k):
                # every part of the object, never one half of it
                frame = [(parts.FREE[name][len(used) % len(parts.FREE[name])], 0, 0, 0)] if name in parts.FREE \
                    else parts.GROUPS[name]["N"]
                for c in free:
                    at = [(c[0] + dx, c[1] + dy) for _, dx, dy, _ in frame]
                    if not all(a in free for a in at) or \
                            any(abs(a[0] - u[0]) <= 1 and abs(a[1] - u[1]) <= 1 for u in used for a in at):
                        continue
                    for (item, _, _, dz), a in zip(frame, at):
                        self.put(a[0], a[1], dz, item, "yard")
                    used += at
                    self.taken |= set(at)
                    free = [f for f in free if f not in at]
                    break
        gx0, gy0, gx1, gy1 = garden or (x0, y0, x0, y0)
        self.yard_at = {"fence": len(cells), "gate": list(gate), "garden": [gx0, gy0, gx1, gy1]}

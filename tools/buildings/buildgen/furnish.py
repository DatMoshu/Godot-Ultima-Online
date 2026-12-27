"""Room furnishing, done in the building's final frame (after turning), so every wall-backed piece stands against a
north or west wall and uses art drawn for it (see parts.py).

Geometry per storey comes from the turned description: walls (outer edge + partitions), doors, windows, stair
cells. Furniture never stands on a stair, within two cells of its foot, beside its flight, on a door cell or within
two cells inside a door; tall pieces (hearth, armoire, shelves, forge) never stand in front of a window or door.
"""
import random

from . import parts

TALL = {"armoire", "drawers", "forge", "hearth", "shelf", "bookcase", "kegs", "net", "oars", "hide", "screen", "stove", "vat"}


class Storey:
    def __init__(self, n, z, walls, doors, windows, blocked):
        self.n, self.z = n, z
        self.walls, self.doors, self.windows = walls, doors, windows
        self.blocked = set(blocked)   # stairs, arrivals, door and stair clearances
        self.used = set()             # floor cells holding furniture
        self.stairs = set()           # stair cells and stairwells (build.py)
        self.hung = set()             # cells whose wall holds hung decor

    def free(self, c):
        return c not in self.walls and c not in self.blocked and c not in self.used


class Room:
    def __init__(self, r, st):
        self.name, self.type, self.storey = r["name"], r["type"], st
        self.box = r["box"]
        x0, y0, x1, y1 = self.box
        self.cells = {(x, y) for x in range(x0, x1 + 1) for y in range(y0, y1 + 1)} - st.walls

    def wall_cells(self, side):
        """Cells along the room's north (side N) or west (side W) wall, in order, with a wall behind."""
        x0, y0, x1, y1 = self.box
        st = self.storey
        if side == "N":
            return [(x, y0) for x in range(x0, x1 + 1) if (x, y0 - 1) in st.walls and (x, y0) in self.cells]
        return [(x0, y) for y in range(y0, y1 + 1) if (x0 - 1, y) in st.walls and (x0, y) in self.cells]

    @staticmethod
    def behind(c, side):
        return (c[0], c[1] - 1) if side == "N" else (c[0] - 1, c[1])


class Furnisher:
    def __init__(self, storeys, seed):
        self.storeys = storeys
        self.rng = random.Random(seed)
        self.rows = []         # (x, y, z, item)
        self.placed = []       # (room, part, cells)
        self.avoid = {}        # group name -> cells it may not take (a forge: the ways upstairs its stack would block)
        self.hearths = []      # {room, side, cells, z}
        self.notes = []

    def put(self, x, y, z, item):
        if item:                      # 0: nothing, as in a room whose carpet leaves no place for a rug
            self.rows.append((int(x), int(y), int(z), int(item)))

    def pick(self, seq):
        return seq[self.rng.randrange(len(seq))]

    # ------------------------------------------------------------------------------------------- primitives
    def fits(self, room, cells, side=None, tall=False):
        st = room.storey
        if not all(c in room.cells and st.free(c) for c in cells):
            return False
        if side and tall:
            for c in cells:
                b = room.behind(c, side)
                if b in st.windows or b in st.doors or b not in st.walls:
                    return False
        return True

    def against(self, room, name, side, anchor, z=None):
        """Place group `name` against the room's `side` wall with its first cell at `anchor`."""
        pieces = parts.GROUPS[name][side]
        cells = [(anchor[0] + dx, anchor[1] + dy) for _, dx, dy, _ in pieces]
        wall_cells = [c for (_, dx, dy, _), c in zip(pieces, cells) if (dy if side == "N" else dx) == 0]
        if not self.fits(room, cells) or not self.fits(room, wall_cells, side, name in TALL):
            return None
        if name in self.avoid and set(cells) & self.avoid[name]:
            return None                                  # e.g. a forge's stack would rise into a way upstairs
        if any(room.behind(c, side) not in room.storey.walls for c in wall_cells):
            return None
        zz = room.storey.z if z is None else z
        for (item, dx, dy, dz), c in zip(pieces, cells):
            self.put(c[0], c[1], zz + dz, item)
        room.storey.used |= set(cells)
        self.placed.append((room.name, name, cells))
        return cells

    def stand_free(self, room, name):
        """Group `name` standing on the open floor (no wall behind) when every wall run is taken: a smithy whose
        door and forge fill its short walls still gets its anvil. Nearest the room's first piece (the forge)."""
        placed = [c for r_, _, cells in self.placed if r_ == room.name for c in cells]
        cands = sorted(room.cells, key=lambda c: min((abs(c[0] - p[0]) + abs(c[1] - p[1]) for p in placed), default=0))
        for c in cands:
            for side in ("N", "W"):
                pieces = parts.GROUPS[name][side]
                cells = [(c[0] + dx, c[1] + dy) for _, dx, dy, _ in pieces]
                if not self.fits(room, cells) or (name in self.avoid and set(cells) & self.avoid[name]):
                    continue
                for (item, dx, dy, dz), cc in zip(pieces, cells):
                    self.put(cc[0], cc[1], room.storey.z + dz, item)
                room.storey.used |= set(cells)
                self.placed.append((room.name, name, cells))
                return cells
        return None

    def first_against(self, room, name, sides=("N", "W"), order=None):
        if order == "ends":
            cands = [sc for s in sides for sc in _ends_first([(s, c) for c in room.wall_cells(s)])]
        else:
            cands = [(s, c) for s in sides for c in room.wall_cells(s)]
            self.rng.shuffle(cands)
        for s, c in cands:
            got = self.against(room, name, s, c)
            if got:
                return s, got
        return None

    def free_put(self, room, pieces, at, z=None):
        cells = [(at[0] + dx, at[1] + dy) for _, dx, dy, _ in pieces]
        if not all(c in room.cells and room.storey.free(c) for c in cells):
            return None
        zz = room.storey.z if z is None else z
        for (item, dx, dy, dz), c in zip(pieces, cells):
            self.put(c[0], c[1], zz + dz, item)
        room.storey.used |= set(cells)
        return cells

    def hang(self, room, kind, side=None, every=4, limit=None):
        """Hung decor (paintings, torches, sconces) on north or west wall cells with a plain wall behind,
        spaced apart, never over a tall piece."""
        st = room.storey
        n = 0
        tall_cells = {c for _, p, cells in self.placed if p in TALL for c in cells}
        for s in ([side] if side else ["N", "W"]):
            run = room.wall_cells(s)
            last = -99
            def plain(c):
                b = room.behind(c, s)
                return not (b in st.windows or b in st.doors or c in tall_cells or c in st.blocked) and \
                    not any(abs(c[0] - h[0]) + abs(c[1] - h[1]) < 2 for h in st.hung)

            for i, c in enumerate(run):
                if i - last < every or not plain(c):
                    continue
                item, dz = self.pick(parts.WALL_HUNG[kind][s])
                cells = [c]
                if item in parts.HUNG_PAIR:   # both halves or neither
                    other, dx, dy = parts.HUNG_PAIR[item]
                    cells.append((c[0] + dx, c[1] + dy))
                    if cells[1] not in run or not plain(cells[1]):
                        continue
                    self.put(*cells[1], st.z + dz, other)
                self.put(c[0], c[1], st.z + dz, item)
                st.hung |= set(cells)
                self.placed.append((room.name, kind, cells))
                last = i
                n += 1
                if limit and n >= limit:
                    return n
        return n

    # ------------------------------------------------------------------------------------------- hearth
    def hearth_at(self, room, side, cells, kind="stone"):
        """A two-cell fireplace at the cells the layout chose (a side wall at the back, away from the front door),
        a rug and a clear cell in front of it, logs beside it."""
        st = room.storey
        cells = sorted(tuple(c) for c in cells)
        spec = parts.HEARTHS[kind][side]
        for (item, dx, dy), c in zip(spec["fire"], cells):
            self.put(c[0], c[1], st.z, item)
        st.used |= set(cells)
        front = [(c[0], c[1] + 1) if side == "N" else (c[0] + 1, c[1]) for c in cells]
        for f in front:
            if f in room.cells:
                self.put(f[0], f[1], st.z, parts.RUGS[0])
        st.blocked |= set(front) | {(f[0] + (f[0] - c[0]), f[1] + (f[1] - c[1])) for f, c in zip(front, cells)}
        h = {"room": room.name, "side": side, "cells": cells, "z": st.z, "kind": kind}
        self.hearths.append(h)
        self.placed.append((room.name, "hearth", cells))
        for c in room.wall_cells(side):
            if min(abs(c[0] - h_[0]) + abs(c[1] - h_[1]) for h_ in cells) == 1 and self.against(room, "logs", side, c):
                break
        return h

    # ------------------------------------------------------------------------------------------- bar
    def bar(self, room, corners=("NW", "NE", "SW", "SE"), bw=4, bd=2):
        """An L counter in a corner: the barkeep's corner behind it with shelves and kegs on its wall, a flap by
        the wall, stools on the guest sides only. Counter fronts face the guests (stock bars #726, #931)."""
        x0, y0, x1, y1 = room.box
        st = room.storey
        order = list(corners) + [c for c in ("NW", "NE", "SW", "SE") if c not in corners]
        for corner in order:
            west, north = corner[1] == "W", corner[0] == "N"
            xs = list(range(x0, x0 + bw)) if west else list(range(x1 - bw + 1, x1 + 1))
            ys = list(range(y0, y0 + bd)) if north else list(range(y1 - bd + 1, y1 + 1))
            cx = x0 + bw if west else x1 - bw              # the counter column
            ry = y0 + bd if north else y1 - bd             # the counter row
            inside = [(x, y) for x in xs for y in ys]
            col = [(cx, y) for y in ys]
            wall_x = x0 if west else x1
            row = [(x, ry) for x in xs if x != wall_x]
            corner_cell = (cx, ry)
            flap = (wall_x, ry)
            col_face, row_face = ("E" if west else "W"), ("S" if north else "N")
            sx = cx + (1 if west else -1)
            sy = ry + (1 if north else -1)
            stools = [(sx, y) for y in ys] + [(x, sy) for x in xs if x != wall_x]
            counter = col + row + [corner_cell]
            ring = [(sx, ry), (cx, sy), (sx, sy)]
            need = inside + counter + [flap] + stools + ring
            if not all(c in room.cells and st.free(c) for c in need):
                continue
            for c in col:
                self.put(c[0], c[1], st.z, parts.COUNTER[col_face][0])
            for c in row + [corner_cell]:
                self.put(c[0], c[1], st.z, parts.COUNTER[row_face][0])
            for c in counter:
                if self.rng.random() < 0.6:
                    self.put(c[0], c[1], st.z + 6, self.pick(parts.BAR_GOODS))
            for c in stools[::2]:
                self.put(c[0], c[1], st.z, parts.STOOL)
            st.used |= set(counter) | set(stools[::2])
            st.blocked |= {flap} | set(stools) | set(ring)
            back_side = "N" if north else ("W" if west else None)
            if back_side:
                back = [c for c in inside if (c[1] == y0 if back_side == "N" else c[0] == x0)]
                kinds = ["shelf", "kegs", "shelf", "barrels"]
                k = 0
                for c in back:
                    if c not in st.used and self.against(room, kinds[k % len(kinds)], back_side, c):
                        k += 1
            st.blocked |= set(inside)
            self.placed.append((room.name, "bar", counter))
            return corner
        self.notes.append(f"{room.name}: no corner for a bar")
        return None

    # ------------------------------------------------------------------------------------------- tables
    def tables(self, room, kinds=("ns", "ew", "small"), limit=None):
        """A mix of long tables with benches (both ways) and small tables with four chairs over the open floor,
        an aisle round each; tabletops dressed from a varied list."""
        st = room.storey
        x0, y0, x1, y1 = room.box
        groups = {"ns": parts.TABLE_NS, "ew": parts.TABLE_EW, "small": parts.TABLE_SMALL, "low": parts.TABLE_LOW, "round": parts.TABLE_ROUND}
        n = 0
        if "long" in kinds:                                      # one board down the hall, then small tables where there is room left
            n += self.long_table(room)
            kinds = [k for k in kinds if k != "long"]
        for y in range(y0 + 1, y1 - 1):
            for x in range(x0 + 1, x1 - 1):
                if limit is not None and n >= limit:
                    return n
                box = [(x + i, y + j) for i in range(3) for j in range(3)]
                if not all(c in room.cells and st.free(c) for c in box):
                    continue
                ring = {(cx + i, cy + j) for cx, cy in box for i in (-1, 0, 1) for j in (-1, 0, 1)} - set(box)
                if any(c in st.used for c in ring):
                    continue
                kind = self.pick(list(kinds))
                g = groups[kind]
                cells = self.free_put(room, g, (x, y))
                st.used |= set(box)
                for tx, ty in parts.TABLE_CELLS[kind]:
                    if self.rng.random() < 0.75:
                        self.put(x + tx, y + ty, st.z + parts.TABLE_LIFT.get(kind, 4), self.pick(parts.TABLE_TOPS))
                st.blocked |= {c for c in ring if c in room.cells}
                self.placed.append((room.name, "tables", cells))
                n += 1
        return n

    def long_table(self, room):
        """The longest table with benches that the open floor takes, five to eleven tiles, along the room -> 1, or 0 where not even five fit."""
        st, (x0, y0, x1, y1) = room.storey, room.box
        for n in range(11, 4, -1):
            for along in (("x", "y") if x1 - x0 >= y1 - y0 else ("y", "x")):
                w, h = (n, 3) if along == "x" else (3, n)
                spots = [(x, y) for x in range(x0 + 1, x1 - w + 1) for y in range(y0 + 1, y1 - h + 1)]
                for x, y in sorted(spots, key=lambda c: abs(2 * c[0] + w - x0 - x1) + abs(2 * c[1] + h - y0 - y1)):
                    box = {(x + i, y + j) for i in range(w) for j in range(h)}
                    ring = {(a + i, b + j) for a, b in box for i in (-1, 0, 1) for j in (-1, 0, 1)} - box
                    if not all(c in room.cells and st.free(c) for c in box) or any(c in st.used for c in ring):
                        continue
                    ids = ((0xB7F, 0xB80, 0xB7E), (0xB2D,) * 3) if along == "x" else ((0xB76, 0xB7A, 0xB75), (0xB60, 0xB61, 0xB5F))
                    at = (lambda i, j: (x + i, y + j)) if along == "x" else (lambda i, j: (x + j, y + i))
                    for i in range(n):
                        part = 0 if i == 0 else 2 if i == n - 1 else 1
                        self.put(*at(i, 1), st.z, ids[0][part])
                        for j in (0, 2):
                            self.put(*at(i, j), st.z, ids[1][part])
                        if self.rng.random() < .7:
                            self.put(*at(i, 1), st.z + 4, self.pick(parts.TABLE_TOPS))
                    st.used |= box
                    st.blocked |= {c for c in ring if c in room.cells}
                    self.placed.append((room.name, "tables", sorted(box)))
                    return 1
        return 0

    def corners(self, room, items, k=2):
        st = room.storey
        x0, y0, x1, y1 = room.box
        n = 0
        for c in ((x1, y0), (x0, y1), (x1, y1), (x0, y0)):
            if n >= k:
                break
            if c in room.cells and st.free(c):
                self.put(c[0], c[1], st.z, self.pick(items))
                st.used.add(c)
                n += 1

    # ------------------------------------------------------------------------------------------- rooms
    def bedroom(self, room, fancy=False):
        bed = "canopy_bed" if fancy else "bed"
        got = None
        for side in sorted(("N", "W"), key=lambda s: -len(room.wall_cells(s))):
            for c in _ends_first(room.wall_cells(side)):
                if self.against(room, bed, side, c) or (fancy and self.against(room, "bed", side, c)):
                    got = (side, c)
                    break
            if got:
                break
        if not got:
            self.notes.append(f"{room.name}: no wall for a bed")
            return
        side, c = got
        foot = (c[0], c[1] + 2) if side == "N" else (c[0] + 2, c[1])
        if self.free_put(room, [(self.pick([0xE43, 0xE42]), 0, 0, 0)], foot):
            self.placed.append((room.name, "chest", [foot]))
        heads = [(c[0] + 1, c[1]), (c[0] - 1, c[1])] if side == "N" else [(c[0], c[1] + 1), (c[0], c[1] - 1)]
        for cell in heads:
            if self.against(room, "nightstand", side, cell):
                break
        other = "W" if side == "N" else "N"
        for name in self.rng.sample(["drawers", "armoire", "washstand", "shelf"], 2):
            self.first_against(room, name, (other, side))
        free = [c for c in sorted(room.cells) if room.storey.free(c)]
        if free:
            mid = free[len(free) // 2]
            self.put(mid[0], mid[1], room.storey.z, self.pick(parts.RUGS))
        self.hang(room, "painting", every=5, limit=1)
        self.hang(room, "sconce", every=6, limit=1)

    def common(self, room, hearth=None, corners=("NW", "NE", "SW", "SE"), kind="stone"):
        if hearth:
            self.hearth_at(room, hearth["side"], hearth["cells"], kind)
        self.bar(room, corners)
        self.tables(room)
        self.corners(room, [0xE77, 0x154D, 0xB26], 2)
        self.hang(room, "torch", every=4)
        self.hang(room, "sconce", every=6, limit=3)
        self.hang(room, "painting", every=6, limit=3)

    def kitchen(self, room):
        """A family kitchen round the hearth: a table with chairs, a dresser of shelves, barrels, a cauldron."""
        self.tables(room, kinds=("small", "ns"))
        for name in ("shelf", "shelf", "water_barrel", "barrels", "drawers"):
            self.first_against(room, name)
        for h in self.hearths:
            if h["room"] == room.name:
                c = h["cells"][-1]
                side = h["side"]
                near = (c[0] + 1, c[1] + 1) if side == "N" else (c[0] + 1, c[1] + 1)
                if self.free_put(room, [(0x974, 0, 0, 0)], near):
                    self.placed.append((room.name, "cauldron", [near]))
        self.corners(room, [0xE77, 0xE7F], 1)
        self.hang(room, "torch", every=5, limit=2)
        self.hang(room, "painting", every=6, limit=1)

    def store(self, room):
        for name in ("crates", "barrels", "shelf", "crates", "kegs"):
            self.first_against(room, name)
        self.corners(room, [0xE77, 0xE7F, 0xE3D, 0xE3C], 2)

    def counter_line(self, room, cells, guest_side, goods=None):
        """A straight counter (tellers, a shop) on the given cells, its fronts toward the guests: front art exists
        for guests to the south or east; north or west guests see the plain backs, as stock counters do."""
        st = room.storey
        item = parts.COUNTER[guest_side][0]
        done = []
        for c in map(tuple, cells):
            if c in room.cells and st.free(c):
                self.put(c[0], c[1], st.z, item)
                if goods:                                   # a market stall: its wares heaped along the counter
                    a_ = self.pick(goods)
                    self.put(c[0], c[1], st.z + 6, a_)
                    b_ = self.pick([g for g in goods if g != a_] or goods)
                    self.put(c[0], c[1], st.z + 7, b_)
                elif self.rng.random() < 0.3:
                    self.put(c[0], c[1], st.z + 6, self.pick([0x1851, 0xEEF, 0xFBF, 0x14F0]))
                done.append(c)
        st.used |= set(done)
        out = {"S": (0, 1), "N": (0, -1), "E": (1, 0), "W": (-1, 0)}[guest_side]
        st.blocked |= {(c[0] + out[0], c[1] + out[1]) for c in done} | {(c[0] - out[0], c[1] - out[1]) for c in done}
        self.placed.append((room.name, "counter", done))
        return done

    def strongroom(self, room):
        for name in ("strongbox", "strongbox", "strongbox", "strongbox", "chest"):
            self.first_against(room, name, order="ends")
        free = [c for c in sorted(room.cells) if room.storey.free(c)]
        for c in free[1::3][:6]:
            self.put(c[0], c[1], room.storey.z, self.pick(parts.GOLD))
        self.hang(room, "torch", every=4, limit=1)

    def office(self, room):
        """An office in one of three arrangements (master's study, clerks' room, map and records room), so a
        floor of offices is not one room repeated."""
        kind = self.rng.choice(["study", "clerks", "records"])
        if kind == "study":
            for name in ("desk", "bookcase", "bookcase", "armoire"):
                self.first_against(room, name)
            self.tables(room, kinds=("small",))
        elif kind == "clerks":
            for name in ("desk", "desk", "desk", "shelf", "chest"):
                self.first_against(room, name)
        else:
            for name in ("desk", "bookcase", "bookcase", "bookcase", "crates"):   # the desk first: a small room
                                                                          # filled with cases had none
                self.first_against(room, name)
            self.tables(room, kinds=("ns",))
        free = [c for c in sorted(room.cells) if room.storey.free(c)]
        if free:
            mid = free[len(free) // 2]
            self.put(mid[0], mid[1], room.storey.z, self.pick(parts.RUGS))
        self.corners(room, [0xB26], 1)
        self.hang(room, "sconce", every=6, limit=2)
        self.hang(room, "painting", every=5, limit=2)

    def bank_hall(self, room, counter=None):
        if counter:
            self.counter_line(room, counter["cells"], counter["guest_side"])
        self.corners(room, [0xB26], 2)
        self.hang(room, "torch", every=6)
        self.hang(room, "sconce", every=5, limit=4)
        self.hang(room, "painting", every=7, limit=2)
        for name in ("bookcase", "chest"):
            self.first_against(room, name)
        # the public floor: statues and a pedestal stand in it, so it is not a bare slab before the counter
        self.free_items(room, "statue", 2)
        self.free_items(room, "pedestal", 1)

    def free_items(self, room, kind, k):
        """k freestanding pieces of `kind` spread over the room's open floor, a clear cell round each."""
        st = room.storey
        cells = [c for c in sorted(room.cells) if st.free(c)
                 and all(((c[0] + i, c[1] + j) in room.cells and st.free((c[0] + i, c[1] + j)))
                         for i in (-1, 0, 1) for j in (-1, 0, 1))]
        self.rng.shuffle(cells)
        n = 0
        for c in cells:
            if n >= k:
                break
            if any(abs(c[0] - u[0]) <= 1 and abs(c[1] - u[1]) <= 1 for u in st.used):
                continue
            self.put(c[0], c[1], st.z, self.pick(parts.FREE[kind]))
            st.used.add(c)
            self.placed.append((room.name, kind, [c]))
            n += 1
        return n

    def bed_row(self, room, k):
        """Up to k beds in a row along the room's longer north or west wall, a free cell between each two (a ward,
        a dormitory): every bed keeps its side open to the room."""
        side = max(("N", "W"), key=lambda s_: len(room.wall_cells(s_)))
        n = 0
        last = None
        for c in room.wall_cells(side):
            if n >= k:
                break
            if last is not None and abs(c[0] - last[0]) + abs(c[1] - last[1]) < 2:
                continue
            if self.against(room, "bed", side, c):
                last = c
                n += 1
        return n

    def pews(self, room):
        """A chapel nave: an altar with candles before the north wall, or before the south one where the front door is in the
        north; rows of benches facing it with an aisle down the middle."""
        st = room.storey
        x0, y0, x1, y1 = room.box
        mid = (x0 + x1) // 2
        north = (mid, y0 + 1) in room.cells and st.free((mid, y0 + 1))
        wall, into = (y0, 1) if north else (y1, -1)
        for c, item in (((mid, wall + into), 0x1223), ((mid - 1, wall + into), 0xB26), ((mid + 1, wall + into), 0xB26)):
            if c in room.cells and st.free(c):
                self.put(c[0], c[1], st.z, item)
                st.used.add(c)
        self.placed.append((room.name, "altar", [(mid, wall + into)]))
        st.blocked |= {(x, wall + 2 * into) for x in range(x0, x1 + 1)} | {(x, wall) for x in range(mid - 1, mid + 2)}
        n = 0
        for y in range(wall + 4 * into, y1 if north else y0, 2 * into):
            for x in range(x0 + 1, x1):
                if abs(x - mid) <= 1:
                    continue                                   # the aisle
                c = (x, y)
                if c in room.cells and st.free(c):
                    self.put(x, y, st.z, 0xB2D)
                    st.used.add(c)
                    n += 1
        self.placed.append((room.name, "pews", [[n, 0]]))

    def horse_stalls(self, room):
        """Horse stalls along one long wall of the room, the one with the most room for them (the street side,
        with its open bays, loses): 3 cells wide and 2 deep, a low fence between stalls, a water trough against
        the wall and hay on the floor of each; the aisle before them stays clear."""
        best = None
        for side in ("N", "W", "S", "E"):
            plan = self._stall_plan(room, side)
            if best is None or len(plan[1]) > len(best[1]):
                best = plan
        side, stalls = best
        st = room.storey
        along_x = side in "NS"
        fence = parts.FENCES["wood"]["NS" if along_x else "EW"]
        trough = parts.GROUPS["trough"]["N" if along_x else "W"]
        for cells, back, div in stalls:
            tx, ty = back
            for item, dx, dy, dz in trough:
                self.put(tx + dx, ty + dy, st.z + dz, item)
            hc = cells[-1]
            self.put(hc[0], hc[1], st.z, 0xF36)
            for c in div:
                self.put(c[0], c[1], st.z, fence)
                st.used.add(c)
            st.used |= {(tx + dx, ty + dy) for _, dx, dy, _ in trough}
            st.blocked |= set(cells)
            self.placed.append((room.name, "stall", cells))
        return len(stalls)

    def _stall_plan(self, room, side):
        st = room.storey
        x0, y0, x1, y1 = room.box
        along_x = side in "NS"
        lo, hi = (x0, x1) if along_x else (y0, y1)
        wall_row = {"N": y0, "S": y1, "W": x0, "E": x1}[side]
        step_in = 1 if side in "NW" else -1

        def cell(a, j):
            r = wall_row + step_in * j
            return (a, r) if along_x else (r, a)
        out, a, used = [], lo, set()
        while a + 2 <= hi:
            cells = [cell(a + i, j) for i in range(3) for j in range(2)]
            div = [cell(a + 3, j) for j in range(2)] if a + 3 <= hi else []
            # the trough goes against the wall cells of the stall: its two pieces run along the wall
            back = cell(a, 0) if along_x else cell(a, 0)
            ok = all(c in room.cells and st.free(c) and c not in used for c in cells) and \
                all(c in room.cells and st.free(c) for c in div)
            if ok:
                out.append((cells, back, div))
                used |= set(cells) | set(div)
                a += 4
            else:
                a += 1
        return side, out

    def market_stalls(self, room):
        """Market stalls: short counters in rows across the hall, goods on them, aisles between."""
        st = room.storey
        x0, y0, x1, y1 = room.box
        kinds = sorted(parts.STALL_GOODS)
        self.rng.shuffle(kinds)
        n = 0
        for y in range(y0 + 2, y1 - 1, 4):
            for x in range(x0 + 2, x1 - 2, 5):
                cells = [(x + i, y) for i in range(3)]
                if all(c in room.cells and st.free(c) for c in cells):
                    goods = parts.STALL_GOODS[kinds[n % len(kinds)]]   # each counter one stall's wares
                    for c in cells:
                        self.put(c[0], c[1], st.z, parts.COUNTER["S"][0])
                        a_ = self.pick(goods)
                        self.put(c[0], c[1], st.z + 6, a_)
                        self.put(c[0], c[1], st.z + 7, self.pick([g for g in goods if g != a_] or goods))
                    st.used |= set(cells)
                    st.blocked |= {(c[0], c[1] + 1) for c in cells} | {(c[0], c[1] - 1) for c in cells}
                    self.placed.append((room.name, "stall", cells))
                    n += 1
        return n

    def recipe(self, room, r):
        """A room from a recipe: wall groups, tables, freestanding pieces, beds, hung decor, corner lights."""
        if r.get("beds"):
            self.bed_row(room, r["beds"])
        if r.get("pews"):
            self.pews(room)
        if r.get("stalls"):
            self.market_stalls(room)
        if r.get("horse_stalls"):
            self.horse_stalls(room)
        for name in r.get("against", []):
            # "forge@N": a group whose art only runs east-west goes on a north wall, else on any wall
            name, _, only = name.partition("@")
            if not (only and self.first_against(room, name, (only,))):
                if not self.first_against(room, name) and name in STAND_FREE:
                    self.stand_free(room, name)
        if r.get("tables"):
            self.tables(room, kinds=tuple(r["tables"]), limit=r.get("max_tables"))
        for kind, k in r.get("free", []):
            self.free_items(room, kind, k)
        if r.get("rug"):
            free = [c for c in sorted(room.cells) if room.storey.free(c)]
            if free:
                self.put(*free[len(free) // 2], room.storey.z, self.pick(parts.RUGS))
        for kind, every, limit in r.get("hang", [("torch", 6, None)]):
            self.hang(room, kind, every=every, limit=limit)
        if r.get("corners"):
            self.corners(room, r["corners"], r.get("n_corners", 2))

    def furnish(self, room):
        t = room.type
        if t in ("bedroom", "master_bedroom"):
            self.bedroom(room, fancy=t == "master_bedroom")
        elif t in ("kitchen", "scullery"):
            self.kitchen(room)
        elif t == "store":
            self.store(room)
        elif t == "strongroom":
            self.strongroom(room)
        elif t == "office":
            self.office(room)
        elif t in RECIPES:
            self.recipe(room, RECIPES[t])
        elif t == "hall":
            self.hang(room, "sconce", every=5)
        else:
            self.notes.append(f"{room.name}: no furnishing rule for type '{t}'")


def _ends_first(run):
    """A wall run's cells from both ends inward (beds and chests sit in corners first)."""
    out = []
    i, j = 0, len(run) - 1
    while i <= j:
        out.append(run[i])
        if j != i:
            out.append(run[j])
        i, j = i + 1, j - 1
    return out


STAND_FREE = {"anvil"}   # groups that may stand on the open floor when no wall run is left (stand_free)

# room recipes for civic and guild buildings (types named in programs.civic configs)
RECIPES = {
    "guild_hall": {"against": ["bookcase", "chest", "armoire", "barrels", "chest"], "tables": ["ns", "ew"], "max_tables": 2,
                   "free": [("brazier", 2), ("statue", 2), ("dummy", 1)],
                   "hang": [("banner", 4, 4), ("weapons", 3, None), ("torch", 5, None)]},
    "armoury": {"against": ["armoire", "chest", "crates", "barrels"], "free": [("anvil_free", 1)],
                "hang": [("weapons", 3, None), ("torch", 6, 2)]},
    "dormitory": {"beds": 4, "against": ["chest", "chest"], "hang": [("torch", 6, 2)]},
    "library": {"against": ["bookcase"] * 6 + ["desk"], "tables": ["small"], "max_tables": 2, "free": [("globe", 1)],
                "hang": [("sconce", 5, None)], "corners": [0xB26]},
    "lab": {"against": ["alchemy", "alchemy", "shelf", "bookcase", "chest"], "free": [("crystal", 1), ("pedestal", 1)],
            "hang": [("torch", 5, None)]},
    "ward": {"beds": 5, "against": ["washstand", "shelf", "chest"], "hang": [("torch", 6, None)]},
    "stage_hall": {"tables": ["ew", "small"], "max_tables": 3, "free": [("harp", 1), ("music", 2), ("brazier", 2)],
                   "hang": [("banner", 4, 4), ("torch", 6, None)], "corners": [0xB26]},
    "exchange": {"against": ["bookcase", "chest", "strongbox"], "tables": ["small"], "max_tables": 2,
                 "hang": [("board", 6, 2), ("torch", 6, None)], "corners": [0xB26]},
    "workshop": {"against": ["crates", "barrels", "shelf", "chest"], "tables": ["ns"], "max_tables": 1, "hang": [("torch", 6, 2)]},
    "smithy": {"against": ["forge@N", "anvil", "trough", "ore", "crates", "barrels"], "free": [("anvil_free", 1)],
               "hang": [("weapons", 4, 2)]},
    "smith_shop": {"against": ["armoire", "chest", "crates"], "hang": [("weapons", 2, None), ("torch", 6, 2)]},
    "cellar": {"against": ["barrels", "crates", "kegs", "crates", "chest"], "free": [("pickpocket", 2)],
               "hang": [("torch", 5, 2)]},
    "lodge": {"against": ["chest", "barrels", "logs"], "tables": ["ns"], "max_tables": 2, "free": [("brazier", 1)],
              "hang": [("weapons", 4, 3), ("torch", 6, None)]},
    "warehouse": {"against": ["crates", "barrels", "crates", "kegs", "crates", "barrels", "crates", "barrels"],
                  "free": [("crate", 8), ("barrel", 6), ("sack", 3)], "hang": [("torch", 7, None)]},
    "stores": {"against": ["crates", "barrels", "shelf", "crates", "kegs", "barrels", "crates", "shelf", "crates", "barrels"],
               "free": [("sack", 2), ("crate", 1)], "hang": [("torch", 7, None)]},
    "chartroom": {"against": ["bookcase", "bookcase", "desk", "chest"], "tables": ["ns"], "free": [("globe", 1)],
                  "hang": [("sconce", 5, None)]},
    "nave": {"pews": True, "free": [("statue", 1)], "hang": [("banner", 5, 2), ("sconce", 4, None)]},
    "vestry": {"against": ["armoire", "chest", "bookcase", "shelf"], "hang": [("sconce", 5, None)], "corners": [0xB26]},
    # upper rooms by house kind (upper_rooms.json)
    "sacristy": {"against": ["armoire", "armoire", "shelf", "chest", "armoire"], "hang": [("banner", 5, 1), ("sconce", 4, 3)],
                 "corners": [0xB26], "n_corners": 4},
    "scriptorium": {"against": ["desk", "bookcase", "desk", "desk", "bookcase", "desk"], "hang": [("sconce", 4, 3)], "corners": [0xB26], "rug": True},
    "priest_room": {"beds": 1, "against": ["desk", "bookcase", "chest"], "hang": [("sconce", 5, 2)], "corners": [0xB26], "n_corners": 1, "rug": True},
    "guest_room": {"beds": 1, "against": ["washstand", "chest"], "tables": ["small"], "max_tables": 1,
                   "hang": [("painting", 5, 1), ("sconce", 6, 1)], "rug": True},
    "guest_twin": {"beds": 2, "against": ["armoire", "chest", "washstand"], "hang": [("painting", 5, 1), ("sconce", 6, 1)], "rug": True},
    "children_room": {"beds": 2, "against": ["drawers", "chest", "shelf"], "hang": [("painting", 4, 2), ("sconce", 6, 1)], "rug": True},
    "linen_room": {"against": ["armoire", "shelf", "armoire", "shelf", "chest", "washstand"], "free": [("dress_form", 1)], "hang": [("sconce", 6, 1)]},
    "sewing_room": {"against": ["loom", "chest", "shelf"], "free": [("spinning", 1), ("dress_form", 1)], "hang": [("sconce", 5, 2)], "rug": True},
    "study": {"against": ["desk", "bookcase", "bookcase", "armoire"], "free": [("globe", 1)], "hang": [("painting", 5, 1), ("sconce", 5, 2)], "rug": True},
    "drawing_office": {"against": ["desk", "desk", "shelf", "chest"], "tables": ["ns"], "max_tables": 1, "free": [("gears", 2)], "hang": [("sconce", 5, 2)]},
    "counting_room": {"against": ["desk", "strongbox", "desk", "shelf"], "tables": ["small"], "max_tables": 1, "hang": [("sconce", 5, 2)], "rug": True},
    "meeting_room": {"against": ["bookcase", "armoire"], "tables": ["ew", "ns"], "max_tables": 2, "hang": [("painting", 4, 2), ("sconce", 5, None)],
                     "corners": [0xB26]},
    "dining_room": {"against": ["shelf", "drawers", "armoire"], "tables": ["ew", "ns"], "max_tables": 1, "hang": [("painting", 5, 2), ("sconce", 5, 2)]},
    "mess": {"against": ["kegs", "shelf", "water_barrel"], "tables": ["ew", "ns"], "max_tables": 3, "hang": [("shield", 4, 2), ("torch", 6, 2)]},
    "practice_room": {"against": ["armor_stand", "chest", "armor_stand"], "free": [("dummy", 3)], "hang": [("weapons", 3, 3), ("torch", 6, 2)]},
    "music_room": {"against": ["bookcase", "chest"], "tables": ["small"], "max_tables": 1, "free": [("harp", 1), ("music", 2)],
                   "hang": [("painting", 5, 1), ("sconce", 5, 2)], "rug": True},
    "herb_room": {"against": ["shelf", "alchemy", "shelf", "chest", "shelf"], "hang": [("sconce", 5, 2)]},
    "sail_loft": {"against": ["crates", "shelf", "chest"], "tables": ["ns"], "max_tables": 1, "free": [("rope", 3), ("sack", 1)], "hang": [("torch", 6, 2)]},
    "observatory": {"against": ["bookcase", "desk"], "free": [("globe", 1), ("crystal", 1), ("pedestal", 1)], "hang": [("sconce", 4, None)], "rug": True},
    "lookout": {"against": ["desk", "chest"], "free": [("globe", 1), ("rope", 1)], "hang": [("sconce", 5, 2)]},
    "stable": {"horse_stalls": True, "free": [("hay", 2), ("barrel", 1)], "hang": [("torch", 6, None)]},
    "market": {"stalls": True, "free": [("barrel", 2), ("crate", 2)], "hang": [("board", 8, 1), ("torch", 6, None)]},
    "shop": {"against": ["display", "display", "shelf", "display", "crates", "chest"], "free": [("barrel", 1)],
             "hang": [("torch", 6, 2)]},
    "parlour": {"against": ["bookcase", "armoire", "chest", "shelf"], "tables": ["small", "ns"],
                "hang": [("painting", 5, 2), ("sconce", 5, 2)]},
    "clock_room": {"against": ["clock", "clock", "desk", "chest", "clock"], "free": [("clock_parts", 4), ("bell", 1)],
                   "hang": [("sconce", 5, None)]},
    "stall": {"against": ["crates", "barrels", "shelf", "crates"], "free": [], "hang": []},
    # a market stall's back by its wares (programs.stall names the room type stall_<goods>)
    "stall_produce": {"against": ["crates", "barrels", "crates"], "free": [("sack", 1)], "hang": []},
    "stall_cloth": {"against": ["loom", "shelf"], "free": [("dress_form", 1)], "hang": []},
    "stall_fish": {"against": ["barrels", "water_barrel", "crates"], "free": [], "hang": []},
    "stall_bread": {"against": ["shelf", "crates", "barrels"], "free": [("flour", 1)], "hang": []},
    "stall_pottery": {"against": ["shelf", "crates", "shelf"], "free": [], "hang": []},
    "landing": {"hang": [("sconce", 5, None), ("painting", 4, 2)]},
    "bakeshop": {"against": ["display", "shelf", "display", "barrels"], "free": [("flour", 2)], "hang": [("torch", 6, 2)]},
    "bakery": {"against": ["shelf", "water_barrel", "barrels", "shelf"], "tables": ["small"],
               "free": [("flour", 3)], "hang": [("torch", 6, 1)]},
    "tailor_shop": {"against": ["display", "shelf", "armoire", "display"], "free": [("dress_form", 2)],
                    "hang": [("torch", 6, 2)]},
    "tailor_work": {"against": ["loom", "loom", "shelf", "chest"], "free": [("spinning", 2), ("dress_form", 1)],
                    "hang": [("sconce", 6, 1)]},
    "alchemist_shop": {"against": ["display", "shelf", "alchemy", "display"], "free": [("crystal", 1)],
                       "hang": [("sconce", 6, 2)]},
    "tinker_work": {"against": ["shelf", "chest", "crates", "shelf"], "tables": ["small"], "max_tables": 1,
                    "free": [("gears", 4), ("clock_parts", 2)], "hang": [("sconce", 6, 1)]},
    "bowyer_work": {"against": ["shelf", "chest", "barrels"], "tables": ["ns"], "max_tables": 1,
                    "free": [("shafts", 4)], "hang": [("weapons", 3, 2), ("torch", 6, 1)]},
    "butchery": {"against": ["carcass", "carcass", "barrels", "water_barrel", "shelf"], "tables": ["ns"], "max_tables": 1, "hang": [("torch", 6, 1)]},
    "jeweler_work": {"against": ["desk", "strongbox", "chest", "shelf"], "free": [("gems", 3)],
                     "hang": [("sconce", 5, 2)]},
    "mage_shop": {"against": ["bookcase", "display", "bookcase", "shelf"], "free": [("crystal", 1), ("spellbook", 2), ("globe", 1)],
                  "hang": [("sconce", 5, 2)]},
    "armourer_shop": {"against": ["armor_stand", "display", "armor_stand", "armoire", "display"],
                      "hang": [("shield", 3, 3), ("weapons", 4, 2), ("torch", 6, 1)]},
    "taproom": {"against": ["kegs", "barrels", "shelf", "kegs", "barrels"], "tables": ["ns", "ew", "small"], "max_tables": 5,
                "free": [("brazier", 1)], "hang": [("torch", 5, None), ("painting", 6, 2)]},
    "pantry": {"against": ["shelf", "barrels", "water_barrel", "kegs", "shelf"], "free": [("flour", 1)],
               "hang": [("torch", 6, 1)]},
    "provisioner_shop": {"against": ["shelf", "display", "crates", "barrels", "kegs"], "free": [("sack", 2), ("barrel", 1)],
                         "hang": [("torch", 6, 2)]},
    "throne_room": {"free": [("throne", 1), ("statue", 2), ("brazier", 2)], "hang": [("banner", 3, None)]},
}

"""The client's three map files and tiledata.mul, as arrays.

The first record of the statics file is left blank: the client reads a block whose objects start at offset 0 as an empty
block, so without it everything in the first used block would be missing. tools/mapgen/MapGen/Output/MapFiles.cs is the twin.
"""
import hashlib
from pathlib import Path

import numpy as np

STATIC = np.dtype([("x", "<i4"), ("y", "<i4"), ("z", "<i2"), ("id", "<u2"), ("hue", "<u2")])
_LAND = np.dtype([("tile", "<u2"), ("z", "i1")])
_FILE = np.dtype([("id", "<u2"), ("x", "u1"), ("y", "u1"), ("z", "i1"), ("hue", "<u2")])
_INDEX = np.dtype([("at", "<i4"), ("length", "<i4"), ("extra", "<i4")])
_BLOCK = 196

IMPASSABLE, WET, SURFACE, BRIDGE, DOOR = 0x40, 0x80, 0x200, 0x400, 0x20000000
STAIR = 0x40000000 | 0x80000000


def names(facet):
    return [f"map{facet}.mul", f"staidx{facet}.mul", f"statics{facet}.mul"]


class Map:
    """Land tiles and heights [y, x], and the objects as one record array."""

    def __init__(self, tile, z, statics):
        self.tile, self.z, self.statics = tile, z, statics
        self.height, self.width = tile.shape

    def window(self, x0, y0, x1, y1):
        s = self.statics
        inside = s[(s["x"] >= x0) & (s["x"] < x1) & (s["y"] >= y0) & (s["y"] < y1)].copy()
        inside["x"] -= x0
        inside["y"] -= y0
        return Map(self.tile[y0:y1, x0:x1], self.z[y0:y1, x0:x1], inside)

    def by_row(self, kinds):
        """The objects for whose id `kinds` is true: their numbers in `statics`, row by row and otherwise in order, and where
        each row of the map starts in that list."""
        s = self.statics
        n = np.flatnonzero(kinds[s["id"]])
        x, y = s["x"][n], s["y"][n]
        inside = (x >= 0) & (x < self.width) & (y >= 0) & (y < self.height)
        n, y = n[inside], y[inside].astype("u2")
        order = np.argsort(y, kind="stable")
        return n[order], np.concatenate([[0], np.cumsum(np.bincount(y, minlength=self.height))])

    def wet(self, items):
        """Cells with a water land tile or a water object."""
        out = items.land_wet[self.tile & 0x3FFF].copy()
        water = items.item_wet[self.statics["id"]]
        out[self.statics["y"][water], self.statics["x"][water]] = True
        return out


def read(folder, facet, size):
    width, height = size
    wb, hb = width // 8, height // 8
    land, index, objects = (Path(folder, name).read_bytes() for name in names(facet))
    if len(land) != wb * hb * _BLOCK or len(index) != wb * hb * _INDEX.itemsize:
        raise ValueError(f"{folder}: the files do not hold a {width}x{height} map")
    cells = np.frombuffer(land, "u1").reshape(-1, _BLOCK)[:, 4:].copy().view(_LAND).reshape(wb, hb, 8, 8).transpose(1, 2, 0, 3).reshape(height, width)
    rows = np.frombuffer(index, _INDEX)
    used = np.flatnonzero((rows["at"] >= 0) & (rows["length"] > 0))
    count = rows["length"][used] // _FILE.itemsize
    first = rows["at"][used] // _FILE.itemsize
    if len(used) and (rows["at"][used] + rows["length"][used]).max() > len(objects):
        raise ValueError(f"{folder}: staidx{facet}.mul points outside statics{facet}.mul")
    total = int(count.sum())
    at = np.repeat(first - (np.cumsum(count) - count), count) + np.arange(total)
    record = np.frombuffer(objects, _FILE)[at]
    block = np.repeat(used, count)
    statics = np.empty(total, STATIC)
    statics["x"], statics["y"] = block // hb * 8 + record["x"], block % hb * 8 + record["y"]
    for name in ("z", "id", "hue"):
        statics[name] = record[name]
    return Map(cells["tile"].copy(), cells["z"].copy(), statics)


def write(m, folder, facet):
    folder = Path(folder)
    folder.mkdir(parents=True, exist_ok=True)
    wb, hb = m.width // 8, m.height // 8
    land = np.empty((wb, hb, 8, 8), _LAND)
    land["tile"] = m.tile.reshape(hb, 8, wb, 8).transpose(2, 0, 1, 3)
    land["z"] = m.z.reshape(hb, 8, wb, 8).transpose(2, 0, 1, 3)
    blocks = np.zeros((wb * hb, _BLOCK), "u1")
    blocks[:, 4:] = land.view("u1").reshape(wb * hb, -1)
    s = m.statics
    block = s["x"].astype("i8") // 8 * hb + s["y"] // 8
    order = np.argsort(block, kind="stable")
    count = np.bincount(block, minlength=wb * hb)
    index = np.zeros(wb * hb, _INDEX)
    index["at"], index["length"] = -1, -1
    used = count > 0
    index["at"][used] = (np.cumsum(count) - count + 1)[used] * _FILE.itemsize
    index["length"][used] = count[used] * _FILE.itemsize
    record = np.empty(len(s), _FILE)
    record["x"], record["y"] = s["x"][order] & 7, s["y"][order] & 7
    for name in ("z", "id", "hue"):
        record[name] = s[name][order]
    objects = bytes(_FILE.itemsize) + record.tobytes() if len(s) else b""
    for name, payload in zip(names(facet), (blocks.tobytes(), index.tobytes(), objects)):
        (folder / name).write_bytes(payload)


def digest(folder, facet):
    """One SHA-256 over the three files; it names a map."""
    sha = hashlib.sha256()
    for name in names(facet):
        sha.update(Path(folder, name).read_bytes())
    return sha.hexdigest()


class Items:
    """What tiledata.mul says about land tiles and objects; reads the old (32-bit) and new (64-bit flags) layouts."""

    def __init__(self, path):
        raw = np.frombuffer(Path(path).read_bytes(), "u1")
        new = len(raw) >= 512 * (4 + 32 * 30) and (len(raw) - 512 * (4 + 32 * 30)) % (4 + 32 * 41) == 0
        wide, land_row, item_row = (8, 30, 41) if new else (4, 26, 37)
        land_end = 512 * (4 + 32 * land_row)

        def rows(block, size):
            usable = block[:len(block) // (4 + 32 * size) * (4 + 32 * size)]
            return usable.reshape(-1, 4 + 32 * size)[:, 4:].reshape(-1, size)

        land, item = rows(raw[:land_end], land_row), rows(raw[land_end:], item_row)
        flags = f"<u{wide}"
        self.land_flags = np.ascontiguousarray(land[:, :wide]).view(flags).ravel().astype("u8")
        known = np.ascontiguousarray(item[:, :wide]).view(flags).ravel().astype("u8")
        self.known = len(known)
        self.item_flags, self.item_height = np.zeros(0x10000, "u8"), np.zeros(0x10000, "i4")
        self.item_flags[:len(known)] = known[:0x10000]
        self.item_height[:len(known)] = item[:0x10000, wide + 12]
        self.land_wet, self.item_wet = (self.land_flags & WET) != 0, (self.item_flags & WET) != 0

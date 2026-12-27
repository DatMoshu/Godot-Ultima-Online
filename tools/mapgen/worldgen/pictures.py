"""Pictures of a map, as [y, x, 3] arrays: its tiles in the client's radar colours, and its shape with hill shading."""
import struct
import zlib

import numpy as np

from . import grid
from .land.biomes import ENGINE_BIOMES, WATER

RELIEF = {"grassland": (118, 160, 82), "forest": (72, 118, 62), "dense_forest": (52, 98, 54), "jungle": (50, 112, 58), "savanna": (170, 172, 96),
          "desert": (212, 188, 124), "tundra": (184, 190, 176), "snow": (244, 247, 250), "mountain": (128, 118, 108), "high_mountain": (150, 142, 134),
          "swamp": (92, 110, 76), "beach": (226, 210, 160)}


def preview(m, radarcol):
    """The map as the client's own radar draws it: the top object's colour, else the land tile's."""
    colour = np.fromfile(radarcol, "<u2", 0x10000)
    rgb = np.stack([((colour >> shift) & 31) * 255 // 31 for shift in (10, 5, 0)], -1).astype("u1")
    shown = np.zeros(0x10000, bool)
    shown[:len(colour) - 0x4000] = colour[0x4000:] != 0
    objects, row = m.by_row(shown)
    out = np.empty((m.height, m.width, 3), "u1")

    def draw(y0, y1):
        seen = m.tile[y0:y1].astype("i4") & 0x3FFF
        s = m.statics[objects[row[y0]:row[y1]]]
        s = s[np.argsort(s["z"], kind="stable")]
        seen[s["y"] - y0, s["x"]] = 0x4000 + s["id"].astype("i4")
        np.take(rgb, seen, axis=0, out=out[y0:y1], mode="clip")
    grid.strips(m.width, m.height, draw)
    return out


def relief(height, biome, water, networks=None, settled=None):
    """The map with hill shading, light from the north-west: shows the shape of the land, not its tiles. Roads and roofs when given."""
    h, w = height.shape
    palette = np.array([RELIEF.get(name, RELIEF["grassland"]) for name in ENGINE_BIOMES], "f4")
    shallow, deep = (74, 136, 176), (24, 52, 100)
    m = grid.Layers(w, h, height=height, biome=biome, water=water)
    m.new(z=np.float32, picture=np.uint8)
    m.picture = np.empty((h, w, 3), "u1")

    def dry(s):
        s.z[:] = np.where(s.water > 0, 0, s.height)
    m.rows(dry)
    m.z, m.ocean = grid.gaussian(m.z, 1.0), water == WATER.index("ocean")
    m.off = grid.distance(~m.ocean, 40, np.float64)

    def shade(s):
        top = max(0, s.y0 - 1)      # the slope at a cell comes from the rows beside it
        dy, dx = (d[s.y0 - top:s.y1 - top] for d in np.gradient(m.z[top:s.y1 + 1]))
        light = np.clip(1 + 0.22 * (dx + dy), 0.55, 1.35)
        ground, depth = np.minimum(s.biome, len(palette) - 1).astype(np.intp), np.clip(s.off / 40, 0, 1)
        for k in range(3):
            s.picture[..., k] = np.where(s.ocean, shallow[k] * (1 - depth) + deep[k] * depth, np.clip(palette[ground, k] * light, 0, 255))
        s.picture[(s.water == WATER.index("lake")) | (s.water == WATER.index("river"))] = (74, 132, 178)
    m.rows(shade)
    picture = m.picture
    for edge in (networks or {"edges": []})["edges"]:
        if edge["class"] in ("road", "trail"):
            x, y = np.asarray(edge["path"]).T
            for k in range(max(1, edge.get("width", 1))):
                k -= (edge.get("width", 1) - 1) // 2
                for a, b in ((np.clip(x + k, 0, w - 1), y), (x, np.clip(y + k, 0, h - 1))):
                    picture[b, a] = (92, 84, 76) if edge["class"] == "road" else (122, 100, 72)
    for town in (settled or {"towns": []})["towns"]:
        for b in town["buildings"]:
            (x, y), (wide, long) = (b["x"] + 2, b["y"] + 2), (max(1, b["size"][0] - 4), max(1, b["size"][1] - 4))
            roof = np.array((150, 82, 62) if (b["x"] + b["y"]) % 3 else (104, 112, 126), "f4")
            picture[y:y + long, x:x + wide] = roof
            half = (np.s_[y + long // 2:y + long, x:x + wide] if b["facing"] in "SN" else np.s_[y:y + long, x + wide // 2:x + wide])
            picture[half] = roof * 0.76
    return picture


def save(picture, path):
    """Write a PNG. Its strips are packed on several threads; the parts of one zlib stream may simply follow each other."""
    h, w, _ = picture.shape

    def pack(y0, y1):
        # each row starts with its filter, 1: every byte less the one three before it
        rows = np.empty((y1 - y0, 1 + 3 * w), "u1")
        colours = picture[y0:y1].reshape(y1 - y0, -1)
        rows[:, 0], rows[:, 1:4] = 1, colours[:, :3]
        np.subtract(colours[:, 3:], colours[:, :-3], out=rows[:, 4:])
        packer = zlib.compressobj(6, zlib.DEFLATED, -15)
        return packer.compress(rows) + packer.flush(zlib.Z_FINISH if y1 == h else zlib.Z_FULL_FLUSH), zlib.adler32(rows), rows.size
    parts = grid.strips(w, h, pack)
    low, high = 1, 0        # the checksum of everything, from those of the parts
    for _, check, size in parts:
        high = (high + size * (low - 1) + (check >> 16)) % 65521
        low = (low + (check & 0xFFFF) - 1) % 65521
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n")
        for kind, data in ((b"IHDR", struct.pack(">IIBBBBB", w, h, 8, 2, 0, 0, 0)), (b"IDAT", b"\x78\x9c" + b"".join(p[0] for p in parts) + struct.pack(">HH", high, low)), (b"IEND", b"")):
            f.write(struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data)))

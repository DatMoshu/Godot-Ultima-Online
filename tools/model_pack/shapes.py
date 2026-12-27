"""The shape file of a model pack (docs/data_formats.md, "Downloaded models"). Integers only: no colour has a place in it.

  header   24 bytes  "GSHP", version (2), zero (2), objects, arts, faces, corners
  art       6 bytes  graphic, width, height of a piece of UO art the paint is taken from
  object   16 bytes  graphic (2), category (1), zero (1), first face, faces (2), zero (2), first corner
  face      6 bytes  role, flags, corners, zero, art (2)
  corner   10 bytes  x, y, z in 1/256 units, then column and row in that art in 1/16 pixels

Everything is little-endian. Objects are in order of graphic and use the faces and corners one after another, so every
byte of a file has one meaning and `read` can refuse all others. Same input, same bytes.
"""

from __future__ import annotations

import struct
from dataclasses import dataclass, field

MAGIC, VERSION = b"GSHP", 1
HEADER, ART, OBJECT, FACE, CORNER = (struct.Struct(f) for f in ("<4sHH4I", "<3H", "<HBBIHHI", "<4BH", "<5h"))
OPAQUE, TWO_SIDED = 1, 2                # the art's holes are filled; the face shows from both sides
CATEGORIES = ("world", "props")
UNIT, PIXEL = 256, 16
MOST_ROLES, MOST_CORNERS, MARGIN = 15, 32, 4   # paint may start this many pixels outside its art


@dataclass
class Face:
    role: int
    flags: int
    art: int                                    # the graphic whose art paints it
    corners: list[tuple[float, float, float]]   # x and y in 22nds of a tile, z in UO heights
    pixels: list[tuple[float, float]]


@dataclass
class Shape:
    graphic: int
    category: str
    faces: list[Face] = field(default_factory=list)


def _whole(value: float, scale: int) -> int:
    n = round(value * scale)
    if not -32768 <= n <= 32767:
        raise ValueError(f"{value} does not fit the format")
    return n


def write(shapes: list[Shape], sizes: dict[int, tuple[int, int]]) -> bytes:
    shapes = sorted(shapes, key=lambda s: s.graphic)
    arts = sorted({s.graphic for s in shapes} | {f.art for s in shapes for f in s.faces})
    number = {graphic: i for i, graphic in enumerate(arts)}
    objects, faces, corners = bytearray(), bytearray(), bytearray()
    for shape in shapes:
        objects += OBJECT.pack(shape.graphic, CATEGORIES.index(shape.category), 0, len(faces) // FACE.size,
                               len(shape.faces), 0, len(corners) // CORNER.size)
        for face in shape.faces:
            faces += FACE.pack(face.role, face.flags, len(face.corners), 0, number[face.art])
            for (x, y, z), (u, v) in zip(face.corners, face.pixels, strict=True):
                corners += CORNER.pack(_whole(x, UNIT), _whole(y, UNIT), _whole(z, UNIT), _whole(u, PIXEL), _whole(v, PIXEL))
    data = HEADER.pack(MAGIC, VERSION, 0, len(shapes), len(arts), len(faces) // FACE.size, len(corners) // CORNER.size)
    data += b"".join(ART.pack(g, *sizes[g]) for g in arts) + bytes(objects) + bytes(faces) + bytes(corners)
    read(data)
    return data


def read(data: bytes) -> tuple[list[Shape], dict[int, tuple[int, int]]]:
    """Reads a file back the way the client does. Raises ValueError for anything the format has no meaning for."""
    def need(ok: bool, what: str) -> None:
        if not ok:
            raise ValueError(what)

    need(len(data) >= HEADER.size, "the file is cut short")
    magic, version, zero, n_objects, n_arts, n_faces, n_corners = HEADER.unpack_from(data)
    need(magic == MAGIC, "this is not a shape file")
    need(version == VERSION and zero == 0, f"version {version} is not one this build reads")
    at_objects = HEADER.size + n_arts * ART.size
    at_faces = at_objects + n_objects * OBJECT.size
    at_corners = at_faces + n_faces * FACE.size
    need(at_corners + n_corners * CORNER.size == len(data), "the file's length does not match its header")

    arts, sizes = [], {}
    for graphic, width, height in ART.iter_unpack(data[HEADER.size:at_objects]):
        need(not arts or graphic > arts[-1], "the art table is out of order")
        need(0 < width <= 1024 and 0 < height <= 1024, f"art 0x{graphic:04X} has no usable size")
        arts.append(graphic)
        sizes[graphic] = (width, height)

    shapes, face_at, corner_at, last = [], 0, 0, -1
    for graphic, category, zero, first_face, faces, zero2, first_corner in OBJECT.iter_unpack(data[at_objects:at_faces]):
        name = f"0x{graphic:04X}"
        need(graphic > last and graphic in sizes, f"{name} is out of order or has no art")
        need(category < len(CATEGORIES) and zero == zero2 == 0, f"{name} has an unknown category or a filled gap")
        need(first_face == face_at and first_corner == corner_at and 0 < faces <= n_faces - face_at, f"{name} points outside the file")
        shape = Shape(graphic, CATEGORIES[category])
        for i in range(face_at, face_at + faces):
            role, flags, count, zero, art = FACE.unpack_from(data, at_faces + i * FACE.size)
            need(role <= MOST_ROLES and flags <= 3 and zero == 0 and 3 <= count <= MOST_CORNERS and art < len(arts)
                 and corner_at + count <= n_corners, f"{name} has a face this format has no meaning for")
            width, height = sizes[arts[art]]
            points, pixels = [], []
            for k in range(corner_at, corner_at + count):
                x, y, z, u, v = CORNER.unpack_from(data, at_corners + k * CORNER.size)
                points.append((x / UNIT, y / UNIT, z / UNIT))
                pixels.append((u / PIXEL, v / PIXEL))
                need(-MARGIN <= u / PIXEL <= width + MARGIN and -MARGIN <= v / PIXEL <= height + MARGIN,
                     f"{name} is painted from outside its art")
            corner_at += count
            shape.faces.append(Face(role, flags, arts[art], points, pixels))
        need(corner_at - first_corner <= 65535, f"{name} has too many corners")
        face_at, last = face_at + faces, graphic
        shapes.append(shape)
    need(face_at == n_faces and corner_at == n_corners, "the file has faces that belong to no object")
    return shapes, sizes

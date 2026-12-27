"""The world pack the UOHD views read: models.bin (UOWM version 1), categories.json and page_NNN.png.

The layout is the client's own (Game/WorldModels/Shared/WorldModelPack.cs and Render/Uohd/PropCategories.cs):

  header     32 bytes  "UOWM", version, graphics, vertices, indices, pages, boundaries, 0
  graphic    48 bytes  id, page, first vertex, vertices, first index, indices, bounds (6 floats), flags
  vertex     32 bytes  x, y, z, u, v, normal (3 signed bytes), role, flags, 7 zero bytes
  index       2 bytes  relative to the graphic's own first vertex

x and y run 0..22 across a tile and z is in UO height units. Everything is little-endian. Same input, same bytes.
"""

from __future__ import annotations

import hashlib
import json
import struct
import zlib
from dataclasses import dataclass, field
from pathlib import Path

PAGE = 1024
HEADER, GRAPHIC, VERTEX, INDEX, BOUNDARY = 32, 48, 32, 2, 28
TWO_SIDED = 1


@dataclass
class Quad:
    """One textured rectangle: four corners in order, each (x, y, z), with their pixels in the cell."""

    corners: list[tuple[float, float, float]]
    pixels: list[tuple[float, float]]
    normal: tuple[int, int, int]
    cell: list[list[int]]  # rows of 0xRRGGBBAA


@dataclass
class Model:
    graphic: int
    family: str
    quads: list[Quad] = field(default_factory=list)


def png(width: int, height: int, rgba: bytes | bytearray) -> bytes:
    def chunk(kind: bytes, body: bytes) -> bytes:
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body))

    stride = width * 4
    raw = b"".join(b"\0" + bytes(rgba[y * stride:(y + 1) * stride]) for y in range(height))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b""))


class _Pages:
    """Fills square pages shelf by shelf, in the order given, one transparent pixel around every cell."""

    def __init__(self) -> None:
        self.pages: list[bytearray] = []
        self.x = self.y = self.shelf = PAGE

    def place(self, cells: list[list[list[int]]]) -> tuple[int, list[tuple[int, int]]]:
        """All cells of one graphic on one page: the page number and each cell's corner."""
        for fresh in (False, True):
            if fresh or not self.pages:
                self.pages.append(bytearray(PAGE * PAGE * 4))
                self.x = self.y = self.shelf = 0
            x, y, shelf, spots = self.x, self.y, self.shelf, []
            for cell in cells:
                h, w = len(cell) + 2, len(cell[0]) + 2
                if w > PAGE or h > PAGE:
                    raise ValueError("a cell is larger than a page")
                if x + w > PAGE:
                    x, y, shelf = 0, y + shelf, 0
                if y + h > PAGE:
                    break
                spots.append((x + 1, y + 1))
                x, shelf = x + w, max(shelf, h)
            else:
                self.x, self.y, self.shelf = x, y, shelf
                page = self.pages[-1]
                for cell, (left, top) in zip(cells, spots):
                    for row, line in enumerate(cell):
                        at = ((top + row) * PAGE + left) * 4
                        page[at:at + len(line) * 4] = struct.pack(f">{len(line)}I", *line)
                return len(self.pages) - 1, spots
        raise ValueError("one graphic needs more than a page")


def write(folder: Path, models: list[Model], made_from: dict) -> dict:
    """Writes the pack into `folder` (created if needed) and returns a short summary."""
    models = sorted(models, key=lambda m: m.graphic)
    pages = _Pages()
    graphics, vertices, indices = bytearray(), bytearray(), bytearray()
    vertex_count = index_count = 0
    entries = []
    for model in models:
        cells = list({id(q.cell): q.cell for q in model.quads}.values())  # a wall's face and top share one
        page, placed = pages.place(cells)
        spots = [placed[next(i for i, c in enumerate(cells) if c is q.cell)] for q in model.quads]
        points = [p for q in model.quads for p in q.corners]
        low, high = [min(p[i] for p in points) for i in range(3)], [max(p[i] for p in points) for i in range(3)]
        graphics += struct.pack("<HHIIII6fI", model.graphic, page, vertex_count, len(points), index_count,
                                len(model.quads) * 6, *low, *high, 0)
        for number, (quad, (left, top)) in enumerate(zip(model.quads, spots)):
            for (x, y, z), (px, py) in zip(quad.corners, quad.pixels):
                vertices += struct.pack("<5f3b2B7x", x, y, z, (left + px) / PAGE, (top + py) / PAGE,
                                        *quad.normal, 0, TWO_SIDED)
            indices += struct.pack("<6H", *(number * 4 + i for i in (0, 1, 2, 0, 2, 3)))
        vertex_count += len(points)
        index_count += len(model.quads) * 6
        entries.append({"graphic": model.graphic, "category": "world", "family": model.family,
                        "hue": "zero", "animation": "static"})

    data = struct.pack("<4s7I", b"UOWM", 1, len(models), vertex_count, index_count, len(pages.pages), 0, 0)
    data += bytes(graphics) + bytes(vertices) + bytes(indices)
    folder.mkdir(parents=True, exist_ok=True)
    for stale in folder.glob("page_*.png"):
        stale.unlink()
    for number, page in enumerate(pages.pages):
        (folder / f"page_{number:03d}.png").write_bytes(png(PAGE, PAGE, page))
    digest = hashlib.sha256(data).hexdigest()
    (folder / "categories.json").write_text(
        json.dumps({"version": 1, "modelsSha256": digest, "graphics": entries}, separators=(",", ":")) + "\n",
        encoding="utf-8", newline="\n")
    (folder / "models.bin").write_bytes(data)
    summary = {"tool": "tools/uohd_assets", "graphics": len(models), "quads": sum(len(m.quads) for m in models),
               "pages": len(pages.pages), "modelsSha256": digest, **made_from}
    (folder / "generated.json").write_text(json.dumps(summary, indent=2, sort_keys=True) + "\n", encoding="utf-8", newline="\n")
    return summary


def inspect(folder: Path) -> dict:
    """Reads a pack back the way the client does. Raises ValueError naming the first thing wrong."""
    data = (folder / "models.bin").read_bytes()
    if len(data) < HEADER or data[:4] != b"UOWM":
        raise ValueError("models.bin is not a UOWM pack")
    version, graphics, vertices, indices, pages, boundaries, _ = struct.unpack_from("<7I", data, 4)
    if version != 1:
        raise ValueError(f"models.bin is version {version}; the client reads version 1")
    size = HEADER + GRAPHIC * graphics + VERTEX * vertices + INDEX * indices + BOUNDARY * boundaries
    if size != len(data):
        raise ValueError(f"models.bin is {len(data)} bytes but its header describes {size}")
    ids, last = [], -1
    for i in range(graphics):
        graphic, page, first_vertex, vertex_count, first_index, index_count = struct.unpack_from("<HHIIII", data, HEADER + i * GRAPHIC)
        if graphic <= last or page >= pages or first_vertex + vertex_count > vertices or first_index + index_count > indices:
            raise ValueError(f"models.bin: graphic record {i} (0x{graphic:04X}) is out of order or out of range")
        ids.append(graphic)
        last = graphic
    missing = [n for n in range(pages) if not any((folder / f"page_{n:03d}{s}").exists() for s in (".dds", ".png", "_lo.png"))]
    if missing:
        raise ValueError(f"{len(missing)} of {pages} page images are missing, first page_{missing[0]:03d}")
    listing = folder / "categories.json"
    if listing.exists():
        info = json.loads(listing.read_text(encoding="utf-8"))
        if info.get("modelsSha256") != hashlib.sha256(data).hexdigest():
            raise ValueError("categories.json belongs to another models.bin")
        if [g["graphic"] for g in sorted(info["graphics"], key=lambda g: g["graphic"])] != ids:
            raise ValueError("categories.json does not list exactly the packed graphics")
    return {"graphics": graphics, "vertices": vertices, "pages": pages, "bytes": len(data)}

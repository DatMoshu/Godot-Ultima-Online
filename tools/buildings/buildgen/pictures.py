"""Isometric pictures of a built building, straight from its statics and the user's own art (read only).

The drawing rules for flat ground are the client's: 44x44 diamonds, 4 pixels per z, its draw order by depth, its
hidden and translucent statics and its tree shadows. It is for judging a layout; GUO in game is the proof.
UO art draws only the south and east faces of a piece, so a building's other faces are seen by building it turned
(facing S, E, N, W). Upper floors are cuts: every static at or above a z is left out.
"""
from __future__ import annotations

from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont

from .stock import client_data, tiledata
from guo.uoart import decode_land, decode_static
from guo.uoread import Art

GRASS = [0x3, 0x4, 0x5, 0x6]
BACK = (18, 28, 34)
PAD = 12                                       # cells of grass round the building
HIDDEN = {0x0001, 0x21BC, 0xA1FE, 0xA1FF, 0xA200, 0xA201, *range(0x2198, 0x21A5)}
# statics the client gives a ground shadow, beside everything flagged foliage (trees and rocks)
SHADOWED = {3221, 3222, 3225, 3227, 3228, 3229, 3230, 3238, 3240, 3242, 3243, 3273, 3274, 3275, 3276, 3277, 3280, 3283,
            3286, 3288, 3290, 3293, 3296, 3299, 3302, 3320, 3323, 3326, 3329, 3383, 3384, 3394, 3395, 3417, 3440, 3461,
            3476, 3480, 3484, 3488, 3492, 3496, 4792, 4793, 4794, 4795, 4945, 4948, 4950, 4953, 4955, 4958, 4959, 4960,
            4962, *range(6001, 6013)}
BACKGROUND, TRANSLUCENT, FOLIAGE, MULTI_MOVABLE = 0x1, 0x8, 0x20000, 0x10000000000


def _rgba(px: list[int], w: int, h: int, opaque: np.ndarray | None = None) -> np.ndarray:
    v = np.array(px, np.uint16).reshape(h, w)
    out = np.zeros((h, w, 4), np.uint8)
    for k, shift in enumerate((10, 5, 0)):
        out[..., k] = ((v >> shift) & 31).astype(np.uint16) * 255 // 31
    out[..., 3] = 255 * (v != 0 if opaque is None else opaque)
    return out


class Sprites:
    """The client's land and object pictures, decoded once."""

    def __init__(self, data_dir: Path):
        self.art, self.land_art, self.static_art = Art(data_dir), {}, {}
        inside = np.array(decode_land(b"\x01\x00" * 1012)).reshape(44, 44) != 0
        self.diamond = inside

    def land(self, tile: int):
        if tile not in self.land_art:
            raw = self.art.get_land(tile)
            self.land_art[tile] = _rgba(decode_land(raw), 44, 44, self.diamond) if raw else None
        return self.land_art[tile]

    def static(self, item: int):
        if item not in self.static_art:
            raw = self.art.get_static(item)
            if raw:
                w, h, px = decode_static(raw)
                self.static_art[item] = _rgba(px, w, h)
            else:
                self.static_art[item] = None
        return self.static_art[item]


_sprites: dict = {}


def sprites() -> Sprites:
    folder = client_data()
    if folder not in _sprites:
        _sprites[folder] = Sprites(folder)
    return _sprites[folder]


def _blit(canvas: np.ndarray, im: np.ndarray, left: int, top: int) -> None:
    h, w = im.shape[:2]
    H, W = canvas.shape[:2]
    x0, y0, x1, y1 = max(0, left), max(0, top), min(W, left + w), min(H, top + h)
    if x1 <= x0 or y1 <= y0:
        return
    src = im[y0 - top:y1 - top, x0 - left:x1 - left]
    a = src[:, :, 3:4].astype(np.float32) / 255.0
    canvas[y0:y1, x0:x1] = np.clip(src[:, :, :3] * a + canvas[y0:y1, x0:x1] * (1.0 - a), 0, 255).astype(np.uint8)


def _shadow(im: np.ndarray) -> np.ndarray:
    """UltimaBatcher2D.DrawShadow: the sprite at half height, leaning right, as 40% black."""
    h, w = im.shape[0] // 2, im.shape[1]
    out = np.zeros((h, w + h, 4), np.uint8)
    for row in range(h):
        out[row, h - row:h - row + w, 3] = (im[row * 2, :, 3] > 0) * 102
    return out


def draw(statics, centre, *, land=None, zoom: float = 1.0, width: int = 1100, height: int = 900, ref_z: int = 0,
         cut: int | None = None, pad: int = PAD) -> Image.Image:
    """statics (x, y, z, item, ...) and ground tiles {(x, y): tile} on flat grass, centred on cell `centre`."""
    rows = [tuple(int(v) for v in r[:4]) for r in statics if cut is None or r[2] < cut]
    art, items = sprites(), tiledata().item
    W, H = int(np.ceil(width / zoom)), int(np.ceil(height / zoom))
    canvas = np.empty((H, W, 3), np.uint8)
    canvas[:] = BACK
    xs, ys = [r[0] for r in rows] or [0], [r[1] for r in rows] or [0]
    ox, oy = min(xs) - pad, min(ys) - pad
    gw, gh = max(xs) - ox + pad + 1, max(ys) - oy + pad + 1
    ground = np.array(GRASS, np.uint16)[np.random.default_rng(7).integers(0, 4, (gh, gw))]
    for (x, y), tid in (land or {}).items():
        if 0 <= x - ox < gw and 0 <= y - oy < gh:
            ground[y - oy, x - ox] = tid
    cx, cy = centre[0] - ox, centre[1] - oy
    ref_z = int(round(ref_z))
    rad = int(np.ceil(max(W, H) / 44.0)) + 14

    def screen(x, y, z):
        return W // 2 + (x - cx - y + cy) * 22, H // 2 + (x - cx + y - cy) * 22 - 4 * (z - ref_z)

    todo = []
    for y in range(max(0, cy - rad), min(gh - 1, cy + rad + 1)):
        for x in range(max(0, cx - rad), min(gw - 1, cx + rad + 1)):
            px, py = screen(x, y, ref_z)
            if -60 < px < W + 60 and -600 < py < H + 600:
                todo.append((x + y + 1.25, 0, len(todo), x, y, int(ground[y, x]), 0))
    cells: dict = {}
    for r in rows:                              # equal depths go cell by cell, as the client walks its tiles
        cells.setdefault(r[:2], []).append(r)
    for x, y, z, item in (r for cell in cells.values() for r in cell):
        if item in HIDDEN:
            continue
        x, y = x - ox, y - oy
        t = items[item]
        level = z - bool(t["flags"] & BACKGROUND) + (t["height"] != 0) + bool(t["flags"] & MULTI_MOVABLE)
        todo.append((x + y + (127 + level) * 0.01, 1, len(todo), x, y, item, z))
    for _depth, kind, _seq, x, y, number, z in sorted(todo, key=lambda d: d[:3]):
        px, py = screen(x, y, z)
        if kind == 0:
            im = art.land(number)
            if im is not None:
                _blit(canvas, im, px - 22, py)
            continue
        im = art.static(number)
        if im is None:
            continue
        flags = items[number]["flags"]
        if flags & TRANSLUCENT:
            im = im.copy()
            im[:, :, 3] = im[:, :, 3].astype(np.uint16) * 178 // 255
        left, top = px - (im.shape[1] >> 1), py + 44 - im.shape[0]
        if flags & FOLIAGE or number in SHADOWED:
            _blit(canvas, _shadow(im), left, top + im.shape[0] // 2 - 10)
        _blit(canvas, im, left, top)
    out = Image.fromarray(canvas)
    if (W, H) != (width, height):
        out = out.resize((width, height), Image.Resampling.BOX if zoom < 1 else Image.Resampling.NEAREST)
    return out


def rows_of(res: dict) -> list:
    """A built result's statics plus its doors drawn closed (without them every picture has a hole for a door)."""
    return [tuple(s[:4]) for s in res["statics"]] + [(d["x"], d["y"], d["z"], d["item"]) for d in res["doors"]]


def font(size: int):
    try:
        return ImageFont.load_default(size)
    except TypeError:                               # an old Pillow has one size only
        return ImageFont.load_default()


def labelled(im: Image.Image, text: str, size: int = 20) -> Image.Image:
    d = ImageDraw.Draw(im)
    d.rectangle([0, 0, im.width, size + 14], fill=(10, 14, 18))
    d.text((12, 6), text, fill=(235, 235, 225), font=font(size))
    return im


def framed(res: dict, width: int, height: int, cut: int | None = None) -> Image.Image:
    """The building fitted into a frame: every piece of it on screen, never enlarged."""
    rows = rows_of(res)
    art = sprites()
    left, top, right, bottom = [], [], [], []
    for x, y, z, item in rows:
        im = art.static(item)
        if im is None or (cut is not None and z >= cut):
            continue
        px, py = (x - y) * 22, (x + y) * 22 - 4 * z
        left.append(px - im.shape[1] // 2)
        right.append(px + im.shape[1] // 2)
        top.append(py + 44 - im.shape[0])
        bottom.append(py + 44)
    for x, y in res["land"]:                                                # its ground too
        px, py = (x - y) * 22, (x + y) * 22
        left.append(px - 22)
        right.append(px + 22)
        top.append(py)
        bottom.append(py + 44)
    x0, y0, x1, y1 = min(left), min(top) - 40, max(right), max(bottom)      # 40: room for a label
    zoom = min(1.0, width / (x1 - x0 + 40), height / (y1 - y0 + 40))
    u, v = (x0 + x1) / 2 / 22, (y0 + y1) / 2 / 22                           # the frame's middle, as a cell
    return draw(rows, (round((u + v) / 2), round((v - u) / 2)), land=res["land"], zoom=zoom, width=width, height=height,
                cut=cut, pad=48)

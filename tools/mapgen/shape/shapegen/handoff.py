"""Hand-off 9: painted-draft pair for the engine (draft/NAME.terrain.png + NAME.altitude.png).

Palette and altitude encoding follow engine/MapGen/Passes/Terrain/ImageImportPass.cs: terrain is one
palette colour per biome, altitude is an L8 shade mapped linearly to MinZ..MaxZ (defaults -10..80).
"""
from pathlib import Path

import numpy as np
from PIL import Image

from . import biomes as bm

PALETTE = {
    "deep_water": (0x00, 0x00, 0x80), "shallow_water": (0x40, 0x80, 0xC0), "beach": (0xF0, 0xE0, 0xB0),
    "grassland": (0x60, 0xC0, 0x40), "forest": (0x20, 0x80, 0x20), "dense_forest": (0x10, 0x50, 0x10),
    "jungle": (0x00, 0x60, 0x00), "savanna": (0xC0, 0xB0, 0x40), "desert": (0xE0, 0xC0, 0x60),
    "tundra": (0xC0, 0xC0, 0xA0), "snow": (0xF0, 0xF0, 0xF0), "mountain": (0x80, 0x80, 0x80),
    "high_mountain": (0x40, 0x40, 0x40), "swamp": (0x60, 0x80, 0x40), "wetland": (0x80, 0xA0, 0x60),
    "cave": (0x60, 0x40, 0x20), "cave_wall": (0xA0, 0x90, 0x80),
}
MIN_Z, MAX_Z = -10, 80


def write(g, out, name="shape"):
    res = g["res"]
    folder = Path(out) / "draft"
    folder.mkdir(parents=True, exist_ok=True)
    lut = np.zeros((256, 3), dtype=np.uint8)
    for i, b in enumerate(bm.ENGINE_BIOMES):
        lut[i] = PALETTE.get(b, PALETTE["shallow_water"] if b == "river" else (255, 0, 255))
    rgb = lut[res["biome"]]
    z = np.clip(res["height"].astype(np.float64), MIN_Z, MAX_Z)
    alt = np.rint((z - MIN_Z) * 255.0 / (MAX_Z - MIN_Z)).astype(np.uint8)
    Image.fromarray(rgb, "RGB").save(folder / f"{name}.terrain.png")
    Image.fromarray(alt, "L").save(folder / f"{name}.altitude.png")

"""uo-tiles.json for the Python steps: which kind of ground a land tile is, and whether it is an edge tile."""
import json
from functools import lru_cache
from pathlib import Path

import numpy as np

FILE = Path(__file__).resolve().parents[1] / "MapGen" / "uo-tiles.json"
GROUND = ["unknown", "water", "beach", "grassland", "forest", "jungle", "snow", "mountain", "swamp", "dirt", "paved"]
_SAME = {"desert": "beach", "savanna": "grassland", "dense_forest": "forest", "tundra": "snow", "high_mountain": "mountain", "wetland": "swamp"}


def _numbers(value):
    if isinstance(value, dict):
        return {key: _numbers(v) for key, v in value.items() if key != "about"}
    if isinstance(value, list):
        return [_numbers(v) for v in value]
    return int(value, 16) if isinstance(value, str) and value.startswith("0x") else value


class Tiles:
    def __init__(self, table):
        self.table = table
        self.bridges = table["bridges"]
        self.ground = np.zeros(0x4000, "u1")
        self.edge = np.zeros(0x4000, bool)
        self.shape = {}    # road edge tile: (ground, road, shape)
        self.pairs = {(p["owner"], p["other"]): {shape: [i[0] if isinstance(i, list) else i for i in ids] for shape, ids in p.get("edges", {}).items()}
                      for p in table["edges"]["pairs"]}
        for (owner, other), shapes in self.pairs.items():
            for shape, ids in shapes.items():
                if other in ("dirt", "paved"):
                    self.shape.update((i, (owner, other, shape)) for i in ids)
                self.ground[ids], self.edge[ids] = GROUND.index(owner), True
        ground, rock, water = table["ground"], table["rock"], table["water"]
        plain = {**ground["land"], "dirt": ground["dirt_road"], "paved": ground["paved_road"], "water": _flat([ground["open_water"], water["deep_bed"], water["bed_rings"]])}
        for name, ids in plain.items():
            self.ground[ids], self.edge[ids] = GROUND.index(_SAME.get(name, name)), False
        rocky = rock["cave_east_outer"] + rock["cave_east_inner"] + rock["cave_south_outer"] + rock["cave_south_inner"]
        self.ground[rocky], self.edge[rocky] = GROUND.index("mountain"), True
        self.meets = np.zeros((len(GROUND), len(GROUND)), bool)     # two grounds that need edge tiles between them
        for (owner, other), shapes in self.pairs.items():
            if shapes and "water" not in (owner, other):
                a, b = GROUND.index(owner), GROUND.index(other)
                self.meets[a, b] = self.meets[b, a] = True


def _flat(value):
    if isinstance(value, dict):
        value = list(value.values())
    return [i for v in value for i in _flat(v)] if isinstance(value, list) else [value]


@lru_cache(maxsize=1)
def load():
    return Tiles(_numbers(json.loads(FILE.read_text(encoding="utf-8"))))

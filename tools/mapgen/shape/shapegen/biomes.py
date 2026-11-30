"""Stage 7: biomes from a data table (tools/shape/biomes.json), shared by regions and tiles."""
import json
from pathlib import Path

import numpy as np

HERE = Path(__file__).resolve().parents[1]
ENGINE_BIOMES = ["unassigned", "deep_water", "shallow_water", "beach", "grassland", "forest", "dense_forest",
                 "jungle", "savanna", "desert", "tundra", "snow", "mountain", "high_mountain", "swamp",
                 "wetland", "lava", "cave", "road", "river", "cave_wall"]
BASE_VOCAB = {
    "water": ["none", "ocean", "lake", "river", "shore"],
    "biome": ENGINE_BIOMES,
    "material": ["grass", "sand", "rock", "forest_floor", "swamp", "snow", "paved", "dirt", "jungle_floor",
                 "water_bed", "cave_floor", "lava", "void"],
    "network_class": ["none", "river", "stream", "road", "street", "trail"],
    "place_kind": ["settlement", "harbour", "ruin", "camp", "shrine", "dungeon_entrance", "landmark"],
    "parcel_use": ["house", "shop", "civic", "park", "yard", "quay"],
}


def load_table():
    t = json.loads((HERE / "biomes.json").read_text(encoding="utf-8"))
    for rule in t["rules"] + [{"biome": t["default"]}]:
        if rule["biome"] not in ENGINE_BIOMES:
            raise ValueError(f"biomes.json: unknown engine biome {rule['biome']}")
    return t


def classify(table, elev, rain, temp, wet, slope, patch=None):
    """Vectorised first-match classification; returns u1 engine biome ids."""
    out = np.full(elev.shape, ENGINE_BIOMES.index(table["default"]), dtype=np.uint8)
    todo = np.ones(elev.shape, dtype=bool)
    fields = {"elev": elev, "rain": rain, "temp": temp, "wet": wet, "slope": slope,
              "patch": patch if patch is not None else np.zeros_like(elev)}
    for rule in table["rules"]:
        m = todo.copy()
        for key, val in rule.items():
            if key == "biome":
                continue
            name, kind = key.rsplit("_", 1)
            m &= (fields[name] >= val) if kind == "min" else (fields[name] <= val)
        out[m] = ENGINE_BIOMES.index(rule["biome"])
        todo &= ~m
    return out


def materials_lut():
    t = json.loads((HERE / "materials.json").read_text(encoding="utf-8"))["biome_to_material"]
    mats = BASE_VOCAB["material"]
    lut = np.full(256, mats.index("void"), dtype=np.uint8)
    for i, b in enumerate(ENGINE_BIOMES):
        lut[i] = mats.index(t.get(b, "void"))
    return lut


def region_wetness(mesh, parent, flow, elevation, water):
    """0..1 swampiness: flat, low ground that is on a big river (mouths) or beside a lake."""
    land = water != 1
    fl = np.log1p(flow)
    lo, hi = (np.quantile(fl[land], [0.6, 0.98]) if land.any() else (0, 1))
    fscore = np.clip((fl - lo) / max(hi - lo, 1e-9), 0, 1)
    down = np.where(parent >= 0, parent, np.arange(mesh.n))
    drop = np.abs(elevation - elevation[down])
    flat = np.clip(1.0 - drop / 2.5, 0, 1)
    low = np.clip(1.0 - elevation / 6.0, 0, 1)
    lake = (water == 2)
    near = np.zeros(mesh.n)
    np.add.at(near, mesh.nbr_src, lake[mesh.nbr_idx].astype(float))
    near = np.clip(near, 0, 1)
    return np.where(land & ~lake, np.maximum(fscore, 0.9 * near) * low * flat, 0.0)

"""The world folder (guo.world/1): a finished map as plain rasters and lines, with names and no tile numbers.

world.json lists every layer with its file, shape and SHA-256. docs/data_formats.md section 26 has the format.
"""
import json
from hashlib import sha256
from pathlib import Path

import numpy as np

from .land.biomes import ENGINE_BIOMES, WATER

SCHEMA = "guo.world/1"
RASTERS = {"height": "<i2", "biome": "u1", "water": "u1"}
VOCAB = {"biome": ENGINE_BIOMES, "water": WATER}


class World:
    def __init__(self, name, seed, rasters, networks, sea_level=0, settings=None):
        self.name, self.seed, self.rasters, self.networks = name, int(seed), rasters, networks
        self.sea_level, self.settings = sea_level, settings or {}

    @property
    def size(self):
        h, w = self.rasters["height"].shape
        return w, h


def _json(value):
    return (json.dumps(value, ensure_ascii=False, indent=1, sort_keys=True, allow_nan=False) + "\n").encode("utf-8")


def save(world, folder):
    folder = Path(folder)
    folder.mkdir(parents=True)
    layers = {}

    def put(layer, file, payload, **extra):
        (folder / file).write_bytes(payload)
        layers[layer] = {"file": file, "sha256": sha256(payload).hexdigest(), **extra}

    for name, dtype in RASTERS.items():
        data = world.rasters[name].astype(dtype)
        put(f"rasters.{name}", f"{name}.bin", data.tobytes(), dtype=dtype.lstrip("<"), shape=list(data.shape))
    put("networks", "networks.json", _json(world.networks))
    (folder / "world.json").write_bytes(_json({
        "schema": SCHEMA, "name": world.name, "seed": str(world.seed), "size": list(world.size), "sea_level": world.sea_level,
        "settings": world.settings, "vocab": VOCAB, "layers": layers,
    }))


def load(folder):
    """Read a world folder back; ValueError says which file or value is wrong."""
    folder = Path(folder).resolve()
    try:
        manifest = json.loads((folder / "world.json").read_bytes())
        if manifest["schema"] != SCHEMA:
            raise ValueError(f"expected schema {SCHEMA}")
        w, h = manifest["size"]
        rasters = {name: np.frombuffer(_layer(folder, manifest, f"rasters.{name}"), dtype).reshape(h, w).copy() for name, dtype in RASTERS.items()}
        networks = json.loads(_layer(folder, manifest, "networks"))
        for name in ("biome", "water"):
            if manifest["vocab"][name] != VOCAB[name]:
                raise ValueError(f"unknown {name} names")
            if rasters[name].max() >= len(VOCAB[name]):
                raise ValueError(f"{name}: a value has no name")
        return World(manifest["name"], manifest["seed"], rasters, networks, manifest["sea_level"], manifest["settings"])
    except (OSError, KeyError, TypeError, ValueError) as error:
        raise ValueError(f"{folder}: not a usable world: {error}") from error


def _layer(folder, manifest, name):
    entry = manifest["layers"][name]
    path = (folder / entry["file"]).resolve()
    if not path.is_relative_to(folder):
        raise ValueError(f"{name}: file is outside the world folder")
    payload = path.read_bytes()
    if sha256(payload).hexdigest() != entry["sha256"]:
        raise ValueError(f"{name}: {entry['file']} was changed after the world was written")
    return payload

"""Read, write and validate independent layers of a generic world folder."""

from dataclasses import dataclass
from hashlib import sha256
import json
from math import isfinite, prod
from pathlib import Path
import re
from typing import Any

import numpy as np


ARRAYS = {
    "regions.point": ("f4", ("R", 2)),
    "regions.triangle": ("u4", ("T", 3)),
    "regions.halfedge": ("i4", ("S",)),
    "regions.boundary": ("u1", ("R",)),
    "regions.elevation": ("f4", ("R",)),
    "regions.water": ("u1", ("R",)),
    "regions.rainfall": ("f4", ("R",)),
    "regions.temperature": ("f4", ("R",)),
    "regions.biome": ("u1", ("R",)),
    "regions.flow_to": ("i4", ("R",)),
    "regions.flow": ("f4", ("R",)),
    **{
        f"rasters.{name}": (dtype, ("H", "W"))
        for name, dtype in {
            "height": "i2", "water_depth": "u1", "water": "u1",
            "material": "u1", "slope": "u1", "biome": "u1",
            "region": "u4", "network": "u1", "rainfall": "u1", "temperature": "u1",
        }.items()
    },
}
RECORDS = {"networks", "places", "parcels", "objects"}
VOCABS = {"water", "biome", "material", "network_class", "place_kind", "parcel_use"}


@dataclass
class World:
    manifest: dict[str, Any]
    layers: dict[str, Any]

    @property
    def size(self):
        return tuple(self.manifest["size"])


def _json(value):
    return json.dumps(value, ensure_ascii=False, indent=2, sort_keys=True, allow_nan=False) + "\n"


def save(world: World, directory):
    """Write a world using canonical file paths and freshly computed digests."""
    root = Path(directory)
    root.mkdir(parents=True, exist_ok=True)
    manifest = {**world.manifest, "layers": {}}
    old_entries = world.manifest.get("layers", {})
    for name, value in sorted(world.layers.items()):
        entry = {"written_by": old_entries.get(name, {}).get("written_by", "save")}
        if name in ARRAYS:
            folder, field = name.split(".")
            entry["file"] = f"{folder}/{field}.bin"
            dtype = ARRAYS[name][0]
            if value.dtype.newbyteorder("<") != np.dtype("<" + dtype):
                raise ValueError(f"{name}: expected dtype {dtype}, got {value.dtype}")
            payload = value.astype("<" + dtype, copy=False).tobytes(order="C")
            entry.update(dtype=dtype, shape=list(value.shape))
        elif name in RECORDS:
            entry["file"] = f"{name}.json"
            if name == "objects":
                entry["file"] += "l"
                payload = "".join(json.dumps(row, sort_keys=True, allow_nan=False) + "\n"
                                  for row in value).encode("utf-8")
            else:
                payload = _json(value).encode("utf-8")
        else:
            raise ValueError(f"Unknown layer {name}")
        path = root / entry["file"]
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(payload)
        entry["sha256"] = sha256(payload).hexdigest()
        manifest["layers"][name] = entry
    (root / "world.json").write_bytes(_json(manifest).encode("utf-8"))


def _require(condition, message):
    if not condition:
        raise ValueError(message)


def _number(value):
    return type(value) in (int, float) and isfinite(value)


def _integers(value, count):
    return isinstance(value, list) and len(value) == count and all(type(i) is int for i in value)


def _digest(value):
    return isinstance(value, str) and bool(re.fullmatch(r"[0-9a-f]{64}", value))


def _read_manifest(root):
    manifest = json.loads((root / "world.json").read_bytes())
    _require(manifest["schema"] == "uomap.world/1", "expected schema uomap.world/1")
    _require(isinstance(manifest["name"], str), "name must be text")
    _require(re.fullmatch(r"-?[0-9]+", manifest["seed"]), "seed must be a decimal string")
    size = manifest["size"]
    _require(_integers(size, 2) and min(size) > 0, "size must be two positive integers")
    _require(_integers(manifest.get("origin", [0, 0]), 2), "origin must be two integers")
    bounds = manifest["height_range"]
    _require(_integers(bounds, 2) and bounds[0] <= bounds[1], "invalid height_range")
    _require(type(manifest["sea_level"]) is int, "sea_level must be an integer")
    generator = manifest["generator"]
    _require(all(isinstance(generator[k], str) for k in ("name", "version"))
             and _digest(generator["settings_sha256"]), "invalid generator")
    _require(isinstance(manifest["stages"], list), "stages must be a list")
    for stage in manifest["stages"]:
        _require(all(isinstance(stage[k], str) for k in ("name", "version"))
                 and all(isinstance(stage[k], list) and all(isinstance(n, str) for n in stage[k])
                         for k in ("reads", "writes"))
                 and _number(stage["ms"]) and stage["ms"] >= 0, "invalid stage")
    _require(isinstance(manifest["layers"], dict), "layers must be an object")
    _require(isinstance(manifest["vocab"], dict), "vocab must be an object")
    for kind, names in manifest["vocab"].items():
        _require(isinstance(names, list) and all(
            isinstance(n, str) and re.fullmatch(r"[a-z][a-z_]*", n) for n in names
        ) and len(set(names)) == len(names), f"invalid vocabulary {kind}")
    return manifest


def _read_layer(root, name, entry, dimensions):
    _require(name in ARRAYS or name in RECORDS, "unknown layer")
    _require(isinstance(entry["written_by"], str), "written_by must be text")
    path = (root / entry["file"]).resolve()
    _require(path.is_relative_to(root) and path != root / "world.json", "invalid layer path")
    payload = path.read_bytes()
    _require(_digest(entry["sha256"]) and sha256(payload).hexdigest() == entry["sha256"],
             "SHA-256 digest mismatch")
    if name in RECORDS:
        _require("shape" not in entry and "dtype" not in entry, "unexpected array metadata")
        if name == "objects":
            return [json.loads(line) for line in payload.splitlines()]
        data = json.loads(payload)
        _require(data["schema"] == f"uomap.{name}/1", f"expected schema uomap.{name}/1")
        return data

    dtype, axes = ARRAYS[name]
    shape = entry["shape"]
    _require(entry["dtype"] in (dtype, "<" + dtype), f"expected dtype {dtype}")
    _require(_integers(shape, len(axes)) and min(shape) >= 0, "invalid shape")
    inferred = dimensions.copy()
    for length, axis in zip(shape, axes):
        _require(length == (axis if isinstance(axis, int) else inferred.setdefault(axis, length)),
                 f"inconsistent shape {shape}")
    if "S" in inferred:
        _require(inferred["S"] % 3 == 0, "halfedge count must be a multiple of three")
        _require(inferred.setdefault("T", inferred["S"] // 3) * 3 == inferred["S"],
                 "halfedge count must be three times triangle count")
    dtype = np.dtype("<" + dtype)
    _require(len(payload) == prod(shape) * dtype.itemsize, "file length disagrees with shape")
    dimensions.update(inferred)
    return np.frombuffer(payload, dtype=dtype).reshape(shape).copy()


def _check_array(name, data, manifest, dimensions):
    field = name.split(".")[1]
    if data.dtype.kind == "f":
        _require(np.isfinite(data).all(), "non-finite value")
    if field == "point":
        _require((data >= 0).all() and (data < manifest["size"]).all(),
                 "region centre outside world")
    vocab = "network_class" if field == "network" else field
    if vocab in VOCABS:
        _require(vocab in manifest["vocab"], f"missing vocabulary {vocab}")
        _require(not data.size or data.max() < len(manifest["vocab"][vocab]),
                 f"index outside {vocab} vocabulary")
    limit, axis = {
        "triangle": (0, "R"), "region": (0, "R"), "flow_to": (-1, "R"),
        "halfedge": (-1, "S"),
    }.get(field, (None, None))
    if axis and data.size:
        _require(data.min() >= limit and (axis not in dimensions or data.max() < dimensions[axis]),
                 "mesh index out of range")
    if field == "halfedge":
        sides = np.flatnonzero(data >= 0)
        _require((data[sides] != sides).all() and (data[data[sides]] == sides).all(),
                 "halfedge opposites must be reciprocal")
    bounds = {
        "height": manifest["height_range"], "rainfall": (0, 1),
        "temperature": (0, 1), "boundary": (0, 1), "flow": (0, np.inf),
    }.get(field)
    if name.startswith("rasters.") and field in ("rainfall", "temperature"):
        bounds = None  # u1 0..255 rasters
    if bounds and data.size:
        _require(data.min() >= bounds[0] and data.max() <= bounds[1], "value out of range")


def _check_records(world):
    vocab = world.manifest["vocab"]
    width, height = world.size
    layers = world.layers
    ids = set()

    def records(value):
        _require(isinstance(value, list) and all(isinstance(v, dict) for v in value),
                 "expected an array of records")
        return value

    def identify(row):
        ident = row["id"]
        _require(isinstance(ident, str) and ident and ident not in ids, f"invalid or duplicate id {ident}")
        ids.add(ident)
        return ident

    def point(xy, tile=False):
        _require(isinstance(xy, list) and len(xy) == 2 and all(_number(v) for v in xy),
                 f"invalid coordinate {xy}")
        _require(not tile or _integers(xy, 2), f"expected a tile centre at {xy}")
        x, y = xy
        _require(0 <= x < width and 0 <= y < height, f"coordinate outside world {xy}")

    def polygon(points):
        _require(isinstance(points, list) and len(points) >= 4 and points[0] == points[-1],
                 "boundary must be a closed polygon")
        for xy in points:
            point(xy)

    def member(table, value):
        _require(value in vocab.get(table, []), f"{value} absent from {table} vocabulary")

    edges, places, lots = {}, {}, set()
    if "networks" in layers:
        nodes = {}
        for row in records(layers["networks"]["nodes"]):
            xy = [row["x"], row["y"]]
            point(xy, tile=True)
            _require(row["kind"] in ("source", "confluence", "mouth", "junction", "gate", "bridge", "end"),
                     "unknown node kind")
            nodes[identify(row)] = xy
        for row in records(layers["networks"]["edges"]):
            ident = identify(row)
            member("network_class", row["class"])
            _require(_number(row["width"]) and row["width"] > 0, f"{ident}: invalid width")
            path = row["path"]
            _require(isinstance(path, list) and len(path) >= 2, f"{ident}: invalid path")
            for xy in path:
                point(xy, tile=True)
            _require(nodes.get(row["from"]) == path[0] and nodes.get(row["to"]) == path[-1],
                     f"{ident}: path endpoints must match nodes")
            if "flow" in row:
                _require(_number(row["flow"]) and row["flow"] >= 0, f"{ident}: invalid flow")
            edges[ident] = row
    if "places" in layers:
        for row in records(layers["places"]["places"]):
            ident = identify(row)
            member("place_kind", row["kind"])
            point([row["x"], row["y"]])
            _require(isinstance(row["tags"], list) and all(isinstance(t, str) for t in row["tags"]),
                     f"{ident}: tags must be an array of strings")
            if "size_class" in row:
                _require(row["size_class"] in ("hamlet", "village", "town", "city"),
                         f"{ident}: invalid size_class")
            if "boundary" in row:
                polygon(row["boundary"])
            for gate in records(row.get("gates", [])):
                xy = [gate["x"], gate["y"]]
                point(xy, tile=True)
                _require(isinstance(gate["edge"], str) and gate["edge"], f"{ident}: invalid gate edge")
                if "networks" in layers:
                    edge = edges.get(gate["edge"])
                    _require(edge and xy in (edge["path"][0], edge["path"][-1]),
                             f"{ident}: gate must match an edge endpoint")
            places[ident] = row
    if "parcels" in layers:
        for place, group in layers["parcels"]["settlements"].items():
            if "places" in layers:
                _require(places.get(place, {}).get("kind") == "settlement", f"unknown settlement {place}")
            streets = group["streets"]
            _require(isinstance(streets, list) and all(isinstance(s, str) for s in streets),
                     f"{place}: streets must be an array of edge ids")
            if "networks" in layers:
                for street in streets:
                    _require(edges.get(street, {}).get("class") == "street", f"unknown street {street}")
            blocks = set()
            for row in records(group["blocks"]):
                blocks.add(identify(row))
                polygon(row["boundary"])
            for row in records(group["lots"]):
                ident = identify(row)
                lots.add(ident)
                _require(row["block"] in blocks, f"{ident}: unknown block")
                member("parcel_use", row["use"])
                boundary = row["boundary"]
                polygon(boundary)
                frontage = row["frontage"]
                _require(frontage["edge"] in streets, f"{ident}: unknown frontage street")
                points = frontage["points"]
                _require(len(points) == 2 and any(points in ([a, b], [b, a])
                         for a, b in zip(boundary, boundary[1:])), f"{ident}: frontage must be a lot edge")
    for row in records(layers.get("objects", [])):
        ident = identify(row)
        point([row["x"], row["y"]])
        _require(isinstance(row["role"], str) and row["role"], f"{ident}: invalid role")
        if "parcel" in row and "parcels" in layers:
            _require(row["parcel"] in lots, f"{ident}: unknown parcel")
        if "facing" in row:
            _require(row["facing"] in ("n", "ne", "e", "se", "s", "sw", "w", "nw"),
                     f"{ident}: invalid facing")


INVALID = (OSError, ValueError, KeyError, TypeError, AttributeError, OverflowError)


def _read(directory):
    root = Path(directory).resolve()
    try:
        manifest = _read_manifest(root)
    except INVALID as exc:
        return None, [f"world.json: {exc}"]
    world = World(manifest, {})
    findings = []
    dimensions = dict(zip(("W", "H"), world.size))
    for name, entry in manifest["layers"].items():
        try:
            world.layers[name] = _read_layer(root, name, entry, dimensions)
        except INVALID as exc:
            findings.append(f"{name}: {exc}")
    for name, data in world.layers.items():
        if name in ARRAYS:
            try:
                _check_array(name, data, manifest, dimensions)
            except INVALID as exc:
                findings.append(f"{name}: {exc}")
    try:
        _check_records(world)
    except INVALID as exc:
        findings.append(f"structured layers: {exc}")
    return world, findings


def validate(directory) -> list[str]:
    """Return errors found in the manifest and its available layers."""
    return _read(directory)[1]


def load(directory) -> World:
    """Load all declared layers, raising ValueError with findings on invalid data."""
    world, findings = _read(directory)
    if findings:
        raise ValueError("\n".join(findings))
    return world

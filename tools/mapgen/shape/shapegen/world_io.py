"""Write a generated world as a uomap.world/1 folder plus shape.json and the painted-draft hand-off."""
import json
from hashlib import sha256
from pathlib import Path

import numpy as np

from .. import world as uworld

from . import VERSION, biomes as bm, settings  # noqa: E402

CLIMATE = {"rasters.rainfall": "rainfall", "rasters.temperature": "temperature"}


def build_networks(res, seed):
    """networks.json: rivers as edges source -> mouth/lake, pointing downstream."""
    edges, nodes = res["_edges"], res["_nodes"]
    node_ids = {}
    node_rows = []
    order = []
    for e in edges:
        order.append(e["start"])
        order.append(e["end"])
    for xy in order:
        if xy not in node_ids:
            node_ids[xy] = f"node:{len(node_ids)}"
            node_rows.append({"id": node_ids[xy], "x": int(xy[0]), "y": int(xy[1]), "kind": nodes.get(xy, "end")})
    rows = []
    for i, e in enumerate(edges):
        rows.append({"id": f"river:{i}", "class": "river" if e["width"] >= 2.0 else "stream",
                     "from": node_ids[e["start"]], "to": node_ids[e["end"]], "width": float(e["width"]),
                     "path": e["path"], "flow": round(float(e["flow"]), 4)})
    return {"schema": "uomap.networks/1", "nodes": node_rows, "edges": rows}


def region_layers(g):
    m = g["mesh"]
    rain = g["rain"]
    return {
        "regions.point": m.point.astype("<f4"), "regions.triangle": m.triangle.astype("<u4"),
        "regions.halfedge": m.halfedge.astype("<i4"), "regions.boundary": m.boundary.astype("u1"),
        "regions.elevation": g["elevation"].astype("<f4"), "regions.water": g["water"].astype("u1"),
        "regions.rainfall": rain["rainfall"].astype("<f4"), "regions.temperature": rain["temperature"].astype("<f4"),
        "regions.biome": g["rbiome"].astype("u1"), "regions.flow_to": g["flow_to"].astype("<i4"),
        "regions.flow": g["flow"].astype("<f4"),
    }


def write(g, out, name=None, climate=False, draft=True):
    out = Path(out)
    if out.exists() and any(out.iterdir()):
        raise SystemExit(f"{out} exists and is not empty")
    res, cfg = g["res"], g["cfg"]
    w, h = g["size"]
    layers = region_layers(g)
    for k in ("height", "water", "water_depth", "biome", "material", "slope", "region", "network", "rainfall", "temperature"):
        dt = {"height": "<i2", "region": "<u4"}.get(k, "u1")
        layers[f"rasters.{k}"] = res[k].astype(dt)
    layers["networks"] = build_networks(res, g["seed"])
    height = res["height"]
    manifest = {
        "schema": "uomap.world/1",
        "name": name or g.get("name") or f"shape {g['template'] or 'sketch'} {g['seed']}",
        "seed": str(g["seed"]), "size": [w, h], "origin": [0, 0], "sea_level": 0,
        "height_range": [int(height.min()), int(height.max())],
        "generator": {"name": "uomap-shape", "version": VERSION, "settings_sha256": settings.digest(cfg)},
        "vocab": bm.BASE_VOCAB,
        "layers": {k: {"written_by": "shape"} for k in layers},
        "stages": g["stages"],
    }
    uworld.save(uworld.World(manifest, layers), out)
    meta = {
        "schema": "uomap.shape/1", "name": manifest["name"], "seed": str(g["seed"]), "size": [w, h],
        "template": g["template"], "sketch": g["sketch_meta"], "regions": int(g["mesh"].n),
        "wind_angle": g["rain"]["wind_angle"], "river_threshold": g["river_threshold"], "river_regions": g["river_regions"],
        "peaks": g["peaks"], "ranges": g["ranges"], "depressions": g["drain"]["depressions"], "metrics": g["metrics"],
        "stages": g["stages"], "settings": cfg,
    }
    (out / "shape.json").write_text(json.dumps(meta, indent=2, sort_keys=True, default=float) + "\n", encoding="utf-8")
    if draft:
        write_draft(g, out)
    return manifest


def write_draft(g, out):
    from . import handoff
    handoff.write(g, out)

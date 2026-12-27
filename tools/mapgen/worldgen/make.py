"""One map, start to finish: land, roads, tiles, bridges, check, preview. run.py is the command line."""
import json
import shutil
import subprocess
import time
from pathlib import Path

import numpy as np
from PIL import Image
from scipy import ndimage

from . import bridges, check, mapfiles, roads, towns
from .land import pipeline, settings, sketch
from .land.biomes import ENGINE_BIOMES, WATER
from .world import World, save

RUN_SCHEMA = "guo.mapgen.run/1"
MAX_SIZE = (7168, 4096)
# Each slider is 0 to 100 and 50 is normal.
SLIDERS = {
    "sea": "How much of the map is sea",
    "coast": "A calm coast to a ragged one",
    "mountains": "How much of the land is mountain",
    "rivers": "How many rivers; 0 for none",
    "forest": "How much of the land is wooded",
    "warmth": "Cold and snowy to hot and dry",
    "beaches": "How much of the coast is beach",
    "roads": "How many places the roads join; 0 for no roads",
    "towns": "How many buildings stand at those places; 0 for none",
}
EDGES = {"sea": "Sea all round the map", "open": "Land may run off the map"}
SNOW = {"north": "Cold in the north", "south": "Cold in the south", "both": "Cold at both ends", "none": "Snow on high peaks only"}
DRAWING = "drawing"  # the land name of a map made from a picture


class MakeError(Exception):
    pass


def land_settings(sliders, edge="sea", snow="north"):
    """The land settings the choices stand for."""
    base = settings.load()
    mountains, rivers, forest = (sliders[name] / 50 for name in ("mountains", "rivers", "forest"))
    warmth = (sliders["warmth"] - 50) / 50
    few, many = min(1.0, mountains), max(0.0, mountains - 1)
    return settings.load(
        edge=edge, cold=snow, land_amount=1.6 - 0.012 * sliders["sea"], coast_amount=sliders["coast"] / 50,
        range_per_mpx=base["range_per_mpx"] * mountains, mountain_target=base["mountain_target"] * mountains,
        range_height=max(5, base["range_height"] * min(1.0, 1.5 * mountains)), range_width=[v * (1 + 0.5 * many) for v in base["range_width"]],
        range_scale_max=base["range_scale_max"] + 0.7 * many, mountain_height=base["mountain_height"] * max(0.2, few),
        hill_height=base["hill_height"] * (0.5 + 0.5 * few), rock_elev=base["rock_elev"] + 21 * max(0.0, 1 - 2 * mountains) - 3 * many,
        rivers=rivers > 0, river_max_per_mpx=max(1, round(base["river_max_per_mpx"] * rivers)),
        river_quantile=min(0.98, max(0.6, 1 - (1 - base["river_quantile"]) * rivers)),
        forest_share=min(0.9, base["forest_share"] * forest), forest_foot_band=max(0.01, base["forest_foot_band"] * min(1.0, forest)),
        temp_south=base["temp_south"] + 0.3 * warmth, desert_region_radius=round(base["desert_region_radius"] * (1 + max(0.0, warmth))),
        snow=warmth < 0.9)


def generate(out, land, size, seed, sliders, client_data, tile_step, progress, edge="sea", snow="north", drawing=None):
    """Make a map in the new folder `out`. tile_step is the built guo-mapgen program; `drawing` replaces the land shape."""
    w, h = size
    if drawing is None and land not in sketch.shape_names():
        raise MakeError(f"there is no land shape '{land}'; choose {', '.join(sketch.shape_names())}")
    if w % 8 or h % 8 or not (256 <= w <= MAX_SIZE[0] and 256 <= h <= MAX_SIZE[1]):
        raise MakeError(f"size {w}x{h}: both sides must be multiples of 8, from 256x256 to {MAX_SIZE[0]}x{MAX_SIZE[1]}")
    for name in ("tiledata.mul", "radarcol.mul"):
        if not (Path(client_data) / name).is_file():
            raise MakeError(f"{name} was not found in the client data folder: {client_data}")
    land_cfg = land_settings(sliders, edge, snow)
    if drawing is not None:
        sketch.from_picture(drawing, w, h, land_cfg)  # a bad drawing stops here, before the folder exists
    out.mkdir(parents=True)
    if drawing is None:
        shape = sketch.load_shape(land)
    else:
        land, copy = DRAWING, out / ("drawing" + Path(drawing).suffix.lower())
        shutil.copyfile(drawing, copy)
        shape = {"picture": copy, "margin": 0.035, "desert": True}
    clock, started = {}, time.perf_counter()
    # The usual share of the time each step takes, for a progress bar.
    share = {"land": 0.27, "roads": 0.33, "towns": 0.18, "tiles": 0.09, "bridges": 0.01, "buildings": 0.01, "check": 0.1}
    begun = 0.0

    def step(name, message, work):
        nonlocal begun
        progress(message, part=round(begun, 2))
        begun += share[name]
        t = time.perf_counter()
        result = work()
        clock[name] = round(time.perf_counter() - t, 1)
        return result

    res = step("land", "Shaping the land", lambda: pipeline.generate(size, seed, shape, land_cfg, progress))
    shaded = relief(res["height"], res["biome"], res["water"])
    shaded.save(out / "relief.png")
    progress("The land is ready", picture=str(out / "relief.png"))
    world = World(f"{land} {seed}", seed, {k: res[k] for k in ("height", "biome", "water")}, {"nodes": [], "edges": []},
                  settings={"land": land, "edge": edge, "snow": snow, **sliders})
    laid = step("roads", "Laying roads", lambda: roads.plan(world, sliders["roads"] / 50))
    pieces = towns.Pieces() if sliders["towns"] and sliders["roads"] else None
    settled = step("towns", "Planning towns", lambda: towns.plan(world, sliders["towns"] / 50 if pieces else 0, pieces, progress))
    save(world, out / "world")
    tiles = step("tiles", "Placing tiles", lambda: _tiles(tile_step, out, sliders, progress))
    items = mapfiles.Items(Path(client_data) / "tiledata.mul")
    m = mapfiles.read(out / "map", 0, size)
    built = step("bridges", "Building bridges", lambda: bridges.build(m, items, world.networks, seed % 2**31))
    doors = step("buildings", "Raising buildings", lambda: towns.build(m, settled, pieces)) if settled["towns"] else []
    towns.write_doors(doors, out / "doors.cfg")
    towns.write_spawners(settled, out / "spawners.json")
    _write(out / "towns.json", settled)
    repaired = check.repair(m)
    report = step("check", "Checking the map", lambda: check.check(m, items, world.networks, built, (res["water"] > 0) & (res["water"] < WATER.index("shore")), settled))
    report["repaired_road_edges"] = repaired
    report["tile_warnings"] = tiles["warnings"]
    mapfiles.write(m, out / "map", 0)
    back = mapfiles.read(out / "map", 0, size)
    if not (np.array_equal(back.tile, m.tile) and np.array_equal(back.z, m.z) and len(back.statics) == len(m.statics)):
        raise MakeError("the written map does not read back the same")
    preview(m, Path(client_data) / "radarcol.mul").save(out / "preview.png")
    shaded = relief(res["height"], res["biome"], res["water"], world.networks, settled)     # towns level the ground they stand on
    shaded.save(out / "relief.png")
    shaded.thumbnail((256, 256))
    shaded.save(out / "thumb.png")
    _write(out / "check.json", report)
    run = {"schema": RUN_SCHEMA, "land": land, "seed": str(seed), "size": [w, h], "edge": edge, "snow": snow, "sliders": sliders, "hash": mapfiles.digest(out / "map", 0),
           "objects": len(m.statics), **laid, "towns": len(settled["towns"]), "buildings": sum(len(t["buildings"]) for t in settled["towns"]), "seconds": {**clock, "all": round(time.perf_counter() - started, 1)}}
    _write(out / "run.json", run)
    return run, report


def _tiles(program, out, sliders, progress):
    """The C# step; its lines are JSON."""
    command = [str(program), "tiles", "--world", str(out / "world"), "--out", str(out / "map"), "--set", f"Land Edges.BeachShare={sliders['beaches'] / 100}"]
    done = None
    with subprocess.Popen(command, stdout=subprocess.PIPE, text=True, encoding="utf-8") as process:
        for line in process.stdout:
            event = json.loads(line)
            if event["event"] == "error":
                raise MakeError(event["message"])
            if event["event"] == "step":
                progress(f"Placing tiles: {event['name'].lower()}")
            else:
                done = event
    if process.returncode or done is None:
        raise MakeError(f"the tile step stopped (exit {process.returncode})")
    return done


def preview(m, radarcol):
    """The map as the client's own radar draws it: the top object's colour, else the land tile's."""
    colour = np.fromfile(radarcol, "<u2", 0x10000)
    seen = m.tile.astype("i4") & 0x3FFF
    s = m.statics[np.argsort(m.statics["z"], kind="stable")]
    s = s[s["id"] < len(colour) - 0x4000]
    has = colour[0x4000 + s["id"].astype("i4")] != 0
    seen[s["y"][has], s["x"][has]] = 0x4000 + s["id"][has]
    c = colour[seen]
    return Image.fromarray(np.stack([((c >> shift) & 31) * 255 // 31 for shift in (10, 5, 0)], -1).astype("u1"), "RGB")


RELIEF = {"grassland": (118, 160, 82), "forest": (72, 118, 62), "dense_forest": (52, 98, 54), "jungle": (50, 112, 58), "savanna": (170, 172, 96),
          "desert": (212, 188, 124), "tundra": (184, 190, 176), "snow": (244, 247, 250), "mountain": (128, 118, 108), "high_mountain": (150, 142, 134),
          "swamp": (92, 110, 76), "beach": (226, 210, 160)}


def relief(height, biome, water, networks=None, settled=None):
    """The map with hill shading, light from the north-west: shows the shape of the land, not its tiles. Roads and roofs when given."""
    palette = np.array([RELIEF.get(name, RELIEF["grassland"]) for name in ENGINE_BIOMES], "f4")
    z = ndimage.gaussian_filter(np.where(water > 0, 0, height).astype("f4"), 1.0)
    dy, dx = np.gradient(z)
    light = np.clip(1 + 0.22 * (dx + dy), 0.55, 1.35)[..., None]
    picture = np.clip(palette[np.minimum(biome, len(palette) - 1)] * light, 0, 255)
    ocean = water == WATER.index("ocean")
    depth = np.clip(ndimage.distance_transform_edt(ocean) / 40, 0, 1)[..., None]
    sea = np.array((74, 136, 176), "f4") * (1 - depth) + np.array((24, 52, 100), "f4") * depth
    picture = np.where(ocean[..., None], sea, picture)
    for name in ("lake", "river"):
        picture[water == WATER.index(name)] = (74, 132, 178)
    for edge in (networks or {"edges": []})["edges"]:
        if edge["class"] in ("road", "trail"):
            x, y = np.asarray(edge["path"]).T
            for k in range(max(1, edge.get("width", 1))):
                k -= (edge.get("width", 1) - 1) // 2
                for a, b in ((np.clip(x + k, 0, picture.shape[1] - 1), y), (x, np.clip(y + k, 0, picture.shape[0] - 1))):
                    picture[b, a] = (92, 84, 76) if edge["class"] == "road" else (122, 100, 72)
    for town in (settled or {"towns": []})["towns"]:
        for b in town["buildings"]:
            (x, y), (w, h) = (b["x"] + 2, b["y"] + 2), (max(1, b["size"][0] - 4), max(1, b["size"][1] - 4))
            roof = np.array((150, 82, 62) if (b["x"] + b["y"]) % 3 else (104, 112, 126), "f4")
            picture[y:y + h, x:x + w] = roof
            half = (np.s_[y + h // 2:y + h, x:x + w] if b["facing"] in "SN" else np.s_[y:y + h, x + w // 2:x + w])
            picture[half] = roof * 0.76
    return Image.fromarray(picture.astype("u1"), "RGB")


def export(run_folder, out, facet, tile_step=None, project=None, origin=(0, 0)):
    """The run's map as files the client and a server can read, and as a world project when `project` is given."""
    run = json.loads((run_folder / "run.json").read_text(encoding="utf-8"))
    if run.get("schema") != RUN_SCHEMA:
        raise MakeError(f"not a finished map: {run_folder}")
    if mapfiles.digest(run_folder / "map", 0) != run["hash"]:
        raise MakeError("the map files in this run were changed after it finished; generate it again")
    out.mkdir(parents=True)
    override = []
    for source, name in zip(mapfiles.names(0), mapfiles.names(facet)):
        shutil.copyfile(run_folder / "map" / source, out / name)
        override.append(f"{name}={(out / name).resolve()}\n")
    (out / "files_override.txt").write_text("".join(override), encoding="utf-8")
    _write(out / "stage.json", {"schema": "guo/stage@1", "map": {str(facet): run["size"]}})
    if (run_folder / "towns.json").is_file():
        # what a ModernUO shard needs besides the map: doors that open and the people of the towns
        shard, name = out / "shard", towns.FACETS[facet]
        (shard / "Decoration" / name).mkdir(parents=True)
        shutil.copyfile(run_folder / "doors.cfg", shard / "Decoration" / name / "generated_doors.cfg")
        towns.write_spawners(json.loads((run_folder / "towns.json").read_text(encoding="utf-8")), shard / "generated_spawners.json", facet)
    if project is not None:
        w, h = run["size"]
        command = [str(tile_step), "project", "--map", str(run_folder / "map"), "--size", f"{w}x{h}", "--out", str(project), "--hash", run["hash"],
                   "--as-facet", str(facet), "--origin", f"{origin[0]},{origin[1]}", "--run", str(run_folder)]
        done = subprocess.run(command, stdout=subprocess.PIPE, text=True, encoding="utf-8")
        if done.returncode:
            raise MakeError(json.loads(done.stdout.splitlines()[-1])["message"] if done.stdout.strip() else "the world project could not be written")
    return run


def _write(path, value):
    path.write_text(json.dumps(value, indent=1) + "\n", encoding="utf-8", newline="\n")

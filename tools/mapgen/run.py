"""Make a map from a seed.

    python tools/mapgen/run.py generate [--land NAME | --drawing PICTURE] [--edge sea|open] [--snow north|south|both|none] [--size 1024 | --size 1536x1024] [--seed N]
                                        [--sea 0-100] [--coast ..] [--mountains ..] [--rivers ..] [--forest ..] [--warmth ..] [--beaches ..] [--roads ..] [--out DIR]
    python tools/mapgen/run.py export --run DIR [--out DIR] [--facet N] [--project DIR [--origin X,Y]]
    python tools/mapgen/run.py choices
    python tools/mapgen/run.py --build-only

generate writes a run folder: preview.png (tile colours), relief.png (hill shading), check.json, run.json, map/ (the client's map files) and world/ (the map as
names, docs/data_formats.md section 26). export copies the map under a facet's file names with a files_override.txt for
the client. Every stdout line is one JSON value; an error is {"event": "error"} and exit code 2.
"""
from __future__ import annotations

import argparse
import json
import os
import random
import subprocess
import sys
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path[:0] = [str(HERE.parent), str(HERE)]

from guo.config import load_config  # noqa: E402

PROJECT = HERE / "cli" / "GuoMapGen.Cli.csproj"


def emit(event, **fields):
    print(json.dumps({"event": event, **fields}), flush=True)


def build(cfg, force=False) -> Path:
    """The C# tile step, built on first use and after a change."""
    out = cfg.build / "mapgen" / "cli"
    exe = out / ("guo-mapgen.exe" if os.name == "nt" else "guo-mapgen")
    sources = [p for folder in ("cli", "MapGen") for p in (HERE / folder).rglob("*") if p.is_file() and not {"bin", "obj"} & set(p.parts)]
    if not force and exe.exists() and exe.stat().st_mtime >= max(p.stat().st_mtime for p in sources):
        return exe
    emit("progress", message="Building the tile step (first use)")
    try:
        result = subprocess.run(["dotnet", "build", str(PROJECT), "-c", "Release", "-o", str(out), "-nologo", "-v", "q"], stdout=sys.stderr)
    except FileNotFoundError:
        raise SystemExit(fail("dotnet was not found. Install the .NET SDK GUO needs and add it to PATH, then retry.")) from None
    if result.returncode:
        raise SystemExit(fail(f"The tile step did not build (exit {result.returncode})."))
    exe.touch()
    return exe


def fail(message) -> int:
    emit("error", message=message)
    return 2


def parse_size(text):
    w, _, h = text.lower().partition("x")
    return int(w), int(h or w)


def parse_origin(text):
    x, y = text.split(",")
    return int(x), int(y)


def new_folder(cfg, given, *default) -> Path:
    folder = (given or cfg.build.joinpath("mapgen", *default)).resolve()
    if cfg.client_data and folder.is_relative_to(Path(cfg.client_data).resolve()):
        raise SystemExit(fail("The output folder is inside UO_CLIENT_DATA; choose another one."))
    if folder.exists():
        if not folder.is_dir() or any(folder.iterdir()):
            raise SystemExit(fail(f"The output folder already exists: {folder}"))
        folder.rmdir()
    return folder


def main(argv=None) -> int:
    try:
        from worldgen import make
        from worldgen.land import sketch
    except ImportError as error:
        return fail(f"The map maker needs a Python package that is missing ({error.name}). Install tools/mapgen/requirements.txt into UO_PYTHON, then retry.")
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--build-only", action="store_true", help="build the C# tile step and stop")
    commands = parser.add_subparsers(dest="command")
    commands.add_parser("choices", help="the land shapes and sliders, as JSON")
    g = commands.add_parser("generate", help="make a map")
    g.add_argument("--land", default="island", choices=sketch.shape_names())
    g.add_argument("--drawing", type=Path, help="a picture to use in place of --land: light is land, dark is sea")
    g.add_argument("--edge", default="sea", choices=make.EDGES, help="sea all round, or land that may run off the map")
    g.add_argument("--snow", default="north", choices=make.SNOW, help="which end of the map is cold")
    g.add_argument("--size", type=parse_size, default=(1024, 1024))
    g.add_argument("--seed", type=int, default=None, help="any whole number; left out, one is picked")
    g.add_argument("--out", type=Path)
    for name, about in make.SLIDERS.items():
        g.add_argument(f"--{name}", type=int, default=50, choices=range(101), metavar="0-100", help=about)
    e = commands.add_parser("export", help="copy a finished map out for the client, a server or the World tab")
    e.add_argument("--run", type=Path, required=True)
    e.add_argument("--out", type=Path)
    e.add_argument("--facet", type=int, default=0, choices=range(6))
    e.add_argument("--project", type=Path, help="also write a world project here")
    e.add_argument("--origin", type=parse_origin, default=(0, 0), help="where on the facet the project puts the map")
    args = parser.parse_args(argv)
    cfg = load_config()
    if args.build_only:
        print(build(cfg, force=True))
        return 0
    if args.command == "choices":
        print(json.dumps({"lands": {n: sketch.load_shape(n)["about"] for n in sketch.shape_names()}, "edges": make.EDGES, "snow": make.SNOW, "sliders": make.SLIDERS, "max_size": make.MAX_SIZE}))
        return 0
    if args.command is None:
        parser.print_help()
        return 0
    try:
        if args.command == "generate":
            seed = random.randrange(1, 2**31) if args.seed is None else args.seed
            if not -(2**63) <= seed < 2**63:
                return fail("The seed must fit in 64 bits.")
            make.check_request(args.land, args.size, cfg.client_data, args.drawing)
            out = new_folder(cfg, args.out, "runs", f"{time.strftime('%Y%m%d-%H%M%S')}-{make.DRAWING if args.drawing else args.land}-{seed}")
            sliders = {name: getattr(args, name) for name in make.SLIDERS}
            run, report = make.generate(out, args.land, args.size, seed, sliders, cfg.client_data, build(cfg), lambda message, **more: emit("progress", message=message, **more), args.edge, args.snow, args.drawing)
            emit("done", run=str(out), check=report, **{k: run[k] for k in ("seed", "size", "hash", "objects", "places", "roads", "bridges", "towns", "buildings", "seconds")})
        else:
            source = args.run.resolve()
            out = new_folder(cfg, args.out, "exports", source.name)
            project = new_folder(cfg, args.project) if args.project else None
            make.export(source, out, args.facet, build(cfg) if project else None, project, args.origin,
                        client_data=cfg.client_data, client_version=cfg.client_version)
            emit("done", export=str(out), project=str(project) if project else None)
    except (make.MakeError, OSError, ValueError) as error:
        return fail(str(error))
    return 0


if __name__ == "__main__":
    sys.exit(main())

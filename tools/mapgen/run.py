"""guo-mapgen entry point: build the map generator CLI if needed, then run it.

    python tools/mapgen/run.py schema
    python tools/mapgen/run.py run --out build/mapgen/runs/first --size 1024 --seed 42 --step-previews
    python tools/mapgen/run.py export --run build/mapgen/runs/first
    python tools/mapgen/run.py --build-only

The CLI's contract (commands, JSON lines, the run folder) is docs/data_formats.md section 26.
UO_CLIENT_DATA and UO_MAPGEN_DATA come from the usual config (environment, config.local.bat,
config.bat) and are passed to the generator, so a run here matches a run from the editor.
"""
from __future__ import annotations

import argparse
import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent))

from guo.config import load_config  # noqa: E402

PROJECT = HERE / "cli" / "GuoMapGen.Cli.csproj"


def output_dir(root: Path) -> Path:
    return load_config(root).build / "mapgen" / "cli"


def cli_path(root: Path) -> Path:
    exe = "guo-mapgen.exe" if os.name == "nt" else "guo-mapgen"
    return output_dir(root) / exe


def newest_source() -> float:
    newest = 0.0
    for folder in ("cli", "MapGen", "data"):
        for path in (HERE / folder).rglob("*"):
            if path.is_file() and "bin" not in path.parts and "obj" not in path.parts:
                newest = max(newest, path.stat().st_mtime)
    return newest


def build(root: Path, force: bool = False) -> Path:
    exe = cli_path(root)
    if not force and exe.exists() and exe.stat().st_mtime >= newest_source():
        return exe
    print("[mapgen] building guo-mapgen ...", file=sys.stderr)
    try:
        result = subprocess.run(
            ["dotnet", "build", str(PROJECT), "-c", "Release", "-o", str(output_dir(root)), "-nologo", "-v", "q"],
            stdout=sys.stderr, stderr=sys.stderr,
        )
    except FileNotFoundError:
        sys.exit("[mapgen] dotnet was not found. Install the .NET SDK required by GUO, add it to PATH, then retry.")
    if result.returncode != 0:
        sys.exit(f"[mapgen] build failed (exit {result.returncode})")
    exe.touch()
    return exe


def run_seeded_world(exe: Path, argv: list[str], env: dict[str, str]) -> int:
    parser = argparse.ArgumentParser(prog="mapgen run --seeded-world", add_help=False, allow_abbrev=False)
    parser.add_argument("--out", required=True, type=Path)
    parser.add_argument("--seed", type=int, default=1234567)
    parser.add_argument("--size", type=int, default=1024)
    parser.add_argument("--width", type=int)
    parser.add_argument("--height", type=int)
    parser.add_argument("--from-world")
    parser.add_argument("--painted-draft")
    args, rest = parser.parse_known_args(argv)
    if args.from_world is not None or args.painted_draft is not None:
        parser.error("seeded terrain cannot be combined with an imported or painted world")
    width = args.size if args.width is None else args.width
    height = args.size if args.height is None else args.height
    if not (64 <= width <= 7168 and 64 <= height <= 4096 and width % 8 == height % 8 == 0):
        parser.error("use dimensions divisible by 8, from 64 x 64 to 7168 x 4096")
    if not -(2**63) <= args.seed < 2**63:
        parser.error("seed must be a signed 64-bit integer")

    try:
        from shape.shapegen import pipeline, world_io
    except ImportError:
        message = "Seeded terrain needs NumPy, SciPy and Pillow. Install tools/mapgen/shape/requirements.txt in UO_PYTHON, then retry."
        print(json.dumps({"event": "error", "message": message}), flush=True)
        return 2

    def progress(message):
        print(json.dumps({"event": "phase", "name": message}), flush=True)

    output = args.out.resolve()
    if env.get("UO_CLIENT_DATA") and output.is_relative_to(Path(env["UO_CLIENT_DATA"]).resolve()):
        parser.error("MapGen output must be outside UO_CLIENT_DATA")
    if output.exists() and (not output.is_dir() or any(output.iterdir())):
        parser.error("choose a new or empty output folder")
    scratch_root = output.parent
    try:
        scratch_root.mkdir(parents=True, exist_ok=True)
        with tempfile.TemporaryDirectory(prefix=".mapgen-shape-", dir=scratch_root) as temporary:
            world = Path(temporary) / "world"
            progress("Generating seeded geography")
            generated = pipeline.generate((width, height), args.seed, log=progress, fit="island")
            world_io.write(generated, world, name=f"Seeded terrain {args.seed}", climate=True, draft=False)
            return subprocess.run(
                [str(exe), "run", "--out", str(output), "--from-world", str(world), "--seed", str(args.seed), *rest],
                env=env,
            ).returncode
    except (OSError, ValueError, RuntimeError) as exc:
        print(json.dumps({"event": "error", "message": f"Seeded terrain generation failed: {exc}"}), flush=True)
        return 2


def main(argv: list[str]) -> int:
    cfg = load_config()
    if argv[:1] == ["--build-only"]:
        print(build(cfg.root, force=True))
        return 0
    exe = build(cfg.root)
    env = dict(os.environ)
    env.setdefault("UO_CLIENT_DATA", str(cfg.client_data))
    if cfg.mapgen_data is not None:
        env.setdefault("MAPGEN_DATA_DIR", str(cfg.mapgen_data))
    if argv[:1] == ["run"] and "--seeded-world" in argv:
        return run_seeded_world(exe, [arg for arg in argv[1:] if arg != "--seeded-world"], env)
    return subprocess.run([str(exe), *argv], env=env).returncode


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))

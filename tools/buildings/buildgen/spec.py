"""Spec files (format guo.buildings/1): finding them, reading them, and saying what is wrong with one."""
from __future__ import annotations

import json
from pathlib import Path

SPEC_FORMAT = "guo.buildings/1"
SPECS = Path(__file__).resolve().parents[1] / "specs"


class SpecError(ValueError):
    """A spec file that cannot be used; the message is one plain sentence."""


def all_specs() -> list[Path]:
    return sorted(SPECS.glob("*.json"))


def find(name: str) -> Path:
    path = Path(name)
    if path.is_file():
        return path
    path = SPECS / f"{name}.json"
    if path.is_file():
        return path
    raise SpecError(f"no spec '{name}': give a name from `run.py list` or a path to a spec file")


def check(spec, where: str) -> dict:
    """The fields every spec needs, in the shapes the generator expects."""
    if not isinstance(spec, dict):
        raise SpecError(f"{where}: a spec is a JSON object")
    if spec.get("format") != SPEC_FORMAT:
        raise SpecError(f"{where}: \"format\" must be \"{SPEC_FORMAT}\"")
    if not (isinstance(spec.get("kind"), str) or isinstance(spec.get("shape"), str)):
        raise SpecError(f"{where}: a spec needs a \"kind\" or a \"shape\"")
    if not (isinstance(spec.get("name"), str) and spec["name"] and all(c.isalnum() or c in "_-" for c in spec["name"])):
        raise SpecError(f"{where}: \"name\" must be letters, digits, _ or -")
    if spec.get("facing", "S") not in ("S", "E", "N", "W"):
        raise SpecError(f"{where}: \"facing\" is S, E, N or W")
    size = spec.get("size")
    if size is not None and not (isinstance(size, list) and len(size) == 2 and all(type(v) is int and 0 < v <= 64 for v in size)):
        raise SpecError(f"{where}: \"size\" is [width, depth] in cells, each 1 to 64")
    for key in ("seed", "storeys"):
        if key in spec and type(spec[key]) is not int:
            raise SpecError(f"{where}: \"{key}\" is a whole number")
    return spec


def load(path: Path) -> dict:
    try:
        spec = json.loads(Path(path).read_text(encoding="utf-8"))
    except OSError as e:
        raise SpecError(f"{path}: cannot be read ({e.strerror})") from e
    except ValueError as e:
        raise SpecError(f"{path}: not JSON ({e})") from e
    return check(spec, Path(path).name)

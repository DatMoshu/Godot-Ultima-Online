"""Regional UO area themes: architectural material rotation + interior decor variant swapping.

Loads themes from `data/themes.json`. Each theme defines:
- `architectural_variants`: walls, roofs, floors, stairs, foundations, doors, trim/finish, columns, yard fence.
- `decor_variants`: stock Classic UO static ID -> list of theme-appropriate replacement IDs (rotated by seed).
- `decor_roles`: semantic interior decor role -> list of stock UO static IDs.
"""
from __future__ import annotations

import hashlib
import json
from functools import lru_cache
from pathlib import Path
from typing import Any

from .stock import part_ids

THEMES_PATH = Path(__file__).resolve().parent / "data" / "themes.json"
ARCH_KEYS = (
    "walls",
    "trim",
    "finish",
    "ground_walls",
    "foundation",
    "foundation_look",
    "floor",
    "ground_floor",
    "stairs",
    "door",
    "columns",
)


def _parse_id(val: int | str) -> int:
    if isinstance(val, int):
        return val
    return int(str(val), 0)


@lru_cache(maxsize=1)
def load_themes() -> dict[str, dict[str, Any]]:
    data = json.loads(THEMES_PATH.read_text(encoding="utf-8"))
    raw = data.get("themes", {})
    out: dict[str, dict[str, Any]] = {}
    for key, cfg in raw.items():
        parsed_decor: dict[int, list[int]] = {}
        for src, dsts in (cfg.get("decor_variants") or {}).items():
            parsed_decor[_parse_id(src)] = [_parse_id(d) for d in dsts]
        parsed_roles: dict[str, list[int]] = {}
        for role, ids in (cfg.get("decor_roles") or {}).items():
            parsed_roles[role] = [_parse_id(i) for i in ids]
        parsed_lighting: dict[str, int] = {}
        for k, v in (cfg.get("lighting_profile") or {}).items():
            parsed_lighting[str(k)] = _parse_id(v)
        parsed_accents: dict[str, list[int]] = {}
        for k, vs in (cfg.get("decor_accents") or {}).items():
            parsed_accents[str(k)] = [_parse_id(i) for i in vs]
        out[key.lower()] = {
            **cfg,
            "name": key.lower(),
            "_decor_map": parsed_decor,
            "_role_map": parsed_roles,
            "_lighting_map": parsed_lighting,
            "_accent_map": parsed_accents,
        }
    return out


def list_themes() -> list[str]:
    return sorted(load_themes().keys())


def get_theme(name: str) -> dict[str, Any]:
    themes = load_themes()
    key = (name or "").strip().lower()
    if key not in themes:
        raise ValueError(f"unknown area_theme '{name}' (available: {', '.join(sorted(themes))})")
    return themes[key]


def get_facade_profile(theme_name: str) -> dict[str, Any]:
    """Return regional facade/entry profile (window_set, trim_style, entry_style, apron, frontage, front_props)."""
    return dict(get_theme(theme_name).get("facade_profile") or {})


def get_lighting_profile(theme_name: str) -> dict[str, int]:
    """Return regional lighting static IDs (exterior_lamp, interior_light, wall_sconce)."""
    return dict(get_theme(theme_name).get("_lighting_map") or {})


def get_decor_accents(theme_name: str) -> dict[str, list[int]]:
    """Return regional interior decor accents (wall_hanging, floor_accent, storage_accent, table_accent)."""
    return {k: list(vs) for k, vs in (get_theme(theme_name).get("_accent_map") or {}).items()}


def get_room_program_biases(theme_name: str) -> dict[str, float]:
    """Return regional room/building program bias weights."""
    raw = get_theme(theme_name).get("room_program_biases") or {}
    return {str(k): float(v) for k, v in raw.items()}


def pick_program_for_theme(theme_name: str, candidates: list[str], seed: int = 1) -> str:
    """Deterministically pick a building/room program from `candidates` biased by regional weights."""
    if not candidates:
        raise ValueError("candidates must be non-empty")
    biases = get_room_program_biases(theme_name)
    weighted: list[str] = []
    for prog in candidates:
        w = max(1, int(round(biases.get(prog, 1.0) * 10)))
        weighted.extend([prog] * w)
    idx = _stable_index(int(seed), f"prog:{get_theme(theme_name)['name']}", len(weighted))
    return weighted[idx]


def _stable_index(seed: int, salt: Any, length: int) -> int:
    if length <= 1:
        return 0
    h = hashlib.blake2b(f"{seed}:{salt}".encode("utf-8"), digest_size=8).digest()
    return int.from_bytes(h, "little") % length


def pick_architectural_variant(theme_name: str, seed: int = 1) -> dict[str, Any]:
    theme = get_theme(theme_name)
    variants = theme.get("architectural_variants") or []
    if not variants:
        return {}
    idx = _stable_index(int(seed), f"arch:{theme['name']}", len(variants))
    return json.loads(json.dumps(variants[idx]))


def apply_theme_to_spec(spec: dict[str, Any], theme_name: str | None = None, *, override: bool = False) -> dict[str, Any]:
    """Return a copy of `spec` with regional architectural materials applied from `area_theme` + `seed`.

    When `override=False` (default when a spec already declares explicit materials in a preset), the theme
    replaces architectural keys so switching `area_theme` on any preset visibly transforms it into that region,
    while preserving shape/size/storeys/facing/seed/kind/name.
    """
    name = theme_name or spec.get("area_theme") or spec.get("theme")
    if not name:
        return dict(spec)
    seed = int(spec.get("seed", 1))
    variant = pick_architectural_variant(name, seed)
    out = dict(spec)
    out["area_theme"] = get_theme(name)["name"]

    # Clear optional finish/trim keys from previous material family before applying the new variant
    for opt_key in ("trim", "finish", "ground_walls", "foundation_look"):
        if opt_key not in variant and not override:
            out.pop(opt_key, None)

    for key in ARCH_KEYS:
        if key in variant:
            out[key] = variant[key]

    if "roof" in variant:
        spec_roof = dict(spec.get("roof") or {})
        var_roof = dict(variant["roof"])
        # Preserve explicit roof ridge or parapet flags if present, but apply themed material/style
        merged_roof = {**spec_roof, **var_roof}
        if "ridge" in spec_roof and merged_roof.get("style") == "gable":
            merged_roof["ridge"] = spec_roof["ridge"]
        out["roof"] = merged_roof

    if "yard_fence" in variant and out.get("yard"):
        if isinstance(out["yard"], dict):
            out["yard"] = {**out["yard"], "fence": variant["yard_fence"]}
        elif out["yard"] is True:
            out["yard"] = {"fence": variant["yard_fence"]}

    facade_prof = get_facade_profile(out["area_theme"])
    if "window_set" in facade_prof and ("windows" not in out or override):
        out["windows"] = {"set": int(facade_prof["window_set"])}
    if "apron" in facade_prof and ("apron" not in out or override):
        out["apron"] = facade_prof["apron"]
    if facade_prof.get("frontage") == "cargo" and ("frontage" not in out or override):
        out["frontage"] = "cargo"
    if "front_props" in facade_prof and not out.get("no_front_props") and ("front_props" not in out or override):
        out["front_props"] = list(facade_prof["front_props"])

    trim_style = facade_prof.get("trim_style")
    if trim_style == "half_timber" and out.get("walls") == "plaster":
        out.setdefault("trim", "timber")
    elif trim_style == "sandstone_carved":
        out.setdefault("columns", "sandstone")
        out.setdefault("foundation_look", "stone")
    elif trim_style == "brick_timber":
        out.setdefault("foundation_look", "brick")
    elif trim_style == "rough_log":
        out.setdefault("foundation_look", "stone")
        out.setdefault("columns", "stone")
    elif trim_style == "marble_pilaster":
        out.setdefault("columns", "marble")
        if out.get("walls") == "stone":
            out.setdefault("finish", "marble")
    elif trim_style == "woodland_log":
        out.setdefault("columns", "stone")

    entry_style = facade_prof.get("entry_style")
    if entry_style == "gable_porch":
        out.setdefault("apron", "cobble")
    elif entry_style == "arched_portico":
        out.setdefault("door", "metal")
        out.setdefault("apron", "cobble")
    elif entry_style == "canal_stoop":
        out.setdefault("apron", "cobble")
    elif entry_style == "heavy_timber":
        out.setdefault("door", "wood")
        out.setdefault("apron", "dirt")
    elif entry_style == "colonnade":
        out.setdefault("columns", "marble")
        out.setdefault("apron", "cobble")
    elif entry_style == "rustic_stoop":
        out.setdefault("door", "wood")
        out.setdefault("apron", "dirt")

    return out


_INTERIOR_LIGHT_IDS = frozenset({0x0B26, 0x0A26, 0x0A28})
_WALL_SCONCE_IDS = frozenset({0x0A0C, 0x09FD})
_EXTERIOR_LAMP_IDS = frozenset({0x0B20, 0x0B22, 0x0B24})
_WALL_HANGING_IDS = frozenset({0x0EA0, 0x0EA1, 0x0EA2, 0x0EA3, 0x0EA4, 0x0EA5, 0x0EA6, 0x0EA7, 0x156C, 0x156E, 0x158A, 0x1E5E})
_FLOOR_ACCENT_IDS = frozenset({0x0AA9, 0x0AB3, 0x0ABD, 0x0AC0, 0x0AD0})
_STORAGE_ACCENT_IDS = frozenset({0x0E40, 0x0E41, 0x0E42, 0x0E43, 0x0E77, 0x0E7F, 0x0E3D, 0x0B46, 0x0B48, 0x19B7, 0x0A97, 0x154D})
_TABLE_ACCENT_IDS = frozenset()


def swap_item_id(
    item_id: int,
    theme_name: str | None,
    *,
    seed: int = 1,
    salt: Any = "",
) -> int:
    """Rotate a single interior decor or lighting static ID for `theme_name` + `seed`."""
    if not theme_name:
        return item_id
    iid = int(item_id)
    if iid in part_ids():   # one half of an object: swapping it alone would cut the object in two
        return item_id
    theme = get_theme(theme_name)
    lighting = theme.get("_lighting_map") or {}
    if iid in _WALL_SCONCE_IDS and "wall_sconce" in lighting:
        return lighting["wall_sconce"]
    if iid in _INTERIOR_LIGHT_IDS and "interior_light" in lighting:
        return lighting["interior_light"]
    if iid in _EXTERIOR_LAMP_IDS and "exterior_lamp" in lighting:
        return lighting["exterior_lamp"]

    choices = theme["_decor_map"].get(iid)
    if not choices:
        accents = theme.get("_accent_map") or {}
        if iid in _WALL_HANGING_IDS:
            choices = accents.get("wall_hanging")
        elif iid in _FLOOR_ACCENT_IDS:
            choices = accents.get("floor_accent")
        elif iid in _STORAGE_ACCENT_IDS:
            choices = accents.get("storage_accent")
        elif iid in _TABLE_ACCENT_IDS:
            choices = accents.get("table_accent")
    choices = [c for c in choices or () if c not in part_ids()]
    if not choices:
        return item_id
    idx = _stable_index(int(seed), f"decor:{theme['name']}:{iid}:{salt}", len(choices))
    return choices[idx]


def apply_theme_to_statics(
    statics: list[tuple[Any, ...]],
    theme_name: str | None,
    *,
    seed: int = 1,
    kinds: tuple[str, ...] = ("furniture", "dressing", "light"),
) -> list[tuple[Any, ...]]:
    """Apply interior decor variant rotation across built statics tuples `(x, y, z, item, kind)`."""
    if not theme_name:
        return list(statics)
    get_theme(theme_name)  # validate early
    out: list[tuple[Any, ...]] = []
    for row in statics:
        x, y, z, item, kind = row[:5]
        if kind in kinds:
            new_item = swap_item_id(item, theme_name, seed=seed, salt=f"{x},{y},{z}")
            out.append((x, y, z, new_item, kind) + tuple(row[5:]))
        else:
            out.append(tuple(row))
    return out

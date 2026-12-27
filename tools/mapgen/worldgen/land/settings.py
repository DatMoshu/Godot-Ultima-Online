"""Land settings: one JSON file, every key {value, comment}."""
import json
from pathlib import Path

FILE = Path(__file__).resolve().with_name("settings.json")


def load(**changes):
    cfg = {key: entry["value"] for key, entry in json.loads(FILE.read_text(encoding="utf-8")).items()}
    unknown = sorted(set(changes) - set(cfg))
    if unknown:
        raise ValueError(f"unknown land settings: {unknown}")
    return {**cfg, **changes}

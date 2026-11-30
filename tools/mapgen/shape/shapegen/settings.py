"""Settings: one JSON file, every key {value, comment}. User files may give bare values."""
import hashlib
import json
from pathlib import Path

HERE = Path(__file__).resolve().parents[1]
DEFAULT_FILE = HERE / "settings.default.json"


def _values(raw):
    out = {}
    for key, entry in raw.items():
        if key.startswith("_"):
            continue
        out[key] = entry["value"] if isinstance(entry, dict) and "value" in entry else entry
    return out


def load(path=None):
    """Return the effective settings dict (defaults overridden by `path`)."""
    cfg = _values(json.loads(DEFAULT_FILE.read_text(encoding="utf-8")))
    if path:
        over = _values(json.loads(Path(path).read_text(encoding="utf-8")))
        unknown = sorted(set(over) - set(cfg))
        if unknown:
            raise ValueError(f"unknown settings keys: {unknown}")
        cfg.update(over)
    return cfg


def digest(cfg):
    return hashlib.sha256(json.dumps(cfg, sort_keys=True).encode()).hexdigest()

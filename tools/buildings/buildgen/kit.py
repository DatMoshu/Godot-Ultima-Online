"""GUO's multi kit (tools/multi) as the generator uses it: a turned description in, the structure's components out,
checked by the kit's validator. The roof and floor materials of data/roofs.json load next to GUO's wall styles; a
user's own or mined styles are left out, so a spec builds the same on every machine."""
from __future__ import annotations

import json
import sys
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[2]
for _p in (TOOLS, TOOLS / "multi"):
    if str(_p) not in sys.path:
        sys.path.append(str(_p))

import generate  # noqa: E402
import kit as multikit  # noqa: E402
import styles  # noqa: E402
import validate  # noqa: E402

ROOF_STYLES = Path(__file__).resolve().parent / "data" / "roofs.json"


class KitError(RuntimeError):
    pass


class Kit:
    """One style catalogue, reused for many requests."""

    def __init__(self):
        self.cat = styles.StyleCatalogue(styles.load_styles([ROOF_STYLES], None, False))

    def ask(self, op: str, *, desc: dict, window=None) -> dict:
        if op != "build_desc":
            raise KitError(f"kit: unknown op {op}")
        desc = json.loads(json.dumps(desc))
        self.cat.notes.clear()
        try:
            if window is not None:
                wall = desc["materials"]["wall"]
                sets = self.cat.style(wall).get("windows")
                if sets:
                    self.cat.set_window(wall, int(window) % len(sets))
            comps, side = generate.build(desc, self.cat)
        except generate.DescriptionError as e:
            raise KitError(f"kit: {e}") from e
        problems = validate.validate(comps, side, None)
        res = {"components": multikit.comps_out(comps), "notes": side["notes"] + list(self.cat.notes), "problems": problems,
               "centre": side["centre"], "storeys": side["storeys"], "roof_z": side["roof_z"], "stairs": side["local"]["stairs"],
               "local": side["local"]["storeys"]}
        return json.loads(json.dumps(res))              # plain lists, as every caller of the kit gets them

    def close(self) -> None:
        pass

    def __enter__(self):
        return self

    def __exit__(self, *exc):
        self.close()

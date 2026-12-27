"""What the generator needs from the user's UO client (read only) and the one table of tile numbers that goes with it."""
from __future__ import annotations

import json
import sys
from functools import lru_cache
from pathlib import Path

TOOLS = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(TOOLS))

from guo import load_config  # noqa: E402
from guo.uoread import TileData  # noqa: E402

FLAGS = {"wall": 0x10, "impassable": 0x40, "surface": 0x200, "bridge": 0x400, "roof": 0x10000000, "door": 0x20000000}
DATA = Path(__file__).resolve().parent / "data"


class ClientError(RuntimeError):
    """The client install cannot be used; the message is one plain sentence."""


def client_data() -> Path:
    """The configured UO install, checked for the files a building needs."""
    folder = load_config().client_data
    if not str(folder) or str(folder) == "." or not folder.is_dir():
        raise ClientError(f"No UO client found: set UO_CLIENT_DATA to your Ultima Online install folder (it is now '{folder}').")
    names = {f.name.lower() for f in folder.iterdir()}
    if "tiledata.mul" not in names or not ({"artlegacymul.uop", "art.mul"} & names):
        raise ClientError(f"'{folder}' is not a UO client: it needs tiledata.mul and the art files (set UO_CLIENT_DATA).")
    return folder


class Items:
    """tiledata's static entries as the generator reads them: items[id]["wall"], ["height"] ..."""

    def __init__(self, td: TileData):
        self.td, self.got = td, {}

    def __getitem__(self, item: int) -> dict:
        row = self.got.get(item)
        if row is None:
            t = self.td.static(item) or {"flags": 0, "height": 0, "name": ""}
            row = self.got[item] = {"height": t["height"], "name": t["name"], "flags": t["flags"],
                                    **{k: bool(t["flags"] & bit) for k, bit in FLAGS.items()}}
        return row

    def column(self, name: str) -> "Column":
        """One field of every item, indexed by item id."""
        return Column(self, name)


class Column:
    def __init__(self, items: Items, name: str):
        self.items, self.name = items, name

    def __getitem__(self, item: int):
        return self.items[item][self.name]


class Tiles:
    def __init__(self, td: TileData):
        self.item = Items(td)


@lru_cache(maxsize=1)
def tiledata() -> Tiles:
    return Tiles(TileData(client_data()))


@lru_cache(maxsize=1)
def part_ids() -> frozenset[int]:
    """Items that are one half of a two-tile object: never swapped or placed alone."""
    return frozenset(json.loads((DATA / "object_parts.json").read_text(encoding="utf-8"))["items"])

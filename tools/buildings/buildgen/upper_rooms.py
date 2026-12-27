"""What the upper rooms of a house are for. The programs draw walls, stairs and doors; upper_rooms.json says by house kind which rooms stand upstairs,
so a chapel has a scriptorium and a priest's room and not five stores ().

Rules: never the same room twice in a row; at most one room of goods in a house (a house of trade in goods, GOODS_HOUSES, may have two)."""
import json
from functools import lru_cache
from pathlib import Path

GOODS = frozenset({"store", "stores", "warehouse", "cellar"})
GOODS_HOUSES = frozenset({"warehouse"})
KEEP = frozenset({"hall", "landing", "clock_room"})                 # ways and works, not rooms to choose
SLEEPING = frozenset({"bedroom", "master_bedroom", "children_room", "guest_room", "guest_twin", "priest_room", "dormitory", "ward"})
MIN_CELLS = {"master_bedroom": 32, "dormitory": 32, "ward": 32}
MIN_SIDE = {"dining_room": 5, "meeting_room": 5, "mess": 6}         # a long table with its benches and a way round it


@lru_cache(1)
def table():
    return {k: v for k, v in json.loads(Path(__file__).with_suffix(".json").read_text(encoding="utf-8")).items() if k != "_"}


def plan_for(spec):
    """The plan of this house, or None for a kind that has none."""
    kind, t = str(spec.get("kind") or ""), table()
    keys = [f"shop_{spec.get('trade')}", "shop"] if kind == "shop" else [kind]
    if kind.startswith("house_") or spec.get("shape"):
        keys.append("house")
    plans = next((t[k] for k in keys if k in t), None)
    return plans and plans[int(spec.get("seed", 1)) % len(plans)]


def assign(spec, rooms):
    """Give each upper room its purpose. `rooms` (dicts of the plan) are changed in place; a spec that names its own `rooms` keeps them."""
    plan = plan_for(spec)
    if not plan or spec.get("rooms"):
        return rooms
    goods_left = 2 if spec.get("kind") in GOODS_HOUSES else 1
    left, used, before = list(plan), {}, None
    for r in sorted((r for r in rooms if r["storey"] > 0 and r["type"] not in KEEP), key=lambda r: r["storey"]):
        x0, y0, x1, y1 = r["box"]
        cells = (x1 - x0 + 1) * (y1 - y0 + 1)

        def suits(t):
            return t != before and cells >= MIN_CELLS.get(t, 0) and min(x1 - x0, y1 - y0) + 1 >= MIN_SIDE.get(t, 0) and (t not in GOODS or goods_left > 0)
        new = next((t for t in left if suits(t)), None)
        if new:
            left.remove(new)
        else:                                                       # more rooms than the plan: the least used once more
            new = min((t for t in dict.fromkeys(plan) if suits(t)), key=lambda t: used.get(t, 0), default=r["type"])
        goods_left -= new in GOODS
        used[new] = used.get(new, 0) + 1
        if r["name"].startswith(r["type"] + "_"):
            r["name"] = new + r["name"][len(r["type"]):]
        r["type"] = before = new
    return rooms

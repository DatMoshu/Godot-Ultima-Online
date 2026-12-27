"""A raised plinth: the building stands `height` z above the street on its own foundation, with a flight of steps
from the street up to its front entry. Civic and guild buildings often stand 6 to 12 z up.

The kit lays the ground floor at floor_z, one foundation course at floor_z - 7 and one row of entrance steps at
floor_z - 5; this adds foundation courses down to the street and continues the steps outward, one row per 5 z,
each standing on stone blocks.
"""
BLOCK = 0x7A3          # a 10-high stone stair block (the stone stair set's support)


def height(spec):
    p = spec.get("plinth", 0)
    return int(p.get("height", 0) if isinstance(p, dict) else p)


def fill(spec):
    p = spec.get("plinth", 0)
    return p.get("fill", True) if isinstance(p, dict) else True


def build(statics, desc, front, td, ground=0):
    """Extra statics for the plinth below the kit's foundation and steps. Returns (rows, info)."""
    z0 = desc.get("floor_z", 7)
    out = {"S": (0, 1), "N": (0, -1), "E": (1, 0), "W": (-1, 0)}[front["side"]]
    rows, info = [], {"courses": 0, "steps": 0}
    found = [(x, y, i) for x, y, z, i, k in statics if k == "structure" and z == z0 - 7 and td.item[i]["wall"]]
    zs = list(range(z0 - 12, ground, -5)) + [ground]
    for zz in zs:
        for x, y, i in found:
            rows.append((x, y, zz, i, "plinth"))
    info["courses"] = len(zs)
    steps = [(x, y, i) for x, y, z, i, k in statics if k == "structure" and z == z0 - 5
             and td.item[i]["surface"] and not td.item[i]["wall"]]
    # only the entry rows: steps outside the footprint on the front side
    k = 1
    while z0 - 5 - 5 * k + 5 > ground + 2:
        zk = z0 - 5 - 5 * k
        for x, y, i in steps:
            rows.append((x + out[0] * k, y + out[1] * k, zk, i, "steps"))
            info["steps"] += 1
        k += 1
    for j in range(k):
        zs_ = z0 - 5 - 5 * j
        zz = zs_ - 10
        while zz > ground - 10 and zs_ >= ground + 10:
            for x, y, i in steps:
                rows.append((x + out[0] * j, y + out[1] * j, max(zz, ground), BLOCK, "steps"))
            zz -= 10
    info["rows"] = k
    return rows, info

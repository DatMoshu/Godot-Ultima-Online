"""Facade pass over the kit's structure, in the building frame: swappable wall dressing the kit's four styles do
not offer. Timber framing on plaster, large glazed windows, a foundation of another material, double doors and
a window in each visible gable end. Every swap is piece for piece (same cell, same z, same run direction).
"""
from . import parts

# plaster run pieces (GUO plaster_tile) -> half-timbered pieces read from the Classic art
PLASTER = {"EW": 0x136, "NS": 0x137, "SE": 0x132}
TIMBER = {"EW": [0x128, 0x12E, 0x12C, 0x130], "NS": [0x129, 0x12F, 0x12D, 0x131], "SE": 0x127}
WINDOWS = {"plaster_tile": {"large": (0x154, 0x155), "tall": (0x156, 0x157), "small": (0x13A, 0x13B)}}
# foundation run sets: (EW, NS, SE corner, post)
FOUNDATION_SETS = {"brick": (0x42, 0x43, 0x41, 0x44), "stone": (0x63, 0x64, 0x65, 0x69)}
# wall finishes swapped piece for piece over a kit style (stone_tile run, corner, post, windows, parapet)
FINISHES = {"marble": {0x1CF: 0xF8, 0x1D0: 0xF9, 0x1D1: 0xFA, 0x1D2: 0xFB, 0x29A6: 0xFC, 0x29AA: 0xFD,
                       0x1E8: 0x2B5, 0x1E9: 0x2A5, 0x1EA: 0x2A6, 0x1EB: 0x2B8}}
GUO_FOUNDATION = {0x63: "EW", 0x64: "NS", 0x65: "SE", 0x66: "SE", 0x69: "post"}


def apply(statics, desc, spec, geo, marks, t):
    """statics: list of [x, y, z, item, kind]; returns (statics, notes)."""
    notes = []
    wall_mat = desc["materials"]["wall"]
    outer = set()
    for g in geo:
        fp = g["fp"]
        outer |= {c for c in fp if any((c[0] + dx, c[1] + dy) not in fp for dx in (-1, 0, 1) for dy in (-1, 0, 1))}
    z0 = desc.get("floor_z", 7)
    out = []
    timber = spec.get("trim") == "timber" and wall_mat == "plaster_tile"
    wins = WINDOWS.get(wall_mat)
    found = FOUNDATION_SETS.get(spec.get("foundation_look", ""))
    finish = FINISHES.get(spec.get("finish", ""), {})
    for s in statics:
        x, y, z, item, kind = s
        if kind == "structure":
            if finish and z >= z0 and item in finish:
                item = finish[item]
            if timber and (x, y) in outer and z >= z0:
                for run, base in PLASTER.items():
                    if item == base:
                        if run == "SE":
                            item = TIMBER["SE"]
                        else:
                            k = (x if run == "EW" else y) + z // 20
                            item = TIMBER[run][k % 2 if k % 4 else 2]
            if wins and item in (0x13A, 0x13B, 0x154, 0x155, 0x156, 0x157):
                ns = item in (0x13B, 0x155, 0x157)
                size = "large" if z < z0 + 20 else "tall"
                item = wins[size][1 if ns else 0]
            if found and item in GUO_FOUNDATION and z < z0:
                role = GUO_FOUNDATION[item]
                item = {"EW": found[0], "NS": found[1], "SE": found[2], "post": found[3]}[role]
        out.append([x, y, z, item, kind])
    return out, notes


def pair_doors(doors, pairs):
    """Two door cells side by side open as a pair: the east (or south) leaf swings the other way."""
    by = {(d["x"], d["y"]): d for d in doors}
    for a, b in pairs:
        da, db = by.get(tuple(a[:2])), by.get(tuple(b[:2]))
        if not da or not db:
            continue
        first, second = sorted([da, db], key=lambda d: (d["x"], d["y"]))
        base = second["item"] - 2 * parts.DOOR_FACINGS.index(second["facing"])
        facing = "EastCCW" if second["facing"] == "WestCW" else "NorthCCW" if second["facing"] == "SouthCW" else second["facing"]
        second["facing"] = facing
        second["item"] = base + 2 * parts.DOOR_FACINGS.index(facing)
    return doors

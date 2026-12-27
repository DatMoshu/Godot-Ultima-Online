"""Wall details as stock buildings have them: the window that belongs in each wall, and gable ends in full stone.

Counted over every Classic multi and Felucca's statics: brown fieldstone (0x1D0, 0x1D1) only ever stands beside
the windows 0x1D3 and 0x1D4 (176 of 176); the blue arrow loops 0xCA and 0xCB belong to granite (0xC8, 0xC9: 853). No stock
building fills a fieldstone gable at all, and stacks of 3-high coping read as another wall, so a stone or sandstone gable is laid
in the same 20-high courses as the wall, the top one slid down to end under the slope.
"""
import collections

# wall or window piece -> the window of its family that faces the same way
WINDOW = {0x1D0: 0x1D3, 0x1D1: 0x1D4, 0x128: 0x13A, 0x12E: 0x13A, 0x12C: 0x13A, 0x129: 0x13B, 0x12F: 0x13B, 0x92: 0x98, 0x91: 0x99,
          0x15F: 0x162, 0x160: 0x163, 0x34: 0x3B, 0x35: 0x3C, 0xC8: 0xCA, 0xC9: 0xCB, 0x1A: 0x22, 0x1B: 0x23}
for _w in list(WINDOW.values()):
    WINDOW[_w] = _w
WINDOW.update({0x154: 0x13A, 0x156: 0x13A, 0x155: 0x13B, 0x157: 0x13B, 0x15D: 0x162, 0x15C: 0x163, 0x24F4: 0x98, 0x24F5: 0x98})
FIELDSTONE = {0x1CF, 0x1D0, 0x1D1, 0x1D2}
SOUTH, EAST = 0x1D0, 0x1D1
FOREIGN = {0xCA: 0x1D3, 0xCB: 0x1D4}                 # granite loops in fieldstone
GLASS = {0x29A6: 0x1D3, 0x29AA: 0x1D4}               # stained glass: churches only
CHURCH = ("chapel", "cathedral")
COPING = {0x1E9: SOUTH, 0x1EA: EAST, 0x198: 0x15F, 0x197: 0x160}      # low course -> the full wall facing the same way
BLOCK = FIELDSTONE | {0x15E, 0x15F, 0x160, 0x161, 0x15A, 0x15B}


def _beside(at, x, y, z):
    return {i for a, b in ((1, 0), (-1, 0), (0, 1), (0, -1)) for i in at.get((x + a, y + b, z), ())}


def windows(statics, kind=""):
    """Swap every window that has no place in the wall it stands in."""
    at = collections.defaultdict(set)
    for x, y, z, i, _k in statics:
        at[x, y, z].add(i)
    swap = {**FOREIGN, **({} if kind in CHURCH else GLASS)}
    return [(x, y, z, swap[i] if i in swap and _beside(at, x, y, z) & FIELDSTONE else i, k) for x, y, z, i, k in statics]


def misfits(statics, kind=""):
    return [(x, y, z, hex(i)) for (x, y, z, i, k), n in zip(statics, windows(statics, kind)) if n[3] != i]


def gables(statics, is_roof):
    """Fieldstone and sandstone gable ends in whole courses. A cell with a window in the course below keeps the low pieces: a stone
    slid down over it would cover the glass."""
    low = collections.defaultdict(list)
    wall = collections.defaultdict(set)
    for x, y, z, i, _k in statics:
        if i in COPING:
            low[x, y, COPING[i]].append(z)
        wall[x, y].add((z, i))
    covered = {(x, y) for x, y, _z, i, _k in statics if is_roof(i)}
    out, gone = [], set()
    for (x, y, stone), zs in low.items():
        base, top = min(zs), max(zs) + 3
        if (x, y) not in covered or top - base <= 3:
            continue                                 # a parapet round a flat roof, or one course where a lower wing meets the house
        if not any(0 <= base - z - 20 <= 1 and i in BLOCK | set(WINDOW) | set(GLASS) for z, i in wall[x, y]):
            continue                                 # coping on a parapet or a chimney, not a gable
        glass = any(0 <= base - z - 20 <= 1 and (i in WINDOW and i not in BLOCK) or z + 20 == base and i in GLASS for z, i in wall[x, y])
        if glass and top - base < 20:
            continue
        gone.add((x, y, stone))
        z = base
        while z + 20 <= top:
            out.append((x, y, z, stone, "structure"))
            z += 20
        if z < top:
            out.append((x, y, top - 20, stone, "structure"))
    return [s for s in statics if s[3] not in COPING or (s[0], s[1], COPING[s[3]]) not in gone] + out

"""Turns a wall's own art into upright planes.

UO paints a wall as a slanted strip: its foot follows one of the tile's edges on screen. A point (fx, fy) of
the tile, 0..1 each way, sits at

    column = (fx - fy) * 22             from the middle of the art
    row    = bottom - 44 + (fx + fy) * 22 - 4 * z

so the foot of a wall standing on the line fy = c is  row = bottom + column + 44 * (c - 1),  and on fx = c it is
row = bottom - column + 44 * (c - 1). Finding which of the two a piece of art follows gives the plane, and the same
formulas give every corner of that plane its pixel. Paint above the height in tiledata is the wall's top seen from
above: it becomes a level strip as deep as it was painted, so it tucks under a floor or roof as the real one does.
The art is used as it is: from UO's own angle the result is the original picture, and from any other angle
neighbouring pieces meet in one straight wall.
"""

from __future__ import annotations

from dataclasses import dataclass

from pack import Quad

TILE = 22
MIN_COLUMNS = 8          # fewer is a post or an ornament: leave it to the original art
SLACK = 2.0              # pixels a foot may stray from its line (rough stone, dithered edges)
MAX_TOP = 24             # pixels of painted top; more than half a tile is something else
ALONG_X, ALONG_Y = "x", "y"


@dataclass
class Plane:
    axis: str            # the tile axis it runs along
    at: float            # where it stands on the other axis, 0..1
    first: int           # columns of the art it takes
    last: int


def _columns(width: int, height: int, art: list[int]) -> dict[int, tuple[int, int]]:
    """Top row and foot (one past the lowest row) of every column with paint."""
    found = {}
    for x in range(width):
        rows = [y for y in range(height) if art[y * width + x]]
        if rows:
            found[x] = (rows[0], rows[-1] + 1)
    return found


def _line(axis: str, at: float, width: int, height: int, column: float) -> float:
    """The foot's row at a column (both in the art's own pixels)."""
    return height + (1 if axis == ALONG_X else -1) * (column - width / 2) + 44 * (at - 1)


def _fit(columns: dict[int, tuple[int, int]], width: int, height: int) -> Plane | None:
    if len(columns) < MIN_COLUMNS:
        return None
    best = None
    for axis in (ALONG_X, ALONG_Y):
        strays = sorted(foot - _line(axis, 1, width, height, x + .5) for x, (_, foot) in columns.items())
        middle = strays[len(strays) // 2]
        close = sum(abs(s - middle) <= SLACK for s in strays) / len(strays)
        if best is None or close > best[0]:
            best = (close, axis, 1 + middle / 44)
    close, axis, at = best
    if close < .6 or not -.1 <= at <= 1.1:
        return None
    # The strip is the run of columns that stand on the line, inside the tile. What sticks out beyond it is the
    # painted top or an ornament.
    sign = 1 if axis == ALONG_X else -1
    good = [x for x, (_, foot) in sorted(columns.items())
            if abs(foot - _line(axis, at, width, height, x + .5)) <= SLACK + 1
            and -.03 <= sign * (x + .5 - width / 2) / TILE + at <= 1.03]
    if len(good) < MIN_COLUMNS:
        return None
    return Plane(axis, min(1.0, max(0.0, at)), good[0], good[-1])


def planes(width: int, height: int, art: list[int]) -> list[Plane]:
    """One plane, two for a corner piece, or none when the art does not stand on a tile edge."""
    columns = _columns(width, height, art)
    half = [{x: c for x, c in columns.items() if (x + .5 < width / 2) == left} for left in (True, False)]
    fitted = [_fit(side, width, height) for side in half]
    if all(fitted) and fitted[0].axis != fitted[1].axis:
        return fitted
    whole = _fit(columns, width, height)
    if whole:
        return [whole]
    if any(p is None and len(side) >= MIN_COLUMNS for p, side in zip(fitted, half)):
        return []
    return [p for p in fitted if p]


def quads(plane: Plane, width: int, height: int, art: list[int], tall: int, colour) -> list[Quad]:
    """The upright face and, where the art shows one, the level top. `tall` is the height in tiledata."""
    sign = 1 if plane.axis == ALONG_X else -1
    middle = width / 2

    def foot(column: float) -> float:
        return _line(plane.axis, plane.at, width, height, column)

    # Take the strip out to the tile's edge where the paint stops a pixel or two short, so neighbours touch.
    first, last = float(plane.first), float(plane.last + 1)
    for edge in (0.0, 1.0):
        column = middle + sign * (edge - plane.at) * TILE
        if abs(column - first) <= 3:
            first = column
        if abs(column - last) <= 3:
            last = column

    top, low = 0.0, 0.0
    for x in range(plane.first, plane.last + 1):
        rows = [y for y in range(height) if art[y * width + x]]
        if rows:
            top = max(top, foot(x + .5) - rows[0])
            low = max(min(low, foot(x + .5) - (rows[-1] + 1)), -4.0)
    deep = top - 4 * tall
    deep = deep if tall and 2 <= deep <= MAX_TOP else 0.0
    face = top - deep

    # The level top reaches back from the face: 22 columns and 22 rows for every tile of depth.
    reach = deep / 44 * TILE
    left = int(min(first, first + sign * reach) // 1)
    right = int(-(-max(last, last + sign * reach) // 1))
    above = int((min(foot(first), foot(last)) - top) // 1) - 1
    below = int(-(-(max(foot(first), foot(last)) - low) // 1))
    cell = []
    for y in range(above, below):
        line = []
        for x in range(left, right):
            # Beside the strip repeat its nearest column, following the slant; above it take the art as painted.
            inside = min(max(x, plane.first), plane.last)
            value = 0
            if 0 <= y < height and 0 <= x < width and foot(x + .5) - y > face:
                value = art[y * width + x]
            if not value:
                row = y + sign * (inside - x)
                value = art[row * width + inside] if 0 <= row < height else 0
                if not value and 0 < row <= height:
                    value = art[(row - 1) * width + inside]  # one more row at the foot hides the ground's seam
            line.append(colour(value))
        cell.append(line)

    def corner(column: float, lift: float, back: float) -> tuple[tuple[float, float, float], tuple[float, float]]:
        a, b = (sign * (column - middle) / TILE + plane.at) * TILE, (plane.at - back / 44) * TILE
        point = (a, b, lift / 4) if plane.axis == ALONG_X else (b, a, lift / 4)
        return point, (column + sign * back / 2 - left, foot(column) - lift - back / 2 - above)

    def surface(points, normal) -> Quad:
        made = [corner(*p) for p in points]
        return Quad([m[0] for m in made], [m[1] for m in made], normal, cell)

    outward = (0, 127, 0) if plane.axis == ALONG_X else (127, 0, 0)
    made = [surface([(first, low, 0), (last, low, 0), (last, face, 0), (first, face, 0)], outward)]
    if deep:
        made.append(surface([(first, face, 0), (last, face, 0), (last, face, deep), (first, face, deep)], (0, 0, 127)))
    return made

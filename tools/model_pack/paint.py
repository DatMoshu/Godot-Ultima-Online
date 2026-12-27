"""Finds, for every face of a model, the place in UO's own art that paints it. Coordinates are all it gives: which
pixels of the art are painted helps to choose them, and no colour is read.

UO paints every object to one projection (docs/data_formats.md, "Shapes read from art"), so a face UO's camera sees has
its paint at a known place. A face it does not see borrows one: from the face its author named, the face across from it,
or the largest visible face of the same part.
"""

from __future__ import annotations

from dataclasses import dataclass

import numpy as np

from shapes import MARGIN, OPAQUE, TWO_SIDED, Face

TOWARDS = np.array([1, 1, .5])      # along this line a point keeps its pixel and comes nearer to UO's camera
OWN, LEND = .5, .3                  # the share of a face that must be visible to use its own paint, and to lend it
SLOPE, GABLE = 12, 13     # roles, see ROLES in run.py
COVERED = .9        # a model whose drawing covers this much of what UO shows needs no such samples
PAINTED = .6        # a solid face needs this share of its place painted, or it takes a sample of the material


@dataclass
class Rule:
    """The author's word on a face: self, mirror, sibling, swatch or flat (UltimateAssets, KitMesh.cs)."""

    kind: str = "self"
    graphic: int = 0
    turns: int = 0
    face: int = -2
    swatch: tuple[int, int, int, int] = (0, 0, 0, 0)


@dataclass
class Plane:
    corners: np.ndarray
    role: int = 0
    opaque: bool = True
    two_sided: bool = False
    part: int = 0
    paint: Rule = None
    fallback: Rule = None
    normal: np.ndarray = None

    def __post_init__(self) -> None:
        a, b = self.corners, np.roll(self.corners, -1, 0)
        n = np.array([((a[:, 1] - b[:, 1]) * (a[:, 2] + b[:, 2])).sum(), ((a[:, 2] - b[:, 2]) * (a[:, 0] + b[:, 0])).sum(),
                      ((a[:, 0] - b[:, 0]) * (a[:, 1] + b[:, 1])).sum()])
        length = np.linalg.norm(n)
        self.normal = n / length if length > 1e-9 else np.zeros(3)


# Places spread evenly over a triangle, as shares of its corners
SAMPLES = np.array([(1 - s - t, s, t) for s in np.arange(.05, 1, .1) for t in np.arange(.05, 1, .1) if s + t < 1])


def project(points: np.ndarray, size: tuple[int, int]) -> np.ndarray:
    x, y, z = points[..., 0], points[..., 1], points[..., 2]
    return np.stack([size[0] / 2 + x - y, size[1] - 44 + x + y - 4 * z], -1)


def visible(planes: list[Plane], size: tuple[int, int]) -> np.ndarray:
    """The share of each face that UO's camera sees, one sample per pixel. Faces turned away have none."""
    flat = [project(p.corners, size) for p in planes]
    low = np.floor(np.min([f.min(0) for f in flat], 0)).astype(int)
    wide, tall = np.ceil(np.max([f.max(0) for f in flat], 0)).astype(int) - low + 1
    near, owner = np.full((tall, wide), -np.inf), np.full((tall, wide), -1)
    area = np.zeros(len(planes))
    for i, (plane, f) in enumerate(zip(planes, flat)):
        facing = plane.normal @ TOWARDS
        if facing < 1e-3 and not (plane.two_sided and abs(facing) >= 1e-3):
            continue
        depth = plane.corners.sum(1)
        for k in range(1, len(f) - 1):
            (ax, ay), (bx, by), (cx, cy) = tri = f[[0, k, k + 1]] - low
            whole = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay)
            if abs(whole) < 1e-9:
                continue
            (x0, y0), (x1, y1) = np.floor(tri.min(0)).astype(int), np.ceil(tri.max(0)).astype(int)
            x, y = np.meshgrid(np.arange(x0, x1) + .5, np.arange(y0, y1) + .5)
            s = ((x - ax) * (cy - ay) - (cx - ax) * (y - ay)) / whole
            t = ((bx - ax) * (y - ay) - (x - ax) * (by - ay)) / whole
            inside = (s >= 0) & (t >= 0) & (s + t <= 1)
            area[i] += inside.sum()
            z = depth[0] + s * (depth[k] - depth[0]) + t * (depth[k + 1] - depth[0])
            front = inside & (z > near[y0:y1, x0:x1])
            near[y0:y1, x0:x1][front] = z[front]
            owner[y0:y1, x0:x1][front] = i
    seen = np.bincount(owner[owner >= 0], minlength=len(planes))
    return np.where(area > 0, seen / np.maximum(area, 1), 0)


def _upright(normal: np.ndarray) -> bool:
    return abs(normal[2]) < .9


def _spread(points: np.ndarray, normal: np.ndarray) -> np.ndarray:
    """Places on a face as 0..1 along it and 0..1 up it (or 0..1 each way on a level one)."""
    if _upright(normal):
        along = np.cross(normal, [0, 0, 1])
        places = np.stack([points @ (along / np.linalg.norm(along)), points[:, 2]], -1)
    else:
        places = points[:, :2]
    low, high = places.min(0), places.max(0)
    return (places - low) / np.maximum(high - low, 1e-5)


def _covers(face: Plane, other: Plane) -> bool:
    """Whether the other face, moved straight through the object, lands on this one."""
    at = other.corners - ((other.corners - face.corners[0]) @ face.normal)[:, None] * face.normal
    return bool((at >= face.corners.min(0) - .5).all() and (at <= face.corners.max(0) + .5).all())


def _onto(points: np.ndarray, normal: np.ndarray, target: Plane) -> np.ndarray:
    """The places on the target face whose paint these points borrow."""
    if abs(normal @ target.normal) > .9:        # across from it, or level with it: straight through
        at = points - ((points - target.corners[0]) @ target.normal)[:, None] * target.normal
        inside = (at >= target.corners.min(0) - .5).all() and (at <= target.corners.max(0) + .5).all()
        if inside:
            return at
    share = _spread(points, normal)
    low, high = target.corners.min(0), target.corners.max(0)
    if _upright(target.normal):
        along = np.cross(target.normal, [0, 0, 1])
        along /= np.linalg.norm(along)
        reach = target.corners @ along
        wide = reach.max() - reach.min()
        if _upright(normal):
            # A narrow side takes a strip as wide as itself, not the whole face squeezed.
            across = points @ (np.cross(normal, [0, 0, 1]) / np.linalg.norm(np.cross(normal, [0, 0, 1])))
            wide = min(wide, np.ptp(across))
        at = np.outer((reach.min() + reach.max() - wide) / 2 + share[:, 0] * wide, along)
        at += np.outer(np.full(len(points), target.corners[0] @ np.array([*target.normal[:2], 0])), [*target.normal[:2], 0]) \
            / max(1e-9, target.normal[:2] @ target.normal[:2])
        level = _upright(normal) and points[:, 2].min() >= low[2] - .1 and points[:, 2].max() <= high[2] + .1
        at[:, 2] = points[:, 2] if level else low[2] + share[:, 1] * (high[2] - low[2])
        return at
    at = np.empty((len(points), 3))
    at[:, :2] = low[:2] + share * (high[:2] - low[:2])
    n = target.normal
    at[:, 2] = target.corners[0, 2] - ((at[:, :2] - target.corners[0, :2]) @ n[:2]) / n[2]
    return at


def painted_share(pixels: np.ndarray, mask: np.ndarray) -> float:
    """How much of a face lies on pixels UO painted. `mask` says which those are."""
    tall, wide = mask.shape
    found = whole = 0.0
    for k in range(1, len(pixels) - 1):
        a, b, c = pixels[0], pixels[k], pixels[k + 1]
        area = abs((b[0] - a[0]) * (c[1] - a[1]) - (c[0] - a[0]) * (b[1] - a[1]))
        at = np.floor(SAMPLES @ np.array([a, b, c])).astype(int)
        inside = (at >= 0).all(1) & (at[:, 0] < wide) & (at[:, 1] < tall)
        found += area * mask[at[inside, 1], at[inside, 0]].sum() / len(at)
        whole += area
    return found / whole if whole > 1e-6 else 1.0


def sample(mask: np.ndarray) -> tuple[int, int, int, int]:
    """The largest rectangle UO painted without a gap, as column, row, width and height: a clean piece of material."""
    best, heights = (0, 0, 0, 0), np.zeros(mask.shape[1] + 1, int)
    for y, row in enumerate(mask):
        heights[:-1] = np.where(row, heights[:-1] + 1, 0)
        stack = []
        for x, height in enumerate(heights):
            start = x
            while stack and stack[-1][1] >= height:
                start, tall = stack.pop()
                if (x - start) * tall > best[2] * best[3]:
                    best = start, y - tall + 1, x - start, tall
            stack.append((start, height))
    return best


def _within(pixels: np.ndarray, size: tuple[int, int]) -> np.ndarray:
    """Moves a place that lies too far outside the art back in, and shrinks it if it is larger than the art."""
    out = pixels.copy()
    for axis in (0, 1):
        low, high, limit = pixels[:, axis].min(), pixels[:, axis].max(), size[axis]
        if low >= -MARGIN and high <= limit + MARGIN:
            continue
        if high - low > limit:
            out[:, axis] = (pixels[:, axis] - low) * limit / (high - low)
        else:
            out[:, axis] += max(0, -low) - max(0, high - limit)
    return out


def plan(graphic: int, planes: list[Plane], sizes: dict[int, tuple[int, int]],
         finish: dict[str, tuple[int, int, int, int, int]] | None = None, painted=None, roof: bool = False) -> list[Face]:
    """
    Every face with its paint. `sizes` holds the width and height of the art each graphic has in the UO files, and
    `finish` a stretch of art for each part of a model that UO's picture cannot paint (finishes.json). `painted` gives
    for a graphic which of its pixels UO painted. Where a solid face would miss them, the client could only drag the
    nearest pixels along, which shows as streaks, so such a face takes a sample of the material instead.
    """
    if not any(p.normal.any() for p in planes):
        return []
    size, seen = sizes[graphic], visible(planes, sizes[graphic])
    area = np.array([np.ptp(project(p.corners, size), 0).prod() for p in planes])
    normals = np.array([p.normal for p in planes])
    parts = np.array([p.part for p in planes])
    middles = np.array([p.corners.mean(0) for p in planes])
    extents = np.array([np.ptp(p.corners, 0) for p in planes]) * [1, 1, 4]      # in pixels: a height unit is four

    def broad(i: int) -> np.ndarray:
        """The faces not much smaller than this one. Stretched over it, a few pixels become stripes."""
        return (np.sort(extents, 1)[:, 1:] >= .35 * np.sort(extents[i])[1:]).all(1)

    def inside(points: np.ndarray) -> float:
        """How much of the place these points have in the picture lies within its frame."""
        at = project(points, size)
        low, high = at.min(0), at.max(0)
        return float(np.prod(np.clip(np.minimum(high, size) - np.maximum(low, 0), 0, None) / np.maximum(high - low, 1e-5)))

    # A face UO's camera sees, but whose place is outside the picture, has no paint of its own.
    seen = np.where([inside(p.corners) < .4 for p in planes], 0, seen)
    if painted:
        # Only for a model that reaches past its drawing. Where the two agree, a small face at the rim is no reason to
        # look elsewhere: a window would take scraps of its frame.
        shares = np.array([painted_share(project(p.corners, size), painted(graphic)) for p in planes])
        if (shares * area * seen).sum() >= COVERED * (area * seen).sum():
            painted = None
    if painted:
        bare = [p.opaque and painted_share(project(p.corners, size), painted(graphic)) < PAINTED for p in planes]
        seen = np.where(bare, 0, seen)
    lends = seen >= LEND

    def across(i: int) -> int | None:
        """The visible face opposite this one, of about its size and right across from it."""
        fits = lends & (normals @ normals[i] < -.9) & broad(i)
        for k in np.flatnonzero(fits):
            fits[k] = _covers(planes[k], planes[i])
        if not fits.any():
            return None
        def flat(v):        # without what lies along the normal
            return np.linalg.norm(v - np.outer(v @ normals[i], normals[i]), axis=1)
        away = flat(middles - middles[i]) + flat(extents - extents[i]) / 2 + 4 * (parts != parts[i])
        best = int(np.argmin(np.where(fits, away, np.inf)))
        return best if away[best] <= max(6, np.linalg.norm(extents[i]) / 2) else None

    def largest(i: int) -> int | None:
        """The largest face to cut a swatch from. One in full view first: what is half hidden is usually an inside."""
        for fits in ((seen >= .8) & (parts == parts[i]), seen >= .8, lends):
            fits = fits & broad(i)
            if fits.any():
                # Upright faces look like upright ones: planks and bricks run the same way.
                alike = np.array([_upright(n) == _upright(normals[i]) for n in normals])
                return int(np.argmax(np.where(fits, area * seen * (1 + 3 * alike), -1)))
        return None

    def borrow(i: int, k: int | None) -> tuple[int, np.ndarray] | None:
        if k is None or k == i or not lends[k]:
            return None
        return graphic, project(_onto(planes[i].corners, normals[i], planes[k]), size)

    low, high = np.min([p.corners.min(0) for p in planes], 0), np.max([p.corners.max(0) for p in planes], 0)

    def reflect(i: int) -> tuple[int, np.ndarray]:
        """The whole object's near side, mirrored: what a face shows when no single face can lend it paint."""
        points = planes[i].corners.copy()
        for axis in (0, 1):
            if normals[i][axis] < -.3:
                points[:, axis] = high[axis] - (points[:, axis] - points[:, axis].min())
        if normals[i][2] < -.3:
            points[:, 2] = high[2]
        return graphic, project(points, size)

    def own(i: int) -> tuple[int, np.ndarray]:
        return graphic, project(planes[i].corners, size)

    def sheet(i: int) -> tuple[int, np.ndarray] | None:
        """The other side of something thin, such as a sail: whatever is painted right behind this place."""
        gap = np.linalg.norm(middles - middles[i], axis=1)
        fits = lends & (normals @ normals[i] < -.7) & (gap < 4)
        if not fits.any():
            return None
        k = int(np.argmin(np.where(fits, gap, np.inf)))
        n, points = normals[k], planes[i].corners
        return graphic, project(points - ((points - planes[k].corners[0]) @ n)[:, None] * n, size)

    def follow(i: int, rule: Rule) -> tuple[int, np.ndarray] | None:
        points = planes[i].corners
        if rule.kind == "mirror":
            if rule.face == -1:
                return own(i) if seen[i] > .15 else None
            return borrow(i, across(i) if rule.face == -2 else rule.face if rule.face < len(planes) else None)
        if rule.kind == "sibling" and rule.graphic in sizes:
            for _ in range(rule.turns % 4):
                points = np.stack([22 - points[:, 1], points[:, 0], points[:, 2]], -1)
            return rule.graphic, project(points, sizes[rule.graphic])
        if rule.kind == "swatch":
            x, y, w, h = rule.swatch
            source = rule.graphic or graphic
            if not w or source not in sizes:
                return borrow(i, largest(i)) if not w else None
            if min(w, h) < 4 and rule is planes[i].fallback and np.sort(extents[i])[1] > 6:
                return None     # a pixel or two for want of better: a large side would become one flat colour
            share = _spread(points, normals[i])
            reach = np.minimum(np.ptp(project(points, size), 0), [w, h])
            return source, np.array([x, y]) + share * [1, -1] * reach + [0, reach[1]]
        return None

    def finished(i: int) -> tuple[int, np.ndarray] | None:
        """A place in the stretch of art that finishes this part, spread over the whole part so that no seam shows."""
        stretch = finish.get(str(planes[i].part), finish.get("*"))
        if not stretch:
            return None         # this part does stand where the picture shows it
        source, x, y, w, h = stretch
        whole = np.concatenate([p.corners for p in planes if p.part == planes[i].part])
        start, reach = whole.min(0), np.maximum(np.ptp(whole, 0), 1e-5)
        wide = int(reach[1] > reach[0])
        share = (planes[i].corners - start) / reach
        return source, np.stack([x + w * share[:, wide], y + h * (1 - share[:, 2])], -1)

    def rim(i: int) -> tuple[int, np.ndarray] | None:
        """The cut edge of a roof piece: the straw or shingles right beside it, so that both sides of a ridge keep their light."""
        gap = np.linalg.norm((middles - middles[i]) * [1, 1, 4], axis=1)
        slopes = lends & np.array([p.role == SLOPE for p in planes])
        if planes[i].role != GABLE or not slopes.any():
            return None
        k = int(np.argmin(np.where(slopes, gap, np.inf)))
        n, points = normals[k], planes[i].corners
        at = points - ((points - planes[k].corners[0]) @ n)[:, None] * n
        return graphic, project(middles[k] + .85 * (at - middles[k]), size)

    def material(i: int) -> tuple[int, np.ndarray] | None:
        """A clean piece of the object's own art, no larger than the face so that its pixels keep their size."""
        x, y, w, h = sample(painted(graphic))
        if min(w, h) < 4:
            return None
        reach = np.minimum(np.maximum(np.ptp(project(planes[i].corners, size), 0), 1), [w, h])
        return graphic, np.array([x, y]) + _spread(planes[i].corners, normals[i]) * [1, -1] * reach + [0, reach[1]]

    faces = []
    for i, plane in enumerate(planes):
        if not plane.normal.any():
            continue        # a sliver; it keeps its number, because rules name faces by number
        found = finished(i) if finish else rim(i) if roof else None
        if found:
            pass
        elif plane.paint.kind != "self":
            found = follow(i, plane.paint)
        elif seen[i] >= OWN:
            found = own(i)
        found = found or follow(i, plane.fallback)
        if found is None and seen[i] > .15:
            found = own(i)
        # A whole back takes a plain side of the object. Anything smaller shows the near side, mirrored.
        whole = (np.sort(extents[i])[1:] >= .8 * np.sort((high - low) * [1, 1, 4] * (np.abs(normals[i]) < .5))[1:]).all()
        art, pixels = found or borrow(i, across(i)) or sheet(i) or (borrow(i, largest(i)) if whole else None) or reflect(i)
        if painted and plane.opaque and painted_share(_within(pixels, sizes[art]), painted(art)) < PAINTED:
            art, pixels = material(i) or (art, pixels)
        flags = OPAQUE * plane.opaque | TWO_SIDED * plane.two_sided
        faces.append(Face(plane.role, flags, art, [tuple(p) for p in plane.corners], [tuple(p) for p in _within(pixels, sizes[art])]))
    return faces

"""Work on whole-map layers in strips of rows, on up to six threads.

A strip fits the processor's cache, so even one thread does it several times faster than a whole layer at once, and no step
needs whole-map working copies. The filters give the same values as the SciPy call named in each; the ones with a reach or a
limit look no further than that, which is what makes them fast.
"""
import os
from concurrent.futures import ThreadPoolExecutor
from math import isqrt
from types import SimpleNamespace

import numpy as np
from scipy import ndimage, sparse
from scipy.sparse import csgraph

_POOL = ThreadPoolExecutor(min(6, os.cpu_count() or 1))     # with the two helpers of pieces.py eight at most
_CELLS = 1 << 18    # cells in one strip


def strips(w, h, work):
    """work(y0, y1) for every strip of rows; what each returns, from top to bottom. Not to be called from inside a strip."""
    rows = max(8, _CELLS // w)
    if h <= rows:
        return [work(0, h)]
    return each(range(0, h, rows), lambda y: work(y, min(h, y + rows)))


def each(items, work):
    """[work(item) for every item], on the same threads."""
    return list(_POOL.map(work, items))


class Layers:
    """The layers of one map by name, each [y, x]."""

    def __init__(self, w, h, **layers):
        self.w, self.h = w, h
        self.__dict__.update(layers)

    def new(self, **kinds):
        """Empty (zero) layers: new(land=bool, height=np.int16)."""
        self.__dict__.update({name: np.zeros((self.h, self.w), kind) for name, kind in kinds.items()})

    def rows(self, work):
        """work(s) for every strip: s has the strip's part of each layer under the same name, and y0, y1 and ys (its rows)."""
        layers = {name: v for name, v in vars(self).items() if isinstance(v, np.ndarray)}
        return strips(self.w, self.h, lambda y0, y1: work(SimpleNamespace(y0=y0, y1=y1, ys=np.arange(y0, y1, dtype=np.float64), **{name: v[y0:y1] for name, v in layers.items()})))


# --- reach: how many cells sideways a shape spans, by the rows up or down from its middle ----------------------------

def disc(square):
    """Cells whose squared distance from the middle is at most `square`."""
    return [isqrt(square - dy * dy) for dy in range(isqrt(square) + 1)]


def diamond(n):
    """n steps to a side neighbour: ndimage's default shape with iterations=n."""
    return list(range(n, -1, -1))


def box(n):
    """n steps to any of the eight neighbours."""
    return [n] * (n + 1)


def near(mask, reach, outside=False):
    """Cells with a set cell inside `reach`: ndimage.binary_dilation. outside: cells beyond the map count as set."""
    h, w = mask.shape
    across, out = np.empty((h, w), np.uint8 if reach[0] < 128 else np.uint16), np.empty((h, w), bool)
    strips(w, h, lambda y0, y1: _sideways(mask[y0:y1], reach[0], outside, across[y0:y1]))

    def work(y0, y1):
        seen = across[y0:y1] <= reach[0]
        for dy in range(1, len(reach)):
            top, bottom = max(y0, dy), min(y1, h - dy)
            if top < y1:
                seen[top - y0:] |= across[top - dy:y1 - dy] <= reach[dy]
            if bottom > y0:
                seen[:bottom - y0] |= across[y0 + dy:bottom + dy] <= reach[dy]
            if outside:
                seen[:max(0, dy - y0)] = True
                seen[max(0, h - dy - y0):] = True
        out[y0:y1] = seen
    strips(w, h, work)
    return out


def opened(mask, reach):
    """ndimage.binary_opening: what is left when nothing thinner than the shape may stay."""
    return near(~near(~mask, reach, True), reach)


def closed(mask, reach):
    """ndimage.binary_closing."""
    return ~near(~near(mask, reach), reach, True)


def distance(mask, limit, dtype=np.float32):
    """How far each cell is from the nearest set cell: ndimage.distance_transform_edt(~mask); inf beyond `limit` cells."""
    h, w = mask.shape
    kind = np.uint16 if limit <= 181 else np.uint32
    far = np.iinfo(kind).max - limit * limit
    square = np.append(np.arange(limit + 1) ** 2, far).astype(kind)
    beside, out = np.empty((h, w), kind), np.empty((h, w), dtype)

    def rows(y0, y1):
        across = np.empty((y1 - y0, w), np.uint8 if limit < 128 else np.uint16)
        _sideways(mask[y0:y1], limit, False, across)
        np.take(square, across, out=beside[y0:y1], mode="clip")

    def work(y0, y1):
        if beside[max(0, y0 - limit):y1 + limit].min() == far:
            out[y0:y1] = np.inf
            return
        best = beside[y0:y1].copy()
        for dy in range(1, limit + 1):
            if dy % 8 == 1 and dy * dy >= best.max():
                break
            top, bottom = max(y0, dy), min(y1, h - dy)
            if top < y1:
                np.minimum(best[top - y0:], beside[top - dy:y1 - dy] + kind(dy * dy), out=best[top - y0:])
            if bottom > y0:
                np.minimum(best[:bottom - y0], beside[y0 + dy:bottom + dy] + kind(dy * dy), out=best[:bottom - y0])
        out[y0:y1] = np.where(best > limit * limit, np.inf, np.sqrt(best.astype(dtype)))
    strips(w, h, rows)
    strips(w, h, work)
    return out


def nearest(mask, y, x, limit=None):
    """The nearest set cell (y, x) of each of these cells: the one ndimage.distance_transform_edt names, so of equally near
    ones the leftmost, then the upper. (-1, -1) where none lies within `limit` cells; without a limit `mask` needs a set cell."""
    h, w = mask.shape
    to_y, to_x, left = np.full(len(y), -1), np.full(len(y), -1), np.arange(len(y))
    inner, outer = 0, limit or 8
    while len(left) and inner != limit:
        dy, dx = np.mgrid[-outer:outer + 1, -outer:outer + 1].reshape(2, -1)
        square = dy * dy + dx * dx
        ring = np.flatnonzero((square > inner * inner) & (square <= outer * outer))
        ring = ring[np.lexsort((dy[ring], dx[ring], square[ring]))]
        while len(left) and len(ring):
            now, ring = np.split(ring, [max(4, _CELLS // len(left))])
            at_y, at_x = y[left, None] + dy[now], x[left, None] + dx[now]
            hit = np.take(mask, at_y * w + at_x, mode="clip") & (at_y >= 0) & (at_y < h) & (at_x >= 0) & (at_x < w)
            first = hit.argmax(1)
            got = np.flatnonzero(hit[np.arange(len(left)), first])
            to_y[left[got]], to_x[left[got]] = at_y[got, first[got]], at_x[got, first[got]]
            left = np.delete(left, got)
        inner, outer = outer, outer * 2
    return to_y, to_x


def _sideways(mask, limit, outside, out):
    """Cells to the nearest set cell in the same row, limit + 1 when it is further. Doubling steps reach any distance."""
    kind, w = out.dtype.type, mask.shape[1]
    here = np.where(mask, kind(0), kind(limit + 1))
    if outside:
        x = np.arange(1, w + 1)
        np.minimum(here, np.minimum(np.minimum(x, x[::-1]), limit + 1).astype(kind), out=here)
    step = 1
    while step <= limit:
        reached = here.copy()
        np.minimum(reached[:, step:], here[:, :-step] + kind(step), out=reached[:, step:])
        np.minimum(reached[:, :-step], here[:, step:] + kind(step), out=reached[:, :-step])
        here, step = reached, step * 2
    out[:] = here


# --- smoothing -------------------------------------------------------------------------------------------------------

def _both_ways(a, line_filter):
    """A filter that runs down the columns, then along the rows."""
    h, w = a.shape
    down, out = np.empty_like(a), np.empty_like(a)
    strips(h, w, lambda x0, x1: line_filter(a[:, x0:x1], axis=0, output=down[:, x0:x1]))
    strips(w, h, lambda y0, y1: line_filter(down[y0:y1], axis=1, output=out[y0:y1]))
    return out


def gaussian(a, sigma):
    """ndimage.gaussian_filter."""
    return _both_ways(a, lambda part, **to: ndimage.gaussian_filter1d(part, sigma, **to))


def mean(a, size):
    """ndimage.uniform_filter."""
    return _both_ways(a, lambda part, **to: ndimage.uniform_filter1d(part, size, **to))


def enlarge(a, w, h):
    """ndimage.zoom(a, order=1) to w x h: straight lines between the cells of `a`."""
    def axis(n, m):
        at = np.arange(m) * ((n - 1) / (m - 1))
        first = np.minimum(np.floor(at).astype(np.intp), n - 2)
        low = 1.0 - (at - first)
        return first, low, 1.0 - low

    (iy, y_low, y_high), (ix, x_low, x_high) = axis(a.shape[0], h), axis(a.shape[1], w)
    out = np.empty((h, w), a.dtype)

    def work(y0, y1):
        upper, lower = a[iy[y0:y1]].astype(np.float64) * y_low[y0:y1, None], a[iy[y0:y1] + 1].astype(np.float64) * y_high[y0:y1, None]
        out[y0:y1] = upper[:, ix] * x_low + upper[:, ix + 1] * x_high + lower[:, ix] * x_low + lower[:, ix + 1] * x_high
    strips(w, h, work)
    return out


# --- pieces ----------------------------------------------------------------------------------------------------------

def pieces(mask, corners=False):
    """ndimage.label: the number of each cell's piece, 0 outside, and the cells of each number. corners: pieces hang together
    by a corner too."""
    h, w = mask.shape
    labels, cells = np.empty((h, w), np.int32), {}

    def number(y0, y1):
        ndimage.label(mask[y0:y1], np.ones((3, 3)) if corners else None, labels[y0:y1])
        cells[y0] = np.bincount(labels[y0:y1].ravel())
    strips(w, h, number)
    # The numbers of all strips in one row, then one number for each piece that a seam cuts.
    tops = sorted(cells)
    first = dict(zip(tops, np.cumsum([0] + [len(cells[y]) for y in tops]).tolist()))
    same = [np.array([(first[y], 0) for y in tops]).T]      # the outside is 0 in every strip
    for above, y in zip(tops, tops[1:]):
        a, b = labels[y - 1], labels[y]
        for u, v in ((a, b), (a[1:], b[:-1]), (a[:-1], b[1:]))[:3 if corners else 1]:
            both = (u > 0) & (v > 0)
            same.append(np.stack([u[both] + first[above], v[both] + first[y]]))
    same, cells = np.concatenate(same, axis=1), np.concatenate([cells[y] for y in tops])
    joined = sparse.coo_matrix((np.ones(same.shape[1]), same), (len(cells), len(cells)))
    _, piece = csgraph.connected_components(joined, directed=False)
    strips(w, h, lambda y0, y1: np.take(piece[first[y0]:], labels[y0:y1], out=labels[y0:y1], mode="clip"))
    return labels, np.bincount(piece, cells).astype(np.int64)


def drop_small(mask, least):
    """`mask` without its pieces (corners touch) of fewer than `least` cells."""
    if least <= 1 or not mask.any():
        return mask
    labels, cells = pieces(mask, corners=True)
    keep, out = cells >= least, np.empty_like(mask)
    keep[0] = False
    strips(mask.shape[1], mask.shape[0], lambda y0, y1: np.take(keep, labels[y0:y1], out=out[y0:y1], mode="clip"))
    return out


def filled(mask):
    """ndimage.binary_fill_holes: holes that sides, not corners, close in."""
    labels, cells = pieces(~mask)
    hole = np.ones(len(cells), bool)
    hole[np.concatenate([[0], labels[0], labels[-1], labels[:, 0], labels[:, -1]])] = False
    return mask | hole[labels]

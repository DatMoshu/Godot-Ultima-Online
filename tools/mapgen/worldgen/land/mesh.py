"""Stage 1: irregular mesh. Poisson-disc points, denser boundary, Delaunay, dual-mesh arrays."""
import numpy as np
from scipy import sparse
from scipy.spatial import Delaunay, cKDTree


def poisson_points(rng, w, h, r, boundary_r, factor):
    """Random sequential adsorption (a maximal Poisson-disc set), vectorised by rounds of
    local-minimum acceptance. Boundary points sit on the frame of tile centres."""
    xmax, ymax = w - 1.0, h - 1.0
    nb_x = max(2, int(round(xmax / boundary_r)))
    nb_y = max(2, int(round(ymax / boundary_r)))
    jx = (rng.random(nb_x) - 0.5) * 0.3 * boundary_r
    jy = (rng.random(nb_y) - 0.5) * 0.3 * boundary_r
    xs = np.linspace(0, xmax, nb_x + 1)
    ys = np.linspace(0, ymax, nb_y + 1)
    edge = [(0, 0), (xmax, 0), (0, ymax), (xmax, ymax)]
    for i in range(1, nb_x):
        edge += [(xs[i] + jx[i], 0.0), (xs[i] + jx[i], ymax)]
    for j in range(1, nb_y):
        edge += [(0.0, ys[j] + jy[j]), (xmax, ys[j] + jy[j])]
    edge = np.asarray(edge, dtype=np.float64)

    n = int(factor * w * h / (r * r))
    cand = rng.random((n, 2)) * [xmax, ymax]
    near = cKDTree(edge).query(cand, distance_upper_bound=0.82 * r)[0]
    cand = cand[~np.isfinite(near)]
    n = len(cand)
    prio = rng.permutation(n).astype(np.int64)
    pairs = cKDTree(cand).query_pairs(r, output_type="ndarray").astype(np.int32)
    alive = np.ones(n, dtype=bool)
    accepted = np.zeros(n, dtype=bool)
    big = np.iinfo(np.int64).max
    while alive.any():
        ok = alive[pairs[:, 0]] & alive[pairs[:, 1]]
        pairs = pairs[ok]
        best = np.full(n, big, dtype=np.int64)
        if len(pairs):
            np.minimum.at(best, pairs[:, 0], prio[pairs[:, 1]])
            np.minimum.at(best, pairs[:, 1], prio[pairs[:, 0]])
        win = alive & (prio < best)
        accepted |= win
        kill = win.copy()
        if len(pairs):
            kill[pairs[win[pairs[:, 0]], 1]] = True
            kill[pairs[win[pairs[:, 1]], 0]] = True
        alive &= ~kill
    inner = cand[accepted]
    # Stable order: boundary first, then interior by (y, x).
    order = np.lexsort((inner[:, 0], np.round(inner[:, 1], 6)))
    pts = np.vstack([edge, inner[order]])
    boundary = np.zeros(len(pts), dtype=np.uint8)
    boundary[: len(edge)] = 1
    return pts.astype(np.float32), boundary


class Mesh:
    """Dual-mesh arrays plus CSR region adjacency and per-region area."""

    def __init__(self, points, boundary):
        pts = np.asarray(points, dtype=np.float64)
        tri = Delaunay(pts).simplices.astype(np.int64)
        a, b, c = pts[tri[:, 0]], pts[tri[:, 1]], pts[tri[:, 2]]
        cross = (b[:, 0] - a[:, 0]) * (c[:, 1] - a[:, 1]) - (b[:, 1] - a[:, 1]) * (c[:, 0] - a[:, 0])
        flip = cross < 0
        tri[flip] = tri[flip][:, [0, 2, 1]]
        tri = tri[np.abs(cross) > 1e-9]
        self.point = points.astype(np.float32)
        self.boundary = boundary
        self.triangle = tri.astype(np.uint32)
        r = len(points)
        s_from = tri.reshape(-1)
        s_to = np.roll(tri, -1, axis=1).reshape(-1)
        key = s_from * r + s_to
        rkey = s_to * r + s_from
        order = np.argsort(key)
        pos = np.clip(np.searchsorted(key[order], rkey), 0, len(key) - 1)
        found = key[order][pos] == rkey
        self.halfedge = np.where(found, order[pos], -1).astype(np.int32)
        self.n = r
        edges = np.unique(np.sort(np.stack([s_from, s_to], 1), axis=1), axis=0)
        e0 = np.concatenate([edges[:, 0], edges[:, 1]])
        e1 = np.concatenate([edges[:, 1], edges[:, 0]])
        o = np.lexsort((e1, e0))
        self.nbr_idx = e1[o].astype(np.int32)
        counts = np.bincount(e0, minlength=r)
        self.nbr_ptr = np.concatenate([[0], np.cumsum(counts)]).astype(np.int64)
        self.nbr_src = np.repeat(np.arange(r, dtype=np.int32), counts)
        pa, pb, pc = (pts[tri[:, k]] for k in range(3))
        area = 0.5 * np.abs((pb[:, 0] - pa[:, 0]) * (pc[:, 1] - pa[:, 1]) - (pb[:, 1] - pa[:, 1]) * (pc[:, 0] - pa[:, 0]))
        ra = np.zeros(r)
        for k in range(3):
            np.add.at(ra, tri[:, k], area / 3.0)
        self.area = ra.astype(np.float32)

    def graph(self, weights=None):
        w = np.ones(len(self.nbr_idx)) if weights is None else weights
        return sparse.csr_matrix((w, self.nbr_idx, self.nbr_ptr), shape=(self.n, self.n))


def build(rng, w, h, cfg):
    pts, boundary = poisson_points(rng, w, h, cfg["mesh_spacing"], cfg["boundary_spacing"], cfg["candidate_factor"])
    return Mesh(pts, boundary)

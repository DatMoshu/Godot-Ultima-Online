"""Seeded lattice value noise, evaluated on regular grids as two sparse matrix products."""
import numpy as np
from scipy import sparse


def fade(t):
    return t * t * t * (t * (t * 6 - 15) + 10)


class Lattice:
    """Random lattice with spacing `cell` tiles, quintic-interpolated."""

    def __init__(self, rng, cell, w, h):
        self.cell = float(cell)
        self.nx = int(np.ceil(w / cell)) + 4
        self.ny = int(np.ceil(h / cell)) + 4
        self.v = (rng.random((self.ny, self.nx), dtype=np.float32) * 2 - 1).astype(np.float32)

    def _axis(self, coords, n):
        t = np.asarray(coords, dtype=np.float64) / self.cell + 1.0
        i0 = np.clip(np.floor(t).astype(np.int64), 0, n - 2)
        f = np.clip(t - i0, 0, 1)
        wgt = fade(f).astype(np.float32)
        rows = np.repeat(np.arange(len(t)), 2)
        cols = np.stack([i0, i0 + 1], 1).ravel()
        data = np.stack([1 - wgt, wgt], 1).ravel().astype(np.float32)
        return sparse.csr_matrix((data, (rows, cols)), shape=(len(t), n), dtype=np.float32)

    def grid(self, ys, xs):
        """Values on the outer product of tile rows `ys` and columns `xs`."""
        wy = self._axis(ys, self.ny)
        wx = self._axis(xs, self.nx)
        a = (wx @ self.v.T).T
        return np.asarray(wy @ a, dtype=np.float32)

    def points(self, x, y):
        tx = np.asarray(x, dtype=np.float64) / self.cell + 1.0
        ty = np.asarray(y, dtype=np.float64) / self.cell + 1.0
        ix = np.clip(np.floor(tx).astype(np.int64), 0, self.nx - 2)
        iy = np.clip(np.floor(ty).astype(np.int64), 0, self.ny - 2)
        fx = fade(np.clip(tx - ix, 0, 1))
        fy = fade(np.clip(ty - iy, 0, 1))
        v = self.v
        top = v[iy, ix] * (1 - fx) + v[iy, ix + 1] * fx
        bot = v[iy + 1, ix] * (1 - fx) + v[iy + 1, ix + 1] * fx
        return (top * (1 - fy) + bot * fy).astype(np.float32)


class Fbm:
    """Sum of lattice octaves; cells in tiles, amplitudes scale by `gain` per octave."""

    def __init__(self, rng, w, h, top_cell, octaves, gain=0.5, lacunarity=2.0):
        self.octaves = []
        total = 0.0
        amp = 1.0
        cell = float(top_cell)
        for _ in range(octaves):
            if cell < 1.0:
                break
            self.octaves.append((Lattice(rng, cell, w, h), amp))
            total += amp
            amp *= gain
            cell /= lacunarity
        self.norm = 1.0 / max(total, 1e-9)

    def grid(self, ys, xs):
        out = None
        for lat, amp in self.octaves:
            g = lat.grid(ys, xs) * np.float32(amp * self.norm)
            out = g if out is None else out + g
        return out

    def points(self, x, y):
        out = 0.0
        for lat, amp in self.octaves:
            out = out + lat.points(x, y) * (amp * self.norm)
        return np.asarray(out, dtype=np.float32)


def child_rng(seed, *path):
    """Independent generator for a named stage: stable for (seed, path)."""
    key = [int(seed) & 0xFFFFFFFF, (int(seed) >> 32) & 0xFFFFFFFF]
    for p in path:
        key.extend(ord(c) for c in str(p))
        key.append(0)
    return np.random.default_rng(np.random.SeedSequence(key))

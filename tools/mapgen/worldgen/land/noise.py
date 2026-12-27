"""Seeded lattice value noise, evaluated on regular grids one axis at a time."""
import numpy as np


def fade(t):
    return t * t * t * (t * (t * 6 - 15) + 10)


def _blend(a, b, share):
    """a * (1 - share) + b * share, in place: a few whole-strip steps, so that threads do not wait for each other."""
    a *= 1 - share
    b *= share
    a += b
    return a


class Lattice:
    """Random lattice with spacing `cell` tiles, quintic-interpolated."""

    def __init__(self, rng, cell, w, h):
        self.cell = float(cell)
        self.nx = int(np.ceil(w / cell)) + 4
        self.ny = int(np.ceil(h / cell)) + 4
        self.v = (rng.random((self.ny, self.nx), dtype=np.float32) * 2 - 1).astype(np.float32)

    def _axis(self, coords, n):
        """The lattice line before each coordinate and the share of the next one."""
        t = np.asarray(coords, dtype=np.float64) / self.cell + 1.0
        i0 = np.clip(np.floor(t).astype(np.int64), 0, n - 2)
        return i0, fade(np.clip(t - i0, 0, 1)).astype(np.float32)

    def grid(self, ys, xs):
        """Values on the outer product of tile rows `ys` (rising) and columns `xs`."""
        iy, down = self._axis(ys, self.ny)
        ix, right = self._axis(xs, self.nx)
        v = self.v[iy[0]:iy[-1] + 2]    # the lattice rows these tile rows lie between
        across = _blend(np.take(v, ix, axis=1), np.take(v, ix + 1, axis=1), right)
        iy, down = iy - iy[0], down[:, None]
        return _blend(np.take(across, iy, axis=0), np.take(across, iy + 1, axis=0), down)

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
            g = lat.grid(ys, xs)
            g *= np.float32(amp * self.norm)
            out = g if out is None else np.add(out, g, out=out)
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

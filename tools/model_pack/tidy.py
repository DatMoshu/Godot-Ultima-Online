# SPDX-License-Identifier: BSD-2-Clause
"""Fewer corners for the same picture. The client copies every corner of every object near the player while walking.

Two things go: faces nobody can see (the bottom of an object, the edges of a flat one), and the cuts between faces that
lie in one plane and share one stretch of paint.
"""
from __future__ import annotations

import numpy as np

import shapes

FLAT = 1.0          # an object this low, in UO heights, is a floor or a carpet: only its top shows
SCALE = np.array([1, 1, 4.0])       # so that a height counts in the same unit as a width


def _normal(corners: np.ndarray) -> np.ndarray:
    points = corners * SCALE
    following = np.roll(points, -1, 0)
    normal = np.cross(points - points.mean(0), following - points.mean(0)).sum(0)
    return normal / max(np.linalg.norm(normal), 1e-12)


def unseen(faces: list[shapes.Face], props: bool) -> list[shapes.Face]:
    """Without the faces that never show. A flat object's top is then seen from below too, as a floor's picture is."""
    normals = [_normal(np.array(f.corners)) for f in faces]
    heights = np.array([[min(c[2] for c in f.corners), max(c[2] for c in f.corners)] for f in faces])
    low, high = heights[:, 0].min(), heights[:, 1].max()
    if high - low <= FLAT:
        tops = [f for f, n in zip(faces, normals) if n[2] > .9]
        if not tops:
            return faces
        for face in tops:
            face.flags |= shapes.TWO_SIDED
        return tops
    if not props:
        return faces        # a slab of a building may be above the player
    kept = [f for f, n, (_, top) in zip(faces, normals, heights) if not (n[2] < -.9 and top <= low + .25)]
    return kept or faces


def _key(corner) -> tuple:
    return tuple(int(round(v * 32)) for v in corner)


def _join(a: shapes.Face, b: shapes.Face, normal: np.ndarray) -> tuple[list, list] | None:
    """Two faces as one, if they share a seam, are painted as one, and stay convex."""
    ka, kb = [_key(c) for c in a.corners], [_key(c) for c in b.corners]
    na, nb = len(ka), len(kb)
    for i in range(na):
        if ka[i] not in kb:
            continue
        j = kb.index(ka[i])
        if ka[i - 1] == kb[(j + 1) % nb]:
            continue            # the seam starts earlier
        seam = 0                # its length in edges
        while seam < min(na, nb) - 1 and ka[(i + seam + 1) % na] == kb[(j - seam - 1) % nb]:
            seam += 1
        if not seam:
            continue
        # a's corners from the end of the seam round to its start, then b's that are not on it
        order = [(a, (i + seam + k) % na) for k in range(na - seam + 1)] + [(b, (j + 1 + k) % nb) for k in range(nb - seam - 1)]
        corners = [f.corners[k] for f, k in order]
        pixels = [f.pixels[k] for f, k in order]
        if len({_key(c) for c in corners}) != len(corners):
            return None
        points = np.array(corners) * SCALE
        ahead = np.roll(points, -1, 0) - points
        turns = np.cross(np.roll(ahead, 1, 0), ahead) @ normal
        lengths = np.linalg.norm(ahead, axis=1) * np.linalg.norm(np.roll(ahead, 1, 0), axis=1)
        return (corners, pixels) if (turns >= -1e-3 * lengths - 1e-6).all() else None
    return None


def _same_paint(a: shapes.Face, b: shapes.Face, normal: np.ndarray) -> bool:
    """Whether b lies in a's plane and a's paint simply goes on into it."""
    ours, theirs = np.array(a.corners), np.array(b.corners)
    if np.abs(((theirs - ours[0]) * SCALE) @ normal).max() > .05:
        return False
    middle = ours.mean(0)
    fit, _, rank, _ = np.linalg.lstsq(np.c_[(ours - middle) * SCALE, np.ones(len(ours))], np.array(a.pixels), rcond=1e-4)
    return rank >= 3 and np.abs(np.c_[(theirs - middle) * SCALE, np.ones(len(theirs))] @ fit - b.pixels).max() < .1


def joined(faces: list[shapes.Face]) -> list[shapes.Face]:
    """With neighbours in one plane made into one face."""
    faces = list(faces)
    normals = [_normal(np.array(f.corners)) for f in faces]
    edges: dict[tuple, list[int]] = {}
    for i, face in enumerate(faces):
        for corner in face.corners:
            edges.setdefault(_key(corner), []).append(i)
    todo = list(range(len(faces)))
    while todo:
        i = todo.pop()
        if faces[i] is None:
            continue
        near = {k for corner in faces[i].corners for k in edges[_key(corner)] if k != i and faces[k] is not None}
        for k in sorted(near):
            a, b = faces[i], faces[k]
            if (a.role, a.flags, a.art) != (b.role, b.flags, b.art) or normals[i] @ normals[k] < .9999 \
                    or len(a.corners) + len(b.corners) - 2 > shapes.MOST_CORNERS or not _same_paint(a, b, normals[i]):
                continue
            if (whole := _join(a, b, normals[i])) is None:
                continue
            faces[i] = shapes.Face(a.role, a.flags, a.art, *whole)
            faces[k] = None
            for corner in b.corners:
                edges[_key(corner)].append(i)
            todo.append(i)
            break
    return _straight([f for f in faces if f is not None])


def _straight(faces: list[shapes.Face]) -> list[shapes.Face]:
    """Without the corners halfway along a straight edge, unless another face has a corner there: it would show a gap."""
    uses: dict[tuple, int] = {}
    for face in faces:
        for corner in face.corners:
            uses[_key(corner)] = uses.get(_key(corner), 0) + 1
    for face in faces:
        k = 0
        while len(face.corners) > 3 and k < len(face.corners):
            before, at, after = (np.r_[np.array(face.corners[(k + d) % len(face.corners)]) * SCALE, face.pixels[(k + d) % len(face.corners)]]
                                 for d in (-1, 0, 1))
            along = after - before
            share = (at - before)[:3] @ along[:3] / max(along[:3] @ along[:3], 1e-12)
            if uses[_key(face.corners[k])] == 1 and 0 < share < 1 and np.abs(before + share * along - at).max() < .03:
                del face.corners[k], face.pixels[k]
            else:
                k += 1
    return faces


def tidy(faces: list[shapes.Face], props: bool) -> list[shapes.Face]:
    return joined(unseen(faces, props)) if faces else faces

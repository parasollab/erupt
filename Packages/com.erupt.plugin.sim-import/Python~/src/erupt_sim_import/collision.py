"""Collision shapes: convex hulls and their simplification."""

from __future__ import annotations

import numpy as np

from . import meshes
from .meshes import TriMesh


def _box_around(points: np.ndarray, minimum: float = 1e-3) -> TriMesh:
    """An axis-aligned box around the points, at least `minimum` thick on every axis."""
    low, high = meshes.bounds(points)
    size = np.maximum(high - low, minimum)
    shape = meshes.box(size)
    return TriMesh(shape.positions + (low + high) / 2.0, shape.triangles)


def convex_hull(points: np.ndarray) -> TriMesh:
    """The convex hull of the points as a closed mesh with outward-facing triangles.

    Points that do not span a volume (fewer than four, or all in one plane or on one line) get a
    thin box around them instead: a planning scene needs a solid.
    """
    points = np.unique(np.asarray(points, dtype=float).reshape(-1, 3), axis=0)
    if len(points) < 4:
        return _box_around(points) if len(points) else TriMesh(np.zeros((0, 3)), np.zeros((0, 3), dtype=np.int64))
    from scipy.spatial import ConvexHull, QhullError

    try:
        hull = ConvexHull(points)
    except (QhullError, ValueError):
        return _box_around(points)
    triangles = hull.simplices.copy()
    # Qhull does not orient its facets; its plane equations point outwards.
    a, b, c = (points[triangles[:, i]] for i in range(3))
    flipped = np.einsum("ij,ij->i", np.cross(b - a, c - a), hull.equations[:, :3]) < 0.0
    triangles[flipped] = triangles[flipped][:, ::-1]
    used, inverse = np.unique(triangles.ravel(), return_inverse=True)
    return TriMesh(points[used], np.asarray(inverse).reshape(-1, 3))


def _directions(count: int) -> np.ndarray:
    """`count` unit vectors spread evenly over the sphere (Fibonacci lattice)."""
    i = np.arange(count) + 0.5
    polar = np.arccos(1.0 - 2.0 * i / count)
    azimuth = np.pi * (1.0 + 5.0**0.5) * i
    return np.stack([np.sin(polar) * np.cos(azimuth), np.sin(polar) * np.sin(azimuth), np.cos(polar)], axis=1)


def simplified_hull(points: np.ndarray, max_vertices: int = 64) -> TriMesh:
    """A convex hull with at most `max_vertices` vertices, for a physics-engine collider.

    Keeps the hull vertices that are extreme in evenly spread directions, so the result lies
    inside the true hull and touches it in every one of those directions.
    """
    hull = convex_hull(points)
    if len(hull.positions) <= max_vertices:
        return hull
    extreme = np.unique(np.argmax(hull.positions @ _directions(max_vertices).T, axis=0))
    return convex_hull(hull.positions[extreme])

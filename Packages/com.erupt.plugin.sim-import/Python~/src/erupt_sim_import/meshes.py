"""Triangle meshes: construction, transformation, merging, and tessellated primitives."""

from __future__ import annotations

from dataclasses import dataclass

import numpy as np

from . import frames


@dataclass
class TriMesh:
    """A triangle mesh. `normals` and `uvs` are per vertex or absent."""

    positions: np.ndarray  # (N, 3) float
    triangles: np.ndarray  # (M, 3) int
    normals: np.ndarray | None = None  # (N, 3)
    uvs: np.ndarray | None = None  # (N, 2)

    def __post_init__(self):
        self.positions = np.asarray(self.positions, dtype=float).reshape(-1, 3)
        self.triangles = np.asarray(self.triangles, dtype=np.int64).reshape(-1, 3)
        if self.normals is not None:
            self.normals = np.asarray(self.normals, dtype=float).reshape(-1, 3)
        if self.uvs is not None:
            self.uvs = np.asarray(self.uvs, dtype=float).reshape(-1, 2)

    @property
    def is_empty(self) -> bool:
        return len(self.positions) == 0 or len(self.triangles) == 0

    def transformed(self, transform: np.ndarray) -> "TriMesh":
        """This mesh under an affine transform. A mirroring transform reverses the winding, so
        triangles keep facing outwards."""
        triangles = self.triangles
        if np.linalg.det(transform[:3, :3]) < 0.0:
            triangles = triangles[:, ::-1]
        normals = None if self.normals is None else frames.transform_normals(transform, self.normals)
        return TriMesh(frames.transform_points(transform, self.positions), triangles.copy(), normals, self.uvs)

    def with_normals(self) -> "TriMesh":
        if self.normals is not None:
            return self
        return TriMesh(self.positions, self.triangles, vertex_normals(self.positions, self.triangles), self.uvs)


def vertex_normals(positions: np.ndarray, triangles: np.ndarray) -> np.ndarray:
    """Area-weighted vertex normals."""
    normals = np.zeros_like(positions, dtype=float)
    if len(triangles):
        a, b, c = (positions[triangles[:, i]] for i in range(3))
        face = np.cross(b - a, c - a)
        for i in range(3):
            np.add.at(normals, triangles[:, i], face)
    lengths = np.linalg.norm(normals, axis=1, keepdims=True)
    normals = normals / np.where(lengths > 1e-12, lengths, 1.0)
    normals[(lengths < 1e-12).ravel()] = (0.0, 0.0, 1.0)
    return normals


def drop_degenerate(mesh: TriMesh) -> TriMesh:
    """Removes triangles that repeat a vertex or have no area."""
    t = mesh.triangles
    keep = (t[:, 0] != t[:, 1]) & (t[:, 1] != t[:, 2]) & (t[:, 0] != t[:, 2])
    a, b, c = (mesh.positions[t[:, i]] for i in range(3))
    keep &= np.linalg.norm(np.cross(b - a, c - a), axis=1) > 1e-14
    return TriMesh(mesh.positions, t[keep], mesh.normals, mesh.uvs)


def triangulate(counts, indices) -> tuple[np.ndarray, np.ndarray]:
    """Fan-triangulates polygons. Returns `(corner triangles (M, 3), face of each triangle (M,))`,
    where a corner is an index into `indices` (the face-vertex list)."""
    counts = np.asarray(counts, dtype=np.int64)
    starts = np.concatenate(([0], np.cumsum(counts)[:-1])) if len(counts) else np.zeros(0, dtype=np.int64)
    corner_triangles = []
    faces = []
    for size in np.unique(counts):
        if size < 3:
            continue
        which = np.nonzero(counts == size)[0]
        base = starts[which]
        for k in range(1, size - 1):
            corner_triangles.append(np.stack([base, base + k, base + k + 1], axis=1))
            faces.append(which)
    if not corner_triangles:
        return np.zeros((0, 3), dtype=np.int64), np.zeros(0, dtype=np.int64)
    corner_triangles = np.concatenate(corner_triangles)
    faces = np.concatenate(faces)
    order = np.argsort(faces, kind="stable")
    return corner_triangles[order], faces[order]


def weld_corners(positions, corner_point, corner_triangles, corner_normals=None, corner_uvs=None) -> TriMesh:
    """Builds an indexed mesh from per-corner data: corners that share a point, a normal and a
    texture coordinate become one vertex."""
    used = np.unique(corner_triangles.ravel())
    columns = [np.asarray(corner_point)[used].reshape(-1, 1).astype(float)]
    if corner_normals is not None:
        columns.append(np.round(np.asarray(corner_normals, dtype=float)[used], 5))
    if corner_uvs is not None:
        columns.append(np.round(np.asarray(corner_uvs, dtype=float)[used], 6))
    keys = np.concatenate(columns, axis=1)
    _, first, inverse = np.unique(keys, axis=0, return_index=True, return_inverse=True)
    inverse = np.asarray(inverse).ravel()
    remap = np.full(int(corner_triangles.max()) + 1 if len(corner_triangles) else 1, -1, dtype=np.int64)
    remap[used] = inverse
    chosen = used[first]
    return TriMesh(
        np.asarray(positions, dtype=float)[np.asarray(corner_point)[chosen]],
        remap[corner_triangles],
        None if corner_normals is None else np.asarray(corner_normals, dtype=float)[chosen],
        None if corner_uvs is None else np.asarray(corner_uvs, dtype=float)[chosen],
    )


def concatenate(parts: list[TriMesh], keep_attributes: bool = True) -> TriMesh:
    """One mesh from several. With `keep_attributes`, normals are computed for the parts that lack
    them and texture coordinates are zero-filled when only some parts have them."""
    parts = [p for p in parts if not p.is_empty]
    if not parts:
        return TriMesh(np.zeros((0, 3)), np.zeros((0, 3), dtype=np.int64))
    offsets = np.concatenate(([0], np.cumsum([len(p.positions) for p in parts])[:-1]))
    positions = np.concatenate([p.positions for p in parts])
    triangles = np.concatenate([p.triangles + o for p, o in zip(parts, offsets)])
    if not keep_attributes:
        return TriMesh(positions, triangles)
    normals = np.concatenate([p.with_normals().normals for p in parts])
    uvs = None
    if any(p.uvs is not None for p in parts):
        uvs = np.concatenate([p.uvs if p.uvs is not None else np.zeros((len(p.positions), 2)) for p in parts])
    return TriMesh(positions, triangles, normals, uvs)


def bounds(points: np.ndarray) -> tuple[np.ndarray, np.ndarray]:
    points = np.asarray(points, dtype=float).reshape(-1, 3)
    return points.min(axis=0), points.max(axis=0)


# --- Tessellated primitives, centred on the origin, axis along Z --------------------------------


def box(size) -> TriMesh:
    """A box with full extents `size`, with flat-shaded faces."""
    hx, hy, hz = (np.asarray(size, dtype=float) / 2.0).tolist()
    positions, normals, triangles = [], [], []
    for axis in range(3):
        for sign in (-1.0, 1.0):
            n = np.zeros(3)
            n[axis] = sign
            u = np.zeros(3)
            u[(axis + 1) % 3] = 1.0
            v = np.cross(n, u)
            half = np.array([hx, hy, hz])
            centre = n * half
            corners = [centre + (su * u + sv * v) * half for su, sv in ((-1, -1), (1, -1), (1, 1), (-1, 1))]
            start = len(positions)
            positions.extend(corners)
            normals.extend([n] * 4)
            triangles.extend([[start, start + 1, start + 2], [start, start + 2, start + 3]])
    return TriMesh(np.array(positions), np.array(triangles), np.array(normals))


def sphere(radius: float, segments: int = 24, rings: int = 12) -> TriMesh:
    positions, triangles = [], []
    for r in range(rings + 1):
        polar = np.pi * r / rings
        for s in range(segments):
            azimuth = 2.0 * np.pi * s / segments
            positions.append([np.sin(polar) * np.cos(azimuth), np.sin(polar) * np.sin(azimuth), np.cos(polar)])
    for r in range(rings):
        for s in range(segments):
            a = r * segments + s
            b = r * segments + (s + 1) % segments
            c = a + segments
            d = b + segments
            if r > 0:
                triangles.append([a, c, b])
            if r < rings - 1:
                triangles.append([b, c, d])
    unit = np.array(positions)
    return drop_degenerate(TriMesh(unit * radius, np.array(triangles), unit.copy()))


def cylinder(radius: float, height: float, segments: int = 24) -> TriMesh:
    """A capped cylinder along Z, `height` long."""
    angles = 2.0 * np.pi * np.arange(segments) / segments
    ring = np.stack([np.cos(angles), np.sin(angles), np.zeros(segments)], axis=1)
    h = height / 2.0
    positions, normals, triangles = [], [], []
    # Side: two rings with radial normals.
    positions.extend(ring * radius + [0, 0, -h])
    positions.extend(ring * radius + [0, 0, h])
    normals.extend(ring)
    normals.extend(ring)
    for s in range(segments):
        a, b = s, (s + 1) % segments
        triangles.append([a, b, segments + b])
        triangles.append([a, segments + b, segments + a])
    # Caps.
    for sign in (-1.0, 1.0):
        start = len(positions)
        positions.extend(ring * radius + [0, 0, sign * h])
        positions.append([0, 0, sign * h])
        normals.extend([[0, 0, sign]] * (segments + 1))
        centre = start + segments
        for s in range(segments):
            a, b = start + s, start + (s + 1) % segments
            triangles.append([centre, a, b] if sign > 0 else [centre, b, a])
    return TriMesh(np.array(positions), np.array(triangles), np.array(normals))


def capsule(radius: float, height: float, segments: int = 24, rings: int = 6) -> TriMesh:
    """A capsule along Z: a cylinder `height` long with a hemisphere on each end."""
    ball = sphere(radius, segments, rings * 2)
    top = ball.positions[:, 2] >= 0.0
    positions = ball.positions.copy()
    positions[top, 2] += height / 2.0
    positions[~top, 2] -= height / 2.0
    # The equator row belongs to the upper half; the stretched quads between it and the next row
    # form the cylinder wall, and the sphere's normals are right for both.
    return TriMesh(positions, ball.triangles, ball.normals)


def ellipsoid(radii, segments: int = 24, rings: int = 12) -> TriMesh:
    unit = sphere(1.0, segments, rings)
    radii = np.asarray(radii, dtype=float)
    normals = unit.positions / radii
    normals /= np.linalg.norm(normals, axis=1, keepdims=True)
    return TriMesh(unit.positions * radii, unit.triangles, normals)

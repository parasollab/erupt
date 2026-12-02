"""Rigid and affine transforms. Everything is in the bundle's frame: right-handed, Z up, metres.

Matrices are 4x4, column-vector convention (`p_world = M @ p_local`). Quaternions are `[x, y, z, w]`.
"""

from __future__ import annotations

import numpy as np

IDENTITY = np.eye(4)


def quat_from_matrix(rotation: np.ndarray) -> np.ndarray:
    """Unit quaternion `[x, y, z, w]` (w >= 0) of a 3x3 rotation matrix."""
    m = np.asarray(rotation, dtype=float)
    trace = m[0, 0] + m[1, 1] + m[2, 2]
    if trace > 0.0:
        s = np.sqrt(trace + 1.0) * 2.0
        q = np.array([(m[2, 1] - m[1, 2]) / s, (m[0, 2] - m[2, 0]) / s, (m[1, 0] - m[0, 1]) / s, 0.25 * s])
    elif m[0, 0] > m[1, 1] and m[0, 0] > m[2, 2]:
        s = np.sqrt(1.0 + m[0, 0] - m[1, 1] - m[2, 2]) * 2.0
        q = np.array([0.25 * s, (m[0, 1] + m[1, 0]) / s, (m[0, 2] + m[2, 0]) / s, (m[2, 1] - m[1, 2]) / s])
    elif m[1, 1] > m[2, 2]:
        s = np.sqrt(1.0 + m[1, 1] - m[0, 0] - m[2, 2]) * 2.0
        q = np.array([(m[0, 1] + m[1, 0]) / s, 0.25 * s, (m[1, 2] + m[2, 1]) / s, (m[0, 2] - m[2, 0]) / s])
    else:
        s = np.sqrt(1.0 + m[2, 2] - m[0, 0] - m[1, 1]) * 2.0
        q = np.array([(m[0, 2] + m[2, 0]) / s, (m[1, 2] + m[2, 1]) / s, 0.25 * s, (m[1, 0] - m[0, 1]) / s])
    q /= np.linalg.norm(q)
    return -q if q[3] < 0.0 else q


def matrix_from_quat(quat) -> np.ndarray:
    """3x3 rotation matrix of a quaternion `[x, y, z, w]` (normalised here)."""
    x, y, z, w = np.asarray(quat, dtype=float) / np.linalg.norm(quat)
    return np.array(
        [
            [1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
            [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
            [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)],
        ]
    )


def compose(position, rotation: np.ndarray | None = None) -> np.ndarray:
    """4x4 transform from a position and a 3x3 rotation (identity if omitted)."""
    m = np.eye(4)
    if rotation is not None:
        m[:3, :3] = rotation
    m[:3, 3] = position
    return m


def compose_quat(position, quat) -> np.ndarray:
    return compose(position, matrix_from_quat(quat))


def nearest_rotation(linear: np.ndarray) -> np.ndarray:
    """The proper rotation closest to a 3x3 matrix (polar decomposition)."""
    u, _, vt = np.linalg.svd(linear)
    r = u @ vt
    if np.linalg.det(r) < 0.0:
        u[:, -1] = -u[:, -1]
        r = u @ vt
    return r


def rigid_part(transform: np.ndarray) -> np.ndarray:
    """The rigid transform (rotation and translation) of an affine one; scale and shear dropped."""
    return compose(transform[:3, 3], nearest_rotation(transform[:3, :3]))


def decompose(transform: np.ndarray, tolerance: float = 1e-4):
    """Splits an affine transform into `(rotation 3x3, scale (3,), translation (3,), is_clean)`.

    `rotation @ diag(scale)` reproduces the linear part when `is_clean`; it is False for a sheared
    transform, which no rotation and per-axis scale can express. A mirrored transform gets a
    negative scale on X so the rotation stays proper.
    """
    linear = np.asarray(transform[:3, :3], dtype=float)
    scale = np.linalg.norm(linear, axis=0)
    safe = np.where(scale > 1e-12, scale, 1.0)
    rotation = linear / safe
    if np.linalg.det(rotation) < 0.0:
        rotation[:, 0] = -rotation[:, 0]
        scale = scale.copy()
        scale[0] = -scale[0]
    is_clean = bool(np.allclose(rotation.T @ rotation, np.eye(3), atol=tolerance))
    if not is_clean:
        rotation = nearest_rotation(linear)
    return rotation, scale, np.array(transform[:3, 3], dtype=float), is_clean


def invert(transform: np.ndarray) -> np.ndarray:
    return np.linalg.inv(transform)


def transform_points(transform: np.ndarray, points: np.ndarray) -> np.ndarray:
    points = np.asarray(points, dtype=float)
    return points @ transform[:3, :3].T + transform[:3, 3]


def transform_normals(transform: np.ndarray, normals: np.ndarray) -> np.ndarray:
    """Normals under an affine transform (inverse transpose), renormalised."""
    linear = transform[:3, :3]
    out = np.asarray(normals, dtype=float) @ np.linalg.inv(linear)
    lengths = np.linalg.norm(out, axis=1, keepdims=True)
    return out / np.where(lengths > 1e-12, lengths, 1.0)


def up_axis_to_z(up_axis: str) -> np.ndarray:
    """Rotation that takes a stage with the given up axis ("Y" or "Z") to Z up."""
    if up_axis.upper() == "Y":
        # (x, y, z) with Y up -> (x, -z, y) with Z up: a quarter turn about X.
        return np.array([[1.0, 0.0, 0.0], [0.0, 0.0, -1.0], [0.0, 1.0, 0.0]])
    return np.eye(3)

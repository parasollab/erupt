"""Turns what a front end found (geometry parts grouped into bodies) into bundle bodies.

A front end describes every piece of geometry in the simulator's terms: a mesh or a primitive, a
transform to the world, whether it is seen or collided with. This module expresses the pieces in
their body's frame, merges the visible ones into one mesh with a submesh per material, and makes
the collision shapes a planning scene takes: primitives where the simulator has primitives, one
merged mesh for the rest.
"""

from __future__ import annotations

from dataclasses import dataclass, field

import numpy as np

from . import collision, frames, meshes
from .bundle import Body, Environment, Material, Primitive, VisualMesh, unique_id
from .meshes import TriMesh


@dataclass
class Part:
    """One piece of geometry.

    A primitive has `shape` and `size`, about its local origin with its axis along local Z:
    box `(x, y, z)` full extents; sphere `(radius,)`; cylinder and capsule `(radius, height)`
    (a capsule's height excludes its caps); ellipsoid `(rx, ry, rz)`.

    `approximation` says how a collision mesh is collided with in the simulator: `hull`
    (its convex hull), `mesh` (its triangles), `box` or `sphere` (its bounds).
    """

    kind: str  # visual | collision
    transform: np.ndarray  # local frame -> world, affine
    mesh: TriMesh | None = None
    shape: str = ""
    size: tuple = ()
    material: int = -1
    approximation: str = "hull"


@dataclass
class BodySpec:
    name: str
    source_path: str
    role: str  # static | movable
    frame: np.ndarray  # body frame -> world, rigid
    parts: list = field(default_factory=list)
    robot: str = ""


@dataclass
class Options:
    # A body whose triangle-mesh collision geometry is larger than this is collided with as the
    # convex hull of each of its parts instead.
    max_collision_triangles: int = 20000
    # What a body without any collision geometry is collided with: `mesh` (its visible triangles),
    # `hull` (their convex hull, per part) or `none`. A movable always gets a hull.
    visual_collision: str = "mesh"
    hull_vertices: int = 64
    # A flat body whose top is the lowest in the scene and within this distance of z = 0 is the
    # ground.
    ground_tolerance: float = 0.05


class MaterialTable:
    """The bundle's materials; equal materials are stored once."""

    def __init__(self, environment: Environment):
        self.environment = environment
        self.by_key = {m.key(): i for i, m in enumerate(environment.materials)}
        self.names = {m.name for m in environment.materials}

    def add(self, material: Material) -> int:
        key = material.key()
        if key in self.by_key:
            return self.by_key[key]
        base, n = material.name or "material", 2
        name = base
        while name in self.names:
            name = f"{base}_{n}"
            n += 1
        material.name = name
        self.names.add(name)
        self.environment.materials.append(material)
        self.by_key[key] = len(self.environment.materials) - 1
        return self.by_key[key]


def tessellate(shape: str, size) -> TriMesh:
    if shape == "box":
        return meshes.box(size)
    if shape == "sphere":
        return meshes.sphere(size[0])
    if shape == "cylinder":
        return meshes.cylinder(size[0], size[1])
    if shape == "capsule":
        return meshes.capsule(size[0], size[1])
    if shape == "ellipsoid":
        return meshes.ellipsoid(size)
    raise ValueError(f"unknown primitive shape '{shape}'")


def _uniform(values, tolerance: float = 1e-3) -> bool:
    values = np.abs(np.asarray(values, dtype=float))
    return bool(np.max(values) - np.min(values) <= tolerance * max(1.0, float(np.max(values))))


def _primitives_for(part: Part, to_body: np.ndarray) -> list | None:
    """The solid primitives a primitive part becomes in its body's frame, or None when its
    transform (shear, or a scale the shape cannot take) leaves it no longer that primitive."""
    rotation, scale, translation, clean = frames.decompose(to_body)
    if not clean:
        return None
    scale = np.abs(scale)
    quat = tuple(frames.quat_from_matrix(rotation))
    if part.shape == "box":
        return [Primitive("box", tuple(np.asarray(part.size, dtype=float) * scale), tuple(translation), quat)]
    if part.shape == "sphere" and _uniform(scale):
        d = 2.0 * part.size[0] * scale[0]
        return [Primitive("sphere", (d, d, d), tuple(translation), quat)]
    if part.shape == "cylinder" and _uniform(scale[:2]):
        d = 2.0 * part.size[0] * scale[0]
        return [Primitive("cylinder", (d, d, part.size[1] * scale[2]), tuple(translation), quat)]
    if part.shape == "capsule" and _uniform(scale):
        d = 2.0 * part.size[0] * scale[0]
        height = part.size[1] * scale[2]
        out = [Primitive("cylinder", (d, d, height), tuple(translation), quat)] if height > 1e-6 else []
        for sign in (-1.0, 1.0):
            centre = translation + rotation @ np.array([0.0, 0.0, sign * height / 2.0])
            out.append(Primitive("sphere", (d, d, d), tuple(centre), quat))
        return out
    return None


def _bounds_primitive(part: Part, to_body: np.ndarray) -> list | None:
    """A mesh the simulator collides with as its bounding box or sphere."""
    rotation, scale, translation, clean = frames.decompose(to_body)
    if not clean:
        return None
    low, high = meshes.bounds(part.mesh.positions)
    centre = frames.transform_points(to_body, ((low + high) / 2.0).reshape(1, 3))[0]
    quat = tuple(frames.quat_from_matrix(rotation))
    scale = np.abs(scale)
    if part.approximation == "box":
        return [Primitive("box", tuple(np.maximum((high - low) * scale, 1e-3)), tuple(centre), quat)]
    if part.approximation == "sphere" and _uniform(scale):
        radius = float(np.max(np.linalg.norm(part.mesh.positions - (low + high) / 2.0, axis=1))) * scale[0]
        return [Primitive("sphere", (2 * radius,) * 3, tuple(centre), quat)]
    return None


def _merge_visual(pieces: list) -> VisualMesh | None:
    """`pieces` is a list of (mesh in body frame, material index)."""
    pieces = [(m, material) for m, material in pieces if not m.is_empty]
    if not pieces:
        return None
    merged = meshes.concatenate([m for m, _ in pieces])
    offsets = np.concatenate(([0], np.cumsum([len(m.positions) for m, _ in pieces])[:-1]))
    by_material = {}
    for (mesh, material), offset in zip(pieces, offsets):
        by_material.setdefault(material, []).append(mesh.triangles + offset)
    submeshes = [(np.concatenate(tris), material) for material, tris in by_material.items()]
    return VisualMesh(merged.positions, merged.normals, merged.uvs, submeshes)


def _without_duplicates(primitives: list) -> list:
    """Drops primitives that repeat an earlier one (converted assets sometimes hold a collider twice)."""
    kept, seen = [], set()
    for primitive in primitives:
        key = (primitive.shape,) + tuple(
            round(float(v), 5) for v in (*primitive.size, *primitive.position, *primitive.rotation)
        )
        if key not in seen:
            seen.add(key)
            kept.append(primitive)
    return kept


def _primitive_points(primitive: Primitive) -> np.ndarray:
    """Points on a primitive's surface in the body frame, for bounds and hulls."""
    if primitive.shape == "box":
        shape = meshes.box(primitive.size)
    elif primitive.shape == "sphere":
        shape = meshes.sphere(primitive.size[0] / 2.0, 12, 6)
    else:
        shape = meshes.cylinder(primitive.size[0] / 2.0, primitive.size[2], 12)
    return frames.transform_points(frames.compose_quat(primitive.position, primitive.rotation), shape.positions)


def build_body(spec: BodySpec, environment: Environment, options: Options, taken_ids: set) -> Body | None:
    to_frame = frames.invert(spec.frame)
    visual_pieces = []
    primitives = []
    hull_meshes = []  # collision meshes that are convex hulls already
    raw_meshes = []  # (mesh, part) pairs collided with as triangles

    for part in spec.parts:
        to_body = to_frame @ part.transform
        if part.kind == "visual":
            source = part.mesh if part.mesh is not None else tessellate(part.shape, part.size)
            visual_pieces.append((meshes.drop_degenerate(source.transformed(to_body)), part.material))
            continue
        if part.mesh is None:
            solid = _primitives_for(part, to_body)
            if solid is not None:
                primitives.extend(solid)
            else:
                hull_meshes.append(collision.convex_hull(tessellate(part.shape, part.size).transformed(to_body).positions))
            continue
        if part.mesh.is_empty:
            continue
        if part.approximation in ("box", "sphere"):
            solid = _bounds_primitive(part, to_body)
            if solid is not None:
                primitives.extend(solid)
                continue
        local = part.mesh.transformed(to_body)
        if part.approximation == "mesh":
            raw_meshes.append(meshes.drop_degenerate(TriMesh(local.positions, local.triangles)))
        else:
            hull_meshes.append(collision.convex_hull(local.positions))

    visual = _merge_visual(visual_pieces)
    primitives = _without_duplicates(primitives)

    if sum(len(m.triangles) for m in raw_meshes) > options.max_collision_triangles:
        environment.warn(
            f"{spec.name}: its triangle-mesh collision geometry has more than "
            f"{options.max_collision_triangles} triangles; the convex hull of each part is used instead."
        )
        hull_meshes.extend(collision.convex_hull(m.positions) for m in raw_meshes)
        raw_meshes = []

    collision_parts = hull_meshes + raw_meshes
    if not collision_parts and not primitives and visual_pieces and not spec.robot:
        mode = "hull" if spec.role == "movable" else options.visual_collision
        if mode == "mesh" and sum(len(m.triangles) for m, _ in visual_pieces) > options.max_collision_triangles:
            mode = "hull"
        if mode == "mesh":
            collision_parts = [TriMesh(m.positions, m.triangles) for m, _ in visual_pieces]
        elif mode == "hull":
            collision_parts = [collision.convex_hull(m.positions) for m, _ in visual_pieces]
        if mode != "none":
            environment.warn(
                f"{spec.name}: no collision geometry in the source; its visible geometry is used "
                f"({'triangles' if mode == 'mesh' else 'convex hulls'})."
            )

    collision_mesh = meshes.concatenate(collision_parts, keep_attributes=False) if collision_parts else None
    if collision_mesh is not None and collision_mesh.is_empty:
        collision_mesh = None
    if visual is None and collision_mesh is None and not primitives:
        return None

    hull = None
    if spec.role == "movable":
        points = [collision_mesh.positions] if collision_mesh is not None else []
        points.extend(_primitive_points(p) for p in primitives)
        if not points and visual is not None:
            points = [visual.positions]
        if points:
            hull = collision.simplified_hull(np.concatenate(points), options.hull_vertices)

    return Body(
        id=unique_id(spec.name, taken_ids),
        name=spec.name,
        source_path=spec.source_path,
        role=spec.role,
        position=tuple(spec.frame[:3, 3]),
        rotation=tuple(frames.quat_from_matrix(spec.frame[:3, :3])),
        visual=visual,
        collision=collision_mesh,
        hull=hull,
        primitives=primitives,
        robot=spec.robot,
    )


def world_bounds(body: Body) -> tuple[np.ndarray, np.ndarray] | None:
    """World-space bounds of a body's collision geometry, or of its visible geometry without any."""
    points = []
    if body.collision is not None:
        points.append(body.collision.positions)
    points.extend(_primitive_points(p) for p in body.primitives)
    if not points and body.visual is not None:
        points.append(body.visual.positions)
    if not points:
        return None
    frame = frames.compose_quat(body.position, body.rotation)
    return meshes.bounds(frames.transform_points(frame, np.concatenate(points)))


def mark_ground(environment: Environment, options: Options) -> None:
    """Gives the role `ground` to the floor: a flat static body whose top is the lowest top in the
    scene and lies at z = 0, where simulators put their floor. The Unity importer shows the ground
    but leaves it out of the planning scene unless asked: a robot standing on a published floor
    starts in collision with it.
    """
    tops = []
    for body in environment.bodies:
        if body.robot:
            continue
        box = world_bounds(body)
        if box is not None:
            tops.append((box[1][2], body, box))
    if not tops:
        return
    lowest = min(top for top, _, _ in tops)
    for top, body, (low, high) in tops:
        if body.role != "static":
            continue
        extent = high - low
        flat = extent[2] <= 0.25 * min(extent[0], extent[1])
        if flat and top <= lowest + 0.02 and abs(top) <= options.ground_tolerance:
            body.role = "ground"


def assemble(specs: list, environment: Environment, options: Options | None = None) -> None:
    """Adds a body to the environment for every spec that has geometry, then marks the ground."""
    options = options or Options()
    taken = {body.id for body in environment.bodies}
    for spec in specs:
        body = build_body(spec, environment, options, taken)
        if body is None:
            environment.warn(f"{spec.name}: no geometry, left out.")
            continue
        environment.bodies.append(body)
    mark_ground(environment, options)
    if len(environment.bodies) > 200:
        environment.warn(
            f"{len(environment.bodies)} bodies: a planning scene this large is slow to send. "
            "Merge fixtures with --body, or leave some out with --skip."
        )

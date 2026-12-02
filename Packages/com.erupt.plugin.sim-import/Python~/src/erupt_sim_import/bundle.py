"""The environment bundle: the model the front ends fill and the files the Unity importer reads.

A bundle is a folder:

    environment.json   everything but vertex data (see `Environment.to_json`)
    meshes.bin         little-endian float32 / uint32 arrays the JSON points into by byte offset
    textures/          image files the materials name

Frame: right-handed, Z up, metres. Rotations are quaternions `[x, y, z, w]`. Mesh vertices are in
their body's frame. The JSON avoids dictionaries, nulls and nested arrays so that Unity's
`JsonUtility` reads it: "no value" is `-1` for an index and `""` for a string.
"""

from __future__ import annotations

import json
import re
import shutil
from dataclasses import dataclass, field
from pathlib import Path

import numpy as np

from . import FORMAT_NAME, FORMAT_VERSION, __version__
from .meshes import TriMesh

ROLES = ("static", "movable", "ground")
SHAPES = ("box", "sphere", "cylinder")


@dataclass
class Material:
    name: str
    color: tuple = (0.8, 0.8, 0.8, 1.0)  # linear RGBA; alpha below 1 only with `transparent`
    metallic: float = 0.0
    roughness: float = 0.5
    base_color_texture: str = ""  # source image file, copied into the bundle on write
    orm_texture: str = ""  # occlusion (R), roughness (G), metallic (B)
    transparent: bool = False

    def key(self) -> tuple:
        return (
            tuple(round(float(c), 4) for c in self.color),
            round(float(self.metallic), 4),
            round(float(self.roughness), 4),
            self.base_color_texture,
            self.orm_texture,
            self.transparent,
        )


@dataclass
class VisualMesh:
    """A body's visible geometry: one vertex buffer, one index list per material."""

    positions: np.ndarray
    normals: np.ndarray
    uvs: np.ndarray | None
    submeshes: list  # of (triangles (M, 3), material index or -1)


@dataclass
class Primitive:
    """A solid collision primitive, posed in its body's frame.

    `size` is the full extent along X, Y, Z for a box; `[d, d, d]` (diameter) for a sphere;
    `[d, d, h]` for a cylinder along its local Z.
    """

    shape: str
    size: tuple
    position: tuple = (0.0, 0.0, 0.0)
    rotation: tuple = (0.0, 0.0, 0.0, 1.0)


@dataclass
class Body:
    id: str  # unique, [A-Za-z0-9_]: the planning-scene object id
    name: str
    source_path: str
    role: str
    position: tuple
    rotation: tuple
    visual: VisualMesh | None = None
    collision: TriMesh | None = None  # merged collision mesh (triangles only)
    hull: TriMesh | None = None  # small convex hull, for the physics collider of a movable
    primitives: list = field(default_factory=list)
    robot: str = ""  # set on the leftover geometry of a robot (e.g. its mobile base)


@dataclass
class Link:
    name: str
    source_path: str
    position: tuple
    rotation: tuple


@dataclass
class Joint:
    name: str
    type: str  # revolute | prismatic | fixed | free | ball | other
    parent: str  # link name, "" for the world
    child: str
    position: float = 0.0
    has_position: bool = False


@dataclass
class Arm:
    name: str
    base_link: str
    tip_link: str
    joints: list


@dataclass
class Robot:
    name: str
    source_path: str
    links: list = field(default_factory=list)
    joints: list = field(default_factory=list)
    arms: list = field(default_factory=list)


@dataclass
class Environment:
    name: str
    source_kind: str  # usd | mjcf | isaaclab
    source_file: str
    materials: list = field(default_factory=list)
    bodies: list = field(default_factory=list)
    robots: list = field(default_factory=list)
    warnings: list = field(default_factory=list)

    def warn(self, message: str) -> None:
        if message not in self.warnings:
            self.warnings.append(message)


def sanitize_id(name: str) -> str:
    cleaned = re.sub(r"[^A-Za-z0-9_]", "_", name).strip("_")
    return cleaned or "object"


def unique_id(name: str, taken: set) -> str:
    base = sanitize_id(name)
    candidate, n = base, 2
    while candidate in taken:
        candidate = f"{base}_{n}"
        n += 1
    taken.add(candidate)
    return candidate


def _floats(values, digits: int = 6) -> list:
    return [round(float(v), digits) for v in values]


class _BinWriter:
    def __init__(self):
        self.chunks = []
        self.size = 0

    def add(self, array: np.ndarray, dtype: str) -> int:
        data = np.ascontiguousarray(array, dtype=dtype).tobytes()
        offset = self.size
        self.chunks.append(data)
        self.size += len(data)
        return offset


def _copy_texture(source: str, folder: Path, copied: dict) -> str:
    """Copies a texture into the bundle once; returns its path relative to the bundle."""
    if not source:
        return ""
    if source in copied:
        return copied[source]
    path = Path(source)
    if not path.is_file():
        copied[source] = ""
        return ""
    folder.mkdir(parents=True, exist_ok=True)
    taken = {Path(v).name.lower() for v in copied.values() if v}
    name, n = path.name, 2
    while name.lower() in taken:
        name = f"{path.stem}_{n}{path.suffix}"
        n += 1
    shutil.copyfile(path, folder / name)
    copied[source] = f"textures/{name}"
    return copied[source]


def write(environment: Environment, out_dir) -> Path:
    """Writes the bundle folder (replacing an earlier one) and returns the path of its JSON."""
    out = Path(out_dir)
    out.mkdir(parents=True, exist_ok=True)
    for stale in ("environment.json", "meshes.bin"):
        (out / stale).unlink(missing_ok=True)
    if (out / "textures").is_dir():
        shutil.rmtree(out / "textures")

    binary = _BinWriter()
    meshes = []

    def add_mesh(name, positions, normals, uvs, submeshes) -> int:
        entry = {
            "name": name,
            "vertexCount": int(len(positions)),
            "positionOffset": binary.add(positions, "<f4"),
            "normalOffset": -1 if normals is None else binary.add(normals, "<f4"),
            "uvOffset": -1 if uvs is None else binary.add(uvs, "<f4"),
            "submeshes": [],
        }
        for triangles, material in submeshes:
            entry["submeshes"].append(
                {
                    "indexOffset": binary.add(triangles, "<u4"),
                    "indexCount": int(np.asarray(triangles).size),
                    "material": int(material),
                }
            )
        meshes.append(entry)
        return len(meshes) - 1

    def add_plain(name, mesh: TriMesh | None) -> int:
        if mesh is None or mesh.is_empty:
            return -1
        return add_mesh(name, mesh.positions, None, None, [(mesh.triangles, -1)])

    copied = {}
    materials = []
    for material in environment.materials:
        base = _copy_texture(material.base_color_texture, out / "textures", copied)
        orm = _copy_texture(material.orm_texture, out / "textures", copied)
        for source, stored in ((material.base_color_texture, base), (material.orm_texture, orm)):
            if source and not stored:
                environment.warn(f"Texture not found, left out: {source}")
        materials.append(
            {
                "name": material.name,
                "color": _floats(material.color, 4),
                "metallic": round(float(material.metallic), 4),
                "roughness": round(float(material.roughness), 4),
                "baseColorTexture": base,
                "ormTexture": orm,
                "transparent": bool(material.transparent),
            }
        )

    bodies = []
    for body in environment.bodies:
        visual = -1
        if body.visual is not None and len(body.visual.positions):
            visual = add_mesh(
                f"{body.id}_visual", body.visual.positions, body.visual.normals, body.visual.uvs, body.visual.submeshes
            )
        bodies.append(
            {
                "id": body.id,
                "name": body.name,
                "sourcePath": body.source_path,
                "role": body.role,
                "position": _floats(body.position),
                "rotation": _floats(body.rotation, 7),
                "visualMesh": visual,
                "collisionMesh": add_plain(f"{body.id}_collision", body.collision),
                "hullMesh": add_plain(f"{body.id}_hull", body.hull),
                "primitives": [
                    {
                        "shape": p.shape,
                        "size": _floats(p.size),
                        "position": _floats(p.position),
                        "rotation": _floats(p.rotation, 7),
                    }
                    for p in body.primitives
                ],
                "robot": body.robot,
            }
        )

    robots = []
    for robot in environment.robots:
        robots.append(
            {
                "name": robot.name,
                "sourcePath": robot.source_path,
                "links": [
                    {
                        "name": link.name,
                        "sourcePath": link.source_path,
                        "position": _floats(link.position),
                        "rotation": _floats(link.rotation, 7),
                    }
                    for link in robot.links
                ],
                "joints": [
                    {
                        "name": joint.name,
                        "type": joint.type,
                        "parent": joint.parent,
                        "child": joint.child,
                        "position": round(float(joint.position), 6),
                        "hasPosition": bool(joint.has_position),
                    }
                    for joint in robot.joints
                ],
                "arms": [
                    {"name": arm.name, "baseLink": arm.base_link, "tipLink": arm.tip_link, "joints": list(arm.joints)}
                    for arm in robot.arms
                ],
            }
        )

    document = {
        "format": FORMAT_NAME,
        "version": FORMAT_VERSION,
        "name": environment.name,
        "source": {
            "kind": environment.source_kind,
            "file": environment.source_file,
            "generator": f"erupt_sim_import {__version__}",
        },
        "frame": "right-handed, Z up, metres",
        "meshFile": "meshes.bin",
        "meshByteLength": binary.size,
        "materials": materials,
        "meshes": meshes,
        "bodies": bodies,
        "robots": robots,
        "warnings": list(environment.warnings),
    }
    (out / "meshes.bin").write_bytes(b"".join(binary.chunks))
    path = out / "environment.json"
    path.write_text(json.dumps(document, indent=1) + "\n", encoding="utf-8")
    return path


def read(bundle_dir) -> dict:
    """Reads a bundle back for checks: the JSON document, with every mesh entry given
    `positions`, `normals`, `uvs` and each submesh `triangles` as arrays."""
    folder = Path(bundle_dir)
    document = json.loads((folder / "environment.json").read_text(encoding="utf-8"))
    if document.get("format") != FORMAT_NAME:
        raise ValueError(f"{folder} is not an ERUPT environment bundle")
    data = (folder / document["meshFile"]).read_bytes()
    if len(data) != document["meshByteLength"]:
        raise ValueError("meshes.bin does not have the length environment.json states")
    for mesh in document["meshes"]:
        n = mesh["vertexCount"]

        def block(offset, width):
            if offset < 0:
                return None
            return np.frombuffer(data, dtype="<f4", count=n * width, offset=offset).reshape(n, width)

        mesh["positions"] = block(mesh["positionOffset"], 3)
        mesh["normals"] = block(mesh["normalOffset"], 3)
        mesh["uvs"] = block(mesh["uvOffset"], 2)
        for sub in mesh["submeshes"]:
            sub["triangles"] = np.frombuffer(
                data, dtype="<u4", count=sub["indexCount"], offset=sub["indexOffset"]
            ).reshape(-1, 3)
    return document

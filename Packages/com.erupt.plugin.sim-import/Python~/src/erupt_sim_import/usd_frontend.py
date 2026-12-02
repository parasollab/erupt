"""USD front end: reads a composed stage (a file, or the live stage of a running simulator).

Needs `pxr`: `pip install usd-core`, or the copy inside Isaac Sim. What is read:

- geometry: meshes and the cube, sphere, cylinder, capsule and plane prims;
- what is seen: prims that are visible and not of purpose `guide` or `proxy`;
- what is collided with: prims under `PhysicsCollisionAPI`, with the approximation the simulator
  uses for them;
- structure: `PhysicsRigidBodyAPI` and the physics joints, which say what moves together;
- materials: UsdPreviewSurface, and the OmniPBR and OmniGlass MDL materials of Isaac Sim assets.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from pathlib import Path

import numpy as np

from . import frames
from .assemble import BodySpec, MaterialTable, Options, Part, assemble
from .bundle import Arm, Environment, Joint, Link, Material, Robot
from .classify import KinJoint, find_arms, subtree_links
from .meshes import TriMesh, triangulate, weld_corners
from .overrides import Overrides

INFINITE_PLANE_HALF_EXTENT = 5.0
PLANE_THICKNESS = 0.02

_APPROXIMATIONS = {
    "convexHull": "hull",
    "boundingCube": "box",
    "boundingSphere": "sphere",
    "none": "mesh",
    "convexDecomposition": "mesh",
    "meshSimplification": "mesh",
    "sdf": "mesh",
}
_TEXTURE_FOLDERS = ("", "textures", "texture", "Textures", "Texture", "materials/textures", "Materials/Textures")


@dataclass
class Hints:
    """What a running simulator knows that its stage does not say (see `isaaclab_frontend`).

    `poses` maps a prim path to its world pose `(position, quaternion [x, y, z, w])` in the stage's
    own units and axes; it replaces the pose the stage holds for that prim and carries everything
    below it along. `origin` is subtracted from every position (the origin of the one environment
    exported out of several). `joint_positions` maps a joint's prim path or name to its value in
    radians or metres. `robots` lists prim paths whose mechanisms are robots.
    """

    poses: dict = field(default_factory=dict)
    origin: tuple = (0.0, 0.0, 0.0)
    joint_positions: dict = field(default_factory=dict)
    robots: list = field(default_factory=list)


@dataclass
class _Geom:
    prim: object
    visual: bool
    collides: bool
    body: str  # path of the rigid body it belongs to, "" for none


@dataclass
class _JointInfo:
    path: str
    name: str
    type: str
    body0: str  # rigid body path, "" for the world
    body1: str
    position: float = 0.0
    has_position: bool = False
    closes_loop: bool = False


class _Reader:
    def __init__(self, stage, name, source_file, source_kind, options, overrides, root, texture_dirs, hints, remote_reader=None):
        from pxr import Usd, UsdGeom

        self.Usd = Usd
        self.UsdGeom = UsdGeom
        self.stage = stage
        self.options = options
        self.overrides = overrides
        self.hints = hints or Hints()
        self.texture_dirs = [Path(d) for d in texture_dirs]
        self.remote_reader = remote_reader
        self.remote_files = {}
        self.environment = Environment(name=name, source_kind=source_kind, source_file=source_file)
        self.materials = MaterialTable(self.environment)
        self.time = Usd.TimeCode.EarliestTime()
        self.xforms = UsdGeom.XformCache(self.time)
        self.predicate = Usd.TraverseInstanceProxies(
            Usd.PrimIsActive & Usd.PrimIsDefined & Usd.PrimIsLoaded & ~Usd.PrimIsAbstract
        )
        self.root = stage.GetPrimAtPath(root) if root else stage.GetPseudoRoot()
        if not self.root or not self.root.IsValid():
            raise ValueError(f"No prim at {root} in the stage")
        self.normalise = self._stage_normalisation()
        self.hint_poses = {str(path).rstrip("/"): pose for path, pose in self.hints.poses.items()}
        self.material_cache = {}
        self.mesh_cache = {}
        self.geoms = []
        self.rigid_bodies = {}  # path -> prim
        self.kinematic = set()
        self.joints = []
        self.articulation_roots = []

    # --- frames ----------------------------------------------------------------------------

    def _stage_normalisation(self) -> np.ndarray:
        """Stage world -> bundle world: metres, Z up, the exported environment's origin at zero."""
        UsdGeom = self.UsdGeom
        stage = self.stage
        metres = 1.0
        if stage.HasAuthoredMetadata(UsdGeom.Tokens.metersPerUnit):
            metres = float(UsdGeom.GetStageMetersPerUnit(stage))
        else:
            self.environment.warn("The stage does not state its unit (metersPerUnit); metres are assumed.")
        up = "Z"
        if stage.HasAuthoredMetadata(UsdGeom.Tokens.upAxis):
            up = str(UsdGeom.GetStageUpAxis(stage))
        else:
            self.environment.warn("The stage does not state its up axis (upAxis); Z is assumed.")
        self.metres = metres
        m = np.eye(4)
        m[:3, :3] = frames.up_axis_to_z(up) * metres
        # The same change of basis, for coordinates given in a prim's own frame.
        self.basis_inverse = np.linalg.inv(m)
        return m @ frames.compose(-np.asarray(self.hints.origin, dtype=float))

    def _stage_world(self, prim) -> np.ndarray:
        """Local-to-world of a prim in stage units, column-vector convention."""
        return np.array(self.xforms.GetLocalToWorldTransform(prim), dtype=float).T

    def world(self, prim) -> np.ndarray:
        """Local-to-world of a prim in the bundle's frame, with any hinted pose applied."""
        own = self._stage_world(prim)
        if self.hint_poses:
            path = prim.GetPath()
            while not path.IsAbsoluteRootPath() and str(path) != "":
                key = str(path)
                if key in self.hint_poses:
                    anchor = self._stage_world(self.stage.GetPrimAtPath(path))
                    position, quat = self.hint_poses[key]
                    _, scale, _, clean = frames.decompose(anchor)
                    posed = frames.compose_quat(position, quat)
                    if clean:
                        posed[:3, :3] = posed[:3, :3] * scale
                    own = posed @ np.linalg.inv(anchor) @ own
                    break
                path = path.GetParentPath()
        return self.normalise @ own

    def frame(self, prim) -> np.ndarray:
        """The rigid frame of a prim in the bundle's frame.

        The change of units and up axis applies to a prim's own axes as well as to the world's:
        a prim that is not rotated in a Y-up stage is not rotated in the bundle either, and its
        up direction is its local Z there. A robot link keeps the x-forward, z-up convention so.
        """
        return frames.rigid_part(self.world(prim) @ self.basis_inverse)

    # --- traversal -------------------------------------------------------------------------

    def collect(self) -> None:
        from pxr import UsdGeom, UsdPhysics

        skip = self.overrides.skip

        def visit(prim, body: str, colliding: bool, visible: bool):
            path = str(prim.GetPath())
            if self.overrides.matches(skip, path):
                return
            if prim.HasAPI(UsdPhysics.RigidBodyAPI):
                api = UsdPhysics.RigidBodyAPI(prim)
                if api.GetRigidBodyEnabledAttr().Get(self.time) is not False:
                    body = path
                    self.rigid_bodies[path] = prim
                    if api.GetKinematicEnabledAttr().Get(self.time):
                        self.kinematic.add(path)
            if prim.HasAPI(UsdPhysics.ArticulationRootAPI):
                self.articulation_roots.append(path)
            if prim.HasAPI(UsdPhysics.CollisionAPI):
                colliding = UsdPhysics.CollisionAPI(prim).GetCollisionEnabledAttr().Get(self.time) is not False
            if prim.IsA(UsdPhysics.Joint):
                self._add_joint(prim)
                return
            if prim.IsA(UsdGeom.Imageable):
                imageable = UsdGeom.Imageable(prim)
                if imageable.GetVisibilityAttr().Get(self.time) == UsdGeom.Tokens.invisible:
                    visible = False
                if prim.IsA(UsdGeom.Gprim):
                    purpose = imageable.ComputePurpose()
                    seen = visible and purpose in (UsdGeom.Tokens.default_, UsdGeom.Tokens.render)
                    if seen or colliding:
                        self.geoms.append(_Geom(prim, seen, colliding, body))
            for child in prim.GetFilteredChildren(self.predicate):
                visit(child, body, colliding, visible)

        if self.root.IsPseudoRoot():
            for child in self.root.GetFilteredChildren(self.predicate):
                visit(child, "", False, True)
        else:
            visit(self.root, "", False, True)

    def _body_of(self, path) -> str:
        """The rigid body a joint target belongs to: the target or the nearest body above it."""
        while path and not path.IsAbsoluteRootPath() and str(path) != "":
            if str(path) in self.rigid_bodies:
                return str(path)
            path = path.GetParentPath()
        return ""

    def _add_joint(self, prim) -> None:
        from pxr import UsdPhysics

        joint = UsdPhysics.Joint(prim)
        if joint.GetJointEnabledAttr().Get(self.time) is False:
            return
        targets0 = joint.GetBody0Rel().GetTargets()
        targets1 = joint.GetBody1Rel().GetTargets()
        if prim.IsA(UsdPhysics.RevoluteJoint):
            kind = "revolute"
        elif prim.IsA(UsdPhysics.PrismaticJoint):
            kind = "prismatic"
        elif prim.IsA(UsdPhysics.FixedJoint):
            kind = "fixed"
        elif prim.IsA(UsdPhysics.SphericalJoint):
            kind = "ball"
        else:
            kind = "other"
        info = _JointInfo(
            path=str(prim.GetPath()),
            name=prim.GetName(),
            type=kind,
            body0=str(targets0[0]) if targets0 else "",
            body1=str(targets1[0]) if targets1 else "",
            closes_loop=bool(joint.GetExcludeFromArticulationAttr().Get(self.time)),
        )
        value = self.hints.joint_positions.get(info.path, self.hints.joint_positions.get(info.name))
        if value is not None:
            info.position, info.has_position = float(value), True
        else:
            for attribute, scale in (
                ("state:angular:physics:position", np.pi / 180.0),
                ("state:linear:physics:position", None),
            ):
                attr = prim.GetAttribute(attribute)
                if attr and attr.HasAuthoredValue():
                    raw = float(attr.Get(self.time))
                    info.position = raw * scale if scale else raw * self.metres
                    info.has_position = True
                    break
        self.joints.append(info)

    # --- geometry --------------------------------------------------------------------------

    def _mesh_data(self, prim):
        """`(points, corner point index, corner triangles, face of triangle, corner normals,
        corner uvs)` of a mesh prim; cached per prototype for instanced meshes."""
        UsdGeom = self.UsdGeom
        key = str(prim.GetPrimInPrototype().GetPath()) if prim.IsInstanceProxy() else str(prim.GetPath())
        if key in self.mesh_cache:
            return self.mesh_cache[key]
        mesh = UsdGeom.Mesh(prim)
        points = mesh.GetPointsAttr().Get(self.time)
        counts = mesh.GetFaceVertexCountsAttr().Get(self.time)
        indices = mesh.GetFaceVertexIndicesAttr().Get(self.time)
        if not points or not counts or not indices:
            self.mesh_cache[key] = None
            return None
        points = np.asarray(points, dtype=float)
        counts = np.asarray(counts, dtype=np.int64)
        indices = np.asarray(indices, dtype=np.int64)
        if indices.max() >= len(points) or counts.sum() != len(indices):
            self.environment.warn(f"{prim.GetPath()}: inconsistent mesh, left out.")
            self.mesh_cache[key] = None
            return None
        corner_triangles, faces = triangulate(counts, indices)
        if mesh.GetOrientationAttr().Get(self.time) == UsdGeom.Tokens.leftHanded:
            corner_triangles = corner_triangles[:, ::-1]
        face_of_corner = np.repeat(np.arange(len(counts)), counts)

        def per_corner(values, interpolation, width):
            if values is None:
                return None
            values = np.asarray(values, dtype=float).reshape(-1, width)
            if interpolation == UsdGeom.Tokens.faceVarying and len(values) == len(indices):
                return values
            if interpolation in (UsdGeom.Tokens.vertex, UsdGeom.Tokens.varying) and len(values) == len(points):
                return values[indices]
            if interpolation == UsdGeom.Tokens.uniform and len(values) == len(counts):
                return values[face_of_corner]
            return None

        normals = None
        if mesh.GetSubdivisionSchemeAttr().Get(self.time) in (None, UsdGeom.Tokens.none):
            primvars = UsdGeom.PrimvarsAPI(prim)
            primvar = primvars.GetPrimvar("normals")
            if primvar and primvar.HasValue():
                normals = per_corner(primvar.ComputeFlattened(self.time), primvar.GetInterpolation(), 3)
            else:
                normals = per_corner(mesh.GetNormalsAttr().Get(self.time), mesh.GetNormalsInterpolation(), 3)
        uvs = None
        primvars = UsdGeom.PrimvarsAPI(prim)
        candidates = [primvars.GetPrimvar("st")] + [
            p for p in primvars.GetPrimvars() if "texCoord2" in str(p.GetTypeName()) or p.GetPrimvarName() in ("UVMap", "st0", "uv")
        ]
        for primvar in candidates:
            if primvar and primvar.HasValue():
                uvs = per_corner(primvar.ComputeFlattened(self.time), primvar.GetInterpolation(), 2)
                if uvs is not None:
                    break
        result = (points, indices, corner_triangles, faces, normals, uvs)
        self.mesh_cache[key] = result
        return result

    def _primitive(self, prim):
        """`(shape, size, extra local transform)` of a primitive gprim in stage units, or None."""
        UsdGeom = self.UsdGeom

        def axis_to_z(axis) -> np.ndarray:
            # Rotation taking the shape's own axis (local Z of the tessellated primitive) to `axis`.
            if axis == "X":
                return frames.compose((0, 0, 0), np.array([[0.0, 0.0, 1.0], [0.0, 1.0, 0.0], [-1.0, 0.0, 0.0]]))
            if axis == "Y":
                return frames.compose((0, 0, 0), np.array([[1.0, 0.0, 0.0], [0.0, 0.0, 1.0], [0.0, -1.0, 0.0]]))
            return np.eye(4)

        if prim.IsA(UsdGeom.Cube):
            size = float(UsdGeom.Cube(prim).GetSizeAttr().Get(self.time) or 2.0)
            return "box", (size, size, size), np.eye(4)
        if prim.IsA(UsdGeom.Sphere):
            return "sphere", (float(UsdGeom.Sphere(prim).GetRadiusAttr().Get(self.time) or 1.0),), np.eye(4)
        if prim.IsA(UsdGeom.Cylinder):
            shape = UsdGeom.Cylinder(prim)
            return (
                "cylinder",
                (float(shape.GetRadiusAttr().Get(self.time) or 1.0), float(shape.GetHeightAttr().Get(self.time) or 2.0)),
                axis_to_z(shape.GetAxisAttr().Get(self.time)),
            )
        if prim.IsA(UsdGeom.Capsule):
            shape = UsdGeom.Capsule(prim)
            return (
                "capsule",
                (float(shape.GetRadiusAttr().Get(self.time) or 0.5), float(shape.GetHeightAttr().Get(self.time) or 1.0)),
                axis_to_z(shape.GetAxisAttr().Get(self.time)),
            )
        if prim.IsA(UsdGeom.Plane):
            shape = UsdGeom.Plane(prim)
            # A collision plane is infinite; the slab stands in for it, its top face on the plane.
            half = INFINITE_PLANE_HALF_EXTENT / self.metres
            thickness = PLANE_THICKNESS / self.metres
            offset = axis_to_z(shape.GetAxisAttr().Get(self.time)) @ frames.compose((0.0, 0.0, -thickness / 2.0))
            return "box", (2 * half, 2 * half, thickness), offset
        return None

    def parts_of(self, geom: _Geom) -> list:
        from pxr import UsdPhysics, UsdShade

        UsdGeom = self.UsdGeom
        prim = geom.prim
        world = self.world(prim)
        parts = []
        if prim.IsA(UsdGeom.Mesh):
            data = self._mesh_data(prim)
            if data is None:
                return []
            points, indices, corner_triangles, faces, normals, uvs = data
            if geom.collides:
                approximation = "mesh"
                attr = UsdPhysics.MeshCollisionAPI(prim).GetApproximationAttr()
                if attr and attr.HasAuthoredValue():
                    approximation = _APPROXIMATIONS.get(str(attr.Get(self.time)), "mesh")
                mesh = weld_corners(points, indices, corner_triangles)
                parts.append(Part("collision", world, mesh, approximation=approximation))
            if geom.visual:
                binding = UsdShade.MaterialBindingAPI(prim)
                remaining = np.ones(len(corner_triangles), dtype=bool)
                for subset in binding.GetMaterialBindSubsets():
                    face_ids = subset.GetIndicesAttr().Get(self.time)
                    if face_ids is None or len(face_ids) == 0:
                        continue
                    chosen = np.isin(faces, np.asarray(face_ids)) & remaining
                    if not chosen.any():
                        continue
                    remaining &= ~chosen
                    material = self.material_of(subset.GetPrim(), prim)
                    parts.append(
                        Part("visual", world, weld_corners(points, indices, corner_triangles[chosen], normals, uvs), material=material)
                    )
                if remaining.any():
                    material = self.material_of(prim, prim)
                    parts.append(
                        Part("visual", world, weld_corners(points, indices, corner_triangles[remaining], normals, uvs), material=material)
                    )
            return parts
        primitive = self._primitive(prim)
        if primitive is None:
            self.environment.warn(f"{prim.GetPath()}: a {prim.GetTypeName()} is not supported, left out.")
            return []
        shape, size, extra = primitive
        transform = world @ extra
        if geom.collides:
            parts.append(Part("collision", transform, None, shape, size))
        if geom.visual and not prim.IsA(UsdGeom.Plane):
            parts.append(Part("visual", transform, None, shape, size, material=self.material_of(prim, prim)))
        return parts

    # --- materials -------------------------------------------------------------------------

    def material_of(self, bound_prim, gprim) -> int:
        from pxr import UsdShade

        material, _ = UsdShade.MaterialBindingAPI(bound_prim).ComputeBoundMaterial()
        if (not material or not material.GetPrim().IsValid()) and bound_prim != gprim:
            material, _ = UsdShade.MaterialBindingAPI(gprim).ComputeBoundMaterial()
        if material and material.GetPrim().IsValid():
            key = str(material.GetPath())
            if key not in self.material_cache:
                self.material_cache[key] = self.materials.add(self._read_material(material))
            return self.material_cache[key]
        # No material: the display colour, if there is one.
        color = self.UsdGeom.Gprim(gprim).GetDisplayColorAttr().Get(self.time)
        if color is not None and len(color):
            rgb = tuple(float(c) for c in color[0])
            opacity = self.UsdGeom.Gprim(gprim).GetDisplayOpacityAttr().Get(self.time)
            alpha = float(opacity[0]) if opacity is not None and len(opacity) else 1.0
            key = ("display", rgb, alpha)
            if key not in self.material_cache:
                self.material_cache[key] = self.materials.add(
                    Material(name="display_colour", color=rgb + (alpha,), transparent=alpha < 0.999)
                )
            return self.material_cache[key]
        return -1

    def _surface_shader(self, material):
        from pxr import UsdShade

        for context in (None, "mdl"):
            try:
                shader = material.ComputeSurfaceSource() if context is None else material.ComputeSurfaceSource([context])
            except Exception:  # noqa: BLE001 - older bindings take a token, not a list
                shader = material.ComputeSurfaceSource(context) if context else None
            if isinstance(shader, tuple):
                shader = shader[0]
            if shader and shader.GetPrim().IsValid():
                return shader
        for child in self.Usd.PrimRange(material.GetPrim(), self.predicate):
            if child.IsA(UsdShade.Shader):
                return UsdShade.Shader(child)
        return None

    def _input(self, shader, name):
        """`(value, texture file)` of a shader input: a constant, or the file of the texture
        node connected to it."""
        from pxr import Sdf, UsdShade

        port = shader.GetInput(name)
        if not port:
            return None, ""
        if port.HasConnectedSource():
            for source in port.GetConnectedSources()[0]:
                node = UsdShade.Shader(source.source.GetPrim())
                file_input = node.GetInput("file") if node else None
                if file_input:
                    return None, self._resolve_texture(file_input.GetAttr())
            attributes = port.GetValueProducingAttributes()
            value = attributes[0].Get(self.time) if attributes else None
        else:
            value = port.Get(self.time)
        if isinstance(value, Sdf.AssetPath):
            return None, self._resolve_texture(port.GetAttr())
        return value, ""

    def _resolve_texture(self, attribute) -> str:
        asset = attribute.Get(self.time)
        if asset is None:
            return ""
        authored = str(getattr(asset, "path", asset) or "")
        if not authored:
            return ""
        if "<UDIM>" in authored:
            self.environment.warn(f"UDIM texture sets are not supported, left out: {authored}")
            return ""
        resolved = str(getattr(asset, "resolvedPath", "") or "")
        if resolved and Path(resolved).is_file():
            return resolved
        # A file on a server (an Isaac asset's textures on Nucleus or the web): fetched through
        # the reader the caller gave, when there is one.
        remote = next((p for p in (resolved, authored) if "://" in p), "")
        if remote:
            if remote not in self.remote_files:
                self.remote_files[remote] = self.remote_reader(remote) if self.remote_reader else ""
            if self.remote_files[remote]:
                return self.remote_files[remote]
            self.environment.warn(f"Texture on a server, left out: {remote}")
            return ""
        # Not where the file says (an asset moved from another machine keeps absolute paths):
        # look for the file by name beside the layers that mention it and beside the stage.
        folders = []
        for spec in attribute.GetPropertyStack(self.time):
            real = spec.layer.realPath
            if real:
                folders.append(Path(real).parent)
        root = self.stage.GetRootLayer().realPath
        if root:
            folders.append(Path(root).parent)
        folders.extend(self.texture_dirs)
        name = Path(authored.replace("\\", "/")).name
        for folder in folders:
            relative = folder / authored
            if not Path(authored).is_absolute() and relative.is_file():
                return str(relative)
            for sub in _TEXTURE_FOLDERS:
                candidate = folder / sub / name
                if candidate.is_file():
                    return str(candidate)
        self.environment.warn(f"Texture not found, left out: {authored}")
        return ""

    def _read_material(self, material) -> Material:
        name = material.GetPrim().GetName()
        shader = self._surface_shader(material)
        if shader is None:
            return Material(name=name)

        def number(*names, default):
            for n in names:
                value, _ = self._input(shader, n)
                if value is not None:
                    try:
                        return float(value)
                    except (TypeError, ValueError):
                        continue
            return default

        def colour(*names):
            for n in names:
                value, texture = self._input(shader, n)
                if texture:
                    return None, texture
                if value is not None:
                    try:
                        return tuple(float(c) for c in value)[:3], ""
                    except TypeError:
                        continue
            return None, ""

        identifier = str(shader.GetIdAttr().Get(self.time) or "")
        mdl = shader.GetPrim().GetAttribute("info:mdl:sourceAsset:subIdentifier")
        mdl_name = str(mdl.Get(self.time) or "") if mdl else ""
        source = shader.GetPrim().GetAttribute("info:mdl:sourceAsset")
        if not mdl_name and source and source.Get(self.time):
            mdl_name = Path(str(source.Get(self.time).path)).stem

        if identifier == "UsdPreviewSurface":
            rgb, texture = colour("diffuseColor")
            opacity = number("opacity", default=1.0)
            return Material(
                name=name,
                color=(rgb or ((1.0, 1.0, 1.0) if texture else (0.18, 0.18, 0.18))) + (opacity,),
                metallic=number("metallic", default=0.0),
                roughness=number("roughness", default=0.5),
                base_color_texture=texture,
                transparent=opacity < 0.999,
            )
        if "Glass" in mdl_name:
            rgb, _ = colour("glass_color", "glass_color_constant")
            return Material(name=name, color=(rgb or (1.0, 1.0, 1.0)) + (0.25,), roughness=0.05, transparent=True)

        # OmniPBR and the MDL materials that follow its input names.
        _, texture = colour("diffuse_texture", "albedo_texture", "base_color_texture")
        rgb, _ = colour("diffuse_color_constant", "base_color", "diffuse_reflection_color", "diffuseColor")
        tint, _ = colour("diffuse_tint")
        if texture:
            rgb = tint or (1.0, 1.0, 1.0)
        elif rgb is None:
            rgb = (0.2, 0.2, 0.2) if mdl_name == "OmniPBR" else (0.5, 0.5, 0.5)
        _, orm = colour("ORM_texture")
        opacity = 1.0
        enabled, _ = self._input(shader, "enable_opacity")
        if enabled:
            opacity = number("opacity_constant", default=1.0)
        return Material(
            name=name,
            color=tuple(rgb) + (opacity,),
            metallic=number("metallic_constant", "metallic", default=1.0 if orm else 0.0),
            roughness=number("reflection_roughness_constant", "roughness", default=1.0 if orm else 0.5),
            base_color_texture=texture,
            orm_texture=orm,
            transparent=opacity < 0.999,
        )

    # --- structure -------------------------------------------------------------------------

    def _components(self):
        """Rigid bodies grouped by the joints between them. Returns a list of
        `(body paths, joints)` for every group held together by at least one joint."""
        parent = {path: path for path in self.rigid_bodies}

        def find(path):
            while parent[path] != path:
                parent[path] = parent[parent[path]]
                path = parent[path]
            return path

        from pxr import Sdf

        for joint in self.joints:
            joint.body0 = self._body_of(Sdf.Path(joint.body0)) if joint.body0 else ""
            joint.body1 = self._body_of(Sdf.Path(joint.body1)) if joint.body1 else ""
            if joint.body0 and joint.body1 and joint.body0 != joint.body1:
                parent[find(joint.body1)] = find(joint.body0)
        groups = {}
        for joint in self.joints:
            member = joint.body0 or joint.body1
            if member:
                groups.setdefault(find(member), ([], []))[1].append(joint)
        for path in self.rigid_bodies:
            if find(path) in groups:
                groups[find(path)][0].append(path)
        return list(groups.values())

    def _orient(self, bodies: list, joints: list):
        """Orients a group's joints away from its root: `(root body, [(joint, parent, child)])`.
        The root is the body a joint ties to the world, else the articulation root, else a body
        that is never a joint's second body."""
        root = None
        for joint in joints:
            if not joint.body0 or not joint.body1:
                root = joint.body0 or joint.body1
                if joint.type == "fixed":
                    break
        if root is None:
            for path in self.articulation_roots:
                inside = [b for b in bodies if b == path or b.startswith(path + "/")]
                if path in bodies:
                    root = path
                    break
                if inside and root is None:
                    seconds = {j.body1 for j in joints}
                    firsts = [b for b in inside if b not in seconds]
                    root = (firsts or inside)[0]
        if root is None:
            seconds = {j.body1 for j in joints}
            root = next((b for b in bodies if b not in seconds), bodies[0])

        neighbours = {}
        for joint in joints:
            if joint.body0 and joint.body1 and not joint.closes_loop:
                neighbours.setdefault(joint.body0, []).append((joint, joint.body1))
                neighbours.setdefault(joint.body1, []).append((joint, joint.body0))
        oriented, seen, queue = [], {root}, [root]
        while queue:
            current = queue.pop(0)
            for joint, other in neighbours.get(current, []):
                if other in seen:
                    continue
                seen.add(other)
                oriented.append((joint, current, other))
                queue.append(other)
        return root, oriented

    def _static_groups(self, loose: list) -> list:
        """Groups geometry that belongs to no rigid body into bodies: `[(prim path, geoms)]`.

        Going down from the top, a prim becomes one body when splitting it further would cut an
        object apart: it holds geometry directly, it pairs a collision-only child with a
        visual-only one, it is an instance, a model component, or carries mass. Otherwise each of
        its children that has geometry is looked at the same way.
        """
        from pxr import Kind, Usd, UsdPhysics

        if not loose:
            return []
        UsdGeom = self.UsdGeom
        under = {}  # prim path -> geoms in its subtree
        for geom in loose:
            path = geom.prim.GetPath()
            while True:
                under.setdefault(str(path), []).append(geom)
                if path.IsAbsoluteRootPath() or path == self.root.GetPath():
                    break
                path = path.GetParentPath()

        top = str(self.root.GetPath())
        groups = []

        def children_with_geometry(prim):
            return [c for c in prim.GetFilteredChildren(self.predicate) if str(c.GetPath()) in under]

        def descend(prim, is_top: bool):
            path = str(prim.GetPath())
            geoms = under.get(path, [])
            if not geoms:
                return
            if prim.IsA(UsdGeom.Gprim):
                groups.append((path, geoms))
                return
            children = children_with_geometry(prim)
            if path in self.overrides.split:
                for child in children:
                    descend(child, False)
                return
            keep = path in self.overrides.bodies
            if not keep and not is_top:
                keep = (
                    prim.IsInstance()
                    or prim.HasAPI(UsdPhysics.MassAPI)
                    or Usd.ModelAPI(prim).GetKind() == Kind.Tokens.component
                    or all(c.IsA(UsdGeom.Gprim) for c in children)
                )
                if not keep:
                    only_collision = any(all(not g.visual for g in under[str(c.GetPath())]) for c in children)
                    only_visual = any(all(not g.collides for g in under[str(c.GetPath())]) for c in children)
                    keep = only_collision and only_visual
            if keep:
                groups.append((path, geoms))
                return
            for child in children:
                descend(child, False)

        if top in under:
            descend(self.root, True)
        return groups

    def read(self) -> Environment:
        self.collect()
        if not self.geoms:
            self.environment.warn("No geometry found in the stage.")
        geoms_of = {}
        for geom in self.geoms:
            geoms_of.setdefault(geom.body, []).append(geom)

        specs = []
        jointed = set()
        for bodies, joints in self._components():
            jointed.update(bodies)
            self._add_mechanism(sorted(bodies), joints, geoms_of, specs)

        for path, prim in self.rigid_bodies.items():
            if path in jointed or path not in geoms_of:
                continue
            role = self.overrides.role_of(path, "static" if path in self.kinematic else "movable")
            parts = [p for g in geoms_of[path] for p in self.parts_of(g)]
            if parts:
                specs.append(BodySpec(prim.GetName(), path, role, self.frame(prim), parts))

        for path, geoms in self._static_groups(geoms_of.get("", [])):
            prim = self.stage.GetPrimAtPath(path)
            parts = [p for g in geoms for p in self.parts_of(g)]
            if parts:
                role = self.overrides.role_of(path, "static")
                specs.append(BodySpec(prim.GetName(), path, role, self.frame(prim), parts))

        specs.sort(key=lambda spec: spec.source_path)
        assemble(specs, self.environment, self.options)
        return self.environment

    def _add_mechanism(self, bodies: list, joints: list, geoms_of: dict, specs: list) -> None:
        from pxr import Sdf

        root, oriented = self._orient(bodies, joints)
        common = Sdf.Path(bodies[0])
        for body in bodies[1:]:
            common = common.GetCommonPrefix(Sdf.Path(body))
        common_path = str(common)

        # Short, unique link names: the prim name, or the path below the mechanism if names repeat.
        names = {}
        short = [Sdf.Path(b).name for b in bodies]
        for body, name in zip(bodies, short):
            if short.count(name) > 1:
                name = body[len(common_path) :].strip("/").replace("/", "_") or name
            names[body] = name
        world_joint = next((j for j in joints if not j.body0 or not j.body1), None)
        kin = [KinJoint(j.name, j.type, names[parent], names[child]) for j, parent, child in oriented]
        links = [names[b] for b in bodies]
        if world_joint is not None and world_joint.type != "fixed":
            links.append("world")
            kin.append(KinJoint(world_joint.name, world_joint.type, "world", names[root]))
        arms = find_arms(links, kin)

        wanted = self.overrides.matches(self.overrides.robots, common_path) or any(
            self.overrides.matches(self.overrides.robots, b) for b in bodies
        )
        hinted = any(b == r or b.startswith(str(r).rstrip("/") + "/") for r in self.hints.robots for b in bodies)
        forced_role = self.overrides.matches(self.overrides.static + self.overrides.movable, common_path)
        if (arms or wanted or hinted) and not forced_role:
            robot_prim = self.stage.GetPrimAtPath(common)
            name = robot_prim.GetName() if robot_prim and not common.IsAbsoluteRootPath() else names[root]
            taken = {r.name for r in self.environment.robots}
            base, n = name, 2
            while name in taken:
                name = f"{base}_{n}"
                n += 1
            robot = Robot(name=name, source_path=common_path)
            for body in bodies:
                frame = self.frame(self.rigid_bodies[body])
                robot.links.append(
                    Link(names[body], body, tuple(frame[:3, 3]), tuple(frames.quat_from_matrix(frame[:3, :3])))
                )
            if "world" in links:
                robot.links.append(Link("world", "", (0.0, 0.0, 0.0), (0.0, 0.0, 0.0, 1.0)))
            positions = {j.name: j for j in joints}
            for joint in kin:
                source = positions.get(joint.name)
                robot.joints.append(
                    Joint(
                        joint.name,
                        joint.type,
                        joint.parent,
                        joint.child,
                        source.position if source else 0.0,
                        bool(source and source.has_position),
                    )
                )
            in_arms = set()
            for i, arm in enumerate(arms):
                robot.arms.append(Arm(f"arm{i + 1}" if len(arms) > 1 else "arm", arm.base_link, arm.tip_link, arm.joints))
                in_arms |= subtree_links(arm.base_link, links, kin)
            if not arms:
                self.environment.warn(f"{name}: taken as a robot as asked, but no arm was found in it.")
            self.environment.robots.append(robot)
            rest = [b for b in bodies if names[b] not in in_arms and b in geoms_of]
            parts = [p for b in rest for g in geoms_of[b] for p in self.parts_of(g)]
            if parts:
                frame = self.frame(self.rigid_bodies[rest[0]])
                specs.append(BodySpec(f"{name}_base", common_path, "static", frame, parts, robot=name))
            return

        anchored = world_joint is not None or any(b in self.kinematic for b in bodies)
        role = self.overrides.role_of(common_path, "static" if anchored else "movable")
        if any(j.type != "fixed" for j in joints):
            self.environment.warn(f"{common_path}: its joints are fixed at their pose in the file.")
        parts = [p for b in bodies for g in geoms_of.get(b, []) for p in self.parts_of(g)]
        if parts:
            name = self.stage.GetPrimAtPath(common).GetName() if not common.IsAbsoluteRootPath() else names[root]
            frame = self.frame(self.rigid_bodies[root])
            specs.append(BodySpec(name or names[root], common_path, role, frame, parts))


def convert_stage(
    stage,
    name: str,
    source_file: str = "",
    source_kind: str = "usd",
    options: Options | None = None,
    overrides: Overrides | None = None,
    root: str | None = None,
    texture_dirs=(),
    hints: Hints | None = None,
    remote_reader=None,
) -> Environment:
    """Reads an open stage into an environment. `remote_reader`, if given, is called with the
    address of a texture that is not a local file and returns the path of a local copy, or ""."""
    reader = _Reader(
        stage,
        name,
        source_file,
        source_kind,
        options or Options(),
        overrides or Overrides(),
        root,
        texture_dirs,
        hints,
        remote_reader,
    )
    return reader.read()


def load(path, options=None, overrides=None, root=None, texture_dirs=(), hints=None) -> Environment:
    """Reads a USD file into an environment."""
    from pxr import Usd

    path = Path(path)
    stage = Usd.Stage.Open(str(path))
    if stage is None:
        raise ValueError(f"Could not open {path} as a USD stage")
    return convert_stage(stage, path.stem, path.name, "usd", options, overrides, root, texture_dirs, hints)

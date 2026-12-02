"""MuJoCo front end: compiles an MJCF (or loads an MJB) and reads the scene from the model.

Reading the compiled model, not the XML, gets includes, defaults, mesh scaling and frames resolved
by MuJoCo itself. Poses are those of the first keyframe, or of the model's reference pose.
"""

from __future__ import annotations

import tempfile
from pathlib import Path

import numpy as np

from . import frames
from .assemble import BodySpec, MaterialTable, Options, Part, assemble
from .bundle import Arm, Environment, Joint, Link, Material, Robot
from .classify import KinJoint, find_arms, subtree_links
from .materials import srgb_to_linear
from .meshes import TriMesh, weld_corners
from .overrides import Overrides

# Half-extent given to a plane that is infinite in the model.
INFINITE_PLANE_HALF_EXTENT = 5.0
PLANE_THICKNESS = 0.02

_JOINT_TYPES = {0: "free", 1: "ball", 2: "prismatic", 3: "revolute"}
_DEFAULT_RGBA = (0.5, 0.5, 0.5, 1.0)


def _name(mujoco, model, kind, index: int, prefix: str) -> str:
    name = mujoco.mj_id2name(model, kind, index)
    return name if name else f"{prefix}_{index}"


def _quat_xyzw(wxyz) -> tuple:
    w, x, y, z = (float(v) for v in wxyz)
    return (x, y, z, w)


class _Reader:
    def __init__(self, path: Path, overrides: Overrides):
        import mujoco

        self.mujoco = mujoco
        self.path = path
        self.overrides = overrides
        if path.suffix.lower() == ".mjb":
            self.model = mujoco.MjModel.from_binary_path(str(path))
        else:
            self.model = mujoco.MjModel.from_xml_path(str(path))
        self.data = mujoco.MjData(self.model)
        if self.model.nkey > 0:
            mujoco.mj_resetDataKeyframe(self.model, self.data, 0)
        mujoco.mj_forward(self.model, self.data)
        self.environment = Environment(name=path.stem, source_kind="mjcf", source_file=path.name)
        self.materials = MaterialTable(self.environment)
        self.texture_dir = None
        self.mesh_cache = {}
        self.material_cache = {}

    # --- names and poses ------------------------------------------------------------------

    def body_name(self, body: int) -> str:
        return "world" if body == 0 else _name(self.mujoco, self.model, self.mujoco.mjtObj.mjOBJ_BODY, body, "body")

    def body_frame(self, body: int) -> np.ndarray:
        return frames.compose(self.data.xpos[body], self.data.xmat[body].reshape(3, 3))

    def geom_frame(self, geom: int) -> np.ndarray:
        return frames.compose(self.data.geom_xpos[geom], self.data.geom_xmat[geom].reshape(3, 3))

    # --- materials -------------------------------------------------------------------------

    def _texture(self, material: int):
        """`(texture id, is 2D)` of a material's colour texture, or `(-1, False)`."""
        model = self.model
        ids = np.atleast_1d(model.mat_texid[material])
        role = int(getattr(self.mujoco.mjtTextureRole, "mjTEXROLE_RGB", 1)) if hasattr(self.mujoco, "mjtTextureRole") else 0
        candidates = [int(ids[role])] if len(ids) > role else []
        candidates += [int(i) for i in ids]
        for tex in candidates:
            if tex >= 0:
                return tex, int(model.tex_type[tex]) == int(self.mujoco.mjtTexture.mjTEXTURE_2D)
        return -1, False

    def _texture_pixels(self, tex: int) -> np.ndarray:
        model = self.model
        channels = int(model.tex_nchannel[tex]) if hasattr(model, "tex_nchannel") else 3
        h, w = int(model.tex_height[tex]), int(model.tex_width[tex])
        start = int(model.tex_adr[tex])
        return np.asarray(model.tex_data[start : start + h * w * channels]).reshape(h, w, channels)

    def _texture_file(self, tex: int) -> str:
        """Writes a model texture as a PNG and returns its path ('' without Pillow)."""
        try:
            from PIL import Image
        except ImportError:
            self.environment.warn("Pillow is not installed: MuJoCo textures are left out (pip install pillow).")
            return ""
        if self.texture_dir is None:
            self.texture_dir = Path(tempfile.mkdtemp(prefix="erupt_sim_import_"))
        name = _name(self.mujoco, self.model, self.mujoco.mjtObj.mjOBJ_TEXTURE, tex, "texture")
        target = self.texture_dir / f"{name}.png"
        if not target.exists():
            pixels = self._texture_pixels(tex)
            Image.fromarray(pixels[:, :, :3] if pixels.shape[2] >= 3 else pixels[:, :, 0]).save(target)
        return str(target)

    def material_for(self, geom: int, has_uvs: bool) -> int:
        model = self.model
        mat = int(model.geom_matid[geom])
        geom_rgba = tuple(float(v) for v in model.geom_rgba[geom])
        key = (mat, geom_rgba, has_uvs)
        if key in self.material_cache:
            return self.material_cache[key]
        rgba = geom_rgba
        name = "colour"
        metallic, roughness, texture = 0.0, 0.5, ""
        if mat >= 0:
            name = _name(self.mujoco, model, self.mujoco.mjtObj.mjOBJ_MATERIAL, mat, "material")
            if np.allclose(geom_rgba, _DEFAULT_RGBA):
                rgba = tuple(float(v) for v in model.mat_rgba[mat])
            if hasattr(model, "mat_metallic") and model.mat_metallic[mat] >= 0:
                metallic = float(model.mat_metallic[mat])
            if hasattr(model, "mat_roughness") and model.mat_roughness[mat] >= 0:
                roughness = float(model.mat_roughness[mat])
            else:
                roughness = float(np.clip(1.0 - model.mat_shininess[mat], 0.05, 1.0))
            tex, is_2d = self._texture(mat)
            if tex >= 0 and is_2d and has_uvs:
                texture = self._texture_file(tex)
            elif tex >= 0:
                # A texture the geometry has no coordinates for (a cube map, or a 2D map on a
                # primitive): its average colour stands in.
                mean = self._texture_pixels(tex)[:, :, :3].reshape(-1, 3).mean(axis=0) / 255.0
                rgba = tuple(float(a * b) for a, b in zip(rgba[:3], mean)) + (rgba[3],)
        color = srgb_to_linear(rgba)
        index = self.materials.add(
            Material(
                name=name,
                color=color,
                metallic=metallic,
                roughness=roughness,
                base_color_texture=texture,
                transparent=color[3] < 0.999,
            )
        )
        self.material_cache[key] = index
        return index

    # --- geometry --------------------------------------------------------------------------

    def mesh(self, mesh_id: int) -> TriMesh:
        if mesh_id in self.mesh_cache:
            return self.mesh_cache[mesh_id]
        model = self.model
        v0, vn = int(model.mesh_vertadr[mesh_id]), int(model.mesh_vertnum[mesh_id])
        f0, fn = int(model.mesh_faceadr[mesh_id]), int(model.mesh_facenum[mesh_id])
        positions = np.asarray(model.mesh_vert[v0 : v0 + vn], dtype=float)
        faces = np.asarray(model.mesh_face[f0 : f0 + fn], dtype=np.int64)
        corner_normals = None
        if hasattr(model, "mesh_normaladr") and hasattr(model, "mesh_facenormal"):
            n0 = int(model.mesh_normaladr[mesh_id])
            corner_normals = np.asarray(model.mesh_normal[n0 + np.asarray(model.mesh_facenormal[f0 : f0 + fn]).ravel()])
        elif len(model.mesh_normal) >= v0 + vn:
            corner_normals = np.asarray(model.mesh_normal[v0 : v0 + vn])[faces.ravel()]
        corner_uvs = None
        t0 = int(model.mesh_texcoordadr[mesh_id])
        if t0 >= 0:
            uvs = np.asarray(model.mesh_texcoord[t0 + np.asarray(model.mesh_facetexcoord[f0 : f0 + fn]).ravel()], dtype=float)
            # MuJoCo's V runs down the image; the bundle's (like USD's and Unity's) runs up.
            corner_uvs = np.stack([uvs[:, 0], 1.0 - uvs[:, 1]], axis=1)
        corners = np.arange(fn * 3, dtype=np.int64).reshape(fn, 3)
        result = weld_corners(positions, faces.ravel(), corners, corner_normals, corner_uvs)
        self.mesh_cache[mesh_id] = result
        return result

    def parts_of_geom(self, geom: int) -> list:
        mujoco, model = self.mujoco, self.model
        G = mujoco.mjtGeom
        kind = int(model.geom_type[geom])
        size = [float(v) for v in model.geom_size[geom]]
        frame = self.geom_frame(geom)
        collides = bool(model.geom_contype[geom] or model.geom_conaffinity[geom])
        name = _name(mujoco, model, mujoco.mjtObj.mjOBJ_GEOM, geom, "geom")

        mesh, shape, dims = None, "", ()
        if kind == G.mjGEOM_PLANE:
            hx = size[0] if size[0] > 0 else INFINITE_PLANE_HALF_EXTENT
            hy = size[1] if size[1] > 0 else INFINITE_PLANE_HALF_EXTENT
            shape, dims = "box", (2 * hx, 2 * hy, PLANE_THICKNESS)
            # A slab under the plane, its top face on it.
            frame = frame @ frames.compose((0.0, 0.0, -PLANE_THICKNESS / 2.0))
        elif kind == G.mjGEOM_SPHERE:
            shape, dims = "sphere", (size[0],)
        elif kind == G.mjGEOM_CAPSULE:
            shape, dims = "capsule", (size[0], 2 * size[1])
        elif kind == G.mjGEOM_CYLINDER:
            shape, dims = "cylinder", (size[0], 2 * size[1])
        elif kind == G.mjGEOM_ELLIPSOID:
            shape, dims = "ellipsoid", tuple(size)
        elif kind == G.mjGEOM_BOX:
            shape, dims = "box", (2 * size[0], 2 * size[1], 2 * size[2])
        elif kind == G.mjGEOM_MESH:
            mesh = self.mesh(int(model.geom_dataid[geom]))
        else:
            self.environment.warn(f"Geom '{name}': type {G(kind).name} is not supported, left out.")
            return []

        material = self.material_for(geom, mesh is not None and mesh.uvs is not None)
        alpha = self.environment.materials[material].color[3]
        # Groups 0 to 2 are the ones MuJoCo draws by default; collision-only geometry is kept in
        # the higher ones, or made fully transparent.
        visible = int(model.geom_group[geom]) <= 2 and alpha > 0.0
        parts = []
        if visible:
            parts.append(Part("visual", frame, mesh, shape, dims, material))
        if collides:
            parts.append(Part("collision", frame, mesh, shape, dims, approximation="hull"))
        return parts

    # --- structure -------------------------------------------------------------------------

    def tree_kinematics(self, bodies: list):
        """Links and joints of one kinematic tree. A body with several joints gets a link per
        extra joint, so every joint connects two links."""
        model = self.model
        links, joints, positions = [], [], {}
        members = set(bodies)
        for body in bodies:
            name = self.body_name(body)
            parent = int(model.body_parentid[body])
            parent_name = self.body_name(parent) if parent in members or parent == 0 else ""
            if parent == 0 and "world" not in links:
                links.append("world")
            first, count = int(model.body_jntadr[body]), int(model.body_jntnum[body])
            if count == 0:
                joints.append(KinJoint(f"{name}_fixed", "fixed", parent_name, name))
            previous = parent_name
            for k in range(count):
                j = first + k
                jname = _name(self.mujoco, model, self.mujoco.mjtObj.mjOBJ_JOINT, j, "joint")
                child = name if k == count - 1 else f"{name}__{jname}"
                if child != name:
                    links.append(child)
                jtype = _JOINT_TYPES.get(int(model.jnt_type[j]), "other")
                joints.append(KinJoint(jname, jtype, previous, child))
                if jtype in ("revolute", "prismatic"):
                    positions[jname] = float(self.data.qpos[int(model.jnt_qposadr[j])])
                previous = child
            links.append(name)
        return links, joints, positions

    def read(self, options: Options) -> Environment:
        model = self.model
        overrides = self.overrides
        geoms_of = {}
        for geom in range(model.ngeom):
            geoms_of.setdefault(int(model.geom_bodyid[geom]), []).append(geom)

        specs = []
        # Geoms fixed to the world: each is a body of its own.
        for geom in geoms_of.get(0, []):
            name = _name(self.mujoco, model, self.mujoco.mjtObj.mjOBJ_GEOM, geom, "world_geom")
            if overrides.matches(overrides.skip, name):
                continue
            parts = self.parts_of_geom(geom)
            if parts:
                specs.append(BodySpec(name, f"geom:{name}", "static", frames.rigid_part(self.geom_frame(geom)), parts))

        trees = {}
        for body in range(1, model.nbody):
            trees.setdefault(int(model.body_rootid[body]), []).append(body)

        for root, bodies in trees.items():
            root_name = self.body_name(root)
            if overrides.matches(overrides.skip, root_name):
                continue
            links, joints, positions = self.tree_kinematics(bodies)
            arms = find_arms(links, joints)
            is_robot = bool(arms) or overrides.matches(overrides.robots, root_name)
            if is_robot and not overrides.matches(overrides.static + overrides.movable, root_name):
                self.add_robot(root_name, bodies, links, joints, positions, arms, geoms_of, specs)
                continue
            first, count = int(model.body_jntadr[root]), int(model.body_jntnum[root])
            free = any(int(model.jnt_type[first + k]) == 0 for k in range(count))
            role = overrides.role_of(root_name, "movable" if free else "static")
            if any(int(model.body_jntnum[b]) for b in bodies if b != root) or (count and not free):
                self.environment.warn(f"{root_name}: its joints are fixed at their pose in the model.")
            parts = [p for b in bodies for g in geoms_of.get(b, []) for p in self.parts_of_geom(g)]
            if parts:
                specs.append(BodySpec(root_name, f"body:{root_name}", role, self.body_frame(root), parts))

        assemble(specs, self.environment, options)
        return self.environment

    def add_robot(self, name, bodies, links, joints, positions, arms, geoms_of, specs) -> None:
        robot = Robot(name=name, source_path=f"body:{name}")
        frame_of = {self.body_name(b): self.body_frame(b) for b in bodies}
        frame_of["world"] = np.eye(4)
        real = [link for link in links if link in frame_of]
        for link in real:
            frame = frame_of[link]
            robot.links.append(
                Link(link, f"body:{link}", tuple(frame[:3, 3]), tuple(frames.quat_from_matrix(frame[:3, :3])))
            )
        for joint in joints:
            robot.joints.append(
                Joint(joint.name, joint.type, joint.parent, joint.child, positions.get(joint.name, 0.0), joint.name in positions)
            )
        # An arm's base must be a real link: a joint chain that starts on a link invented for a
        # multi-joint body is anchored at that body's parent.
        def real_link(link: str) -> str:
            while link not in frame_of:
                link = next((j.parent for j in joints if j.child == link), "world")
            return link

        in_arms = set()
        for i, arm in enumerate(arms):
            base = real_link(arm.base_link)
            robot.arms.append(Arm(f"arm{i + 1}" if len(arms) > 1 else "arm", base, real_link(arm.tip_link), arm.joints))
            in_arms |= subtree_links(arm.base_link, links, joints)
        if not arms:
            self.environment.warn(f"{name}: taken as a robot as asked, but no arm was found in it.")
        self.environment.robots.append(robot)

        # What is left of the robot outside its arms (a mobile base, a stand) is kept as scenery.
        rest = [b for b in bodies if self.body_name(b) not in in_arms]
        parts = [p for b in rest for g in geoms_of.get(b, []) for p in self.parts_of_geom(g)]
        if parts:
            specs.append(BodySpec(f"{name}_base", f"body:{name}", "static", self.body_frame(rest[0]), parts, robot=name))


def load(path, options: Options | None = None, overrides: Overrides | None = None) -> Environment:
    """Reads an MJCF or MJB file into an environment."""
    reader = _Reader(Path(path), overrides or Overrides())
    return reader.read(options or Options())

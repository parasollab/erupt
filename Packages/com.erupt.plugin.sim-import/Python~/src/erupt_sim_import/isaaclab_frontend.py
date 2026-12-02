"""Isaac Lab front end: exports the scene of a running Isaac Lab environment as a bundle.

The assembled scene of an Isaac Lab task exists only in the simulator: the robot is spawned at a
pose from the task's configuration, objects are placed by a sampler or restored from a recording,
and the physics engine keeps their poses to itself (with Fabric the USD stage is not updated).
`export_env` reads the live stage with the USD front end and takes every moving body's pose and
every joint's value from the physics views.

It runs inside Isaac Lab's Python, on the machine that runs the simulator:

    from erupt_sim_import import isaaclab_frontend
    isaaclab_frontend.export_env(env, "/path/to/bundle", name="my_task")

`scripts/export_isaaclab_env.py` does this for any registered Isaac Lab task. The bundle folder
is then copied to the machine with Unity. Nothing here imports Isaac at module level, so the
module loads (and `collect_hints` can be tested) anywhere.
"""

from __future__ import annotations

import tempfile
from pathlib import Path

from . import bundle
from .assemble import Options
from .overrides import Overrides
from .usd_frontend import Hints, convert_stage


def _rows(values) -> list:
    """A tensor or array as nested Python lists."""
    if hasattr(values, "detach"):
        values = values.detach().cpu()
    if hasattr(values, "tolist"):
        return values.tolist()
    return [list(row) if hasattr(row, "__iter__") else row for row in values]


def _pose(position, quat_wxyz) -> tuple:
    w, x, y, z = (float(v) for v in quat_wxyz)
    return tuple(float(v) for v in position), (x, y, z, w)


def _first(obj, *names):
    """The first of these attributes that the object has, else None."""
    for name in names:
        value = getattr(obj, name, None)
        if value is not None:
            return value
    return None


def _env_paths(paths, env_index: int, per_env: int) -> list:
    """The prim paths of one environment out of a view's paths: views list them per environment
    (a list of lists) or flat, environment after environment."""
    paths = list(paths)
    if paths and isinstance(paths[0], (list, tuple)):
        return list(paths[env_index])
    return paths[env_index * per_env : (env_index + 1) * per_env]


def _common_parent(paths: list) -> str:
    parts = [p.strip("/").split("/") for p in paths]
    shared = []
    for level in zip(*parts):
        if len(set(level)) != 1:
            break
        shared.append(level[0])
    if len(paths) == 1:
        shared = shared[:-1]
    return "/" + "/".join(shared)


def collect_hints(env, env_index: int = 0, robots=("robot",)) -> tuple:
    """What the simulator knows about one environment of a running Isaac Lab scene:
    `(hints, prim paths to leave out, warnings)`.

    `env` is an Isaac Lab environment (anything with a `scene`) or the `InteractiveScene` itself.
    `robots` names the scene entities that are robots even if no arm is found in them; arms are
    found by their kinematics regardless.
    """
    scene = getattr(env, "scene", env)
    warnings = []
    hints = Hints()
    origins = _first(scene, "env_origins")
    if origins is not None:
        hints.origin = tuple(float(v) for v in _rows(origins)[env_index])

    for name, articulation in dict(getattr(scene, "articulations", {}) or {}).items():
        try:
            view = articulation.root_physx_view
            data = articulation.data
            count = int(articulation.num_bodies)
            links = _env_paths(view.link_paths, env_index, count)
            positions = _rows(_first(data, "body_link_pos_w", "body_pos_w"))[env_index]
            rotations = _rows(_first(data, "body_link_quat_w", "body_quat_w"))[env_index]
            for path, position, rotation in zip(links, positions, rotations):
                hints.poses[str(path)] = _pose(position, rotation)
            joints = _env_paths(view.dof_paths, env_index, int(articulation.num_joints))
            values = _rows(data.joint_pos)[env_index]
            for path, value in zip(joints, values):
                hints.joint_positions[str(path)] = float(value)
            if name in robots and links:
                hints.robots.append(_common_parent([str(p) for p in links]))
        except Exception as error:  # noqa: BLE001 - an asset this version cannot read must not stop the export
            warnings.append(f"Articulation '{name}': its state could not be read ({error}); the stage's own poses are used.")

    for name, body in dict(getattr(scene, "rigid_objects", {}) or {}).items():
        try:
            paths = _env_paths(body.root_physx_view.prim_paths, env_index, 1)
            position = _rows(_first(body.data, "root_link_pos_w", "root_pos_w"))[env_index]
            rotation = _rows(_first(body.data, "root_link_quat_w", "root_quat_w"))[env_index]
            if paths:
                hints.poses[str(paths[0])] = _pose(position, rotation)
        except Exception as error:  # noqa: BLE001
            warnings.append(f"Rigid object '{name}': its pose could not be read ({error}); the stage's own pose is used.")

    for name, collection in dict(getattr(scene, "rigid_object_collections", {}) or {}).items():
        try:
            count = int(collection.num_objects)
            paths = list(collection.root_physx_view.prim_paths)
            positions = _rows(_first(collection.data, "object_link_pos_w", "object_pos_w"))[env_index]
            rotations = _rows(_first(collection.data, "object_link_quat_w", "object_quat_w"))[env_index]
            # The view lists the objects of one kind for every environment in turn.
            num_envs = max(1, len(paths) // max(1, count))
            for i in range(count):
                hints.poses[str(paths[i * num_envs + env_index])] = _pose(positions[i], rotations[i])
        except Exception as error:  # noqa: BLE001
            warnings.append(f"Object collection '{name}': its poses could not be read ({error}); the stage's own poses are used.")

    # Every other environment of a vectorised scene is a copy to leave out.
    others = [str(p) for i, p in enumerate(getattr(scene, "env_prim_paths", []) or []) if i != env_index]
    return hints, others, warnings


def _omniverse_reader():
    """Reads a file from a Nucleus server or a web address through Omniverse's client, for
    textures that an Isaac asset keeps beside itself on a server."""
    try:
        import omni.client
    except ImportError:
        return None
    folder = Path(tempfile.mkdtemp(prefix="erupt_sim_import_remote_"))

    def read(url: str) -> str:
        result, _, content = omni.client.read_file(url)
        if result != omni.client.Result.OK:
            return ""
        target = folder / Path(url.split("?")[0]).name
        target.write_bytes(memoryview(content).tobytes())
        return str(target)

    return read


def export_env(
    env,
    out_dir,
    name: str = "environment",
    env_index: int = 0,
    robots=("robot",),
    options: Options | None = None,
    overrides: Overrides | None = None,
    stage=None,
):
    """Writes the bundle of one environment of a running Isaac Lab scene and returns the
    environment that was written. `stage` defaults to the simulator's current stage."""
    if stage is None:
        import omni.usd

        stage = omni.usd.get_context().get_stage()
    hints, others, warnings = collect_hints(env, env_index, robots)
    overrides = overrides or Overrides()
    overrides.skip = list(overrides.skip) + others
    environment = convert_stage(
        stage,
        name=name,
        source_file=name,
        source_kind="isaaclab",
        options=options,
        overrides=overrides,
        hints=hints,
        remote_reader=_omniverse_reader(),
    )
    for warning in warnings:
        environment.warn(warning)
    bundle.write(environment, out_dir)
    return environment

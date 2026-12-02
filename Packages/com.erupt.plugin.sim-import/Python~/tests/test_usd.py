import numpy as np
import pytest

pytest.importorskip("pxr")
pytest.importorskip("PIL")

import usd_fixture
from erupt_sim_import import bundle, cli, usd_frontend
from erupt_sim_import.overrides import Overrides
from erupt_sim_import.usd_frontend import Hints


@pytest.fixture(scope="module")
def stage_file(tmp_path_factory):
    return usd_fixture.build(tmp_path_factory.mktemp("usd"))


@pytest.fixture(scope="module")
def room(stage_file):
    return usd_frontend.load(stage_file)


def body(environment, name):
    return next(b for b in environment.bodies if b.id == name)


def world_bounds(b):
    from erupt_sim_import.assemble import world_bounds as bounds

    return bounds(b)


def test_roles_and_what_is_left_out(room):
    roles = {b.id: b.role for b in room.bodies}
    assert roles == {
        "Floor": "ground",
        "Table": "static",
        "Counter": "static",
        "Conveyor": "static",  # kinematic: it moves in the simulator, but nothing can push it
        "Cabinet": "static",  # fixed to the world; its drawer joint is frozen
        "Kettle": "movable",  # jointed but free
        "Mug": "movable",
        "Can_1": "movable",
        "Can_2": "movable",
    }
    # The switched-off prim, the invisible one and the invisible site are gone.
    assert not any("SwitchedOff" in b.source_path or "Ghost" in b.source_path for b in room.bodies)
    assert any("Cabinet" in w and "fixed" in w for w in room.warnings)


def test_units_and_up_axis_are_normalised(room):
    # Y up, centimetres: (x, y, z) cm -> (x, -z, y) m.
    table = body(room, "Table")
    assert np.allclose(table.position, [1.0, 0.5, 0.0], atol=1e-6)
    low, high = world_bounds(table)
    # The 1.2 m x 0.8 m top is turned a quarter about the up axis.
    assert np.allclose(high - low, [0.8, 1.2, 0.74], atol=1e-6) and high[2] == pytest.approx(0.74)
    low, high = world_bounds(body(room, "Floor"))
    assert high[2] == pytest.approx(0.0, abs=1e-9) and np.allclose(high - low, [5, 5, 0.1], atol=1e-6)
    assert np.allclose(body(room, "Mug").position, [1.0, 0.5, 0.78], atol=1e-6)


def test_primitives_and_their_axes(room):
    table = body(room, "Table")
    assert sorted(p.shape for p in table.primitives) == ["box", "cylinder"]
    leg = next(p for p in table.primitives if p.shape == "cylinder")
    assert np.allclose(leg.size, [0.06, 0.06, 0.7], atol=1e-6)
    # The leg stands up: its axis (local Z of the primitive) is the body's Z.
    from erupt_sim_import import frames

    assert np.allclose(np.abs(frames.matrix_from_quat(leg.rotation) @ [0, 0, 1]), [0, 0, 1], atol=1e-6)
    top = next(p for p in table.primitives if p.shape == "box")
    assert np.allclose(sorted(top.size), [0.04, 0.8, 1.2], atol=1e-6)


def test_visible_and_collision_geometry_are_kept_apart(room):
    counter = body(room, "Counter")
    # Seen: the shell with two materials. Collided with: the two guide-purpose hulls.
    assert len(counter.visual.submeshes) == 2
    assert counter.primitives == [] and len(counter.collision.positions) == 16
    assert counter.visual.uvs is not None and len(counter.visual.positions) == 24
    low, high = world_bounds(counter)
    assert np.allclose(high - low, [1.2, 0.6, 0.9], atol=1e-6)


def test_left_handed_mesh_faces_outwards(room):
    mug = body(room, "Mug")
    p = mug.visual.positions
    volume = sum(
        float(np.einsum("ij,ij->i", p[t[:, 0]], np.cross(p[t[:, 1]], p[t[:, 2]])).sum() / 6.0)
        for t, _ in mug.visual.submeshes
    )
    assert volume == pytest.approx(0.08 * 0.10 * 0.08, rel=1e-6)
    assert mug.hull is not None


def test_materials_and_moved_textures(room, stage_file):
    by_name = {m.name: m for m in room.materials}
    assert by_name["Wood"].color[:3] == pytest.approx((0.5, 0.3, 0.1)) and by_name["Wood"].roughness == pytest.approx(0.7)
    assert by_name["Textured"].base_color_texture.endswith("checker.png")
    assert by_name["Glass"].transparent and by_name["Glass"].color[3] == pytest.approx(0.3)
    # The Isaac material names its textures by a path that does not exist here; they are found
    # by name beside the stage.
    pbr = by_name["Pbr"]
    assert pbr.base_color_texture == str(stage_file.parent / "textures" / "checker.png")
    assert pbr.orm_texture == pbr.base_color_texture and pbr.metallic == 1.0
    assert not any("not found" in w for w in room.warnings)


def test_robot_and_its_arm(room):
    (robot,) = room.robots
    assert robot.name == "Robot" and robot.source_path == "/World/Robot"
    (arm,) = robot.arms
    assert arm.base_link == "base" and arm.tip_link == "link6" and len(arm.joints) == 6
    base = next(link for link in robot.links if link.name == "base")
    assert np.allclose(base.position, [-0.5, -0.2, 0.74], atol=1e-6)
    # A quarter turn about the stage's up axis is a quarter turn about Z here.
    assert np.allclose(np.abs(base.rotation), [0, 0, np.sqrt(0.5), np.sqrt(0.5)], atol=1e-6)
    joints = {j.name: j for j in robot.joints}
    assert joints["joint3"].has_position and joints["joint3"].position == pytest.approx(np.radians(30))
    assert not any(b.robot for b in room.bodies)  # a fixed-base arm leaves nothing behind


def test_instances_are_separate_bodies(room):
    one, two = body(room, "Can_1"), body(room, "Can_2")
    assert np.allclose(np.subtract(two.position, one.position), [0.4, 0, 0], atol=1e-6)
    assert one.primitives[0].shape == "cylinder" and np.allclose(one.primitives[0].size, [0.06, 0.06, 0.1], atol=1e-6)


def test_overrides_and_root(stage_file):
    environment = usd_frontend.load(
        stage_file, overrides=Overrides(skip=["/World/Room"], static=["/World/Mug"], movable=["/World/Robot"])
    )
    roles = {b.id: b.role for b in environment.bodies}
    assert "Table" not in roles and roles["Mug"] == "static" and roles["Robot"] == "movable"
    assert environment.robots == []
    only_room = usd_frontend.load(stage_file, root="/World/Room")
    assert {b.id for b in only_room.bodies} == {"Floor", "Table", "Counter"}
    merged = usd_frontend.load(stage_file, overrides=Overrides(bodies=["/World/Room"]))
    assert "Room" in {b.id for b in merged.bodies} and "Table" not in {b.id for b in merged.bodies}


def test_hints_move_bodies_and_set_joints(stage_file):
    # Poses as a simulator reports them: stage units and axes (centimetres, Y up), with the
    # exported environment's own origin at (1000, 0, 0).
    hints = Hints(
        poses={"/World/Mug": ((1100.0, 90.0, 0.0), (0.0, 0.0, 0.0, 1.0))},
        origin=(1000.0, 0.0, 0.0),
        joint_positions={"joint2": 0.25, "/World/Robot/link4/joint5": -0.5},
    )
    environment = usd_frontend.load(stage_file, hints=hints)
    assert np.allclose(body(environment, "Mug").position, [1.0, 0.0, 0.9], atol=1e-6)
    assert np.allclose(body(environment, "Mug").rotation, [0, 0, 0, 1], atol=1e-6)
    # Everything else is shifted by the origin only.
    assert np.allclose(body(environment, "Table").position, [-9.0, 0.5, 0.0], atol=1e-6)
    joints = {j.name: j.position for j in environment.robots[0].joints}
    assert joints["joint2"] == pytest.approx(0.25) and joints["joint5"] == pytest.approx(-0.5)


def test_command_line_copies_textures(stage_file, tmp_path):
    assert cli.main([str(stage_file), str(tmp_path / "room")]) == 0
    document = bundle.read(tmp_path / "room")
    textured = next(m for m in document["materials"] if m["name"] == "Textured")
    assert textured["baseColorTexture"] == "textures/checker.png"
    assert (tmp_path / "room" / "textures" / "checker.png").is_file()
    assert document["source"]["kind"] == "usd" and len(document["robots"]) == 1

from pathlib import Path

import numpy as np
import pytest

pytest.importorskip("mujoco")

from erupt_sim_import import bundle, cli, mjcf_frontend
from erupt_sim_import.overrides import Overrides

CELL = Path(__file__).parent / "fixtures" / "three_robot_cell.xml"


@pytest.fixture(scope="module")
def cell():
    return mjcf_frontend.load(CELL)


def body(environment, name):
    return next(b for b in environment.bodies if b.id == name)


def test_roles(cell):
    roles = {b.id: b.role for b in cell.bodies}
    assert roles == {
        "floor": "ground",
        "post": "static",
        "table": "static",
        "cabinet": "static",
        "crate": "movable",
        "ball": "movable",
        "bracket": "movable",
    }


def test_three_robots_with_their_base_poses(cell):
    assert [r.name for r in cell.robots] == ["left", "right", "wall"]
    poses = {}
    for robot in cell.robots:
        (arm,) = robot.arms
        assert arm.base_link == robot.name and len(arm.joints) == 6 and arm.tip_link == f"{robot.name}_link6"
        base = next(link for link in robot.links if link.name == arm.base_link)
        poses[robot.name] = (base.position, base.rotation)
    assert np.allclose(poses["left"][0], [0.6, 0.3, 0.74]) and np.allclose(poses["left"][1], [0, 0, 0, 1])
    assert np.allclose(poses["right"][1], [0, 0, np.sin(np.pi / 3), np.cos(np.pi / 3)], atol=1e-6)
    assert np.allclose(poses["wall"][1], [-np.sqrt(0.5), 0, 0, np.sqrt(0.5)], atol=1e-6)
    # The arms themselves are the ERUPT robots' business: none of their geometry is a body.
    assert not any(b.robot for b in cell.bodies)


def test_primitives_stay_primitives(cell):
    table = body(cell, "table")
    assert sorted(p.shape for p in table.primitives) == ["box"] + ["cylinder"] * 4
    top = next(p for p in table.primitives if p.shape == "box")
    assert np.allclose(top.size, [1.2, 0.8, 0.04]) and np.allclose(top.position, [0, 0, 0.72])
    leg = next(p for p in table.primitives if p.shape == "cylinder")
    assert np.allclose(leg.size, [0.06, 0.06, 0.7])
    assert table.collision is None
    floor = body(cell, "floor")
    assert np.allclose(floor.primitives[0].position, [0, 0, -0.01])  # the slab's top face is the plane
    assert np.allclose(body(cell, "ball").primitives[0].size, [0.06] * 3)


def test_a_mesh_geom_is_collided_with_as_its_hull(cell):
    bracket = body(cell, "bracket")
    assert bracket.primitives == [] and bracket.collision is not None and bracket.hull is not None
    assert len(bracket.visual.positions) >= 12
    assert len(bracket.collision.positions) == 10  # the two inner corners of the L are inside the hull


def test_fixture_joints_are_frozen_and_reported(cell):
    cabinet = body(cell, "cabinet")
    assert len(cabinet.primitives) == 2 and cabinet.role == "static"
    assert any("cabinet" in w and "fixed" in w for w in cell.warnings)
    assert np.allclose(cabinet.rotation, [0, 0, np.sqrt(0.5), np.sqrt(0.5)], atol=1e-6)


def test_materials(cell):
    by_name = {m.name: m for m in cell.materials}
    assert by_name["glass"].transparent and by_name["glass"].color[3] == pytest.approx(0.4)
    assert not by_name["wood"].transparent
    # sRGB 0.55 is about 0.263 linear.
    assert by_name["wood"].color[0] == pytest.approx(0.2633, abs=1e-3)
    assert len(body(cell, "cabinet").visual.submeshes) == 2


def test_overrides():
    environment = mjcf_frontend.load(CELL, overrides=Overrides(skip=["post", "wall"], static=["crate"], movable=["left"]))
    roles = {b.id: b.role for b in environment.bodies}
    assert "post" not in roles and roles["crate"] == "static" and roles["left"] == "movable"
    assert [r.name for r in environment.robots] == ["right"]


def test_command_line_writes_a_readable_bundle(tmp_path, capsys):
    assert cli.main([str(CELL), str(tmp_path / "cell"), "--name", "cell"]) == 0
    document = bundle.read(tmp_path / "cell")
    assert document["name"] == "cell" and document["source"]["kind"] == "mjcf"
    assert len(document["robots"]) == 3 and len(document["bodies"]) == 7
    for mesh in document["meshes"]:
        for sub in mesh["submeshes"]:
            assert sub["triangles"].max() < mesh["vertexCount"]
    assert "3 robot(s)" in capsys.readouterr().out

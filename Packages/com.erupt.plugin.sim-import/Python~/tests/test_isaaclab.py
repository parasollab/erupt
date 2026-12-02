"""The Isaac Lab front end, against a stand-in for a running scene: Isaac itself is not needed
to check what is done with its numbers."""

from types import SimpleNamespace

import numpy as np
import pytest

pytest.importorskip("pxr")
pytest.importorskip("PIL")

import usd_fixture
from erupt_sim_import import bundle, isaaclab_frontend


def fake_scene():
    """A two-environment scene over the stage of `usd_fixture`, as Isaac Lab would present it:
    poses in the stage's units (centimetres, Y up), quaternions w first, environment 1 the one of
    interest, 10 m along x from environment 0."""
    link_names = ["base"] + [f"link{i}" for i in range(1, 7)] + ["hand", "finger_left", "finger_right"]
    links = [f"/World/Robot/{name}" for name in link_names]
    lifted = np.array([[1000.0 - 50.0, 100.0 + 12.0 * min(i, 7), 20.0] for i in range(len(links))])
    upright = np.tile([1.0, 0.0, 0.0, 0.0], (len(links), 1))
    elsewhere = np.zeros_like(lifted)
    joints = [f"/World/Robot/{link_names[i - 1]}/joint{i}" for i in range(1, 7)] + [
        "/World/Robot/hand/finger_left_joint",
        "/World/Robot/hand/finger_right_joint",
    ]
    robot = SimpleNamespace(
        num_bodies=len(links),
        num_joints=len(joints),
        root_physx_view=SimpleNamespace(
            link_paths=[[p.replace("/World", "/Other") for p in links], links],
            dof_paths=[[p.replace("/World", "/Other") for p in joints], joints],
        ),
        data=SimpleNamespace(
            body_link_pos_w=np.stack([elsewhere, lifted]),
            body_link_quat_w=np.stack([upright, upright]),
            joint_pos=np.stack([np.zeros(8), np.array([0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.01, 0.01])]),
        ),
    )
    half = np.sqrt(0.5)
    mug = SimpleNamespace(
        root_physx_view=SimpleNamespace(prim_paths=["/Other/Mug", "/World/Mug"]),
        data=SimpleNamespace(
            root_link_pos_w=np.array([[0.0, 0.0, 0.0], [1100.0, 90.0, 0.0]]),
            # A quarter turn about the stage's up axis (Y), w first.
            root_link_quat_w=np.array([[1.0, 0.0, 0.0, 0.0], [half, 0.0, half, 0.0]]),
        ),
    )
    broken = SimpleNamespace(root_physx_view=SimpleNamespace(), data=SimpleNamespace())
    return SimpleNamespace(
        env_origins=np.array([[0.0, 0.0, 0.0], [1000.0, 0.0, 0.0]]),
        env_prim_paths=["/World/Room/Ghost", "/World"],
        articulations={"robot": robot},
        rigid_objects={"mug": mug, "broken": broken},
    )


def test_hints_take_poses_joints_and_the_environment_origin():
    hints, skip, warnings = isaaclab_frontend.collect_hints(fake_scene(), env_index=1)
    assert hints.origin == (1000.0, 0.0, 0.0)
    position, rotation = hints.poses["/World/Mug"]
    assert position == (1100.0, 90.0, 0.0)
    assert rotation == pytest.approx((0.0, np.sqrt(0.5), 0.0, np.sqrt(0.5)))  # x, y, z, w
    assert "/Other/Mug" not in hints.poses and len(hints.poses) == 11
    assert hints.joint_positions["/World/Robot/link2/joint3"] == pytest.approx(0.3)
    assert hints.robots == ["/World/Robot"]
    assert skip == ["/World/Room/Ghost"]
    assert len(warnings) == 1 and "broken" in warnings[0]


def test_export_uses_the_simulators_state_not_the_stages(tmp_path):
    from pxr import Usd

    stage = Usd.Stage.Open(str(usd_fixture.build(tmp_path / "stage")))
    environment = isaaclab_frontend.export_env(
        SimpleNamespace(scene=fake_scene()), tmp_path / "out", name="task", env_index=1, stage=stage
    )
    assert environment.source_kind == "isaaclab"
    bodies = {b.id: b for b in environment.bodies}
    # The mug is where the simulator has it, in this environment's own frame, in metres, Z up.
    assert np.allclose(bodies["Mug"].position, [1.0, 0.0, 0.9], atol=1e-6)
    assert np.allclose(np.abs(bodies["Mug"].rotation), [0, 0, np.sqrt(0.5), np.sqrt(0.5)], atol=1e-6)
    # What the simulator does not move is where the stage has it, shifted by the origin.
    assert np.allclose(bodies["Table"].position, [-9.0, 0.5, 0.0], atol=1e-6)

    (robot,) = environment.robots
    base = next(link for link in robot.links if link.name == "base")
    assert np.allclose(base.position, [-0.5, -0.2, 1.0], atol=1e-6)
    assert np.allclose(base.rotation, [0, 0, 0, 1], atol=1e-6)
    joints = {j.name: j for j in robot.joints}
    assert joints["joint3"].position == pytest.approx(0.3) and joints["joint3"].has_position
    assert any("broken" in w for w in environment.warnings)

    document = bundle.read(tmp_path / "out")
    assert document["source"]["kind"] == "isaaclab" and document["name"] == "task"

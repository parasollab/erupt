import numpy as np
import pytest

from erupt_sim_import import bundle, collision, frames, meshes
from erupt_sim_import.assemble import BodySpec, Options, Part, assemble
from erupt_sim_import.classify import KinJoint, find_arms


def signed_volume(mesh):
    p, t = mesh.positions, mesh.triangles
    return float(np.einsum("ij,ij->i", p[t[:, 0]], np.cross(p[t[:, 1]], p[t[:, 2]])).sum() / 6.0)


def test_quaternion_round_trip():
    rng = np.random.default_rng(1)
    for _ in range(50):
        q = rng.normal(size=4)
        q /= np.linalg.norm(q)
        q = -q if q[3] < 0 else q
        assert np.allclose(frames.quat_from_matrix(frames.matrix_from_quat(q)), q, atol=1e-9)


def test_decompose_scaled_and_mirrored_transforms():
    rotation = frames.matrix_from_quat([0.1, 0.2, 0.3, 0.9])
    m = frames.compose([1, 2, 3], rotation * [2.0, 3.0, 4.0])
    r, s, t, clean = frames.decompose(m)
    assert clean and np.allclose(s, [2, 3, 4]) and np.allclose(r, rotation) and np.allclose(t, [1, 2, 3])
    mirrored = frames.compose([0, 0, 0], np.diag([-1.0, 1.0, 1.0]))
    r, s, _, clean = frames.decompose(mirrored)
    assert clean and np.linalg.det(r) > 0 and s[0] < 0
    sheared = np.eye(4)
    sheared[0, 1] = 0.5
    assert not frames.decompose(sheared)[3]


def test_y_up_becomes_z_up():
    assert np.allclose(frames.up_axis_to_z("Y") @ [1, 2, 3], [1, -3, 2])
    assert np.allclose(frames.up_axis_to_z("Z"), np.eye(3))


@pytest.mark.parametrize(
    "shape,volume",
    [
        (meshes.box((1, 2, 3)), 6.0),
        (meshes.sphere(0.5), 4 / 3 * np.pi * 0.125),
        (meshes.cylinder(0.5, 2.0), np.pi * 0.25 * 2),
        (meshes.capsule(0.5, 1.0), np.pi * 0.25 + 4 / 3 * np.pi * 0.125),
    ],
)
def test_primitives_face_outwards(shape, volume):
    assert signed_volume(shape) == pytest.approx(volume, rel=0.05)
    outward = np.einsum("ij,ij->i", shape.normals, shape.positions)
    assert (outward > -1e-9).all()


def test_mirroring_a_mesh_keeps_it_facing_outwards():
    mirrored = meshes.box((1, 1, 1)).transformed(np.diag([-1.0, 1.0, 1.0, 1.0]))
    assert signed_volume(mirrored) == pytest.approx(1.0)


def test_triangulate_and_weld_split_only_where_attributes_differ():
    counts, indices = [4, 3], [0, 1, 2, 3, 0, 3, 4]
    corners, faces = meshes.triangulate(counts, indices)
    assert corners.tolist() == [[0, 1, 2], [0, 2, 3], [4, 5, 6]] and faces.tolist() == [0, 0, 1]
    points = np.array([[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0], [0, 2, 0]], dtype=float)
    plain = meshes.weld_corners(points, indices, corners)
    assert len(plain.positions) == 5
    uvs = np.array([[0, 0], [1, 0], [1, 1], [0, 1], [0.5, 0.5], [0, 1], [0, 2]], dtype=float)
    split = meshes.weld_corners(points, indices, corners, corner_uvs=uvs)
    assert len(split.positions) == 6  # point 0 has two different coordinates, point 3 one


def test_convex_hull_is_closed_outward_and_survives_flat_input():
    rng = np.random.default_rng(2)
    hull = collision.convex_hull(rng.normal(size=(200, 3)))
    assert signed_volume(hull) > 0
    centre = hull.positions.mean(axis=0)
    a, b, c = (hull.positions[hull.triangles[:, i]] for i in range(3))
    assert (np.einsum("ij,ij->i", np.cross(b - a, c - a), a - centre) > 0).all()
    flat = collision.convex_hull(np.array([[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], dtype=float))
    assert signed_volume(flat) > 0  # a thin box, not an error
    small = collision.simplified_hull(meshes.sphere(1.0, 48, 24).positions, 32)
    assert len(small.positions) <= 32 and signed_volume(small) > 0.5 * 4 / 3 * np.pi


def chain(prefix, base, n, kind="revolute"):
    links = [base] + [f"{prefix}{i}" for i in range(1, n + 1)]
    return links[1:], [KinJoint(f"{prefix}j{i}", kind, links[i - 1], links[i]) for i in range(1, n + 1)]


def test_an_arm_is_a_run_of_revolute_joints():
    links, joints = chain("l", "base", 7)
    links, joints = ["base", "hand", "f1", "f2"] + links, joints + [
        KinJoint("flange", "fixed", "l7", "hand"),
        KinJoint("fj1", "prismatic", "hand", "f1"),
        KinJoint("fj2", "prismatic", "hand", "f2"),
    ]
    arms = find_arms(links, joints)
    assert len(arms) == 1 and arms[0].base_link == "base" and arms[0].tip_link == "l7" and len(arms[0].joints) == 7


def test_a_cabinet_and_a_hand_are_not_arms():
    drawers = [KinJoint(f"d{i}", "prismatic", "body", f"drawer{i}") for i in range(3)]
    assert find_arms(["body", "drawer0", "drawer1", "drawer2"], drawers) == []
    links, joints = ["palm"], []
    for finger in "abcd":
        l, j = chain(finger, "palm", 4)
        links += l
        joints += j
    assert find_arms(links, joints) == []


def test_a_mobile_base_and_two_arms():
    links = ["world", "platform", "torso"]
    joints = [
        KinJoint("drive_x", "prismatic", "world", "platform"),
        KinJoint("lift", "prismatic", "platform", "torso"),
    ]
    for side in ("left", "right"):
        l, j = chain(side, "torso", 6)
        links += l
        joints += j
    arms = find_arms(links, joints)
    assert [a.base_link for a in arms] == ["torso", "torso"]
    assert sorted(a.tip_link for a in arms) == ["left6", "right6"]


def test_a_branch_of_revolute_joints_ends_an_arm():
    links, joints = chain("l", "base", 6)
    links = ["base", "k1", "k2"] + links
    joints += [KinJoint("knuckle1", "revolute", "l6", "k1"), KinJoint("knuckle2", "revolute", "l6", "k2")]
    arms = find_arms(links, joints)
    assert len(arms) == 1 and arms[0].tip_link == "l6"


def test_a_joint_loop_does_not_hang():
    links, joints = chain("l", "base", 3)
    joints.append(KinJoint("loop", "revolute", "l3", "base"))
    assert find_arms(["base"] + links, joints) == []


def test_assemble_keeps_primitives_and_hulls_meshes(tmp_path):
    environment = bundle.Environment("unit", "mjcf", "unit.xml")
    environment.materials.append(bundle.Material("red", (1, 0, 0, 1)))
    frame = frames.compose([1, 2, 3], frames.matrix_from_quat([0, 0, 0.3826834, 0.9238795]))
    specs = [
        BodySpec(
            "thing/one",
            "/thing",
            "movable",
            frame,
            [
                Part("visual", frame @ frames.compose([0, 0, 0.5]), None, "box", (0.2, 0.2, 0.2), material=0),
                Part("collision", frame @ frames.compose([0, 0, 0.5]) @ np.diag([2.0, 1.0, 1.0, 1.0]), None, "box", (0.2, 0.2, 0.2)),
                Part("collision", frame, None, "capsule", (0.05, 0.3)),
                Part("collision", frame @ np.diag([1.0, 2.0, 1.0, 1.0]), None, "sphere", (0.1,)),
                Part("collision", frame, meshes.box((0.1, 0.1, 0.1)), approximation="hull"),
            ],
        )
    ]
    assemble(specs, environment, Options())
    (body,) = environment.bodies
    assert body.id == "thing_one"
    assert np.allclose(body.position, [1, 2, 3])
    shapes = sorted(p.shape for p in body.primitives)
    assert shapes == ["box", "cylinder", "sphere", "sphere"]  # the squashed sphere became a mesh
    box = next(p for p in body.primitives if p.shape == "box")
    assert np.allclose(box.size, [0.4, 0.2, 0.2]) and np.allclose(box.position, [0, 0, 0.5])
    assert body.collision is not None and body.hull is not None and body.visual is not None
    assert len(body.visual.submeshes) == 1 and body.visual.submeshes[0][1] == 0

    document = bundle.read(bundle.write(environment, tmp_path / "out").parent)
    stored = document["bodies"][0]
    assert stored["visualMesh"] >= 0 and stored["collisionMesh"] >= 0 and stored["hullMesh"] >= 0
    visual = document["meshes"][stored["visualMesh"]]
    assert visual["normals"] is not None and visual["positions"].shape == (24, 3)
    assert visual["submeshes"][0]["triangles"].max() < visual["vertexCount"]


def test_ground_is_the_flat_body_at_zero(tmp_path):
    environment = bundle.Environment("unit", "mjcf", "unit.xml")
    slab = lambda z, size: Part("collision", frames.compose([0, 0, z]), None, "box", size)
    specs = [
        BodySpec("floor", "floor", "static", np.eye(4), [slab(-0.05, (4, 4, 0.1))]),
        BodySpec("table", "table", "static", np.eye(4), [slab(0.4, (1, 1, 0.8))]),
        BodySpec("shelf", "shelf", "static", np.eye(4), [slab(1.0, (1, 1, 0.02))]),
    ]
    assemble(specs, environment, Options())
    assert {b.id: b.role for b in environment.bodies} == {"floor": "ground", "table": "static", "shelf": "static"}


def test_a_table_top_without_a_floor_is_not_the_ground():
    environment = bundle.Environment("unit", "mjcf", "unit.xml")
    part = Part("collision", frames.compose([0, 0, 0.4]), None, "box", (1, 1, 0.04))
    assemble([BodySpec("top", "top", "static", np.eye(4), [part])], environment, Options())
    assert environment.bodies[0].role == "static"


def test_ids_are_unique_and_safe():
    taken = set()
    assert [bundle.unique_id(n, taken) for n in ("a b", "a/b", "ä", "")] == ["a_b", "a_b_2", "object", "object_2"]

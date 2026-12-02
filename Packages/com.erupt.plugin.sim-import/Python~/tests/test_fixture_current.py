"""The bundles committed for the Unity tests are what the converter writes today."""

import importlib.util
from pathlib import Path

import numpy as np
import pytest

pytest.importorskip("mujoco")
pytest.importorskip("pxr")
pytest.importorskip("PIL")

from erupt_sim_import import bundle

SCRIPT = Path(__file__).resolve().parents[1] / "scripts" / "regenerate_test_fixtures.py"
spec = importlib.util.spec_from_file_location("regenerate_test_fixtures", SCRIPT)
regenerate = importlib.util.module_from_spec(spec)
spec.loader.exec_module(regenerate)

HINT = "run Python~/scripts/regenerate_test_fixtures.py and commit Tests/Fixtures~"
IGNORED = {"positionOffset", "normalOffset", "uvOffset", "indexOffset", "meshByteLength", "generator"}


def same(a, b, where=""):
    if isinstance(a, dict):
        assert a.keys() == b.keys(), f"{where}: different fields; {HINT}"
        for key in a:
            if key in IGNORED or isinstance(a[key], np.ndarray) or a[key] is None:
                continue
            same(a[key], b[key], f"{where}.{key}")
    elif isinstance(a, list):
        assert len(a) == len(b), f"{where}: {len(a)} entries committed, {len(b)} written now; {HINT}"
        for i, (x, y) in enumerate(zip(a, b)):
            same(x, y, f"{where}[{i}]")
    elif isinstance(a, float) or isinstance(b, float):
        assert a == pytest.approx(b, abs=1e-5), f"{where}: {a} committed, {b} written now; {HINT}"
    else:
        assert a == b, f"{where}: {a!r} committed, {b!r} written now; {HINT}"


@pytest.fixture(scope="module")
def fresh(tmp_path_factory):
    target = tmp_path_factory.mktemp("fixtures")
    regenerate.write_all(target)
    return target


@pytest.mark.parametrize("name", ["three_robot_cell", "room"])
def test_committed_bundle_is_current(fresh, name):
    committed_dir = regenerate.FIXTURES / name
    assert (committed_dir / "environment.json").is_file(), f"{committed_dir} is missing; {HINT}"
    committed, written = bundle.read(committed_dir), bundle.read(fresh / name)
    for document in (committed, written):
        for mesh in document["meshes"]:
            if mesh["name"].endswith("_hull"):
                # Which of several equally extreme points a simplified hull keeps depends on
                # rounding, and so on the platform; its extent, checked below, does not.
                mesh["vertexCount"] = 0
                for sub in mesh["submeshes"]:
                    sub["indexCount"] = 0
    same(committed, written, name)
    for old, new in zip(committed["meshes"], written["meshes"]):
        # Vertex order inside a convex hull may differ between SciPy versions; its extent may not.
        assert np.allclose(old["positions"].min(axis=0), new["positions"].min(axis=0), atol=1e-5), HINT
        assert np.allclose(old["positions"].max(axis=0), new["positions"].max(axis=0), atol=1e-5), HINT
    assert sorted(p.name for p in (committed_dir / "textures").glob("*")) == sorted(
        p.name for p in (fresh / name / "textures").glob("*")
    ) if (committed_dir / "textures").is_dir() else True

"""Regenerates the bundles the Unity tests of this package read (`Tests/Fixtures~`).

Run it after a change to the converter or to the bundle format, from anywhere:

    python -B Packages/com.erupt.plugin.sim-import/Python~/scripts/regenerate_test_fixtures.py

`tests/test_fixture_current.py` fails while the committed bundles differ from what the converter
writes.
"""

from __future__ import annotations

import sys
import tempfile
from pathlib import Path

HERE = Path(__file__).resolve().parent
PYTHON_ROOT = HERE.parent
sys.path[:0] = [str(PYTHON_ROOT / "src"), str(PYTHON_ROOT / "tests")]

FIXTURES = PYTHON_ROOT.parent / "Tests" / "Fixtures~"


def write_all(target: Path) -> None:
    import usd_fixture
    from erupt_sim_import import bundle, mjcf_frontend, usd_frontend

    cell = mjcf_frontend.load(PYTHON_ROOT / "tests" / "fixtures" / "three_robot_cell.xml")
    bundle.write(cell, target / "three_robot_cell")
    with tempfile.TemporaryDirectory() as scratch:
        room = usd_frontend.load(usd_fixture.build(Path(scratch) / "stage"))
        bundle.write(room, target / "room")


if __name__ == "__main__":
    write_all(FIXTURES)
    print(f"Wrote {FIXTURES}")

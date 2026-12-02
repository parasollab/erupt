# erupt_sim_import

The converter of the ERUPT package `com.erupt.plugin.sim-import`: it reads a USD file, a MuJoCo
model or the scene of a running Isaac Lab environment and writes an ERUPT environment bundle,
which the package's Unity importer turns into a scene.

```bash
python3 -m pip install numpy scipy usd-core mujoco pillow     # usd-core for USD, mujoco for MuJoCo
PYTHONPATH=src python3 -B -m erupt_sim_import <input file> <output folder> [options]
python3 -B -m erupt_sim_import --help
```

Inside Isaac Sim, use its own `pxr`: do not install `usd-core` there.

- `src/erupt_sim_import`: the package. `usd_frontend`, `mjcf_frontend` and `isaaclab_frontend`
  read a scene; `assemble` turns what they found into bodies; `bundle` writes the files.
- `scripts/export_isaaclab_env.py`: exports a registered Isaac Lab task (run with Isaac Lab's Python).
- `scripts/regenerate_test_fixtures.py`: rewrites the bundles the Unity tests read.
- `tests`: `python3 -m pytest`.

The options, the rules and the bundle format are described in `../Documentation~/sim-import.md`.

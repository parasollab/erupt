# Changelog

All notable changes to `com.erupt.plugin.sim-import` are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added

- The package: an editor tool that turns a simulator environment into an ERUPT scene.
  - A Python converter (`Python~`, `python -m erupt_sim_import`) for USD files, MuJoCo models
    and, from inside Isaac Lab, the scene of a running environment
    (`isaaclab_frontend.export_env`, `scripts/export_isaaclab_env.py`). It writes an
    environment bundle: a JSON description, the mesh data and the textures.
  - `ERUPT > Environments > Import Simulation Environment…` and
    `EnvironmentImporter.Run` / `RunFromCommandLine`: the bundle becomes an environment prefab
    (fixed bodies as MoveIt collision objects, loose bodies as grabbable ones), its meshes,
    materials and textures, a report, and optionally a scene copied from a template with ERUPT
    robots where the simulator's arms stood.
  - Importing again updates the assets in place and keeps their GUIDs.

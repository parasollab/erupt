# Changelog

All notable changes to `com.erupt.robot.franka` are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added

- Franka Emika Panda with the Franka hand (`Robots/Panda.prefab`, `ROBOT=panda` on the ROS side):
  the arm most simulation benchmarks use, so that an environment imported from a simulator
  (`com.erupt.plugin.sim-import`) can have the same robot as its source. Made with Robot Setup
  from the description of MoveIt's `moveit_resources_panda_description`.

## [1.0.0-preview.1]

### Added

- Franka Research 3 with the Franka hand: wired robot prefab, robot profile and ghost
  prefab, made with ERUPT's Robot Setup from the description the ERUPT ROS workspace uses
  (`ROBOT=fr3`).

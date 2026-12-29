# Changelog

All notable changes to `com.erupt.plugin.robot-switch` are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added

- The plugin: a tier 3 **Robot** tab asks the active robot's ROS side (action `switch_robot`
  of a `robot_manager`, in the robot's namespace) for another robot, and the robot in the
  scene is replaced by the one the manager reports as ready (topic `robot_manager/status`).
- `ERUPT > Robots > Add Robot Switching to Scene` adds the plugin to a scene and lists the
  project's robot prefabs on it.

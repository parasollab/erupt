# Changelog

All notable changes to `com.erupt.plugin.correction` are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Fixed

- The title line of the Rollouts tab is kept inside the panel when a rollout's name is long.

### Added

- The plugin: replays recorded rollouts (arm, gripper and objects) on the active robot from the
  scene's `RolloutLibrary`, with the tool's path drawn in the scene and a tier 3 **Rollouts**
  tab (Previous, Next, Play/Pause, Time, how fast the arm returns after a push, Save
  correction, Reset).
- Corrections: a push of the path, made by holding the end effector while the rollout plays
  (the tool is off its path by as far as the hand has moved, with its tilt held, and eases back
  when let go); an adjustment made while the rollout stands still (the tool moved by its
  handle, or turned about its tool point with three rings, the path blending into that pose and
  out of it); both undoable; and an object put somewhere else. Every play-through is noted as a
  take.
- **Save correction**, available once there is a correction, writes the recorded and the
  corrected rollout to a file on the device and publishes the same text as `std_msgs/String` on
  `correction` in the robot's namespace.
- `ERUPT > Rollouts > Add Rollouts to Scene…` and its command-line twin
  (`RolloutSceneSetup.RunFromCommandLine`).

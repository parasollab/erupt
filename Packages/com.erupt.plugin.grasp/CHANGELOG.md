# Changelog

All notable changes to `com.erupt.plugin.grasp` are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased]

### Added

- The plugin: **Grasps** on an object's menu asks the active robot's ROS side (service
  `generate_grasps` in the robot's namespace) for candidate grasps of the object with the
  robot's gripper, generated there by GraspGenX. The grasps are shown around the object as
  outlines of the open gripper, yellow and the brighter the higher the score, grey when the arm
  cannot reach them,
  with a translucent copy of the robot's gripper on the chosen one.
- Choosing a grasp with the **Grasp** slider on the object's menu, or by pointing at an
  outline and selecting it. **Reach Grasp** poses the robot in the scene at the chosen grasp,
  gripper open, as one undoable step; a grasp out of reach refuses with the ROS side's reason.
- A tier 3 **Grasps** tab: number of grasps, minimum score, whether unreachable grasps are
  shown, and what the active robot's grasp generator reports.
- The grasps stay on show while a part of a robot or a plan is selected, so that a grasp can
  be made the goal, planned to, and another tried when that fails; they go when another
  object is selected or the selection is cleared.
- The verbs are on the menu only while the robot's grasp generator is heard from (topic
  `grasp_generator_status`).

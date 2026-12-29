# ERUPT Robot Switch Plugin

Replaces a robot of an ERUPT scene with another model while the app runs. The **Robot** tab
asks the robot's ROS side for another robot; when that robot is ready, the robot in the scene
is replaced by it. The objects of the scene stay.
Contract and lifecycle: `com.erupt.core/Documentation~/plugin-authoring.md`. What goes over the
wire: `MESSAGES.md`.

## Setup

1. **Scene.** `ERUPT > Robots > Add Robot Switching to Scene` adds the plugin to the open
   scene and lists every robot prefab of the project on it (a prefab beside its robot
   profile, known by the profile's `rosRobotName`). Run it again after adding a robot. Every
   listed robot is built into the app, so take out of the list what the scene does not need.
2. **ROS.** Start the robot's ROS side with `switchable.launch.py` of `erupt_bringup`
   (`erupt_ws`) instead of `demo.launch.py`. It runs a `robot_manager`, which starts the
   robot's stack and replaces it on request.

## Use

| Where | Control | What it does |
| --- | --- | --- |
| **Robot** tab | **Switch to** | Chooses among the robots the manager and the scene both know |
| **Robot** tab | **Switch** | Asks the active robot's manager for the chosen robot |

The tab's first line says what the manager reports; the last line what the last switch came
to. The controls are there only while a manager is heard from.

## Behaviour

- The scene follows the manager: whenever a manager reports a robot as ready that is not the
  robot in the scene, the robot in the scene is replaced. This holds for a switch asked for on
  the tab, one asked for from a terminal, a switch that failed and went back to the previous
  robot, and a scene that starts with another robot than its ROS side.
- The new robot has the old one's id, ROS namespace, base pose and place in the hierarchy.
  The other plugins see the old robot leave and a new one join: plans, goals, grasps and
  tasks of the old robot are dropped.
- **Switch** refuses, with the reason, while the robot executes, while a task is planned for
  it and while it carries an object (whatever would refuse moving its base).
- A robot the manager runs but the plugin's list does not have is left as it is, with a
  warning in the log.
- Any number of robots: each robot's manager is in the robot's own namespace.

# ERUPT Correction Plugin

Replays recorded rollouts of a robot arm in an ERUPT scene and records the user's corrections of
them. A rollout is a recorded motion: the arm's joints, the gripper, and the objects around it,
step by step (a learned policy's attempt at a task, for example). The user watches it, pushes
the tool's path where it should have gone differently, or moves an object, and saves the result.
Contract and lifecycle: `com.erupt.core/Documentation~/plugin-authoring.md`. Formats and
behaviour in full: `Documentation~/corrections.md`. Topic: `MESSAGES.md`.

## Setup

1. **Rollout files.** Put the rollouts of a scene in a folder under `Assets`, one JSON file
   each (the format is in `Documentation~/corrections.md`).
2. **Scene.** `ERUPT > Rollouts > Add Rollouts to Scene…`, and choose the folder. This makes
   the folder's library (`Rollouts.asset`), adds `Prefabs/CorrectionPlugin.prefab` to the open
   scene and gives it the library. `PluginHost` registers the plugin on Start. Run the menu
   item again after adding files.
3. **Objects.** A rollout names objects by id. The scene needs an object for each: one a planner
   plugin publishes under that id, or a GameObject of that name. A scene made by the simulation
   import (`com.erupt.plugin.sim-import`) of the simulator the rollout was recorded in has them.
4. **ROS (optional).** Saved corrections are published on `correction` in the robot's
   namespace. `ros2 run erupt_bringup correction_recorder.py` on the ROS side writes them to
   files. Without a connection they are still saved on the device.

## Use

The tier 3 **Rollouts** tab has seven controls:

| Control | What it does |
|---|---|
| **Previous**, **Next** | Step through the scene's rollouts. The first one is shown when the scene starts |
| **Play** / **Pause** | Play the rollout from where it stands; it stops at its end |
| **Time** | Move through the rollout by hand |
| **A correction blends back in** | How long the arm takes to come back to its path after a push, and how long the path takes to reach and leave a pose adjusted while paused (1 s) |
| **Save correction** | Save what was corrected, to a file and to ROS. Available once there is a correction |
| **Reset** | Forget the corrections of this rollout |

The corrections themselves are made in the scene:

- **Push the path, while it plays.** Take the end effector by its handle and move your hand the
  way the tool should go. The rollout keeps playing with the tool held off its path by as far
  as your hand has moved, its tilt held; when you let go, the arm eases back to the path. What
  the arm did is the corrected path (green over the recorded red).
- **Adjust the pose, while it stands still.** Pause where the pose is wrong. Drag the handle to
  move the tool in place, or drag one of the three rings around the gripper to turn it about
  its tool point (this is how the tilt of a carried bowl is corrected). The path blends into
  the adjusted pose before that moment and out of it after.
- Tier 1 **Undo** takes a push or an adjustment back.
- **Move an object.** Put an object somewhere else; a rollout that is playing stops when you
  pick it up. It stays there for the whole replay. Only objects the robot leaves alone in the
  rollout can be moved.

One plugin serves every robot in the scene: a rollout goes to the active robot, and each robot
has its own replay, corrections and `correction` topic.

## Tests

- Unity: `Tests/` (PlayMode, no ROS), on three robots and on one.
- Not covered by a test: the drag of the end-effector handle on a real robot prefab, and the
  headset.

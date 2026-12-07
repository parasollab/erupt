# Corrections of recorded rollouts

`com.erupt.plugin.correction` replays a recorded motion of a robot arm and of the objects around
it (a *rollout*: of a learned policy, of a planner, of a person) and records how the user
corrects it. This page is the reference: how it works, the two file formats, and what goes over
ROS. The steps are in the package's `README.md` and in the guide *Correcting a recorded motion*
on the documentation site.

## How it works

```
rollout files ── library asset ── replay on the robot ── corrections in the scene ── correction file
 (JSON, built      (per scene)     (arm, gripper,         (push the path,             + std_msgs/String
  into the app)                     objects, tool path)    move an object)              on "correction"
```

- A **rollout** is a file: joint values at a fixed rate, optionally the pose of the tool point,
  and the pose of every object at every step. The scene's `RolloutLibrary` lists the files; they
  are text assets, so they are built into the app.
- One rollout at a time is shown on the active robot. The arm and gripper are posed through the
  robot model (which keeps the joint limits), and each object named in the rollout is put where
  the rollout has it. Nothing is simulated: the bowl is in the gripper because the recording
  says where both were. The tool's path is drawn in the scene, the recorded path in red.
- The replay takes the robot from whatever drove it (a mirror of the real robot's joint states
  lets go) and pauses when something else takes it: the user's hand, a plan preview.
- Objects are written only when the time changes, so a paused scene can be edited.
- What a drag of the end-effector handle does depends on whether the rollout is playing when
  the hand closes: on a playing rollout it is a **push**, made as it plays; on one that stands
  still it is an **adjustment**, made in place. Picking up one of the rollout's objects stops a
  playing rollout (an object that is held, or that is no longer where the replay last put it).
- Every play-through is a **take**: when it was started, and the stretch of the rollout it
  covered. A replay that the user's grab stops and the push starts again is one take.

### A push

Holding the end-effector handle of a robot that shows a rollout is a push of its path. No new
interaction: the drag is the one that moves the arm everywhere else in ERUPT. It works like a
force on a compliant arm that is following its path.

- **The rollout keeps playing.** While the handle is held, the tool is off its path by as far
  as the user has moved their hand since taking hold. A hand that has not moved holds nothing
  off the path; a controller cannot sense force, so the hand's displacement stands in for it.
  (Taking hold stops the replay for a moment, as taking hold of the robot always does; the push
  starts it again in the same frame.)
- **The tool's rotation is held** as the rollout has it. The core's drag solver reaches a
  position and lets the wrist swing; the plugin replaces that posture, each frame, with one from
  its own solver (`ToolPoseSolver`: damped least squares on a Jacobian measured through the
  robot model, so it works on any robot and stays inside the joint limits). A push therefore
  changes where the tool goes and not how it is tilted. A carried object goes along with the hand.
- **Letting go, the arm eases back** to its path over the recovery time (a raised cosine,
  `PathDeformation.Remaining`): 1 s unless the user sets another on the tab. Taking hold again
  on the way back goes on from where the arm is, as the same push.
- **What the arm did is the corrected path.** Every step the replay passes during the push is
  kept with the offset of its moment, the joints solved for it, and drawn in green over the
  red path as it goes. Steps before the hand took hold are not changed: they had already played.
- A push that never took the tool 5 mm from its path is a touch, and nothing changes.
- If the replay stops during a push (the user pauses it, moves the time, saves, or the rollout
  ends), the push ends there. The rest of the way back to the path is worked out at once, so
  the corrected path has no jump in it.
- An object is **carried** over the steps at which it keeps its place relative to the tool while
  the tool travels (`RolloutTracks.FindCarried`). Over those steps it moves with the corrected
  tool. Before it is picked up and after it is put down it stays where the rollout has it.
- Every push is one entry of the undo history ("Push Path"). Pushes add up, within one
  play-through and over several: playing again shows the corrected path, and a push then is
  measured from it.
- A push the arm cannot follow all the way with the tilt held is kept as far as the arm got,
  and the user is told.

Only the drag of the end-effector handle is a push. Dragging a joint or a link pauses the replay
and changes the arm's posture as usual; the next step of the replay puts the rollout's posture
back.

### An adjustment while paused

On a rollout that stands still the user puts the tool in the pose it should have had at that
moment, with time to get it right. This is how the tilt of what the robot carries is corrected.

- **Move.** Dragging the end-effector handle moves the tool where it stands, with its rotation
  held. The replay stays paused.
- **Turn.** Three rings are drawn around the tool point while the replay stands still, one for
  each axis of the robot's planning frame. Dragging a ring turns the tool about that axis,
  through the tool point, by as far as the pointer goes round the ring. What the robot carries
  turns with it. The rings clear the gripper (their radius is a setting) and are not solid:
  nothing collides with them.
- **Letting go keeps it.** The path takes the adjusted pose at that step, blends into it over
  the blend time before the step and out of it over the same time after (the same raised
  cosine, the time set on the tab), and the joints of that stretch are solved again. Unlike a
  push, an adjustment also changes the path before its moment: nothing was playing.
- Under 5 mm and 1° it is a touch and nothing changes.
- Each adjustment is one entry of the undo history ("Adjust Pose"). Adjustments add up with
  each other and with pushes: turn about one ring, then another, then move.
- A drag that starts where two rings cross takes either; start it elsewhere on the ring. A
  ring seen nearly edge-on cannot say how far it was turned, and the tool stays as it was.
- A pose the arm cannot reach is kept as far as the arm got, and the user is told.

### A moved object

The user can pick up an object and put it somewhere else; a playing replay stops when they do.

- An object the rollout **never moves** stays where it was put, for the whole replay. It is
  saved as a moved object, with its pose before and after.
- An object the robot **moves in the rollout** goes back to where the rollout has it, with the
  reason shown at the object: its path is the robot's, and a different start would not be the
  rollout any more.
- Putting an object back where it was takes it out of the correction again.

### Saving

**Save correction** writes the correction file to the device and publishes the same text on the
robot's ROS bus. It needs at least one push, adjustment or moved object: a rollout nobody
corrected cannot be saved or published. A push that is still easing back is finished first. The rollout stays loaded, so
the user can go on and save again; every save is a file of its own. **Reset** goes back to the
recording. Loading another rollout discards a correction that was not saved (the tab says so).

Files are written to `corrections/` under the app's persistent data folder
(`Application.persistentDataPath`; on a Quest
`/sdcard/Android/data/<application id>/files/corrections`, which `adb pull` reads). The
`Save Folder` field of the plugin names another folder.

## Setting a scene up

1. Put the rollout files in a folder under `Assets`.
2. `ERUPT > Rollouts > Add Rollouts to Scene…` and choose the folder. It makes `Rollouts.asset`
   in that folder (the library, files in natural order of their names), adds
   `Prefabs/CorrectionPlugin.prefab` to the open scene if it has no correction plugin, and
   assigns the library. Run it again after adding or removing files.

From a shell, with the editor closed:

```bash
"$UNITY" -batchmode -projectPath . \
  -executeMethod Erupt.Plugins.Correction.Editor.RolloutSceneSetup.RunFromCommandLine \
  -scene Assets/Scenes/Kitchen.unity -rollouts Assets/Rollouts/Kitchen -quit
```

The plugin's settings: **Load First Rollout** (show the first rollout when the scene starts, on),
**Show Path**, **Show Tilt Rings**, **Tilt Ring Radius** (0.14 m), **Recovery Seconds** (how long
the arm takes to return after a push, and how long the path takes to reach and leave an
adjusted pose, 1 s), **Correction Topic** (`correction`), **Save Folder**.

An object of a rollout is found by its id: the id the environment registry has it under (for an
object a planner plugin publishes, its collision object id), otherwise the name of a GameObject.
In a scene made by the simulation import that is the name of the object's rigid body. A rollout
that names an object the scene does not have still plays; the user is told which is missing.

## The rollout file

JSON, read with Unity's `JsonUtility`, so every array is flat. Units and frames are the
recording's, not Unity's: metres and radians; poses in the **robot base frame** (the frame the
robot plans in), right-handed with z up, as `[x, y, z, qw, qx, qy, qz]`.

| Field | Type | Meaning |
|---|---|---|
| `format` | string | `"erupt-rollout"` |
| `version` | int | `1` |
| `id` | string | Names the rollout in the tab and in the files of its corrections |
| `task`, `prompt`, `source` | string | Labels, copied into every correction. `prompt` is shown in the tab |
| `note` | string | Shown in the tab under the prompt: what the person correcting should look for |
| `rateHz` | number | Steps per second |
| `steps` | int | Number of steps, at least 2 |
| `jointNames` | string[] | ROS names of the joints: the arm's, then any gripper joint that should move |
| `positions` | number[] | `steps × joints` values, row by row. Radians; metres for a prismatic joint |
| `toolPoses` | number[] | Optional, `steps × 7`: the pose of the tool point (for example the grasp point) |
| `objects` | array | One entry per object: `id` (in the scene), `name` (in the recording), `poses` (`steps × 7`) |

- **Joints.** A name is translated through the robot's name map, so one file serves robots whose
  joints are prefixed in Unity. A gripper joint the file does not name follows the one it does.
  A rollout with a joint the robot does not have is refused.
- **Tool point.** With `toolPoses`, the plugin works out where the tool point sits in the
  end-effector link from a few steps, and uses it for the drawn path and for the saved tool
  poses. If that place is not the same at every step (more than 1 cm or 3° apart) the file was
  recorded with another robot model and is refused. Without `toolPoses` the tool point is the
  end-effector link.
- **Joint limits.** A rollout that leaves the robot's limits plays inside them; the user is told
  which joint and by how much.

## The correction file

JSON with nested arrays, one row per step, in the same units and frames as the rollout file.

| Field | Meaning |
|---|---|
| `format`, `version` | `"erupt-correction"`, `1` |
| `saved_at` | UTC time, `2026-12-02T16:55:29Z` |
| `conventions` | The units and frames, in words |
| `rollout` | `id`, `task`, `prompt`, `note`, `source` of the rollout |
| `robot` | `id` of the ERUPT robot and `joint_names` (the rollout's, in its order) |
| `rate_hz`, `steps` | As in the rollout |
| `takes` | The play-throughs, in order: `started_at` (UTC), `from_time_s`, `to_time_s` (seconds into the rollout) |
| `pushes` | In the order they were made: `start_step` / `start_time_s` (the first step the push changed: where the hand took hold), `release_step` / `release_time_s`, `end_step` / `end_time_s` (the last step it changed), `peak_displacement_base` (`[x, y, z]`, the furthest the tool was held from its path), `recovery_s` |
| `adjustments` | Made while paused, in order: `step`, `time_s`, `made_at` (UTC), `displacement_base` (`[x, y, z]`, where the tool point was put relative to the path), `rotation_base` (`[qw, qx, qy, qz]`, how the tool was turned about its tool point, in the base frame), `blend_s` |
| `moved_objects` | `id`, `name`, `from_pose_base`, `to_pose_base` of each object the user moved |
| `planned` | The rollout as recorded: `joints` (steps × joints) and `tool_pose_base` (steps × 7) |
| `corrected` | The same after the pushes: what the arm did. The tool poses are measured from the solved joints. `corrected` minus `planned` is the offset the user held at every step |
| `objects` | Keyed by the object's `name`: `id`, `planned_pose_base`, `corrected_pose_base` (steps × 7). A carried object follows the corrected tool; a moved object has its new pose at every step |

The file is named `<rollout id>__<time>.json`, the time as `20261202T165529Z`.

## ROS

| Name | Type | Direction (seen from the app) | When |
|---|---|---|---|
| `correction` | `std_msgs/String` | publish | on **Save correction**: the correction file's text |

The name is relative to the robot's namespace (`/left/correction` for the robot in namespace
`left`). On the ROS side, `correction_recorder.py` of `erupt_bringup` in
[`erupt_ws`](https://github.com/parasollab/erupt_ws) writes each message to a file. The app
saves its own copy whether or not it is connected, and the tab says which of the two happened.

A scene with a planner plugin keeps its planning scene in step as usual: objects the replay
moves are sent on as moves, at the publishers' own rate.

## What it does not do

- It does not correct the timing of the motion: the time of every step is the rollout's. A
  push is made in real time, at the rollout's speed, and does not change the tool's tilt; the
  tilt is corrected while paused.
- It does not check the corrected path for collisions.
- It does not simulate: an object that is not carried stays where the rollout has it, whatever
  the corrected arm passes through.
- The corrected joints are one solution for the corrected tool path, close to the recorded
  joints. They are not a plan a controller was asked to follow.

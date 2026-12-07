# Correcting a recorded motion

The correction plugin (`com.erupt.plugin.correction`) replays a motion that was recorded
somewhere else and records how the user corrects it. The recording is a *rollout*: what a robot
arm, its gripper and the objects around it did, step by step. A typical one is a learned
policy's attempt at a task in a simulator. The user watches it in the headset, pushes the tool's
path to where it should have gone, or moves an object, and saves the result for the system that
learns from it.

Use it when the motion to improve already exists. To show the robot a motion from nothing, see
[Collecting demonstrations](demonstrations.md).

## What you need

- A scene with the objects of the rollouts. If the rollouts come from a simulator, make the
  scene from the same environment: [Importing a simulation environment](import-a-simulation.md).
- The rollouts as files in the plugin's format, one JSON file each. The format is small (joint
  values, the pose of the tool point, the pose of every object, all at a fixed rate) and is
  described in the [reference](../../Packages/com.erupt.plugin.correction/Documentation~/corrections.md).
- A robot in the scene of the model the rollouts were recorded with. The plugin checks this when
  it loads a rollout and says so if the tool would not be where the rollout has it.

## Set up

1. Put the rollout files in a folder under `Assets`, for example `Assets/Rollouts/Kitchen`.
2. Open the scene. Choose **ERUPT > Rollouts > Add Rollouts to Scene…** and pick the folder.
   This makes the scene's list of rollouts, puts the correction plugin into the scene and gives
   it the list.
3. Save the scene. After adding or removing rollout files, run the menu item again.

The rollouts are built into the app with the scene, so the headset needs nothing copied to it.

## Replay

When the scene starts, the first rollout is on show: the arm, the gripper and the objects are
where the recording had them at its start, and the tool's path is drawn in red.

Open the panel and its **Rollouts** tab.

| Control | What it does |
| --- | --- |
| **Previous**, **Next** | Go to another rollout of the scene. |
| **Play** | Play the rollout from where it stands. It reads **Pause** while it plays, and stops at the end. Each play-through is noted in the saved correction. |
| **Time** | Move through the rollout by hand. |
| **A correction blends back in** | How long the arm takes to come back to its path after a push, and how long the path takes to reach and leave a pose you adjusted while paused. |
| **Save correction** | Save what you corrected. |
| **Reset** | Forget your corrections of this rollout. |

The tab also shows what the robot was asked to do, and a note that came with the rollout, such
as what to look for.

Nothing is simulated during a replay. An object is in the gripper because the recording says
where both were.

## Correct

Corrections are made in the scene, not in the tab.

### Push the path

A push works like a hand on a robot that gives way: the rollout keeps playing, the arm goes
where your hand pushes it, and comes back to its path when you let go.

1. Play the rollout.
2. As the motion goes wrong, take the robot's end effector by its handle and move your hand the
   way the tool should go. The arm keeps following its path, shifted by as far as you have moved
   your hand since you took hold.
3. Let go. The arm eases back to its path, over the time set on the tab.

What the arm did is the correction, and it is drawn in green over the red path as it happens.
Play the rollout again to see it.

- Holding the handle without moving your hand changes nothing: it is the movement of your hand
  that pushes.
- Push again as often as you like, in the same play-through or a later one. Pushes add up.
- **Undo** takes the last push back.
- A push changes where the tool goes. It does not change the tool's tilt (pause and use the
  rings for that, below) or the timing.
- A push only changes the path from the moment you take hold: what has already played stays.
- Pausing during a push ends it there; the arm's way back to the path is filled in for you.
- If the arm cannot reach that far with the tilt held, the path is pushed as far as it reaches
  and a message at the end effector says so.

### Adjust the pose while paused

When there is no time to get it right while the rollout plays, stop it. This is the way to
correct how something is held: a bowl the robot carries tilted, for example.

1. Press **Pause** where the pose is wrong, or go there with **Time**. Three rings appear
   around the gripper.
2. To **turn** the tool, drag one of the rings. The tool turns about that ring's axis, through
   the point between the fingers, so what the robot holds tilts and stays in the hand.
3. To **move** the tool, drag the end effector by its handle. It moves where it stands, and the
   rollout stays paused.
4. Let go, and press **Play** to go on.

The corrected path blends into your pose before that moment and out of it after, over the time
set on the tab. To keep a bowl upright through a whole carry, adjust it at a few moments along
the way.

- Every drag you let go of is kept, and you can follow one with another: turn about one ring,
  then another, then move. **Undo** takes the last one back.
- Start a ring drag away from where two rings cross, and from a side where you see the ring
  as a circle and not as a line.
- What a drag of the handle does depends on whether the rollout is playing when you take
  hold: playing, it is a push; paused, it moves the tool in place.

### Move an object

Pick an object up and put it somewhere else. A rollout that is playing stops when you take the
object. It stays where you put it for the whole replay. Use this when the motion would be fine
if the object stood somewhere else.

Only objects the robot leaves alone in the rollout can be moved. One the robot carries or
pushes goes back to its place, with a message saying why.

## Save

Press **Save correction**. The app writes one file and, if it is connected to ROS, publishes
the same text. The tab then says which happened:

- **Saved and published**: the file is on the device and the ROS side received it.
- **Saved on this device only**: there was no ROS connection. The file is still on the device.

**Save correction** is available only once there is a correction: a push, an adjustment, or a
moved object. Nothing has to be switched on to record: whatever you correct is kept until you
save or reset. A correction holds the rollout as it was recorded and as you left it: the joints
and the tool's path, every object's path, each push with when you took hold and let go, each
adjustment with the moment it was made at and how far you moved and turned the tool, each
object you moved, and when each play-through was started. The rollout stays on show
after saving, so you can go on and save again. Going to another rollout discards a correction
that was not saved.

### Where the corrections go

**On the ROS side.** A correction is a `std_msgs/String` on `correction`, in the robot's
namespace (`/left/correction` for the robot in namespace `left`). The recorder node of
[`erupt_ws`](https://github.com/parasollab/erupt_ws) writes every one to a file:

```bash
ros2 launch erupt_bringup demo.launch.py robot:=panda record_corrections:=true
```

or, next to a stack that is already running:

```bash
ros2 run erupt_bringup correction_recorder.py --ros-args -p directory:=~/erupt_corrections
```

**On the device.** The same files are in the `corrections` folder of the app's data. From a
Quest connected by USB:

```bash
adb pull /sdcard/Android/data/<application id>/files/corrections
```

In the editor the folder is `corrections` under Unity's persistent data path for the project.

## Several robots

A rollout goes to the active robot: select a part of the robot you want first. Each robot has
its own replay and corrections, and publishes on its own `correction` topic.

## If something does not work

| What you see | What to do |
| --- | --- |
| "This rollout moves joints this robot does not have" | The rollout is for another robot. Its `jointNames` must be the ROS names of this robot's joints. |
| "This rollout was not recorded with this robot model" | The joint names match but the arm does not: with the rollout's joint angles the tool is elsewhere. Use the robot the rollout was recorded with. |
| "This scene has no …" | An object of the rollout is missing from the scene. The rollout plays without it. Check the object ids in the rollout file against the scene. |
| The objects are in the wrong place relative to the robot | The poses in the file are not in the robot's base frame, or not in the file's conventions (z up, right-handed, quaternion with w first). |
| **Save correction** is greyed out | Nothing has been corrected yet. Push the path, adjust the pose while paused, or move an object. |

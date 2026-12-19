# Grasps: how the plugin works

Reference for `com.erupt.plugin.grasp`. For using it, see the
[Grasps guide](https://parasollab.github.io/erupt/guides/grasps.html); for what goes over the
wire, [ROS interface](ros-interface.md).

## The parts

| Part | Where | What it does |
|---|---|---|
| `GraspPlugin` | Unity | The verbs, the tab, one session per robot, the grasps on show |
| `GraspSession` | Unity | One robot's grasp generator: its status, the request under way |
| `GraspSetWidget` | Unity | The outlines round the object and the gripper copy on the chosen grasp |
| `grasp_server.py` (`erupt_grasp`) | ROS, one per robot | Reads the object from MoveIt, asks the grasp server, checks reachability with MoveIt |
| GraspGenX server | wherever the graphics card is | Generates the grasps |

The app keeps no model of what can be grasped or reached. Which grasps exist is the grasp
model's answer; which the arm can reach, and with which joints, is MoveIt's. The object's
shape is the one in MoveIt's planning scene, so a grasp is generated for the shape the planner
also checks collisions with. For an object imported with a simplified collision shape, that
shape is what is grasped.

## A request, step by step

1. **Grasps** on an object's menu. The robot asked is the owner of the selected thing; an
   object has none, so it is the active robot. Refused, with the reason, when that robot has
   no gripper, its grasp generator is not running or not ready, or the object is not one of
   the planning scene's.
2. The plugin calls `generate_grasps` on the robot's bus with the object's id, the tab's number
   of grasps and minimum score, and the name of the robot's end-effector link.
3. The ROS side samples points on the object's surface, asks the grasp server for grasps of
   that cloud with the robot's gripper, and for each grasp asks MoveIt for a joint state of
   the arm that puts the gripper there, open and free of collisions, with the object too. A
   grasp that is reachable is therefore a pose the user can make the goal and plan to.
4. The answer arrives: every grasp with its pose, its score, whether it is reachable, why not,
   and the joint state. The plugin shows them and chooses the first, which is the best
   reachable one.
5. **Reach Grasp** hands a `JointPoseCommand` (core) to the undo stack: the arm's joints from
   the answer and the gripper's driver joint at its open position. The robot model clamps the
   write to the robot's own limits; when it had to, the user is told which joint.

An answer for an object that is no longer selected is dropped. A request made while another is
under way replaces it.

## Frames

A grasp arrives as two poses in the robot's planning frame, in ROS axes.

- `pose` is the gripper's **grasp frame**: origin at the gripper's base, +Z the approach
  direction, +X the closing direction. `GraspPoses.ToWorld` converts it like any other pose
  in a planning frame (`RosUnityConversion`: ROS x, y, z are Unity x, z, y), so in the scene
  the approach is the pose's up and the closing direction its right
  (`GraspPoses.Approach`, `GraspPoses.Closing`). The outlines are drawn from it with the
  width and depth the answer gives.
- `link_pose` is the pose of the robot's end-effector link. Link transforms are laid out
  differently from other poses (the URDF importer's convention), so `GraspPoses.LinkToWorld`
  applies `RosUnityConversion.WorldConventionToLink`. The gripper copy is placed from it:
  `RobotGhosts.SpawnGripperGhost` (core) returns the copy together with where the
  end-effector link is in it.

Where the grasp frame sits on a particular robot's gripper is known only to the ROS side (the
`grasp` entry of the robot's file there). The app never needs it: it receives the pose of a
link it has.

## When the grasps stop holding

The joint states and what was reachable were worked out for the object and the robot's base
where they stood. The grasps are taken away, not recomputed, when

- the selection is cleared, or another object is selected (a part of a robot or a plan may be
  selected meanwhile: **Set Goal** and **Plan** are on the end effector, and the grasps are
  still there when the user comes back to the object to try another),
- the object moves, turns, is resized or is removed,
- the robot's base is moved (`RobotInstance.BaseMoved`),
- the robot leaves the scene,
- **Grasps** is pressed again.

There is no mode and no "clear" control: the grasps are a widget round the selection and come
and go with it (Guidelines Part 2).

## The verb is there when it can work

`grasp_generator_status` says, once a second, that a robot's grasp generator runs and whether
it is ready. **Grasps** is on an object's menu while the active robot has a gripper and its
generator was heard from in the last five seconds. A generator that is there but not ready
(the grasp server does not answer) keeps the verb, which then refuses with the generator's own
message.

## Settings

On the plugin component, and on the **Grasps** tab while the app runs:

| Setting | Default | Meaning |
|---|---|---|
| Number of grasps | 20 | How many are asked for (1 to 100) |
| Minimum score | 0 | Grasps scored below it are left out; 0 keeps the best, whatever their score |
| Show unreachable | on | Show the grasps the arm cannot reach, in grey |
| Request time-out | 60 s | How long an answer is waited for |
| Status time-out | 5 s | How long a generator counts as running after its last status message |

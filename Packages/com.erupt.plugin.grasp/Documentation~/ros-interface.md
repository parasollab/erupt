# Grasp plugin: ROS interface

What the grasp plugin (`com.erupt.plugin.grasp`) says to a robot's ROS side and expects back.
The reference implementation is the node `grasp_server.py` of the package `erupt_grasp` in the
ERUPT ROS workspace ([`erupt_ws`](https://github.com/parasollab/erupt_ws)), which gets its
grasps from a [GraspGenX](https://github.com/NVlabs/GraspGenX) server. Anything that offers
the same service and topic can take its place.

Both names are **relative**: the plugin uses them on the robot's own bus, so for a robot in the
namespace `left` they are `/left/generate_grasps` and `/left/grasp_generator_status`.

## Topic `grasp_generator_status`

`erupt_interfaces/msg/GraspGeneratorStatus`, published by the ROS side about once a second.

```
bool ready        # the generator can answer generate_grasps now
string gripper    # the name the grasp model knows the robot's gripper by, e.g. franka_panda
string message    # what is wrong when not ready; otherwise what serves the grasps
```

The plugin offers **Grasps** for a robot while this topic is heard (a message in the last five
seconds). When `ready` is false the verb stays and refuses with `message`.

## Service `generate_grasps`

`erupt_interfaces/srv/GenerateGrasps`.

```
string object_id     # id of the collision object in MoveIt's planning scene
uint32 num_grasps    # how many grasps to return at most
float32 min_score    # leave out grasps scored below this (0 to 1); 0 keeps the num_grasps best
string link_name     # the link each grasp's link_pose and joint state are given for
---
bool success
string message       # why not, in words for the user
string frame_id      # the frame the poses are in: the robot's planning frame
string gripper
float32 gripper_width    # gap between the open fingers (m)
float32 gripper_depth    # from the gripper's base to its fingertips (m)
Grasp[] grasps           # reachable first; within each group the best score first
```

`erupt_interfaces/msg/Grasp`:

```
geometry_msgs/Pose pose          # the gripper's grasp frame
geometry_msgs/Pose link_pose     # the pose of the link named in the request at this grasp
float32 score                    # 0 to 1, higher is better
bool reachable
string reason                    # why not reachable, in words for the user
sensor_msgs/JointState ik_solution   # the arm's joints at this grasp; empty when not reachable
```

What the plugin sends and assumes:

- `object_id` is the id of the selected object in the planning scene (`EnvironmentObject.Id`,
  which is the id the MoveIt plugin publishes the object under). The app sends no geometry:
  the ROS side takes the object's shape from MoveIt.
- `link_name` is the robot profile's end-effector link, in the ROS side's name for it. It has
  to be fixed to the gripper.
- Poses are in the robot's planning frame, in ROS axes.
- **The grasp frame** has its origin at the gripper's base, +Z along the approach direction
  (along the fingers, towards the object) and +X along the direction the fingers close in.
  The fingertips are `gripper_depth` along +Z, the open fingers `gripper_width` apart along
  X. This is GraspGenX's convention. The plugin draws the outlines from `pose`, and places
  the gripper copy and the robot from `link_pose` and `ik_solution`.
- `ik_solution` names the arm's joints as the ROS side names them. The plugin writes them
  through the robot model, which keeps the robot's own limits, and opens the gripper.
- `reachable` and `reason` are the ROS side's answer and are shown as they are. The reference
  node asks MoveIt for inverse kinematics free of collisions with the gripper open. A grasp
  whose open gripper touches the object is not reachable ("The open gripper would touch …"):
  a planner refuses such a pose as a goal, and a reachable grasp is one a motion can be
  planned to.
- An answer that does not come within the plugin's time-out (60 s by default) is given up on.

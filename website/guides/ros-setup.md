# The ROS 2 side

ERUPT in the headset is a front end. Planning, the planning scene and execution happen in
ROS 2 with MoveIt 2, on a computer the headset reaches over the network. The companion
repository [`erupt_ws`](https://github.com/parasollab/erupt_ws) holds everything that side
needs and is the reference for it; this page is the short version.

## What runs there

For each robot arm, in that arm's ROS namespace:

| Piece | What it does for the app |
| --- | --- |
| The robot's bringup (driver or simulation, controllers) | Publishes `joint_states`, executes trajectories |
| MoveIt `move_group` | Plans motions, holds the planning scene, executes |
| `planning_scene_watcher` (`planning_scene_utils`) | Reports every change of MoveIt's planning scene to the app, object by object |
| `pick_place_server` (`mtc_pick_place_server`), optional | Plans pick-and-place tasks with MoveIt Task Constructor and lets the app browse and execute the solutions |
| `grasp_server.py` (`erupt_grasp`), optional | Proposes grasps of an object for the robot's gripper and says which of them the arm can reach. It gets the grasps from a GraspGenX server, which needs an NVIDIA graphics card and can run on another computer: see [Grasps](grasps.md) |

And once, for all arms: the **TCP endpoint** (`ros_tcp_endpoint`), which the headset connects
to on port 10000.

## Start a simulated robot with Docker

No ROS installation is needed, only a Docker engine.

```bash
git clone https://github.com/parasollab/erupt_ws.git
cd erupt_ws
docker compose -f docker/compose.yaml up
```

The first run builds the image, which takes a while. After that the command starts a simulated
Franka Research 3 with MoveIt, the planning-scene watcher, the pick-and-place server and the
TCP endpoint.

The image is built on ROS 2 Jazzy. For ROS 2 Lyrical, put `ROS_DISTRO=lyrical` in front of every
`docker compose` command (each distribution has its own image):

```bash
ROS_DISTRO=lyrical docker compose -f docker/compose.yaml up
```

Choose another robot with `ROBOT`, and put it in a namespace with `NAMESPACE`:

```bash
ROBOT=ur5e docker compose -f docker/compose.yaml up
ROBOT=fr3 NAMESPACE=left docker compose -f docker/compose.yaml up
```

| `ROBOT` | Arm | Gripper |
| --- | --- | --- |
| `fr3` (default) | Franka Research 3 | Franka hand |
| `panda` | Franka Emika Panda | Franka hand |
| `ur5e`, `ur10e` | Universal Robots UR5e, UR10e | Robotiq 2F-85 |
| `kinova_gen3` | Kinova Gen3, 7 joints | Robotiq 2F-85 |
| `xarm7` | UFactory xArm7 | xArm gripper |
| `iiwa14` | KUKA LBR iiwa 14 R820 | Robotiq 2F-85 |

These are the same robots that ship as ERUPT robot packages, generated from the same
descriptions, so joint names, link names and limits agree on both sides.

Several arms at once, each in its own namespace:

```bash
ARMS="left=fr3 right=fr3 third=ur5e" docker compose -f docker/compose.yaml --profile arms up arms
```

See [Several robot arms](multi-arm.md).

## Point the app at it

In Unity, open **Robotics > ROS Settings** and enter the IP address of the computer that runs
ROS and port 10000. When the Unity editor and Docker run on the same computer, `127.0.0.1`
works. A headset needs the computer's address on the local network, and both must be on the
same network.

That address is built into the app. When the computer's address changes, or the headset is
taken to another network, enter the new one in the app itself: the panel's **Settings** tab
shows where the app connects and has a keypad to change it. See
[ROS connection](using-the-app.md#ros-connection).

## Without Docker, or with a real robot

Build `erupt_ws` from source on Ubuntu 24.04 with ROS 2 Jazzy, or on Ubuntu 26.04 with ROS 2
Lyrical. The steps are the same for both: one script fetches the sources that are not in the ROS
binary packages, at the commits pinned for the distribution that is sourced, installs the
binary packages and builds (the repository's README has the details).

```bash
sudo apt install git python3-colcon-common-extensions python3-rosdep
git clone https://github.com/parasollab/erupt_ws.git
cd erupt_ws
source /opt/ros/$ROS_DISTRO/setup.bash      # /opt/ros/jazzy or /opt/ros/lyrical
scripts/setup_workspace.sh --build
source install/setup.bash
```

Then start the same launch files:

```bash
ros2 launch erupt_bringup demo.launch.py robot:=fr3
```

## Jazzy or Lyrical

The app does not have to be built for one or the other. When it connects, the TCP endpoint
says which distribution it runs on, and the app sends its messages in that distribution's
layout. One message differs between the two: the planning request
(`moveit_msgs/MotionPlanRequest`) has a further field at its end in Lyrical. This needs the
endpoint that `erupt_ws` pins and an app of the same release:

| App | ROS side | Result |
| --- | --- | --- |
| This release | Jazzy or Lyrical, with the endpoint of this release | Works |
| This release | Jazzy with an older endpoint | Works: an endpoint that does not name its distribution is taken to run Jazzy |
| An older release | Lyrical | The robot and the planning scene are shown, but **Plan** is never answered: update the app |

With a ROS system of your own, use the `ros_tcp_endpoint` from `erupt_ws` (`endpoint.launch.py`),
not another copy of it, so that the app is told the distribution.

For a real robot, or a simulator of your own, start your usual bringup and MoveIt, and add the
pieces ERUPT needs in the same namespace:

```bash
ros2 launch planning_scene_utils planning_scene_watcher.launch.py
ros2 launch erupt_bringup endpoint.launch.py
```

For pick-and-place, also start `pick_place_server` and make sure `move_group` loads
`move_group/ExecuteTaskSolutionCapability`. The robot in Unity has to match the robot in ROS:
see [Adding a robot](add-a-robot.md).

## Names the app uses

Every name is relative to the robot's namespace. For a robot without a namespace
`joint_states` is `/joint_states`; for the robot in namespace `left` it is
`/left/joint_states`.

| Name | Kind | Direction (seen from the app) |
| --- | --- | --- |
| `joint_states` | topic | in |
| `<controller>/joint_trajectory` | topic | out |
| `plan_kinematic_path`, `query_planner_interface`, `describe_planner_params`, `set_planner_params`, `get_planning_scene`, `check_state_validity` | services | out |
| `collision_object` | topic | out |
| `collision_objects_ros`, `attached_collision_objects_ros` | topics | in |
| `execute_trajectory` | action | out (the gripper) |
| `execute_task_solution` | action | out |
| `pick_place`, `execute_solution` | actions | out |
| `get_solution` | service | out |
| `pick_place/description`, `pick_place/statistics` | topics | in |
| `generate_grasps` | service | out |
| `grasp_generator_status` | topic | in |

The message types and the provider of each name are listed in the `erupt_ws` README. The
controller name and the planning group differ per robot and come from the robot's profile in
Unity.

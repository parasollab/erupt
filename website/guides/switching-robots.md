# Switching robots

The robot-switch plugin (`com.erupt.plugin.robot-switch`) replaces a robot with another model
while the app runs: a Franka Research 3 becomes a UR5e, on the ROS side and in the app, and the
objects of the scene stay where they are.

## What you need

- **The plugin in the scene, with the robots it may switch to.** In the Unity editor, open the
  scene and choose **ERUPT > Robots > Add Robot Switching to Scene**, then save. It lists every
  robot of the project on the plugin. Every listed robot is built into the app: remove from the
  plugin's **Robots** list the ones the scene does not need.
- **The robot's ROS side started with a robot manager.** In `erupt_ws`, start
  `switchable.launch.py` instead of `demo.launch.py`:

  ```bash
  ros2 launch erupt_bringup switchable.launch.py robot:=fr3
  ```

  The manager starts the robot's stack and replaces it with another robot's when asked to.
  With `namespace:=left` it serves the robot in the namespace `left`.

## Switch

Open the **Robot** tab of the panel. Its first line says which robot the ROS side runs.
**Switch to** goes through the robots that can be chosen; **Switch** asks for the chosen one.
The tab then says what the ROS side is doing (saving the scene, stopping, starting, restoring).
Starting a robot takes up to a minute or two. When the new robot is ready, it stands where the
old one stood.

A switch is refused, with the reason, while the robot is executing, while a pick-and-place task
is being planned for it, and while it holds an object. When the new robot does not start, the
ROS side starts the previous one again and the tab says why.

A switch can also be asked for from a terminal; the app follows:

```bash
ros2 action send_goal -f /switch_robot erupt_interfaces/action/SwitchRobot "{robot: ur5e}"
```

## What a switch does to the scene

- The objects stay. The ROS side carries the planning scene's objects over to the new robot.
- The plans, the goal, the grasps and the pick-and-place task of the old robot are dropped:
  they were made for its joints.
- An object the robot held is left in the world where it was.
- With several robots, each robot has its own manager, and the tab switches the active robot.

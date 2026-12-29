# Generated ROS messages — robot-switch plugin

`Runtime/Messages/**` is in the form the ROS-TCP-Connector's message generator writes and is
compiled into `Erupt.Plugins.RobotSwitch.Messages`.

| Source ROS package | Files | Generated from |
|---|---|---|
| `erupt_interfaces` (action/SwitchRobot, msg/RobotManagerStatus) | 4 | `erupt_ws` commit `5663579`, `src/erupt_interfaces` on the branch `robot_swap` (2026-12-28) |

The four files were written by hand from the definitions (strings, a bool and a string array),
after the generated files of the other plugins. Regenerating: with the message browser, output
path `Packages/com.erupt.plugin.robot-switch/Runtime/Messages`. Do not generate the other
interfaces of `erupt_interfaces` here: a second copy is a compile error (CS0436). Only Goal /
Result / Feedback of the action are kept.

The definitions hold strings, a bool and a string array only, so they are the same on Jazzy
and Lyrical.

| Name (relative to the robot's namespace) | Kind | Type | Direction |
|---|---|---|---|
| `switch_robot` | action | `erupt_interfaces/action/SwitchRobot` | app → ROS |
| `robot_manager/status` | topic | `erupt_interfaces/msg/RobotManagerStatus` | ROS → app, once a second |

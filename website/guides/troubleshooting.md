# Troubleshooting

Find the symptom, then work through the causes in order; the most common one is first.

## The macOS editor crashes on exit

Open the latest `Unity-*.ips` report in `~/Library/Logs/DiagnosticReports` and check the
crashed thread. With Meta Interaction SDK 207.0.0, a call to `std::__1::mutex::lock()` from
`ISDKEngineTelemetry.dylib` can abort Unity after a successful build or an ordinary editor
session. The reference project calls the SDK's editor shutdown function when Unity quits.
Look for `Interaction SDK editor telemetry shutdown completed.` in the editor log to confirm
the call returned successfully.

## The robot does not react to ROS: planning is refused, or Execute moves nothing

Unity is not connected to ROS. The Unity console then repeats `Connection to ... failed`.

1. **Is the ROS side running?** In the terminal where you started it, the log should have
   settled. `docker ps` shows the container; `docker compose -f docker/compose.yaml logs erupt`
   shows its log.
2. **Is the address right?** The panel's **Settings** tab shows the address the app uses and
   whether it is connected, and **Change address** there sets another one while the app runs
   (see [ROS connection](using-the-app.md#ros-connection)). **Robotics > ROS Settings** in
   Unity sets the address a build starts with. In the editor, with Docker on the same
   computer, the address is `127.0.0.1` and the port 10000. In the headset, the address must
   be your computer's address on the local network; `127.0.0.1` there means the headset
   itself.
3. **Can the headset reach the computer?** Both must be on the same network, and the
   computer's firewall must let port 10000 through. Guest and university networks often stop
   devices from talking to each other; a phone hotspot or your own router avoids that.
4. **Was ROS started after the app?** That is fine: ERUPT connects when ROS appears, sends
   the scene, and each robot takes the pose its ROS robot reports.
5. **Several robots, and only one does not react?** Its **Ros Namespace** does not match the
   namespace of its ROS stack. See [Several robot arms](multi-arm.md).

## The robot in Unity is in a different pose from the real robot

Each robot takes the pose of its ROS robot once, when the connection comes up. After that you
pose it freely, so the two differ as soon as you drag the arm; that is intended. To make the
robot follow the ROS robot all the time, switch **Mirror joints** on in the MoveIt tab.

If the robot never took the ROS robot's pose, no joint states arrive for it: check the
connection (above) and that the joint names on both sides are the same.

## Plan does nothing, or is refused

ERUPT says why in a message next to the menu. The usual reasons:

| Message says | What to do |
| --- | --- |
| ROS is not connected | See the section above |
| The planner found no path | Move the goal, or move an obstacle out of the way. A goal inside an obstacle is always refused |
| The start is in collision | The robot's start pose touches an obstacle in the planning scene. Put the robot back in that pose: the links that touch are tinted red (see *A link of the robot is red* below). Move the obstacle, or set a different start. The `move_group` log on the ROS side names the two things that touch |
| A joint would leave its limits | The plan came from a robot description that differs from the one in Unity. See *Joint limit warnings* below |
| Set a start first | Select the end effector and choose **Set Start** before **Plan** |
| Nothing: **Plan** is never answered, while the robot and the obstacles follow ROS | The ROS side could not read the request. Its log then has `failed to deserialize ROS message` for `GetMotionPlan_Request`. This happens with ROS 2 Lyrical when the app is from before Lyrical support, or when the ROS side runs a `ros_tcp_endpoint` other than the one `erupt_ws` pins: use an app and an `erupt_ws` of the same release. See [Jazzy or Lyrical](ros-setup.md#jazzy-or-lyrical) |

When **Execute** fails, the message at the plan gives the reason the ROS side reported.

After the robot has executed a motion, press **Set Start** again before the next plan.
Otherwise the next plan starts from the old start pose.

## The robot stops while I drag it, and one link turns magenta

A joint reached its limit. The tinted link is the one that stopped, and the message names the
joint. Both appear when you have pulled against the limit for about a second; a limit the arm
only passes shows nothing. Drag back, or choose a goal the arm can reach differently. ERUPT
never moves a joint past its limits, whatever the source of the motion.

## A link of the robot is red

MoveIt finds that link in collision, for the robot as it is posed in the headset: with an
obstacle, with another link of the robot, or (when an object the robot carries is red) through
that object. A plan that starts or ends in this pose is refused. Move the arm or the obstacle
until the red is gone.

- **Red where nothing seems to touch.** MoveIt checks against its own planning scene. An
  obstacle that is there and not in the headset, or one that is larger there, shows up this
  way: see *Obstacles in the headset and in MoveIt disagree* below. MoveIt may also pad the
  robot's links, so a link turns red a little before it visibly touches.
- **Nothing turns red although the arm is inside an obstacle.** The display needs MoveIt's
  answer: check the connection, and that the robot's `move_group` offers the
  `check_state_validity` service (it does by default). Objects that are only scenery in Unity
  and not obstacles in the planning scene do not count.
- **To switch the display off**, clear **Show Collisions** on the `MoveItPlugin` object.

## Joint limit warnings while the robot mirrors ROS

The robot on the ROS side reported a joint position outside the limits ERUPT has for it. That
means the two sides use different robot descriptions. Use the same description on both sides:
the robot packages are generated from the descriptions the ROS workspace launches, so a robot
from `com.erupt.robot.*` matches the robot of the same name in `erupt_ws`.

## Obstacles in the headset and in MoveIt disagree

- **An obstacle I added is missing in MoveIt.** It is sent when the connection is up. If you
  restarted the ROS side, ERUPT sends everything again when it reconnects; give it a few
  seconds.
- **Everything is offset by the same amount.** The robot's planning frame in Unity does not
  match where the ROS side thinks the robot stands. With the robot prefabs as shipped this
  cannot happen, because every robot carries its own planning frame. If you assigned a shared
  planning frame to several robots, the ROS side must be started with the same base poses; see
  [Several robot arms](multi-arm.md).

## Pick and place finds no solution

Open the task in the MTC tab. When there is no solution, the list of stages shows what each
stage found and how often it failed (a line ends in its count, such as "3 solved  1 failed",
with the failures in a warm colour). The stage that found nothing and failed is drawn in that
colour, and a stage that is made of several, such as *place object*, is opened down to it.
**Attempt** steps through the failed attempts and shows the robot in the state MoveIt
rejected, with the reason.

| Stage that fails | Likely reason |
| --- | --- |
| *grasp pose IK* | The object is out of reach, wider than the open gripper, or lying on its side (the hand comes in along the object's own up axis). The server log says what the hand would touch |
| *attach object* | The object touches something the server could not account for; look at the server log for a warning about the object |
| *place pose IK*, *lower object* | The place pose is out of reach, or more than 2 cm inside another object |

## Nothing reacts to clicks in the headset, but the editor works

Menus in the scene need the XR rig with its ray interactors and an event system that takes
XR input. A scene built from scratch often lacks them, and the mouse works without. Start
from the Starter Scene sample, or copy its rig and event system into your scene. If the scene
is fine, run **ERUPT > Project Setup** to check the project's XR settings.

## The app stops receiving data after a while

The endpoint on the ROS side restarts itself if it crashes, and ERUPT reconnects and sends the
scene again. If the connection does not come back within a few seconds, restart the ROS side.

## Unity reports compile errors after adding the packages to my own project

Run **ERUPT > Project Setup**. It adds the packages ERUPT depends on (the ROS connector and the
URDF importer cannot be declared as ordinary dependencies), the `ROS2` scripting define and the
tags the code uses. See [Add ERUPT to your own project](install-package.md).

## Still stuck

Open an issue on GitHub with the Unity console output and, for anything involving ROS, the log
of the ROS side.

# ERUPT Grasp Plugin

Grasps for the objects in an ERUPT scene. With an object selected, **Grasps** on its menu asks
the robot's ROS side for candidate grasps of it with the robot's gripper. They are generated
there by [GraspGenX](https://github.com/NVlabs/GraspGenX), a grasp model that works for any
gripper it is given a description of. The grasps are shown around the object; the user chooses
one and **Reach Grasp** puts the robot in the scene in the joint pose that reaches it.
Contract and lifecycle: `com.erupt.core/Documentation~/plugin-authoring.md`. Behaviour and
frames in full: `Documentation~/grasps.md`. What goes over the wire:
`Documentation~/ros-interface.md` and `MESSAGES.md`.

## Setup

1. **Scene.** Add `Prefabs/GraspPlugin.prefab` to the scene. `PluginHost` registers the plugin
   on Start. The scene also needs the MoveIt plugin: the object's shape is read from MoveIt's
   planning scene, where the MoveIt plugin puts the scene's objects.
2. **ROS.** Start the robot's ROS side with its grasp generator (`grasp:=true` in the ERUPT
   workspace, `erupt_ws`) and a grasp server it can reach: GraspGenX on a computer with an
   NVIDIA graphics card, or the workspace's stand-in for trying the flow without one. The
   `erupt_ws` README has both.
3. **Robot.** The robot needs a gripper, a ghost prefab on its profile (for the translucent
   gripper at the chosen grasp; without one only the outlines are shown), and a `grasp` entry
   in its robot file on the ROS side. The robots that ship with ERUPT have all three.

Nothing appears on a menu until the robot's grasp generator is heard from, so a scene whose
ROS side has none shows no button that cannot work.

## Use

| Where | Control | What it does |
|---|---|---|
| An object's menu | **Grasps** | Asks the active robot's ROS side for grasps of the object and shows them. Pressed again, it asks again |
| An object's menu | **Grasp** (slider) | Steps through the grasps on show; the label gives which one, its score, and whether it is out of reach |
| An object's menu | **Reach Grasp** | Poses the robot at the chosen grasp, gripper open. One step of the undo history |
| In the scene | pointing at a grasp's outline and selecting | Chooses that grasp |
| The **Grasps** tab | **Number of grasps**, **Minimum score**, **Show unreachable grasps** | What is asked for and shown. The tab also says what the active robot's grasp generator reports |

An outline is the open gripper, drawn as two fingers, the palm between them and a stem behind
it: yellow for a reachable grasp, the brighter the higher its score (a low score is a dull
brown), grey for one the arm cannot reach, white for the chosen one. The chosen grasp also carries a
translucent copy of the robot's gripper, until the robot's own gripper is there.

**Reach Grasp** poses the robot in the scene, as a drag of its end effector does. Nothing is
planned and nothing is sent to the real robot. To plan a motion to a grasp: **Set Start** on
the end effector first (gripper open), then the grasp, then **Set Goal** and **Plan**. A
reachable grasp is a goal MoveIt accepts; a plan that brushes the object on the way in is
sometimes rejected, and **Plan** pressed again, or another grasp, gets through. A grasp that is out of reach refuses with the ROS side's
reason ("The gripper would hit 'table'").

The grasps stay while the user works with the robot (selecting its end effector for **Set
Goal** and **Plan**, or a plan), so that another grasp can be tried when one does not plan.
They go away when another object is selected or the selection is cleared, when the object is
moved, resized or removed, when the robot's base is moved, and when new ones are asked for.

## Several robots

One plugin serves any number of robots. The grasps are asked from the robot that owns the
selected thing, which for an object is the active robot (the one whose part was selected
last), on that robot's own ROS namespace. The tab's title names the active robot while the
scene has more than one.

## Tests

`Tests/` runs without ROS on a fake bus, with three robots. `Assets/Erupt.App/Tests/Live` has
the flow against a real stack (T15), which is the check that the frames agree on the two
sides. Neither runs GraspGenX itself: the ROS workspace's `check_grasps.py` does, on the
computer that has it.

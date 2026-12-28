# Grasps

The grasp plugin (`com.erupt.plugin.grasp`) proposes ways for the robot to hold an object. You
select the object and ask for grasps; a set of them appears around it, each one an outline of
the robot's open gripper; you choose one, and the robot in the app takes the pose that reaches
it.

The grasps are made on the ROS side by [GraspGenX](https://github.com/NVlabs/GraspGenX), a
grasp model from NVIDIA that works for any gripper it has a description of. MoveIt then says
which of them the arm can reach. A grasp is a proposal: nothing moves until you choose one and
ask.

## What you need

- **The grasp plugin and the MoveIt plugin in the scene.** The reference scenes have both. In
  your own scene, add `GraspPlugin.prefab` from the package.
- **The robot's ROS side started with its grasp generator**, and a grasp server it can reach.
  See [below](#start-the-ros-side-with-grasps).
- **A robot with a gripper.** The robots that ship with ERUPT all work: the Franka hand, the
  Robotiq 2F-85 and the xArm gripper are grippers GraspGenX knows. For another gripper, see
  [Your own gripper](#your-own-gripper).

## Start the ROS side with grasps

There are two pieces: the ERUPT ROS side, started with `GRASP=true`, and a **grasp server**
that generates the grasps. The grasp server is GraspGenX, which needs a computer with an NVIDIA
graphics card; it does not have to be the computer the rest runs on.

**GraspGenX.** Install it and start its server as its own
[instructions](https://github.com/NVlabs/GraspGenX/tree/main/client-server) describe. In short:

```bash
git clone https://github.com/NVlabs/GraspGenX.git
cd GraspGenX
uv sync --extra serve
uv run --extra serve python client-server/graspgenx_server.py \
    --config ext/graspgenx_checkpoints/release \
    --assets_dir ext/gripper_descriptions/assets --port 5556
```

The model's weights are downloaded the first time, under NVIDIA's own licence for them; read
it before using them in a product. The `erupt_ws` README has the same with Docker.

**ERUPT's ROS side**, told where the grasp server is:

```bash
# in erupt_ws
GRASP=true GRASP_SERVER=tcp://192.168.1.20:5556 docker compose -f docker/compose.yaml up
```

Use the address of the computer that runs GraspGenX, or `tcp://host.docker.internal:5556`
when it is the same computer. Without Docker the same is
`ros2 launch erupt_bringup demo.launch.py grasp:=true grasp_server:=tcp://192.168.1.20:5556`.

**Without a graphics card**, to try the flow:

```bash
GRASP=true FAKE_GRASPS=true docker compose -f docker/compose.yaml up
```

This starts a stand-in for the grasp server. Its grasps are made from the object's bounding
box, from above and from the sides. They are good enough to see how everything works and are
not what GraspGenX would propose. The **Grasps** tab says when the stand-in is what answers.

After installing GraspGenX, check each robot once, with its stack running:

```bash
docker compose -f docker/compose.yaml exec erupt /entrypoint.sh ros2 run erupt_grasp check_grasps.py
```

It asks for grasps of a box and a cylinder and checks that they are where a grasp should be
for that robot's gripper.

## In the app

1. Select an object. With a grasp generator running for the robot, its menu has **Grasps**.
2. Press **Grasps**. After a moment, outlines of the open gripper appear around the object,
   one for each grasp: two fingers, the palm between them, and a stem that points back the way
   the gripper came.

   | An outline is | The grasp is |
   | --- | --- |
   | bright yellow | reachable, with a high score |
   | duller, towards brown | reachable, with a lower score |
   | grey | one the arm cannot reach |
   | white, with a translucent gripper on it | the chosen one |

   <figure class="guide-shot">
     <a href="../images/grasps.webp"><img width="1600" height="1000" src="../images/grasps.webp" alt="A box on the kitchen counter in front of the robot, selected. Yellow outlines of the open gripper reach for it from several sides, one of them white with a translucent gripper on it. The box's menu above it has Resize, Delete, Snap to Surface, Duplicate, Grasps, a slider that reads Grasp: 6 of 16, 0.91, and Reach Grasp." loading="lazy"></a>
     <figcaption>Sixteen grasps of a box from GraspGenX, the sixth chosen with the slider: its outline is white and carries a translucent copy of the robot's gripper.</figcaption>
   </figure>

3. Choose a grasp. The best reachable one is chosen to begin with. Move the **Grasp** slider
   on the object's menu to step through the others, or point at an outline and select it. The
   slider's label says which grasp it is, its score from 0 to 1, and whether it is out of
   reach.
4. Press **Reach Grasp**. The robot in the app takes the pose that puts its gripper at the
   chosen grasp, with the gripper open, and the translucent gripper gives way to the robot's
   own. **Undo** puts it back.

**Reach Grasp** poses the robot in the app, as dragging its end effector does. Nothing is
planned and the real robot does not move.

### Planning a motion to a grasp

1. Select the end effector and press **Set Start** while the robot is where the motion is to
   begin, with its gripper open: the plan is made with the gripper as it is at the start.
2. Select the object, press **Grasps**, choose one and press **Reach Grasp**.
3. Select the end effector again and press **Set Goal**, then **Plan**
   (see [Using the app](using-the-app.md)).

A reachable grasp is a pose MoveIt accepts as a goal. The plan can still fail now and then:
the planner is free in how it arrives, and a path that brushes the object with a finger just
before the end is thrown out by MoveIt's own check. Press **Plan** again, or go back to the
object and choose another grasp; the grasps are still there. With the Franka arm and
GraspGenX, about one grasp in seven needed a second or third press, and none was left
without a plan.

A grasp the arm cannot reach says why when you press **Reach Grasp**: it is out of the arm's
reach, the gripper or the arm would hit something, which is named, or the open gripper would
touch the object itself. A reachable grasp is a pose MoveIt can plan a motion to.

The grasps stay while you work with the robot, so if a plan to one grasp fails you can select
the object again, choose another grasp and try that. They go away when you select another
object or click on nothing, move or resize the object, move the robot's base, or press
**Grasps** again for a new set.

The grasps are made for the object as MoveIt has it. An object that was imported with a
simplified collision shape is grasped by that shape, not by the finer one you see.

## The Grasps tab

Open the panel and its **Grasps** tab. Nothing here is needed for the steps above.

| Control | What it does |
| --- | --- |
| **Number of grasps** | How many grasps are asked for, from 1 to 100. More take longer: each is checked against the arm's reach |
| **Minimum score** | Leaves out grasps the model scores below this. At "any", the best are kept whatever their score |
| **Show unreachable grasps** | Whether grasps the arm cannot reach are shown, in grey |

The line above the controls names the gripper and says what generates the grasps, or what is
missing. The line below says what the last request came to.

## Several robots

The grasps are for the gripper of the active robot, the one you selected a part of last, and
its ROS side is the one asked. With more than one robot the tab's title names it
("Grasps · left"). To get grasps for another robot, select its end effector, then the object.
See [Several robot arms](multi-arm.md).

## Your own gripper

Two things are needed on the ROS side; nothing changes in the app.

1. **GraspGenX has to know the gripper.** Its
   [list](https://github.com/NVlabs/GraspGenX/tree/main/client-server#supported-grippers) has
   many. For one that is not on it, GraspGenX's own tool makes the description from the
   gripper's URDF, without training anything:

   ```bash
   uv run python scripts/gripper_config_wizard.py --urdf /path/to/gripper.urdf --name my_gripper --port 8081
   ```

   It asks for the open pose, the direction the fingers close in and the space between them,
   and writes the description into GraspGenX's gripper folder, where the server finds it by
   name.

2. **The robot's file in `erupt_ws` needs a `grasp` entry**
   (`src/erupt_bringup/config/robots/<robot>.yaml`):

   ```yaml
   grasp:
     gripper: my_gripper                 # the name GraspGenX knows the gripper by
     link: my_gripper_base_link          # the link of the robot the grasp frame is fixed to
     transform: [0, 0, 0, 0, 0, -1.5708] # the grasp frame in that link: x, y, z, roll, pitch, yaw
     width: 0.085                        # gap between the fingers at `open` (m)
     depth: 0.136                        # from the gripper's base to its fingertips (m)
     open: {my_finger_joint: 0.0}        # the gripper as the robot opens it (its SRDF's open pose)
   ```

   GraspGenX's grasp frame has its origin at the gripper's base, +Z along the fingers and +X
   in the direction they close. `transform` says where that frame is in `link`. For a gripper
   whose base link has +Z along the fingers and the fingers closing along Y, it is a quarter
   turn about Z, as above; for one whose fingers close along X it is all zeros. `depth` is in
   the gripper's GraspGenX description (`config.json`: the last number of `fingertip`). `open`
   is the gripper as the robot opens it, and `width` the gap between the fingers then.

Then run `check_grasps.py` as above. It tells you when the robot's own fingers are not where
the grasp says they are, which is what a wrong `transform` looks like.

## If something does not work

| What you see | What it means |
| --- | --- |
| No **Grasps** on the object's menu | The active robot's ROS side runs no grasp generator (start it with `GRASP=true`), the robot has no gripper, or the scene has no grasp plugin |
| "The grasp server at … does not answer" | The grasp generator runs but cannot reach GraspGenX. Check `GRASP_SERVER`, that the server is running, and that port 5556 is open between the two computers. With Docker on a Mac, the container may be unable to reach another computer of your network even though the Mac can: the `erupt_ws` README has a way round it |
| "MoveIt's planning scene has no object …" | The object is not one MoveIt knows. Only objects that are obstacles for the planner can be grasped |
| "No grasps were found" | The model proposed nothing above the minimum score. Lower it on the tab |
| Every outline is grey | No grasp is reachable from where the robot stands. **Reach Grasp** says why for the chosen one; move the object or the robot's base and ask again |
| The gripper copy is not shown | The robot's profile has no ghost prefab. The outlines and **Reach Grasp** work without it |

The reference for the plugin is [Grasps: how the plugin works](../../Packages/com.erupt.plugin.grasp/Documentation~/grasps.md),
and for what the two sides say to each other,
[Grasp plugin: ROS interface](../../Packages/com.erupt.plugin.grasp/Documentation~/ros-interface.md).

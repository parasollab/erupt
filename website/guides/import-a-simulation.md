# Importing a simulation environment

If the task you are working on already exists in a simulator, you do not have to rebuild it in
Unity. The simulation import turns an environment from Isaac Sim (a USD file, or a running
Isaac Lab task) or from MuJoCo into an ERUPT scene:

- the room, the counters and the table are shown and are sent to MoveIt as obstacles;
- loose objects can be grabbed, and the planners plan around them and pick them up;
- an ERUPT robot stands where the simulator's robot stood.

<figure class="guide-shot guide-overview">
  <a href="../images/sim-import-cell.webp"><img width="1600" height="1000" src="../images/sim-import-cell.webp" alt="A table with a red box, a ball and a bracket on it, a cabinet and a post, imported from a MuJoCo model. Three different ERUPT arms stand where the model's three arms stood: two on the table and one mounted sideways beside it."></a>
  <figcaption>A MuJoCo work cell after the import. The model had three arms; a Panda, a UR5e and a Gen3 were chosen to stand in for them.</figcaption>
</figure>

It is an editor tool in the package `com.erupt.plugin.sim-import`. It adds nothing to the app
that runs on the headset.

## What you need

- The package, and the MoveIt plugin it builds on. In the ERUPT project both are there; in
  your own project add
  `https://github.com/parasollab/erupt.git?path=/Packages/com.erupt.plugin.sim-import`
  ([Add ERUPT to your own project](install-package.md)).
- A Python 3.10 or newer on the computer that does the conversion, with the converter's
  modules:

  ```bash
  python3 -m pip install numpy scipy usd-core mujoco pillow
  ```

  `usd-core` reads USD files and `mujoco` reads MuJoCo models; leave out the one you do not
  need. Isaac Sim itself is only needed for a running Isaac Lab task (see below).
- An ERUPT robot for each arm you want in the scene. It does not have to be the simulator's
  model: a Franka Research 3 can stand in for a Panda. ERUPT ships seven arms
  ([Robots](robots.md)), the Panda among them, and [Adding a robot](add-a-robot.md) covers
  the rest.

## Import a file

1. Open **ERUPT > Environments > Import Simulation Environment…**.
2. Under **Source**, pick the USD file (`.usd`, `.usda`, `.usdc`, `.usdz`) or the MuJoCo model
   (`.xml`, `.mjb`).
3. Under **Python**, give the full path of the Python that has the modules. In a terminal,
   `which python3` prints it. The editor does not see a terminal's `PATH`, so a bare `python3`
   may be another one. **Check** says whether the modules are there.
4. Press **Convert and Read**. The window lists the bodies it found and what it took each
   for: **fixed**, **loose** or **ground**.
5. Correct what is wrong. Each body can be imported as something else or left out, and can be
   kept out of the planning scene while staying in the scene.
6. Tick **Make a scene**. For each arm of the simulator's robots, choose an ERUPT robot:
   **Robots ▾** lists the ones in the project.
7. Press **Import**.

The environment is written to `Assets/Environments/<Name>` and the scene to
`Assets/Scenes/<Name>.unity`. Beside the prefab, `<Name>.import.md` reports what was found and
what to look at. Start the ROS side for the robot you chose ([The ROS 2 side](ros-setup.md))
and press Play.

The scene is a copy of the **Starter Scene** sample of the core package, which the importer
imports if it has to. Its rig is built from XR Interaction Toolkit samples: run
**ERUPT > Project Setup** and press **Fix** once before the first import. To start from a
scene of your own, give it as the **Template scene**.

## Import a running Isaac Lab task

The scene of an Isaac Lab task exists only while the simulator runs: the reset places the
objects and the robot, and the physics engine keeps their poses. So the export happens there,
on the machine with Isaac Sim, with Isaac Lab's own Python:

```bash
./isaaclab.sh -p <erupt>/Packages/com.erupt.plugin.sim-import/Python~/scripts/export_isaaclab_env.py \
    --task Isaac-Lift-Cube-Franka-v0 --out ~/bundles/lift --headless
```

The script makes one environment of the task, resets it and writes a folder. Copy that folder
to the computer with Unity, pick it as the **Source** (**Folder…**), press **Read**, and go on
from step 5 above. The computer with Unity then needs no Python.

A benchmark that builds its environments its own way calls the export itself, once its
environment exists:

```python
from erupt_sim_import import isaaclab_frontend
isaaclab_frontend.export_env(env, "/path/to/bundle", name="my_task")
```

## What to expect

- **Drawers and doors do not move.** A jointed fixture is imported at the pose it has in the
  file, as one fixed body.
- **The ground is not sent to MoveIt** unless you tick **Ground in planning scene**. A robot
  that stands on a published floor starts in collision with it, and MoveIt then refuses to
  plan. If the report says a body reaches into a robot's base, keep that body out of the
  planning scene the same way.
- **The simulator's robot is not imported**, only its place. What it has besides its arm (a
  mobile base, a stand) is kept as scenery. A robot whose base hangs in the air gets a plain
  column under it.
- **A humanoid's legs are offered as arms**, because an arm is recognised as a row of revolute
  joints. Leave their robot field empty.
- **Several arms** get the ids `robot1`, `robot2`, … which are also their ROS namespaces: start
  the ROS side with the same names ([Several robot arms](multi-arm.md)).
- **Importing again** after a change in the simulator updates the environment in place. The
  scene is left as it is and shows the new environment, because it holds the prefab.
- **Simulator assets keep their licences.** An environment imported from a benchmark is not
  ERUPT's to give away: check before you commit or share it.
- **On the headset**, a detailed simulator scene costs frame rate like any other detailed
  scene. The report lists the triangles drawn per body.

If the converter takes something for the wrong thing in a way the window cannot correct (a
kitchen that should be one body, a robot it does not recognise), it has options for that, and
**Converter options** in the window passes them on. They are listed in the
[simulation import reference](../../Packages/com.erupt.plugin.sim-import/Documentation~/sim-import.md),
together with what is carried over from each format and the rules the converter applies.

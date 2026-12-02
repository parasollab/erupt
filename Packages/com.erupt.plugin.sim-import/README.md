# ERUPT Simulation Import

Turns a simulator environment into an ERUPT scene. An editor tool: it adds nothing to the app.

| From | You give it |
|---|---|
| A USD file, the format of Isaac Sim (`.usd`, `.usda`, `.usdc`, `.usdz`) | the file |
| A MuJoCo model (`.xml`, `.mjb`) | the file |
| A running Isaac Lab environment | the folder its export script writes on the machine with Isaac Sim |

What comes out:

- **Fixed geometry** (a room, counters, a table) is shown, is solid in Unity, and is sent to
  MoveIt as collision objects, with the simulator's own collision shapes where it has them.
- **Loose objects** (a bowl, a box) can be selected and grabbed like any ERUPT obstacle, and
  the planners plan around them and pick them up.
- **Robots**: an ERUPT robot of your choice stands where each arm of the simulator's robots
  stood. The simulator's robot itself is not imported: an ERUPT robot works because the ROS
  side has a MoveIt configuration for it.
- A **report** of what was found, what was decided and what to look at.

Jointed fixtures (drawers, doors) come in fixed at the pose they have in the file.

## Use

1. Install a Python 3.10 or newer with the converter's modules, once:

   ```bash
   python3 -m pip install numpy scipy usd-core mujoco pillow
   ```

   `usd-core` reads USD and `mujoco` reads MuJoCo models; leave out the one you do not need.
2. Open **ERUPT > Environments > Import Simulation Environment…**.
3. Pick the file (or a bundle folder) as **Source**. For a file, give the full path of that
   Python under **Python** (in a terminal: `which python3`) and press **Check**. The editor
   does not see a terminal's `PATH`.
4. Press **Convert and Read**. The window lists the bodies and the robots it found.
5. Change what is wrong: a body can be imported as fixed, loose or ground, left out, or kept
   out of the planning scene.
6. Tick **Make a scene** and choose an ERUPT robot for each arm (**Robots ▾** lists the ones
   in the project). The scene is a copy of the Starter Scene sample, or of the scene you name
   as the template.
7. Press **Import**.

The result is in `Assets/Environments/<Name>`: the environment prefab, its meshes, materials
and textures, `<Name>.import.md` (the report) and `<Name>.import.json` (your choices). The
scene goes to `Assets/Scenes/<Name>.unity`. Importing the same environment again updates the
assets in place and keeps their GUIDs; an existing scene is left as it is and follows the
prefab.

Start the ROS side for the robot you chose and press Play, as with any ERUPT scene.

## From Isaac Lab

The scene of an Isaac Lab task exists only in the running simulator: the reset places the
objects, and the physics engine keeps their poses. Export it there, with Isaac Lab's Python:

```bash
./isaaclab.sh -p <this package>/Python~/scripts/export_isaaclab_env.py \
    --task Isaac-Lift-Cube-Franka-v0 --out ~/bundles/lift --headless
```

Copy the output folder to the machine with Unity and pick it as the **Source**. A benchmark
with its own way of building environments calls `erupt_sim_import.isaaclab_frontend.export_env(env, out)`
itself, once its environment exists.

## Good to know

- **The ground is not sent to MoveIt** unless you ask for it (**Ground in planning scene**): a
  robot that stands on a published floor starts in collision with it. The same goes for one
  body you choose: set **Planning scene** to **no**.
- **A robot is told from a fixture by its joints**: five or more revolute joints in a row are
  an arm. A humanoid's legs are therefore offered as arms too; leave their robot field empty.
- **A robot on a mobile base or a stand** keeps that base as scenery. A robot whose base hangs
  in the air (a simulator's mounting column belongs to its robot) gets a plain column.
- **The robot does not have to be the simulator's.** A Franka Research 3 can stand in for a
  Panda. Their base frames agree; for robots whose base frames are turned against each other,
  the degree field beside the robot turns it.
- **Textures and colours** carry over from UsdPreviewSurface and from Isaac Sim's OmniPBR and
  OmniGlass materials (colour, texture, roughness, metallic, opacity), and from MuJoCo's
  materials. Normal maps and emission do not.
- **Simulator assets keep their own licences.** An environment imported from a benchmark is
  the benchmark's, not ERUPT's: check before you commit or share it.

The reference, with the converter's options, the rules it applies and the bundle format, is
`Documentation~/sim-import.md`.

## From the command line

```bash
# convert (any machine with the Python modules)
PYTHONPATH=Packages/com.erupt.plugin.sim-import/Python~/src \
  python3 -B -m erupt_sim_import kitchen.usd ~/bundles/kitchen

# import (editor closed)
"$UNITY" -batchmode -quit -projectPath . \
  -executeMethod Erupt.Plugins.SimImport.Editor.EnvironmentImporter.RunFromCommandLine \
  -bundle ~/bundles/kitchen -scene -robot Robot=Packages/com.erupt.robot.franka/Robots/Panda.prefab
```

## Tests

- `Tests/Editor`: the Unity half, on bundles that the Python half wrote (`Tests/Fixtures~`),
  up to the collision-object messages three robots receive.
- `Python~/tests`: the converter (`python3 -m pytest` in `Python~`).
  `Python~/scripts/regenerate_test_fixtures.py` rewrites `Tests/Fixtures~` after a change to
  the converter; a test fails while the two disagree.

Neither runs Isaac Sim. An export from a running Isaac Lab scene is checked by hand.

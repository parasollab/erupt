# Simulation import

`com.erupt.plugin.sim-import` turns a simulator environment into an ERUPT scene. This page is
the reference: how it works, what the converter decides and how to overrule it, what is carried
over, and the format in between. The steps are in the package's `README.md` and in the guide
*Importing a simulation environment* on the documentation site.

## How it works

```
USD file    ─┐
MuJoCo file ─┼─ converter (Python) ─ bundle (a folder) ─ importer (Unity editor) ─ prefab, assets, scene
Isaac Lab   ─┘
```

- The **converter** (`Python~/src/erupt_sim_import`) reads the simulator's description with the
  simulator's own library (`pxr` for USD, `mujoco` for MuJoCo), so composition, instancing,
  includes, defaults and units are resolved by the code that defines them. It decides what each
  piece of geometry is and writes a **bundle**.
- The **importer** (`Editor/`) reads the bundle and writes Unity assets. It needs no USD or
  MuJoCo package in the project.

The bundle is read once, at import time. Nothing loads it at run time and no component keeps a
list of bodies: after the import, the prefab and the scene are the only description of the
environment, like those of a scene built by hand.

## What the converter decides

### What is seen and what is collided with

| | USD | MuJoCo |
|---|---|---|
| Seen | geometry that is visible and of purpose `default` or `render` | geoms in groups 0 to 2 that are not fully transparent |
| Collided with | geometry under `PhysicsCollisionAPI` with collision enabled | geoms with a non-zero `contype` or `conaffinity` |
| Left out | inactive prims, invisible prims, prims of purpose `guide` or `proxy` that do not collide | geoms that are neither |

Simulation assets usually keep a detailed mesh to look at and simpler shapes to collide with.
The two stay apart: a body's visible geometry becomes one mesh with a submesh per material, and
its collision shapes become what the planning scene gets.

| The simulator collides with | The planning scene gets |
|---|---|
| a box, a sphere, a cylinder | that primitive |
| a capsule | a cylinder and two spheres |
| a plane | a slab 2 cm thick with its top face on the plane, 10 m square if the plane is infinite |
| a mesh as its convex hull (`convexHull` in USD; every mesh in MuJoCo) | the hull |
| a mesh as its bounding box or sphere | that box or sphere |
| a mesh as its triangles, or as a convex decomposition | the triangles |
| nothing, on a fixed body | the body's visible triangles (`--visual-collision`) |
| nothing, on a loose body | the hull of its visible geometry |

A body whose triangle collision geometry exceeds `--max-collision-triangles` (20,000) is
collided with as the hull of each of its parts instead, and the report says so.

### What a body is

A **body** is what moves as one piece: it becomes one object in Unity and one object in the
planning scene.

| In the simulator | Becomes |
|---|---|
| a free rigid body (USD: `PhysicsRigidBodyAPI`; MuJoCo: a body with a free joint) | a **loose** body |
| a kinematic rigid body | a **fixed** body |
| rigid bodies joined by joints, tied to the world | one **fixed** body, its joints frozen at their pose in the file |
| rigid bodies joined by joints, free (a kettle with a lid) | one **loose** body, its joints frozen |
| geometry that belongs to no rigid body | **fixed** bodies, see below |
| a flat fixed body whose top is the lowest in the scene and at height zero | the **ground** |
| a mechanism with five or more revolute joints in a row | a **robot** |

Geometry without a rigid body (a room) is split into bodies from the top of the hierarchy down.
A prim becomes one body when splitting it further would cut an object apart: it holds geometry
directly, it has one child that only collides and one that is only seen, it is an instance or a
model component, or it carries mass. Otherwise each of its children is looked at the same way.

### What a robot is

A drive on a joint does not mark a robot: simulators put drives on cabinet doors too. An **arm**
is a run of at least five revolute joints in series. Links joined by fixed joints count as one
piece; a run ends at a branch (a torso with two arms, a gripper with two knuckles) or at
another kind of joint (a finger that slides, a mobile base). The arm's **base link** is the
link its first joint hangs from; that is where an ERUPT robot is put.

A robot's geometry is not imported, except for what is neither an arm nor below one (a mobile
base, a stand), which is kept as scenery and stays out of the planning scene.

### Overruling it

```
python -m erupt_sim_import <input> <output folder> [options]
```

| Option | Effect |
|---|---|
| `--name NAME` | name of the environment (default: the file's name) |
| `--robot NAME` | treat as a robot, even without an arm |
| `--static NAME`, `--movable NAME` | treat as fixed, as loose |
| `--skip NAME` | leave out |
| `--body PATH` | USD: keep this prim as one body |
| `--split PATH` | USD: make a body of each child of this prim |
| `--root PATH` | USD: convert only what is under this prim |
| `--texture-dir DIR` | USD: also look for missing textures here |
| `--visual-collision mesh\|hull\|none` | collision shape of a fixed body without collision geometry |
| `--max-collision-triangles N` | see above |

`NAME` is a USD prim path or a MuJoCo body (or world geom) name, and covers everything below it.
The options that take one can be given several times. In the import window, **Converter
options** passes them on, and the role of a body can be changed after the conversion as well.

## What is carried over

| | Carried over | Not carried over |
|---|---|---|
| Frames | units and up axis (USD: `metersPerUnit`, `upAxis`), to metres and z up, then to Unity's axes | |
| Geometry | meshes (any polygons, either winding), primitives, instances, texture coordinates, normals | subdivision, curves, points, MuJoCo height fields and SDFs, USD cones |
| Materials | colour, base-colour texture, roughness, metallic, opacity; a packed occlusion-roughness-metallic texture becomes the Lit shader's mask | normal maps, emission, clear coat, procedural textures, UDIM sets |
| Material kinds | UsdPreviewSurface; OmniPBR and OmniGlass (and MDL materials with OmniPBR's input names); MuJoCo materials | other MDL materials: their colour, if they have a `diffuse_color_constant` or `base_color` |
| Physics | which bodies are fixed and which are loose, collision shapes | mass, friction, joints of fixtures, drives |
| Robots | each link's pose, each joint's value, the arms | the robot itself |
| Also not | | lights, cameras, sensors |

Textures are copied into the bundle. A texture that is not where the file says (an asset moved
from another machine keeps absolute paths) is looked for by name beside the layers that mention
it, in `textures`, `texture` and `materials/textures` there, and in `--texture-dir`.

MuJoCo colours are display colours and are converted to linear; USD colours are linear already.

## From a running Isaac Lab environment

`isaaclab_frontend.export_env(env, out_dir, name=…, env_index=0, robots=("robot",))` reads the
simulator's current stage with the USD front end and, from the physics views of the scene's
articulations, rigid objects and object collections, the pose of every moving body and the
value of every joint: with Fabric the stage itself is not updated. Of a vectorised scene one
environment is exported, in its own frame (its origin is subtracted) and the others are left
out. Scene entities named in `robots` are robots whatever their joints.

`scripts/export_isaaclab_env.py --task <id> --out <folder>` does this for a task registered
with gymnasium; `--steps N` lets the scene settle first. A benchmark with its own launcher calls
`export_env` itself once its environment exists.

## What the importer writes

`Assets/Environments/<Name>/` (the folder is a setting):

| | |
|---|---|
| `<Name>.prefab` | the environment: one object per body, at unit scale, in the simulator's world frame |
| `Meshes/<body>.visual.asset` | what is drawn; not readable, which halves its memory on the headset |
| `Meshes/<body>.collision.asset`, `.hull.asset` | what is collided with; readable, the planning scene needs the vertices |
| `Materials/`, `Textures/` | Universal pipeline Lit materials and their textures |
| `<Name>.import.md` | the report |
| `<Name>.import.json` | the settings of this import; read again by the window for the next one |

A **fixed** body is an object with its collision shapes (a mesh collider, or built-in
primitives under a `… Collision` child), a `… Visual` child that draws it, the tag
`SnapSurface`, and a `CollisionObjectPublisher`: with `collisionMesh` set for a mesh, or with
`compoundRoots` for primitives. A body with both gets a second publisher for the primitives,
`<id>_shapes`. The publisher's own object never holds a mesh filter, because the publisher tells
a primitive from a mesh by the mesh's name and simulation assets are full of meshes called
"Cube".

A **loose** body draws itself (the selection highlight looks for the renderer of the selected
object), has a convex collider from a hull of at most 64 vertices, and the grab stack of every
ERUPT obstacle (`GrabbableCollisionObjectFactory.Configure`). It is published as a mesh: the
simulator's collision mesh, or the hull for a body made of primitives.

The **ground** is drawn and solid, and published only if asked for.

### The scene

With **Make a scene**, the importer copies a template scene (the Starter Scene sample of
`com.erupt.core` unless another is named), removes the template's `Table` and `Floor`, puts the
environment at the scene's world origin, and places the robots. It refuses a template that
refers to assets the project does not hold, which is what a Starter Scene looks like before
`ERUPT > Project Setup` has imported the XR Interaction Toolkit samples.

A robot is placed so that its base link (its profile's `baseLink`) coincides with the
simulator's arm base. It keeps the planning frame of its prefab, so its ROS side needs no pose
and every body reaches its planning scene at the pose it had relative to the simulator's robot.
A robot at yaw ψ in the simulator has a Unity yaw of 90° − ψ: the link frames of a robot prefab
come from the URDF importer and are turned a quarter against ERUPT's world convention. One
robot keeps an empty id; several get `robot1`, `robot2`, … as id and ROS namespace.

The rig is put 1.1 m from the first robot, on the side behind it if that is free, facing it.

### Command line

```
Unity -batchmode -quit -projectPath . \
  -executeMethod Erupt.Plugins.SimImport.Editor.EnvironmentImporter.RunFromCommandLine …
```

| Argument | |
|---|---|
| `-bundle FOLDER` | the bundle to import |
| `-input FILE` `[-python EXE]` `[-converterArguments "…"]` | convert a file first |
| `-name NAME`, `-out FOLDER` | name; parent folder of the environment's folder (default `Assets/Environments`) |
| `-skip a,b` `-static a,b` `-movable a,b` `-ground a,b` | roles, by body id |
| `-publish a,b` `-noPublish a,b` `-publishGround` | what goes to the planning scene |
| `-noRobotBases` | drop what a robot has besides its arms |
| `-scene [PATH]` `-template SCENE` | make a scene (default `Assets/Scenes/<Name>.unity`) |
| `-robot simRobot[:arm]=prefabPath[@yawDegrees]` | an ERUPT robot for an arm; may be repeated |
| `-noPedestals` | no column under a raised robot |
| `-settings FILE` | a saved `<Name>.import.json` to start from |

## The bundle

A folder:

```
environment.json   everything but vertex data
meshes.bin         little-endian float32 and uint32 arrays, addressed by byte offset
textures/          the image files the materials name
```

Frame: right-handed, z up, metres. Rotations are quaternions `[x, y, z, w]`. Mesh vertices are
in their body's frame. "No value" is `-1` for an index and `""` for a string; there are no
nulls, dictionaries or nested arrays, so that Unity's `JsonUtility` reads the file.

```jsonc
{
  "format": "erupt-environment", "version": 1,
  "name": "kitchen",
  "source": { "kind": "usd | mjcf | isaaclab", "file": "…", "generator": "erupt_sim_import 1.0.0" },
  "meshFile": "meshes.bin", "meshByteLength": 123456,
  "materials": [ { "name": "…", "color": [r, g, b, a],          // linear
                   "metallic": 0, "roughness": 0.5,
                   "baseColorTexture": "textures/a.png",
                   "ormTexture": "",                             // occlusion, roughness, metallic in R, G, B
                   "transparent": false } ],
  "meshes":    [ { "name": "…", "vertexCount": 24,
                   "positionOffset": 0, "normalOffset": 288, "uvOffset": -1,   // 3, 3, 2 floats per vertex
                   "submeshes": [ { "indexOffset": 576, "indexCount": 36, "material": 0 } ] } ],
  "bodies":    [ { "id": "table",                                // unique, [A-Za-z0-9_]: the planning-scene id
                   "name": "…", "sourcePath": "/World/Table",
                   "role": "static | movable | ground",
                   "position": [x, y, z], "rotation": [x, y, z, w],
                   "visualMesh": 3, "collisionMesh": -1, "hullMesh": -1,
                   "primitives": [ { "shape": "box | sphere | cylinder",
                                     "size": [x, y, z],          // box: extents; sphere: diameter three times;
                                                                 // cylinder (along its z): diameter, diameter, height
                                     "position": [x, y, z], "rotation": [x, y, z, w] } ],
                   "robot": "" } ],                              // the robot this is the leftover base of
  "robots":    [ { "name": "…", "sourcePath": "…",
                   "links":  [ { "name": "…", "sourcePath": "…", "position": […], "rotation": […] } ],
                   "joints": [ { "name": "…", "type": "revolute | prismatic | fixed | free | ball | other",
                                 "parent": "…", "child": "…", "position": 0.0, "hasPosition": true } ],
                   "arms":   [ { "name": "arm", "baseLink": "…", "tipLink": "…", "joints": ["…"] } ] } ],
  "warnings": [ "…" ]
}
```

A mesh's triangles wind anticlockwise seen from outside. The importer swaps y and z, which
mirrors a mesh, and turns each triangle to make up for it.

The importer refuses a bundle of another version and one whose mesh file is not the length the
JSON states (a folder copied in part).

## Limits

- Fixtures do not move: a drawer is imported at the pose it has in the file.
- A robot is placed, not converted. A robot ERUPT has no model of needs one first
  ([Robots and Robot Setup](../../com.erupt.core/Documentation~/robots.md)).
- Robot joint values are reported, not applied: in ERUPT a robot takes its pose from the ROS
  side's joint states.
- MuJoCo textures on meshes are written with the V axis turned to match; that has not been
  compared against MuJoCo's own renderer.
- An environment with several hundred bodies is slow to send: the collision-object topic queues
  512 messages and every object is sent in the first second. The report warns above 200.

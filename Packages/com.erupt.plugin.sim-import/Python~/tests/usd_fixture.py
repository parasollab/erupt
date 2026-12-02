"""Builds the USD stage the tests read: a small room, Y up and in centimetres, holding one of
every case the USD front end has to tell apart."""

from __future__ import annotations

from pathlib import Path


def _cube_mesh(stage, path, half=(0.5, 0.5, 0.5), left_handed=False):
    from pxr import UsdGeom

    mesh = UsdGeom.Mesh.Define(stage, path)
    x, y, z = half
    mesh.CreatePointsAttr(
        [(-x, -y, -z), (x, -y, -z), (x, y, -z), (-x, y, -z), (-x, -y, z), (x, -y, z), (x, y, z), (-x, y, z)]
    )
    faces = [(0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4), (2, 3, 7, 6), (1, 2, 6, 5), (3, 0, 4, 7)]
    if left_handed:
        faces = [tuple(reversed(f)) for f in faces]
        mesh.CreateOrientationAttr(UsdGeom.Tokens.leftHanded)
    mesh.CreateFaceVertexCountsAttr([4] * 6)
    mesh.CreateFaceVertexIndicesAttr([i for f in faces for i in f])
    mesh.CreateSubdivisionSchemeAttr(UsdGeom.Tokens.none)
    return mesh


def _place(prim_schema, translate=None, rotate_y=None, scale=None):
    from pxr import UsdGeom

    xform = UsdGeom.Xformable(prim_schema.GetPrim())
    if translate is not None:
        xform.AddTranslateOp().Set(translate)
    if rotate_y is not None:
        xform.AddRotateYOp().Set(rotate_y)
    if scale is not None:
        xform.AddScaleOp().Set(scale)


def build(folder: Path) -> Path:
    """Writes `room.usda` (and a texture) into `folder`; returns the stage file's path."""
    from PIL import Image
    from pxr import Gf, Sdf, Usd, UsdGeom, UsdPhysics, UsdShade

    folder.mkdir(parents=True, exist_ok=True)
    (folder / "textures").mkdir(exist_ok=True)
    Image.new("RGB", (4, 4), (200, 120, 40)).save(folder / "textures" / "checker.png")

    path = folder / "room.usda"
    stage = Usd.Stage.CreateNew(str(path))
    UsdGeom.SetStageUpAxis(stage, UsdGeom.Tokens.y)
    UsdGeom.SetStageMetersPerUnit(stage, 0.01)
    world = UsdGeom.Xform.Define(stage, "/World")
    stage.SetDefaultPrim(world.GetPrim())

    # --- materials ---
    def preview(name, color=None, texture=None, opacity=None):
        material = UsdShade.Material.Define(stage, f"/World/Looks/{name}")
        shader = UsdShade.Shader.Define(stage, f"/World/Looks/{name}/Shader")
        shader.CreateIdAttr("UsdPreviewSurface")
        if color is not None:
            shader.CreateInput("diffuseColor", Sdf.ValueTypeNames.Color3f).Set(Gf.Vec3f(*color))
        if texture is not None:
            sampler = UsdShade.Shader.Define(stage, f"/World/Looks/{name}/Texture")
            sampler.CreateIdAttr("UsdUVTexture")
            sampler.CreateInput("file", Sdf.ValueTypeNames.Asset).Set(Sdf.AssetPath(texture))
            sampler.CreateOutput("rgb", Sdf.ValueTypeNames.Float3)
            shader.CreateInput("diffuseColor", Sdf.ValueTypeNames.Color3f).ConnectToSource(
                sampler.ConnectableAPI(), "rgb"
            )
        shader.CreateInput("roughness", Sdf.ValueTypeNames.Float).Set(0.7)
        if opacity is not None:
            shader.CreateInput("opacity", Sdf.ValueTypeNames.Float).Set(opacity)
        material.CreateSurfaceOutput().ConnectToSource(shader.ConnectableAPI(), "surface")
        return material

    wood = preview("Wood", color=(0.5, 0.3, 0.1))
    textured = preview("Textured", texture="./textures/checker.png")
    glass = preview("Glass", color=(0.6, 0.8, 1.0), opacity=0.3)
    # An Isaac Sim material whose textures are named by paths from another machine.
    pbr = UsdShade.Material.Define(stage, "/World/Looks/Pbr")
    mdl = UsdShade.Shader.Define(stage, "/World/Looks/Pbr/Shader")
    mdl.GetPrim().CreateAttribute("info:implementationSource", Sdf.ValueTypeNames.Token, custom=False).Set("sourceAsset")
    mdl.GetPrim().CreateAttribute("info:mdl:sourceAsset", Sdf.ValueTypeNames.Asset, custom=False).Set(
        Sdf.AssetPath("OmniPBR.mdl")
    )
    mdl.GetPrim().CreateAttribute("info:mdl:sourceAsset:subIdentifier", Sdf.ValueTypeNames.Token, custom=False).Set(
        "OmniPBR"
    )
    mdl.CreateInput("diffuse_texture", Sdf.ValueTypeNames.Asset).Set(Sdf.AssetPath("/somewhere/else/checker.png"))
    mdl.CreateInput("ORM_texture", Sdf.ValueTypeNames.Asset).Set(Sdf.AssetPath("/somewhere/else/checker.png"))
    pbr.CreateSurfaceOutput("mdl").ConnectToSource(mdl.ConnectableAPI(), "out")

    def bind(prim_schema, material):
        UsdShade.MaterialBindingAPI.Apply(prim_schema.GetPrim()).Bind(material)

    # --- the room: geometry without rigid bodies ---
    UsdGeom.Xform.Define(stage, "/World/Room")
    floor = UsdGeom.Cube.Define(stage, "/World/Room/Floor/Slab")
    floor.CreateSizeAttr(100.0)
    _place(floor, translate=(0, -5, 0), scale=(5, 0.1, 5))  # 5 m x 5 m, top face at y = 0
    UsdPhysics.CollisionAPI.Apply(floor.GetPrim())
    bind(floor, pbr)

    table = UsdGeom.Xform.Define(stage, "/World/Room/Table")
    _place(table, translate=(100, 0, -50), rotate_y=90)
    top = UsdGeom.Cube.Define(stage, "/World/Room/Table/Top")
    top.CreateSizeAttr(1.0)
    _place(top, translate=(0, 72, 0), scale=(120, 4, 80))
    leg = UsdGeom.Cylinder.Define(stage, "/World/Room/Table/Leg")
    leg.CreateRadiusAttr(3.0)
    leg.CreateHeightAttr(70.0)
    leg.CreateAxisAttr("Y")
    _place(leg, translate=(0, 35, 0))
    for part in (top, leg):
        UsdPhysics.CollisionAPI.Apply(part.GetPrim())
        bind(part, wood)

    # A fixture the way simulation assets are built: visible meshes and separate colliders.
    UsdGeom.Xform.Define(stage, "/World/Room/CounterGroup/Counter")
    visual = _cube_mesh(stage, "/World/Room/CounterGroup/Counter/Visuals/Shell", half=(60, 45, 30))
    _place(UsdGeom.Xform(stage.GetPrimAtPath("/World/Room/CounterGroup/Counter")), translate=(-150, 45, 100))
    UsdGeom.PrimvarsAPI(visual.GetPrim()).CreatePrimvar(
        "st", Sdf.ValueTypeNames.TexCoord2fArray, UsdGeom.Tokens.faceVarying
    ).Set([(0, 0), (1, 0), (1, 1), (0, 1)] * 6)
    sides = UsdGeom.Subset.CreateGeomSubset(visual, "sides", UsdGeom.Tokens.face, [2, 3, 4, 5], "materialBind")
    ends = UsdGeom.Subset.CreateGeomSubset(visual, "ends", UsdGeom.Tokens.face, [0, 1], "materialBind")
    bind(sides, textured)
    bind(ends, wood)
    colliders = UsdGeom.Xform.Define(stage, "/World/Room/CounterGroup/Counter/Collisions")
    colliders.CreatePurposeAttr(UsdGeom.Tokens.guide)
    for i, offset in enumerate((-30, 30)):
        collider = _cube_mesh(stage, f"/World/Room/CounterGroup/Counter/Collisions/C{i}", half=(30, 45, 30))
        _place(collider, translate=(offset, 0, 0))
        UsdPhysics.CollisionAPI.Apply(collider.GetPrim())
        UsdPhysics.MeshCollisionAPI.Apply(collider.GetPrim()).CreateApproximationAttr("convexHull")
    site = UsdGeom.Cube.Define(stage, "/World/Room/CounterGroup/Counter/Sites/Region")
    site.CreatePurposeAttr(UsdGeom.Tokens.guide)
    site.CreateVisibilityAttr(UsdGeom.Tokens.invisible)

    hidden = UsdGeom.Cube.Define(stage, "/World/Room/SwitchedOff/Box")
    UsdPhysics.CollisionAPI.Apply(hidden.GetPrim())
    stage.GetPrimAtPath("/World/Room/SwitchedOff").SetActive(False)
    ghost = UsdGeom.Xform.Define(stage, "/World/Room/Ghost")
    ghost.CreateVisibilityAttr(UsdGeom.Tokens.invisible)
    UsdGeom.Cube.Define(stage, "/World/Room/Ghost/Box")

    # --- rigid bodies ---
    mug = UsdGeom.Xform.Define(stage, "/World/Mug")
    _place(mug, translate=(100, 78, -50), rotate_y=30)
    UsdPhysics.RigidBodyAPI.Apply(mug.GetPrim())
    mug_mesh = _cube_mesh(stage, "/World/Mug/Shape", half=(4, 5, 4), left_handed=True)
    UsdPhysics.CollisionAPI.Apply(mug_mesh.GetPrim())
    UsdPhysics.MeshCollisionAPI.Apply(mug_mesh.GetPrim()).CreateApproximationAttr("convexHull")
    bind(mug_mesh, glass)

    conveyor = UsdGeom.Xform.Define(stage, "/World/Conveyor")
    _place(conveyor, translate=(0, 40, 200))
    body = UsdPhysics.RigidBodyAPI.Apply(conveyor.GetPrim())
    body.CreateKinematicEnabledAttr(True)
    belt = UsdGeom.Cube.Define(stage, "/World/Conveyor/Belt")
    belt.CreateSizeAttr(1.0)
    _place(belt, scale=(200, 10, 40))
    UsdPhysics.CollisionAPI.Apply(belt.GetPrim())

    # A cabinet fixed to the world with a driven drawer: a fixture, not a robot.
    UsdGeom.Xform.Define(stage, "/World/Cabinet")
    for name, offset in (("Body", (0, 40, 0)), ("Drawer", (0, 40, 45))):
        part = UsdGeom.Xform.Define(stage, f"/World/Cabinet/{name}")
        _place(part, translate=(250 + offset[0], offset[1], -100 + offset[2]))
        UsdPhysics.RigidBodyAPI.Apply(part.GetPrim())
        shape = UsdGeom.Cube.Define(stage, f"/World/Cabinet/{name}/Shape")
        shape.CreateSizeAttr(1.0)
        _place(shape, scale=(60, 80, 40) if name == "Body" else (50, 20, 50))
        UsdPhysics.CollisionAPI.Apply(shape.GetPrim())
        bind(shape, wood)
    anchor = UsdPhysics.FixedJoint.Define(stage, "/World/Cabinet/Body/FixedJoint")
    anchor.CreateBody1Rel().SetTargets(["/World/Cabinet/Body"])
    slide = UsdPhysics.PrismaticJoint.Define(stage, "/World/Cabinet/Drawer/DrawerJoint")
    slide.CreateBody0Rel().SetTargets(["/World/Cabinet/Body"])
    slide.CreateBody1Rel().SetTargets(["/World/Cabinet/Drawer"])
    UsdPhysics.DriveAPI.Apply(slide.GetPrim(), "linear").CreateDampingAttr(10.0)

    # A kettle with a hinged lid, not fixed to anything: a loose object with a joint in it.
    UsdGeom.Xform.Define(stage, "/World/Kettle")
    for name, height in (("Pot", 80), ("Lid", 92)):
        part = UsdGeom.Xform.Define(stage, f"/World/Kettle/{name}")
        _place(part, translate=(60, height, -50))
        UsdPhysics.RigidBodyAPI.Apply(part.GetPrim())
        shape = UsdGeom.Sphere.Define(stage, f"/World/Kettle/{name}/Shape")
        shape.CreateRadiusAttr(6.0 if name == "Pot" else 3.0)
        UsdPhysics.CollisionAPI.Apply(shape.GetPrim())
    hinge = UsdPhysics.RevoluteJoint.Define(stage, "/World/Kettle/Lid/LidJoint")
    hinge.CreateBody0Rel().SetTargets(["/World/Kettle/Pot"])
    hinge.CreateBody1Rel().SetTargets(["/World/Kettle/Lid"])

    # --- a robot: a base fixed to the world, six revolute joints, a two-finger gripper ---
    robot = UsdGeom.Xform.Define(stage, "/World/Robot")
    UsdPhysics.ArticulationRootAPI.Apply(robot.GetPrim())
    names = ["base"] + [f"link{i}" for i in range(1, 7)] + ["hand", "finger_left", "finger_right"]
    for i, name in enumerate(names):
        link = UsdGeom.Xform.Define(stage, f"/World/Robot/{name}")
        if name == "base":
            _place(link, translate=(-50, 74, 20), rotate_y=90)
        else:
            _place(link, translate=(-50, 74 + 12 * min(i, 7), 20), rotate_y=90)
        UsdPhysics.RigidBodyAPI.Apply(link.GetPrim())
        shape = UsdGeom.Capsule.Define(stage, f"/World/Robot/{name}/visuals")
        shape.CreateRadiusAttr(3.0)
        shape.CreateHeightAttr(6.0)
        shape.CreateAxisAttr("Y")
        UsdPhysics.CollisionAPI.Apply(shape.GetPrim())
    root = UsdPhysics.FixedJoint.Define(stage, "/World/Robot/base/root_joint")
    root.CreateBody1Rel().SetTargets(["/World/Robot/base"])
    for i in range(1, 7):
        joint = UsdPhysics.RevoluteJoint.Define(stage, f"/World/Robot/{names[i - 1]}/joint{i}")
        joint.CreateBody0Rel().SetTargets([f"/World/Robot/{names[i - 1]}"])
        joint.CreateBody1Rel().SetTargets([f"/World/Robot/{names[i]}"])
        UsdPhysics.DriveAPI.Apply(joint.GetPrim(), "angular").CreateStiffnessAttr(100.0)
        joint.GetPrim().CreateAttribute("state:angular:physics:position", Sdf.ValueTypeNames.Float).Set(10.0 * i)
    wrist = UsdPhysics.FixedJoint.Define(stage, "/World/Robot/link6/hand_joint")
    wrist.CreateBody0Rel().SetTargets(["/World/Robot/link6"])
    wrist.CreateBody1Rel().SetTargets(["/World/Robot/hand"])
    for name in ("finger_left", "finger_right"):
        finger = UsdPhysics.PrismaticJoint.Define(stage, f"/World/Robot/hand/{name}_joint")
        finger.CreateBody0Rel().SetTargets(["/World/Robot/hand"])
        finger.CreateBody1Rel().SetTargets([f"/World/Robot/{name}"])

    # --- two instances of one asset ---
    stage.CreateClassPrim("/_Assets")
    can = UsdGeom.Xform.Define(stage, "/_Assets/Can")
    UsdPhysics.RigidBodyAPI.Apply(can.GetPrim())
    can_shape = UsdGeom.Cylinder.Define(stage, "/_Assets/Can/Shape")
    can_shape.CreateRadiusAttr(3.0)
    can_shape.CreateHeightAttr(10.0)
    can_shape.CreateAxisAttr("Y")
    UsdPhysics.CollisionAPI.Apply(can_shape.GetPrim())
    for i, x in enumerate((80, 120)):
        instance = UsdGeom.Xform.Define(stage, f"/World/Can_{i + 1}")
        instance.GetPrim().GetReferences().AddInternalReference("/_Assets/Can")
        instance.GetPrim().SetInstanceable(True)
        _place(instance, translate=(x, 79, -30))

    stage.GetRootLayer().Save()
    return path

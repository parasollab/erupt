# Robot Setup: Franka Emika Panda

Written by `ERUPT > Robots > Robot Setup…`. Running it again on the same output folder rewrites this file.

0 problems, 1 warning.

## Warnings

The robot is usable; check that these are what you want.

- 2 collision meshes are too detailed for one convex collider (Unity's limit is 256 polygons): link3_0, link4_0. Unity uses part of the hull and logs "Couldn't create a Convex Mesh" when the robot is first created. The colliders only serve to select and grab the links, so the robot works; simpler collision meshes in the description make the message go away.

## Found

- Copied the description into 'Packages/com.erupt.robot.franka/Robots': the URDF, the SRDF, the ROS-names file and the 20 mesh files the URDF names (23 files new or changed).
- URDF 'panda': 12 links, 11 joints, 9 of them movable; root link 'panda_link0'.
- Planning frame: 'world' (ROS-names file).
- The planning frame 'world' is not a link of the URDF; the SRDF attaches it to 'panda_link0' (floating), so the planning-frame anchor sits on that link.
- Arm group: 'panda_arm' (ROS-names file).
- Gripper group: 'hand' (ROS-names file).
- Arm joints (ROS-names file): panda_joint1, panda_joint2, panda_joint3, panda_joint4, panda_joint5, panda_joint6, panda_joint7.
- Gripper joints (SRDF group 'hand'): panda_finger_joint1, panda_finger_joint2.
- Base link: 'panda_link0' (ROS-names file).
- End-effector link: 'panda_link8' (ROS-names file).
- Named poses (SRDF): ready, extended, transport, open, close.
- Initial pose: 'ready' (ROS-names file).
- Gripper driver joint: 'panda_finger_joint1' (ROS-names file, gripper controller).
- Gripper position 0.035 of 'panda_finger_joint1' from the pose 'open' (ROS-names file).
- Gripper position 0 of 'panda_finger_joint1' from the pose 'close' (ROS-names file).
- Gripper open width 0.07 m, measured in the URDF: the change in the distance between 'panda_leftfinger' and 'panda_rightfinger' from closed to open.
- Joint states topic: 'joint_states' (ROS-names file).
- Trajectory command topic: 'panda_arm_controller/joint_trajectory' (ROS-names file).
- Made the mesh prefabs of 10 STL files (the importer does not do that inside a package).
- Imported 'Packages/com.erupt.robot.franka/Robots/panda.urdf' with the URDF Importer: 12 links, 12 articulation bodies.
- Joint limits in the import agree with the URDF.
- Link frames in the import agree with the URDF.
- Visual and collision geometry overlap on all 11 links that have both.
- Removed 2 of the importer's own control components (keyboard controller, mimic drivers): ERUPT's controller drives the joints.
- Created the prefabs and the profile.

## Written

- `Packages/com.erupt.robot.franka/Robots/Panda.prefab`
- `Packages/com.erupt.robot.franka/Robots/PandaGhost.prefab`
- `Packages/com.erupt.robot.franka/Robots/Panda.asset`
- `Packages/com.erupt.robot.franka/Robots/Panda.setup.md`

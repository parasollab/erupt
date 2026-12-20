# ERUPT MTC Plugin

MoveIt Task Constructor solutions, execution and pick/place task recording for ERUPT — a
`Planning` plugin that depends on `com.erupt.plugin.moveit` (planning scene, `moveit_msgs`).
Contract and lifecycle: `com.erupt.core/Documentation~/plugin-authoring.md`. Generated
bindings: `MESSAGES.md`. ROS interface reference: `Documentation~/ros-interface.md`.

## Setup

1. **Scene.** Drop `Prefabs/MtcPlugin.prefab` next to the `ERUPT` root, after or alongside
   `MoveItPlugin.prefab` (`DependsOn = ["moveit"]`; `PluginHost` orders them). One plugin
   serves every robot in the scene: each robot has a session (`MtcPlugin.RobotSession`) with
   its own `PickPlaceClient`, `MtcSolutionPlayer`, `PickPlaceTaskRecorder` and solutions. The
   components on the prefab serve the first robot; further robots get copies with the same
   settings. The tab shows the active robot's session ("MTC · left" with several robots).
2. **ROS host.** Each robot has its own `mtc_pick_place_server` in its namespace, behind the
   `action-support` ROS-TCP-Endpoint: it serves the `pick_place` and `execute_solution`
   actions and the `get_solution` service, and publishes `pick_place/description` and
   `pick_place/statistics`. The names are relative to the robot's namespace: `/pick_place`,
   ... for a robot without a namespace and `/left/pick_place`, ... for one in `left`. A robot
   whose ROS side runs no such server keeps working otherwise: its tab reads "Pick-and-place
   not available for this robot" and the other robots are unaffected. Launch order and the
   server's rules: `Documentation~/ros-interface.md` §0.
3. **Use.** MTC plans on the ROS side, so `MtcPlugin.AcceptsGoals` is false and the end-effector
   goal verbs stay with MoveIt. The tier 3 **MTC** tab has the task's name and the status
   along its top, the controls on the left (the recorder, the current task's solutions as the
   server lists them, by ascending cost, **Preview**, what it plays, the attempts and cancel)
   and one list of the task's stages on the right. With a solution selected the list is the stages
   that solution goes through, in order: a container stage ("pick object") is one line that
   says how many steps it stands for, and its own stages are listed under it only while the
   robot is in one of them or the preview is scoped to it. Without a solution (while planning,
   or when planning found none) the list is every stage with what it solved and how often it
   failed; a stage that solved nothing and failed is drawn in a warm colour, and a container
   that got nowhere is opened down to it. Selecting a solution fetches it (`/get_solution`) and
   gives it `Preview` (on `MtcSolutionPlayer`, mirroring `scene_diff` attachments through the
   `EnvironmentRegistry`) and `Execute` (the `/execute_solution` action, by id) on the menu of
   its handle at the end effector. That menu is as a rule behind the panel while the tab is
   open, so the tab has a **Preview** button of its own for the selected solution; it reads
   **Stop preview** while a preview plays, and so does the handle's menu. To execute, close
   the panel or carry it aside and use the handle's menu. **Plays: whole solution** cycles
   what a preview plays: the whole solution, then each stage that has steps in it
   (a container stage covers its children; one that holds every step is skipped, being the
   whole solution again), so one stage can be watched on its own; the list marks the stages
   the preview plays — earlier
   steps are applied instantly so it starts where it really begins. **Attempt** cycles the
   scoped stage's partial and failed solutions (from the statistics); each one is fetched with
   its `start_scene` and previewed from there, a failed one shows the planner's reason instead.
   Attempts are never executable and never replace the selected solution. The player maps ROS
   joint and link names to the Unity robot through the robot profile's name rule and skips
   gripper-only segments. While a solution executes, the list follows the action feedback:
   the stage the robot is in is highlighted and the finished ones are dimmed. **Cancel** stops
   planning or execution (shown as cancelled, not as an error).
   **Record pick & place** on the tab starts the pick/place recorder, which is the plan
   button (it reads **Stop recording** while it runs; there is no mode to switch to): grab an object,
   release it where it should go, and the task is sent as a plan-only `/pick_place` goal
   (`executeOnServer` on the recorder plans and executes in one goal, skipping the browser).
   A new plan clears the browser: the server invalidates every earlier task and solution id.
4. **Tests.** Test Runner → `Erupt.Plugins.Mtc.Tests` (PlayMode) against `FakeRosBus`.

## Layout

```
Runtime/MtcPlugin.cs             the plugin (Erupt.Plugins.Mtc): PlanningPlugin, AcceptsGoals = false
Runtime/PickPlaceClient.cs       mtc_pick_place_server client: plan, solution ids, /get_solution, execute, cancel
Runtime/MtcSolutionPlayer.cs     solution preview on the robot: whole / stage range / from start_scene, attachment mirroring, name mapping; during execution, live joint states and attach/detach from step feedback
Runtime/SolutionsTab.cs          tier 3 tab: recorder entry, solution browser, preview and its scope, stage attempts, and the stage list (solution, execution, planning failures)
Runtime/PickPlaceTaskRecorder.cs capture of a pick/place task: the object is watched from where it stands to where it is put down (a grab let go, or the end of a mouse or handle drag that moved it)
Runtime/Messages/                moveit_task_constructor_msgs + erupt_interfaces (Erupt.Plugins.Mtc.Messages)
Tests/                           PickPlaceClientTests, SolutionsTabTests, MtcSolutionPlayerTests, MtcExecutionStepTests, PickPlaceTaskRecorderTests
Prefabs/MtcPlugin.prefab
Documentation~/ros-interface.md  topics, services, actions, message fields, node start-up order
```

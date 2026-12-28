# Using the app

ERUPT shows your robot and its surroundings in the headset. You build the surroundings, tell
the robot where to go, look at the plan before anything moves, and then run it.

## Where the controls are

Controls live in three places, called tiers. Nothing else in the app is a menu.

- **Tier 1, the wrist bar.** Floats just above the back of your left hand like a watch
  face, with a controller or with bare hands. It has **Menu**, which opens and closes the
  panel, **Undo** and **Redo**. Press it with your right hand: point and pull the trigger,
  or poke it.
- **Tier 2, the menu on the selected thing.** Select something and its actions appear above
  it:
  - an obstacle: **Resize**, **Delete**, **Snap to Surface**, **Duplicate**
  - the end effector: **Set Start**, **Set Goal**, **Plan**, then **Open/Close Gripper** and
    **Reset Pose**
  - a plan: **Execute**, **Preview** (or **Stop Preview** while it plays), a **Speed** slider
    for the preview, then **Delete**

  A selected obstacle also gets arrows and rings round it, for moving and turning it. See
  [Moving and turning an obstacle](#moving-and-turning-an-obstacle).

  **Hide**, at the right of the menu's header, puts the menu away without deselecting, so
  you can look at the selected thing and move it with nothing over it. A small **Show menu**
  tab stays in its place and brings the menu back. See [Putting a menu away](#putting-a-menu-away).
  A menu that has come up in the wrong place can be carried somewhere else by its header.
  See [Moving a menu](#moving-a-menu).
- **Tier 3, the panel.** Open it with **Menu** on the wrist bar, with the controller's Menu
  button, or with the hand menu gesture. It shows one tab at a time:
  - **Scene**: add a cube, sphere or cylinder, and **Clear Objects** to take away again
    everything you added
  - **MoveIt**: planner, allowed time, and whether the robot mirrors the ROS robot's joints.
    **Parameters** opens the attempts and every parameter of the planner you picked. A change
    applies from the next plan until MoveIt restarts; **Reset to defaults** takes it back
  - **MTC**: the pick-and-place recorder, the best solutions and the stages of the one you
    selected. **Planner** opens the planner of the next task and its parameters, which are
    separate from those on the MoveIt tab. While a single stage is chosen to be played, its
    place is taken by **Attempt**; go back to the whole solution to see it
  - **Demonstrations**: record, replay and publish
  - **Settings**: the ROS address, the collision haptics and the guide (see below)

  A tab is there only when its module is: without the MTC package there is no MTC tab, and
  the same goes for the actions a module adds to the menus.

<figure class="guide-shot">
  <a href="../images/kitchen-fr3-selection.webp"><img width="1600" height="1000" src="../images/kitchen-fr3-selection.webp" alt="The bar with Menu, Undo and Redo at the top of the view, and the End Effector menu above the selected end effector." loading="lazy"></a>
  <figcaption>Tier 1 is the bar with <strong>Menu</strong>, <strong>Undo</strong> and <strong>Redo</strong>. Tier 2 is the menu above the selection, here the end effector. The pictures on this page are from the editor without a headset, where the bar sits at the top of the view instead of on your wrist.</figcaption>
</figure>

Tier 3, the panel, tab by tab:

<fieldset class="motion-steps" aria-label="The tabs of the panel">
  <div class="motion-frames" style="--frames: 5">
    <input id="panel-scene" type="radio" name="panel-tab" checked>
    <label for="panel-scene">Scene</label>
    <input id="panel-moveit" type="radio" name="panel-tab">
    <label for="panel-moveit">MoveIt</label>
    <input id="panel-mtc" type="radio" name="panel-tab">
    <label for="panel-mtc">MTC</label>
    <input id="panel-demonstrations" type="radio" name="panel-tab">
    <label for="panel-demonstrations">Demonstrations</label>
    <input id="panel-settings" type="radio" name="panel-tab">
    <label for="panel-settings">Settings</label>
    <figure>
      <img width="1055" height="750" src="../images/panel-scene.webp" alt="The Scene tab: Add Cube, Add Sphere, Add Cylinder." loading="lazy">
      <figcaption><strong>Scene.</strong> Each button puts a shape in front of you, selected and ready to move.</figcaption>
    </figure>
    <figure>
      <img width="1055" height="750" src="../images/panel-moveit.webp" alt="The MoveIt tab: Pipeline ompl, Planner default, Attempts 10, Time 5 s, Mirror joints off, Plan, Reset start/goal." loading="lazy">
      <figcaption><strong>MoveIt.</strong> Press a setting to step through its values. <strong>Plan</strong> and <strong>Reset start/goal</strong> are greyed out until a start and a goal are set.</figcaption>
    </figure>
    <figure>
      <img width="1055" height="750" src="../images/panel-mtc.webp" alt="The MTC tab before a task. Along the top: No task, and READY. On the left: Record pick and place and the greyed-out buttons Preview, Plays: whole solution, Attempt and Cancel. On the right: Record a pick and place to see its stages here." loading="lazy">
      <figcaption><strong>MTC.</strong> Before a task is recorded, only <strong>Record pick &amp; place</strong> can be pressed.</figcaption>
    </figure>
    <figure>
      <img width="1055" height="750" src="../images/panel-demonstrations.webp" alt="The Demonstrations tab: Ready to record, Record, Replay, Publish, Publish state on, Mirror joint_states off." loading="lazy">
      <figcaption><strong>Demonstrations.</strong> <strong>Replay</strong> and <strong>Publish</strong> are greyed out until something is recorded.</figcaption>
    </figure>
    <figure>
      <img width="1055" height="750" src="../images/panel-settings.webp" alt="The Settings tab: Connected to ROS at 192.168.1.20:10000, Change address, Collision haptics switched on, a Strength slider at 100 %, a Distance slider at 30 cm." loading="lazy">
      <figcaption><strong>Settings.</strong> The <a href="#ros-connection">ROS connection</a> and the <a href="#collision-haptics">collision haptics</a>, both described below.</figcaption>
    </figure>
  </div>
</fieldset>

## The basic flow

1. Open the panel's Scene tab and place an obstacle. Grab it to move it, or use the
   [arrows and rings](#moving-and-turning-an-obstacle) round it; use its menu to resize it.
   Every obstacle is sent to MoveIt as a collision object.
2. Select the robot's end effector.
3. Choose **Set Start**. The motion will start from the pose the robot is in now, which stays
   visible as a translucent copy of the robot.
4. Drag the end-effector handle to where the robot should go, then choose **Set Goal**. A
   second translucent copy marks the goal.
5. Choose **Plan**. When the plan arrives, a blue translucent copy of the robot plays it,
   over and over, and the plan becomes the selection, so its menu is in front of you. The
   robot itself does not move during a preview. The plan stays in the scene as a small purple
   sphere halfway between the start and the goal; select that sphere to get the plan's menu
   back later.
6. Choose **Stop Preview** when you have seen enough (and **Preview** to watch it again), or
   **Execute** to run the plan. Executing ends the preview, and the robot itself then follows
   the ROS robot through the motion.

After the robot has moved, choose **Set Start** again before the next plan.

Two more things are on a plan's menu, below **Execute** and **Preview**:

- **Speed** is a slider for how fast previews play, from 10 % to 200 % of the plan's own
  timing. Slow it down to look at a tight passage; it can be moved while the preview plays.
  It changes what you see and nothing about how the robot runs the plan. One setting serves
  every plan and every pick-and-place solution, and it is remembered the next time you
  start the app.
- **Delete** throws the plan away. Its preview stops and its purple sphere goes; the start
  and the goal stay as they are, so you can choose **Plan** again. A plan the robot is
  already running is not stopped by this. A pick-and-place solution has no **Delete**: it
  goes with its task.

**Reset Pose**, on the end effector's menu, puts the robot in the headset back in the pose
it starts in (its ready pose). It is for when the arm has been dragged somewhere awkward.
Nothing is planned and the ROS robot does not move: like a drag of the end effector, it
only poses the robot you see. **Undo** gives the arm the pose it had.

In the kitchen scene a [guide](#the-guide) leads you through these steps the first time.

<div class="shot-pair">
  <figure class="guide-shot">
    <a href="../images/obstacle-menu.webp"><img width="1600" height="1000" src="../images/obstacle-menu.webp" alt="A cube on the counter next to the robot, selected, with red, green and blue rings and arrows round it and its menu above them: Resize, Delete, Snap to Surface, Duplicate." loading="lazy"></a>
    <figcaption>Step 1: a new cube is selected, so its menu and its arrows and rings are there straight away.</figcaption>
  </figure>
  <figure class="guide-shot">
    <a href="../images/obstacle-resize.webp"><img width="1600" height="1000" src="../images/obstacle-resize.webp" alt="The same cube with a small panel beside it that has a minus and a plus button for Width, Height and Depth, and a Done button." loading="lazy"></a>
    <figcaption><strong>Resize</strong> opens a minus and a plus for each dimension.</figcaption>
  </figure>
</div>

<figure class="guide-shot">
  <a href="../images/home-plan-preview.webp"><img width="1600" height="1000" src="../images/home-plan-preview.webp" alt="A blue copy of the arm on its way from a green copy over a pot to an orange copy over a bowl. The arm itself stands upright behind the plan's menu, which offers Execute and Stop Preview." loading="lazy"></a>
  <figcaption>Step 5: the preview. <span class="copy-key" style="--copy: #5fd96b">Green</span> is the start, <span class="copy-key" style="--copy: #f5a25f">orange</span> the goal, <span class="copy-key" style="--copy: #5b7cf0">blue</span> the motion, and the <span class="copy-key" style="--copy: #8e5fe8">purple</span> sphere is the plan. The goal copy appears where the robot is when you choose <strong>Set Goal</strong>; here the robot has been dragged up and out of it afterwards. The <a href="quick-start.md">quick start</a> shows the steps one at a time.</figcaption>
</figure>

When the app connects, each robot takes the pose its ROS robot reports, once. After that the
robot in the headset is yours to pose, and it follows the ROS robot only while a motion is
executed or while **Mirror joints** is on in the MoveIt tab. A start you had already set is
kept.

For a pick-and-place task, open the MTC tab and press **Record pick &
place**. Grab the object and let it go where it should end up. Without a headset, select the
object and drag it there with the right mouse button; moving it with its arrows and rings
counts as well. Press the button again to stop the recording. ERUPT sends the task to MoveIt
Task Constructor and lists the best three solutions it finds on the left of the tab. Select
one, and its stages are listed on the right in the order the robot goes through them. A stage
that is made of several steps, such as *pick object*, is one line.

<figure class="guide-shot">
  <a href="../images/panel-mtc-solution.webp"><img width="1600" height="1137" src="../images/panel-mtc-solution.webp" alt="The MTC tab with a task. Along the top: pick and place, and PLANNED: 5 solutions. On the left: Record pick and place, three solutions with the first selected, Preview, Plays: whole solution, Attempt and Cancel. On the right: Solution 7, 19 steps, cost 11.82, and under it seven stages from applicability test to move home; pick object says 8 steps and place object 6 steps." loading="lazy"></a>
  <figcaption>A task with its solutions. The list on the right is the selected solution, one line for each stage.</figcaption>
</figure>

Press **Preview** on the tab to watch the selected solution, and **Stop preview** when you
have seen enough. **Plays: whole solution** chooses what the preview plays, the whole solution
or one stage of it; the list marks the stages it plays and opens the stage you chose.

To run the solution, use **Execute** on the menu of its purple sphere, at the robot's hand
(that menu has **Preview** as well). The panel opens in front of you and may stand in front
of that menu: close the panel with **Menu**, or carry it aside by the bar along its top.
While the robot executes the solution, the list follows it: the stage the robot is in is highlighted, and the stages it has finished are
dimmed. When no solution is found, each stage says how many solutions it found and how often
it failed, and **Attempt** shows a failed attempt with the planner's reason.

<div class="shot-pair">
  <figure class="guide-shot">
    <a href="../images/pick-place-record.webp"><img width="1600" height="1000" src="../images/pick-place-record.webp" alt="A small cube held above the counter between a mug and a bowl, selected, with its menu above it." loading="lazy"></a>
    <figcaption>While recording, the object is carried to where it should end up.</figcaption>
  </figure>
  <figure class="guide-shot">
    <a href="../images/pick-place-preview.webp"><img width="1600" height="1000" src="../images/pick-place-preview.webp" alt="The robot lifting the cube off the counter in its gripper." loading="lazy"></a>
    <figcaption>The preview of a solution plays on the robot itself, and the object rides in the gripper.</figcaption>
  </figure>
</div>

For a demonstration, press Record in the Demonstrations tab, move the
robot by its handle, and stop. You can replay the demonstration and publish it to ROS. See
[Collecting demonstrations](demonstrations.md).

## Grasping an object

When the robot's ROS side runs a grasp generator, a selected obstacle's menu has **Grasps**. It
shows ways for the robot's gripper to hold the object, as outlines of the open gripper around
it. Choose one with the **Grasp** slider on the menu, or by pointing at an outline, and
**Reach Grasp** puts the robot in the pose that reaches it. From there, **Set Goal**, **Plan**
and **Execute** work as in the basic flow. See [Grasps](grasps.md) for what it needs and how
it works.

## Moving and turning an obstacle

A selected obstacle has arrows and rings round it, like an interactive marker in RViz:

- **An arrow** at each end of each of the obstacle's three axes. Drag one and the obstacle
  moves along that axis and nowhere else.
- **A ring** across each axis. Drag one round and the obstacle turns about that axis, where
  it stands.

Drag them the way you drag anything else: point at the arrow or ring and hold the grip, pinch
and hold with a tracked hand, or hold the right mouse button. The handle you point at lights
up. The colours are RViz's: red for x, green for y, blue for z, and on an obstacle that stands
upright the blue axis is the one that points up. Each drag is one step for **Undo**.

<figure class="guide-shot">
  <a href="../images/obstacle-handles.webp"><img width="1600" height="1000" src="../images/obstacle-handles.webp" alt="The cube on the counter, turned a little where it stands. The level ring round it is drawn pale, the other two rings red and green, with a blue arrow pointing up and green and red arrows pointing out of its sides." loading="lazy"></a>
  <figcaption>The level ring is being dragged round and has turned the cube where it stands. The ring in hand is drawn pale.</figcaption>
</figure>

Take an arrow or a ring where it stands clear of the obstacle. The rings go all the way
round, so part of each one crosses in front of the obstacle; pointing there takes hold of the
obstacle itself, as it always did, and moves it freely. A handle lights up only where it can
be taken.

The arrows and rings follow the obstacle however it is moved, and grow with it when you resize
it. The menu stands above the arrows; **Hide** puts it away if it is in the way. While the
**Resize** panel is open the arrows and rings are put away, and they come back when you close
it. An obstacle the robot is carrying has no arrows and rings until it is put down.

A ring you look at edge-on shows as a line: take it by an end that sticks out past the
obstacle and pull along it, or look from another side. An arrow that points straight at you
cannot be dragged from there.

## Clearing what you added

**Clear Objects**, on the panel's **Scene** tab, removes every obstacle you added while using
the app: the shapes from that tab and the copies made with **Duplicate**. The scene's own
furniture stays, and so does anything that came from the ROS side or that a robot is carrying.
It is one step for **Undo**, which brings them all back. The button is greyed out while there
is nothing to clear.

## Moving a menu

A menu sometimes comes up where something hides it, or where it hides what you want to see.
Carry it somewhere else by its title bar, the strip with the six dots at its left end:

- **The menu on a selected thing** is carried by its header (the strip with the name in it).
- **The Resize panel** is carried by its header too.
- **The panel** (tier 3) is carried by the light bar along its top.

Point at the title bar and drag it the way you drag anything else: hold the grip, pinch and
hold with a tracked hand, or hold the right mouse button. The dots (or the bar) light up when
you point at them. With the mouse, the scroll wheel during the drag brings the menu nearer or
pushes it away. Buttons and sliders are pressed as before; only the title bar takes hold.

A menu on a selection stays as far from its usual place as you put it, and still goes with its
object when the object moves. It is back in its usual place for the next thing you select, and
the Resize panel the next time you open it. The panel stays where you put it until you close
it, and opens in front of you again the next time.

<figure class="guide-shot">
  <a href="../images/menu-carried.webp"><img width="1600" height="1000" src="../images/menu-carried.webp" alt="The cube's menu standing well to the left of the cube, above the kettle, with six bright dots at the left end of its header. The Resize panel stands beside the cube and has the same dots in its header." loading="lazy"></a>
  <figcaption>The cube's menu has been carried to the left by its header, out of the way of the robot. The dots at the left end of a header mark where a menu is carried by.</figcaption>
</figure>

## Putting a menu away

The menu on a selection stands just above the selected thing. When it is in the way, for
example while you carry an obstacle to its place, press **Hide** in the menu's header. The
menu goes and a small **Show menu** tab stays where it stood. The selection is kept, and
the selected thing can be pointed at, grabbed and moved as before. Press **Show menu** to
get the buttons back.

A menu you have put away stays away when you select something else: the next selection
shows the tab, not the open menu. It is open again the next time the app starts.

<div class="shot-pair">
  <figure class="guide-shot">
    <a href="../images/menu-open.webp"><img width="1600" height="1000" src="../images/menu-open.webp" alt="The End Effector menu above the selected end effector, with Hide at the right end of its header. The guide's card beside the robot asks for the hand to be moved." loading="lazy"></a>
    <figcaption><strong>Hide</strong> is at the right end of the menu's header.</figcaption>
  </figure>
  <figure class="guide-shot">
    <a href="../images/menu-hidden.webp"><img width="1600" height="1000" src="../images/menu-hidden.webp" alt="The same end effector, still selected, with only a small Show menu tab above it. The guide has framed the tab, because the next button it asks for is on the menu." loading="lazy"></a>
    <figcaption>The menu put away: the <strong>Show menu</strong> tab brings it back. Here the guide points at the tab, because its next step needs a button of the menu.</figcaption>
  </figure>
</div>

## The guide

The kitchen scene (`KitchenFR3`) has a guide for people who have never used the app. It
leads through planning one motion, in five steps: select the robot's hand, **Set Start**,
move the hand, **Set Goal**, **Plan**. When the plan arrives and the blue copy of the robot
plays it, the card says **Done**. Running the plan on the robot is not part of the guide;
**Execute** is on the plan's menu as always.

- **A card beside the robot** says which step you are at, what to do, and which control to
  use: the trigger and the grip on a controller, a pinch with tracked hands, the mouse
  buttons in the editor. After half a minute on one step it adds a hint.
- **A pointer** shows where: an arrow at the ball on the robot's hand, or a frame round the
  menu button to press.
- **In the headset the guide puts you in front of the robot** when the app starts, close
  enough to read the menus.

The guide only watches what you do. You can do the steps in another order, do something
else in between, or ignore it, and the card shows the step you are really at. When the
planner finds no way, or the robot is not connected, the card says so.

<figure class="guide-shot">
  <a href="../images/guide-step.webp"><img width="1600" height="1000" src="../images/guide-step.webp" alt="The kitchen scene with the end effector selected. A dark card beside the robot reads Step 2 of 5, Press Set Start, with a short explanation and the control to use. A yellow frame is round the Set Start button of the menu, with an arrow pointing at it." loading="lazy"></a>
  <figcaption>Step 2: the card says what to press and why, and the frame and the arrow show where. The picture is from the editor, so the card names the mouse button; in the headset it names the trigger.</figcaption>
</figure>

### Running it as a demo

**Restart demo**, on the card, is for the person who runs the demo. The card never asks
for it and never points at it. It puts everything back for the next person: the start, the
goal and the plan go, the robot returns to its starting pose if it was moved (a motion
MoveIt plans, like any other), and the scene is loaded again, which removes any obstacle
that was added and puts the next person in front of the robot. In the middle of the steps
the button asks for a second press, so that a stray press does not throw away what the
person has done; once the card says **Done**, one press is enough.

If the robot's computer cannot be reached, **Restart demo** still loads the scene again; the
robot then stays where it is.

### Switching the guide off

The panel's **Settings** tab has **Guide: on / off**. Off takes away the card, the pointer
and the placing in front of the robot, and is remembered the next time you start the app.
Everything else works the same either way.

To have the guide in a scene of your own, add the `DemoGuide` component (in
`Assets/Erupt.App/Guide`) to an empty object in the scene. It needs the ERUPT root, a
robot and the MoveIt plugin, and finds them by itself. Its fields set where the card
stands, how far from the robot you are put, and how long it waits before giving a hint.

## Controllers and hands

Put the controllers down and the app switches to tracked hands. Pick one up and it switches
back. Every feature works with either.

| Action | Controller | Hand |
| --- | --- | --- |
| Select what the ray points at | Trigger | Pinch thumb and index finger |
| Drag the end-effector handle, a joint handle or a link | Hold grip | Pinch, then hold or move |
| Jog the selected joint | Thumbstick up or down | Pinch thumb and middle finger, then raise or lower the hand |
| Grab the selected obstacle | Grip | Pinch, near or at a distance |
| Drag an arrow or a ring of the selected obstacle | Point at it and hold grip | Point at it, pinch and hold |
| Press a button on a menu or panel | Ray and trigger | Ray and pinch, or poke with the index finger |
| Carry a menu or the panel somewhere else | Point at its title bar and hold grip | Point at its title bar, pinch and hold |
| Open the tier 3 panel | **Menu** on the wrist bar, **X**, or the Menu button | **Menu** on the wrist bar, or turn the left palm toward your face and pinch |

Hands have no locomotion (walk instead) and no haptics.

While you hold a controller you see your hand around it, and the fingers follow what yours
do: they lift off the trigger and the grip when you do, and the thumb moves between the
buttons and the stick. The headset works this out from the controller's touch sensors and
buttons, as it does in the Quest home. It is there to show which finger is on which control,
and it changes nothing about what the controller does. Put the controller down and the hand
goes with it; your tracked hand is drawn in its place.

The hand is see-through, with a light outline, so that it hides neither the controller nor
the menu or the robot behind it. It does not show your thumb on the Menu button or on the
Meta button: those two have no touch sensor for the headset to read. That is why **X** on the
left controller opens the panel as well: move your left thumb until you see it on the lower
of the two round buttons, and press.

This needs a build on the headset: it does not show in the editor or over Link. To switch it
off in a scene, find the `ControllerHands` component on the rig's Camera Offset and untick
**Show Controller Hands**. **Pose** on the same component changes the hand from one that
wraps the controller to a natural one, which is drawn without the controller. Under **Look**,
**Fill Color** sets how much the hand covers (its alpha; 0 leaves only the outline),
**Outline Color** and **Outline Sharpness** set the outline, and unticking **Translucent
Hands** gives Meta's solid hand.

## Collision haptics

Both controllers can pulse when a robot's end effector comes close to an obstacle, more
strongly the closer it gets. This is off until you switch it on, on the panel's **Settings**
tab, which also sets how it behaves:

| Control | What it does |
| --- | --- |
| **Collision haptics: on / off** | Switches the pulses on or off. It starts off, and the two sliders are greyed out while it is off |
| **Strength** | How strong the pulse is at contact, from 0 to 100 % |
| **Distance** | How close the end effector has to come before the pulses start, from 5 to 50 cm |

The settings are remembered the next time you start the app.

## ROS connection

The **Settings** tab also says where the app connects and whether it is connected, for
example `Connected to ROS at 192.168.1.48:10000`. A build starts with the address set in
Unity under **Robotics > ROS Settings**. To use another one without building again:

1. Press **Change address**. A keypad takes the place of the other settings, with the
   address in use already entered.
2. Correct it with the keys; **Del** removes the last character. The address is an IPv4
   address, four numbers from 0 to 255 such as `192.168.1.20`. The port is not changed.
3. Press **Connect**. The app closes its connection and connects to the new address at
   once, and the obstacles and each robot's state are sent to the ROS side there. **Cancel**
   puts the keypad away without changing anything, and so does leaving the tab.

An entry that is not an address is refused with a short message at the keypad.

![The Settings tab with the keypad open: the line Connected to ROS at 192.168.1.20:10000, Cancel, the entry 192.168.1.35, the keys 1 to 9, dot, 0 and Del, and Connect.](../images/panel-settings-address.webp)

The address is remembered on that device the next time you start the app. It replaces the
built-in address only for as long as the build still carries that address: after you change
**ROS Settings** in Unity or install a build with another address, the app uses the new
built-in address. Entering the built-in address on the keypad goes back to it as well.

## In the Unity editor, without a headset

Press Play with no headset connected and the mouse and keyboard take over. The wrist bar sits
at the top of the Game view and the panel opens in front of the camera.

| Input | Does |
| --- | --- |
| Left click | Selects what is under the pointer and presses buttons. A click on nothing clears the selection |
| Hold the right button and drag. On a trackpad, or with a one-button mouse: hold `Left Ctrl` and drag with the left button | Moves the arm by its end-effector handle, a joint handle or a link, or moves the selected obstacle. On an arrow or a ring of the selected obstacle: moves it along that axis, or turns it about it. On the title bar of a menu or of the panel: carries it somewhere else |
| Scroll wheel while dragging | Pushes the dragged point away or pulls it closer |
| Scroll wheel otherwise | Turns the selected joint |
| `Tab` | Opens and closes the panel |
| `W` `A` `S` `D` | Move the view |
| `Q` / `E` | Move the view down / up |
| Left `Shift`, held | Move three times as fast |
| Arrow keys, or hold the middle button and drag | Look around |
| `F` | Return to a view of the robots |
| `H` | Hide or show the list of keys |

Some things need the headset: scaling with two hands, and moving two arms at once. An
obstacle is turned with its [rings](#moving-and-turning-an-obstacle), with the mouse as with a
controller.

The mouse and keyboard switch themselves off as soon as a headset is connected. To change a
key or switch them off altogether, select the `ERUPT` object in the scene and look at
**Desktop Controls**.

## Joint limits

The robot in the headset cannot be moved past its joint limits, whichever way you move it.

- When you drag the end effector and a joint reaches its limit, the robot stops following.
  Keep pulling for about a second and ERUPT tells you why: the link at the limit is tinted
  magenta, a short message names the joint, and the controller that caused it pulses twice. A
  limit the arm only passes on its way somewhere else shows nothing, so the messages do not
  flicker past while you move the arm about. Jogging a joint with the thumbstick works the
  same way.
- When a plan or a pick-and-place solution contains a joint value outside the limits, ERUPT
  tells you which joint, shows the preview clamped to the limits, and refuses to execute it.
  A planner plugin can be set to allow execution anyway (`allowExecutionOutsideLimits`).
- When you replay a demonstration that leaves the limits, ERUPT names the joint and shows the
  replay clamped.
- When the real or simulated robot reports a joint position outside the limits ERUPT knows,
  the robot model in Unity and the robot description in ROS disagree. ERUPT shows the robot
  at the limit and warns about the mismatch.

<figure class="guide-shot">
  <a href="../images/joint-limit.webp"><img width="1600" height="1000" src="../images/joint-limit.webp" alt="The arm stretched upwards with one link tinted magenta, and a red message next to it: fr3_joint4 is at its upper limit." loading="lazy"></a>
  <figcaption>The elbow joint turned as far as it goes: the link it moves is tinted and the message names the joint.</figcaption>
</figure>

The limits come from the robot's profile, which is generated from its URDF. See
[Adding a robot](add-a-robot.md).

## Collisions

With MoveIt connected, a link that is in collision is tinted red for as long as it collides,
as in RViz: with an obstacle, with another link of the same robot, or through an object the
robot is carrying (the object is tinted then). You see it while you pose the arm, before you
set a start or a goal there, which is when MoveIt would refuse the plan with "the start state
is in collision" or "the goal is in collision".

The answer comes from the robot's own MoveIt, for the robot as it is posed in the headset, so
it is what the planner will say: it uses the planning scene MoveIt holds, its collision
padding and its allowed collisions. It follows the arm with a short delay, a fraction of a
second. Without a connection to MoveIt nothing is tinted. The robot in the headset is not
stopped by an obstacle; it shows you the collision and lets you move on.

<figure class="guide-shot">
  <a href="../images/link-collision.webp"><img width="1600" height="1000" src="../images/link-collision.webp" alt="The arm with a grey bar passing through its forearm. The forearm link is tinted red; the rest of the arm is white." loading="lazy"></a>
  <figcaption>A bar was placed across the forearm. MoveIt reports that link in collision, and it stays red until the arm or the bar is moved.</figcaption>
</figure>

Red is a collision and magenta is a joint at its limit, the colours RViz uses for the two.

## Several robots

A scene can hold any number of robots. Each one is selected, dragged, planned for and executed
on its own, and two hands can move two robots at once.

The robot you last selected a part of is the *active* robot. While the scene has more than one
robot, the active robot is lightly tinted, the menu on a selection names its robot
("End Effector · left"), and the tier 3 tabs show the active robot's planner, tasks and
demonstrations ("MoveIt · left"). Select a part of another robot to switch.

See [Several robot arms](multi-arm.md) for how to set this up.

## When something is refused

An action that cannot be carried out is never silently dropped. A short message appears where
you were pointing and says why: the goal is out of reach, a joint is at its limit, no planner
is connected for this robot, the robot has no gripper, the execution failed on the ROS side,
and so on.

Two of these happen all the time while an arm is being moved and mean nothing when they pass:
a joint at its limit and a handle held further than the arm reaches. ERUPT tells you about
them once you have stayed there for about a second, and not at all if you move on before that.
Everything else is said at once.

<figure class="guide-shot">
  <a href="../images/out-of-reach.webp"><img width="1600" height="1000" src="../images/out-of-reach.webp" alt="The arm stretched out flat along the counter, with a red message at its end effector: Target is out of reach by 23 cm." loading="lazy"></a>
  <figcaption>The handle was dragged further than the arm goes. The arm follows as far as it can and the message says by how much it falls short.</figcaption>
</figure>

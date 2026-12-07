# Generated ROS messages — correction plugin

| Source ROS package | Files | Generated from |
|---|---|---|
| _(none)_ — uses `std_msgs` from `Unity.Robotics.ROSTCPConnector.Messages` | 0 | — |

## Topics

| Topic | Type | Direction | Purpose |
|---|---|---|---|
| `/{ns}/correction` | `std_msgs/String` | publish | a saved correction (**Save correction**): the JSON document of `Documentation~/corrections.md` |

`{ns}` is the robot's ROS namespace; with an empty namespace the topic is `/correction`. On the
ROS side, `correction_recorder.py` in `erupt_bringup` (`erupt_ws`) writes each message to a file.

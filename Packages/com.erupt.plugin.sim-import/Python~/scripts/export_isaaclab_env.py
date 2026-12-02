"""Exports the scene of a registered Isaac Lab task as an ERUPT environment bundle.

Run it with Isaac Lab's Python, on the machine that runs Isaac Sim:

    ./isaaclab.sh -p <this file> --task Isaac-Lift-Cube-Franka-v0 --out ~/bundles/lift --headless

It makes one environment of the task, resets it, and writes what is in it: the fixed scenery, the
loose objects where the reset put them, and each robot's base pose and joint values. Copy the
output folder to the machine with Unity and pick it in ERUPT > Environments > Import Simulation
Environment….

A task that is not registered with gymnasium, or one that needs its own way of being built (a
benchmark with its own launcher), calls `erupt_sim_import.isaaclab_frontend.export_env(env, out)`
itself once its environment exists.
"""

import argparse
import sys
from pathlib import Path

from isaaclab.app import AppLauncher

parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
parser.add_argument("--task", required=True, help="Gymnasium id of the Isaac Lab task.")
parser.add_argument("--out", required=True, help="Folder to write the bundle into.")
parser.add_argument("--name", help="Name of the environment (default: the task id).")
parser.add_argument("--steps", type=int, default=0, help="Simulation steps with zero actions before the export, to let objects settle.")
parser.add_argument("--robot", action="append", default=None, help="Scene entity that is a robot (default: 'robot'); may be repeated.")
parser.add_argument("--skip", action="append", default=[], help="Prim path to leave out; may be repeated.")
AppLauncher.add_app_launcher_args(parser)
args = parser.parse_args()
app_launcher = AppLauncher(args)
simulation_app = app_launcher.app

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "src"))


def main():
    import gymnasium as gym
    import torch

    import isaaclab_tasks  # noqa: F401 - registers the tasks
    from isaaclab_tasks.utils import parse_env_cfg

    from erupt_sim_import import cli, isaaclab_frontend
    from erupt_sim_import.overrides import Overrides

    env_cfg = parse_env_cfg(args.task, device=args.device, num_envs=1)
    env = gym.make(args.task, cfg=env_cfg).unwrapped
    env.reset()
    for _ in range(args.steps):
        env.step(torch.zeros(env.action_space.shape, device=env.device))

    environment = isaaclab_frontend.export_env(
        env,
        args.out,
        name=args.name or args.task,
        robots=tuple(args.robot or ["robot"]),
        overrides=Overrides(skip=args.skip),
    )
    print(cli.summary(environment))
    print(f"Wrote {Path(args.out) / 'environment.json'}")
    env.close()


if __name__ == "__main__":
    try:
        main()
    finally:
        # Always shut the app down, otherwise a Python error leaves the simulator running.
        simulation_app.close()

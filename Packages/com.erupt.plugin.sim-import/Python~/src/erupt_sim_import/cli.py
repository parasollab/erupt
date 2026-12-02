"""Command line: `python -m erupt_sim_import <input> <output folder> [options]`."""

from __future__ import annotations

import argparse
import sys
from pathlib import Path

from . import __version__, bundle
from .assemble import Options
from .overrides import Overrides

USD_SUFFIXES = (".usd", ".usda", ".usdc", ".usdz")
MJCF_SUFFIXES = (".xml", ".mjcf", ".mjb")


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="erupt_sim_import",
        description="Converts a USD or MuJoCo environment into an ERUPT environment bundle.",
    )
    parser.add_argument("input", help="a USD file (.usd, .usda, .usdc, .usdz) or a MuJoCo file (.xml, .mjb)")
    parser.add_argument("output", help="folder to write the bundle into (created if missing)")
    parser.add_argument("--name", help="name of the environment (default: the input file's name)")
    parser.add_argument("--format", choices=("usd", "mjcf"), help="input format (default: from the file name)")
    names = "a USD prim path or MJCF body name; may be given several times"
    parser.add_argument("--robot", action="append", default=[], metavar="NAME", help=f"treat as a robot: {names}")
    parser.add_argument("--static", action="append", default=[], metavar="NAME", help=f"treat as fixed: {names}")
    parser.add_argument("--movable", action="append", default=[], metavar="NAME", help=f"treat as loose: {names}")
    parser.add_argument("--skip", action="append", default=[], metavar="NAME", help=f"leave out: {names}")
    parser.add_argument("--body", action="append", default=[], metavar="PATH", help="USD: keep this prim as one body")
    parser.add_argument("--split", action="append", default=[], metavar="PATH", help="USD: a body per child of this prim")
    parser.add_argument("--root", metavar="PATH", help="USD: convert only what is under this prim")
    parser.add_argument(
        "--texture-dir", action="append", default=[], metavar="DIR", help="USD: also look for missing textures here"
    )
    parser.add_argument(
        "--visual-collision",
        choices=("mesh", "hull", "none"),
        default="mesh",
        help="collision shape of a fixed body that has no collision geometry (default: its visible triangles)",
    )
    parser.add_argument("--max-collision-triangles", type=int, default=20000, metavar="N")
    parser.add_argument("--version", action="version", version=f"erupt_sim_import {__version__}")
    return parser


def convert(args) -> "bundle.Environment":
    path = Path(args.input)
    if not path.is_file():
        raise SystemExit(f"No such file: {path}")
    kind = args.format
    if kind is None:
        suffix = path.suffix.lower()
        kind = "usd" if suffix in USD_SUFFIXES else "mjcf" if suffix in MJCF_SUFFIXES else None
    if kind is None:
        raise SystemExit(f"Cannot tell the format of {path.name}; pass --format usd or --format mjcf.")
    options = Options(max_collision_triangles=args.max_collision_triangles, visual_collision=args.visual_collision)
    overrides = Overrides(
        robots=args.robot, static=args.static, movable=args.movable, skip=args.skip, bodies=args.body, split=args.split
    )
    try:
        if kind == "usd":
            from . import usd_frontend

            environment = usd_frontend.load(path, options, overrides, root=args.root, texture_dirs=args.texture_dir)
        else:
            from . import mjcf_frontend

            environment = mjcf_frontend.load(path, options, overrides)
    except ModuleNotFoundError as error:
        package = {"pxr": "usd-core", "mujoco": "mujoco", "scipy": "scipy"}.get(error.name, error.name)
        raise SystemExit(f"The Python module '{error.name}' is missing. Install it with: pip install {package}")
    if args.name:
        environment.name = args.name
    return environment


def summary(environment) -> str:
    counts = {}
    for body in environment.bodies:
        counts[body.role] = counts.get(body.role, 0) + 1
    lines = [
        f"{environment.name}: "
        + ", ".join(f"{counts.get(role, 0)} {role}" for role in bundle.ROLES)
        + f", {len(environment.robots)} robot(s), {len(environment.materials)} material(s)"
    ]
    for robot in environment.robots:
        arms = "; ".join(f"{arm.name} from {arm.base_link} ({len(arm.joints)} joints)" for arm in robot.arms)
        lines.append(f"  robot {robot.name}: {arms or 'no arm found'}")
    for warning in environment.warnings:
        lines.append(f"  warning: {warning}")
    return "\n".join(lines)


def main(argv=None) -> int:
    args = build_parser().parse_args(argv)
    environment = convert(args)
    path = bundle.write(environment, args.output)
    print(summary(environment))
    print(f"Wrote {path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())

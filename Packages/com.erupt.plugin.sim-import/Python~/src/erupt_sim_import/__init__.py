"""Converts a simulator environment (USD, MuJoCo MJCF, a live Isaac Lab scene) into an ERUPT
environment bundle: the folder the Unity importer of `com.erupt.plugin.sim-import` reads.

The bundle format is described in `Documentation~/sim-import.md` of the package.
"""

__version__ = "1.0.0"

FORMAT_NAME = "erupt-environment"
FORMAT_VERSION = 1

"""Colour helpers shared by the front ends."""

from __future__ import annotations

import numpy as np


def srgb_to_linear(color) -> tuple:
    """Display (sRGB) colour to linear; alpha, if present, is passed through."""
    c = np.clip(np.asarray(color, dtype=float), 0.0, None)
    rgb = c[:3]
    linear = np.where(rgb <= 0.04045, rgb / 12.92, ((rgb + 0.055) / 1.055) ** 2.4)
    return tuple(float(v) for v in linear) + tuple(float(v) for v in c[3:])

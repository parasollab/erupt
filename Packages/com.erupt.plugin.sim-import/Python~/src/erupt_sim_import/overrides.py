"""What the caller says about the scene, on top of what the front end works out by itself."""

from __future__ import annotations

from dataclasses import dataclass, field


@dataclass
class Overrides:
    """Names are USD prim paths or MJCF body names. An entry also covers everything below it."""

    robots: list = field(default_factory=list)  # treat as a robot even without a detected arm
    static: list = field(default_factory=list)
    movable: list = field(default_factory=list)
    skip: list = field(default_factory=list)
    bodies: list = field(default_factory=list)  # USD: keep this prim as one body
    split: list = field(default_factory=list)  # USD: make a body of each child of this prim

    @staticmethod
    def _covers(entry: str, name: str) -> bool:
        if entry == name:
            return True
        return entry.startswith("/") and name.startswith(entry.rstrip("/") + "/")

    def matches(self, entries: list, name: str) -> bool:
        return any(self._covers(entry, name) for entry in entries)

    def role_of(self, name: str, default: str) -> str:
        if self.matches(self.static, name):
            return "static"
        if self.matches(self.movable, name):
            return "movable"
        return default

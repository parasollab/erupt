"""Tells robots from fixtures by the shape of their kinematic tree, and finds a robot's arms.

A drive on a joint does not mark a robot: simulators put drives on damped cabinet doors too. What
sets an arm apart is several revolute joints in series. A cabinet's drawers all hang off one base;
a microwave has a door and a button.
"""

from __future__ import annotations

from dataclasses import dataclass, field

# A run of this many revolute joints in series is an arm. Five keeps four-joint fingers of a
# dexterous hand out and lets five-axis arms in.
MIN_ARM_JOINTS = 5


@dataclass
class KinJoint:
    name: str
    type: str  # revolute | prismatic | fixed | free | ball | other
    parent: str  # link name, "" for the world
    child: str


@dataclass
class ArmChain:
    base_link: str
    tip_link: str
    joints: list = field(default_factory=list)


def find_arms(links: list, joints: list, min_joints: int = MIN_ARM_JOINTS) -> list:
    """The arms of a mechanism: every run of at least `min_joints` revolute joints in series.

    Links joined by fixed joints count as one rigid piece. A run ends where the piece it reaches
    has no revolute joint leaving it, has several (a branch: a torso with two arms, a gripper with
    two knuckles), or is left through another kind of joint (a prismatic finger, a mobile base's
    slide). Each run starts at the piece it leaves: the arm's base link is the parent link of its
    first joint.
    """
    piece = {link: link for link in links}

    def find(link):
        while piece[link] != link:
            piece[link] = piece[piece[link]]
            link = piece[link]
        return link

    for joint in joints:
        if joint.type == "fixed" and joint.parent in piece and joint.child in piece:
            piece[find(joint.child)] = find(joint.parent)

    outgoing = {}
    has_parent = set()
    for joint in joints:
        if joint.type == "fixed" or joint.child not in piece:
            continue
        if joint.parent in piece:
            outgoing.setdefault(find(joint.parent), []).append(joint)
        has_parent.add(find(joint.child))

    arms = []
    visited = set()

    def finish(chain):
        if chain and len(chain) >= min_joints:
            arms.append(ArmChain(chain[0].parent, chain[-1].child, [j.name for j in chain]))

    def walk(root, chain):
        # A stack, not recursion, and every piece visited once: a mechanism closed into a loop by
        # a joint must end the walk, not repeat it.
        stack = [(root, chain)]
        while stack:
            current, run = stack.pop()
            if current in visited:
                finish(run)
                continue
            visited.add(current)
            leaving = outgoing.get(current, [])
            revolute = [j for j in leaving if j.type == "revolute"]
            if len(revolute) != 1:
                finish(run)
            for joint in leaving:
                child = find(joint.child)
                if joint.type == "revolute":
                    stack.append((child, run + [joint] if len(revolute) == 1 else [joint]))
                else:
                    stack.append((child, []))

    roots = [p for p in dict.fromkeys(find(link) for link in links) if p not in has_parent]
    for root in roots:
        walk(root, [])
    # Pieces only reachable through a loop (no root): start anywhere not yet seen.
    for link in links:
        if find(link) not in visited:
            walk(find(link), [])
    arms.sort(key=lambda arm: arm.joints[0])
    return arms


def subtree_links(base_link: str, links: list, joints: list) -> set:
    """`base_link` and every link below it in the tree."""
    children = {}
    for joint in joints:
        children.setdefault(joint.parent, []).append(joint.child)
    seen = set()
    stack = [base_link]
    while stack:
        link = stack.pop()
        if link in seen:
            continue
        seen.add(link)
        stack.extend(children.get(link, []))
    return seen & set(links) | {base_link}

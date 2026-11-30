"""Gait and perspective shared by the renderer and the atlas timing."""

from math import cos, exp, log, pi, sin
from typing import NamedTuple


PIXELS_PER_UNIT = 36
SIT_YAW, WALK_YAW = -.55, -.97
DEPART_YAW, ARRIVE_YAW, DEPART_TURN_END = -2.71, -.35, .39
WALK_FRAMES, WALK_DELAY, WALK_TRAVEL = 16, 50, 32
BLINK_DELAY = 50
HOLDS = {"HighSniff": (8, 21, 4), "Sniff": (8, 17, 3), "Read": (10, 17, 4)}
STANCE = .625
WALK_STRIDE = WALK_TRAVEL * STANCE / (abs(sin(WALK_YAW)) * PIXELS_PER_UNIT)
DEPTH_GROUND = 89
DEPTH_SHRINK = .73
DEPTH_X, DEPTH_Y = -.24, -.30
DEPTH_CYCLES = 4.6
ARRIVE_CYCLES = DEPTH_CYCLES / 1.5
DEPTH_LOG_SCALE = log(1 - DEPTH_SHRINK)


class Perspective(NamedTuple):
    scale: float
    x: float
    y: float
    opacity: float


def ease(value):
    value = min(max(value, 0), 1)
    return value * value * (3 - 2 * value)


def depth_pose(state, time):
    distance = 1 - time if state == "Arrive" else time
    travel_start = DEPART_TURN_END if state == "Depart" else .23
    travel = ease((distance - travel_start) / (1 - travel_start))
    opacity = 1 - ease((distance - .76) / .24)
    return Perspective(1 - DEPTH_SHRINK * travel, DEPTH_X * travel, DEPTH_Y * travel, opacity)


def depth_cycle(state, scale):
    distance = log(scale) / DEPTH_LOG_SCALE
    return ARRIVE_CYCLES * (1 - distance) if state == "Arrive" else DEPTH_CYCLES * distance


def depth_scale_at(state, cycle):
    distance = 1 - cycle / ARRIVE_CYCLES if state == "Arrive" else cycle / DEPTH_CYCLES
    return exp(DEPTH_LOG_SCALE * distance)


def hold_phase(state, frame):
    first, last, _ = HOLDS[state]
    return 2 * pi * (frame - first) / (last - first + 1)


def limb_phases(cycle, side):
    rear = cycle + (.50 if side < 0 else 0.)
    return rear, rear + .24


def paw_step(phase, stride, height):
    phase %= 1
    if phase < STANCE:
        # The paw moves back at exactly the rate the window moves forward.
        return stride * (.5 - phase / STANCE), 0.
    swing = (phase - STANCE) / (1 - STANCE)
    return -.5 * stride * cos(pi * swing), height * sin(pi * swing)

"""Horizontal gait shared by the sprite renderer and the atlas timing."""

from math import cos, pi, sin


PIXELS_PER_UNIT = 36
SIT_YAW, WALK_YAW = -.55, -.97
WALK_FRAMES, WALK_DELAY, WALK_TRAVEL = 16, 50, 32
STANCE = .625
WALK_STRIDE = WALK_TRAVEL * STANCE / (abs(sin(WALK_YAW)) * PIXELS_PER_UNIT)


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

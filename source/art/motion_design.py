"""Timing and stride shared by the renderer and its regression checks."""

from math import cos, pi, sin


PIXELS_PER_UNIT = 36
WALK_YAW = -.97
WALK_FRAMES, WALK_DELAY, WALK_TRAVEL = 16, 50, 32
STANCE = .625
WALK_STRIDE = WALK_TRAVEL * STANCE / (abs(sin(WALK_YAW)) * PIXELS_PER_UNIT)
READ_FRAMES = 94
READ_OPEN, READ_TURN, READ_CLOSE = 12, 73, 83


def paw_step(phase, stride, height):
    phase %= 1
    if phase < STANCE:
        return stride * (.5 - phase / STANCE), 0.
    swing = (phase - STANCE) / (1 - STANCE)
    reach = .5 - .5 * cos(pi * swing)
    return stride * (reach - .5), height * sin(pi * swing)


def limb_phases(cycle, side):
    rear = cycle + (.50 if side < 0 else 0.)
    return rear, rear + .24

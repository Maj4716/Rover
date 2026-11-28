"""Local eye coordinates shared by the renderer and preview."""

from math import sqrt


NEUTRAL_GAZE = (.30, -.06)
LEGACY_NEUTRAL_GAZE = (.054, .176)
TRACKING_LEFT, TRACKING_RIGHT = -.456, .564
TRACKING_DOWN, TRACKING_UP = -.334, .626
PUPIL_RADIUS = .535
PUPIL_TRAVEL = .399


def gaze_at(horizontal, vertical, neutral=NEUTRAL_GAZE):
    neutral_x, neutral_y = neutral
    x_target = TRACKING_LEFT if horizontal < 0 else TRACKING_RIGHT
    y_target = TRACKING_DOWN if vertical > 0 else TRACKING_UP
    return (neutral_x + (x_target - neutral_x) * min(1., abs(horizontal)),
            neutral_y + (y_target - neutral_y) * min(1., abs(vertical)))


def pupil_center(gaze_x, gaze_y, side):
    # Both eyes share a direction, with slight convergence toward the nose.
    down = max(0., -.198 - gaze_y)
    direction = min(1., max(-1., gaze_x / .20))
    dx = gaze_x + .86 * direction * down - side * .099
    dy = gaze_y + .47 * down - side * .038

    # Project onto an eye ellipse with less room beneath the inner corner.
    inward = min(1., max(0., -side * dx / PUPIL_TRAVEL))
    vertical = .350 - .080 * inward if dy < 0 else PUPIL_TRAVEL
    distance = sqrt((dx / PUPIL_TRAVEL) ** 2 + (dy / vertical) ** 2)
    scale = max(1., distance)
    return dx / scale, dy / scale

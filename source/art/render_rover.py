"""Render the original Rover-inspired dog and its motion library to a bitmap atlas."""

from concurrent.futures import ThreadPoolExecutor
from functools import lru_cache
from math import cos, pi, sin
from pathlib import Path
import argparse
import os
import struct

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

from gaze import NEUTRAL_GAZE
from motion_design import (ARRIVE_YAW, BLINK_DELAY, DEPART_TURN_END, DEPART_YAW, DEPTH_GROUND, DEPTH_SHRINK, DEPTH_X,
                           DEPTH_Y, HOLDS, PIXELS_PER_UNIT, SIT_YAW, STANCE, WALK_DELAY, WALK_FRAMES, WALK_STRIDE,
                           WALK_TRAVEL, WALK_YAW, depth_cycle, depth_pose, depth_scale_at, ease, hold_phase,
                           limb_phases, paw_step)
from render_surfaces import BOX, CURVE, EAR_SHAPE, ELLIPSOID, FUR, TONGUE, PART_PLAIN, PART_HEAD, PART_NECK, raster


WIDTH, HEIGHT, GROUND = 112, 96, 83
STORAGE_SCALE = 2
HEAD_SCALE = .94
FRAME_MS = 100
ASSETS = Path(__file__).resolve().parent.parent / "assets"
STATES = {
    "Idle": 1, "Blink": 7, "Wink": 7, "EarFlick": 8, "Tilt": 10,
    "Look": 23, "LookBehind": 18, "Paw": 18, "Wag": 20, "Bark": 11, "Lick": 18,
    "Sniff": 30, "HighSniff": 29, "PawPrints": 21, "Scratch": 32, "Read": 47, "Treat": 32,
    "Stand": 9, "Walk": WALK_FRAMES, "LieDown": 14, "Rest": 1, "RestBlink": 7,
    "Settle": 15, "Drowse": 9, "Sleep": 1, "Depart": 30, "Arrive": 26,
    "Pee": 43,
    "KeysIn": 4, "KeysHold": 5, "PadIn": 4, "PadHold": 6,
    "KeyEnter": 5, "KeyBackspace": 5, "KeyCopy": 5, "KeyPaste": 5,
}
LOOPS = {"Walk"}
DEPTH_STATES = {"Depart", "Arrive"}
STEP_UP_STATES = {"Stand", "Sniff", "HighSniff", "Lick", "Depart", "Arrive", "Pee"}
REST_YAW = SIT_YAW - .10
PEE_YAW = -1.08
BOOK_SCALE = .98
LIVE_EYES = {"Idle", "Blink", "Wink", "EarFlick", "Tilt", "Rest", "RestBlink"}
BAYER = np.array([[0, 8, 2, 10], [12, 4, 14, 6], [3, 11, 1, 9], [15, 7, 13, 5]])
ORDERED = np.tile(BAYER - 7.5, (HEIGHT // 4, WIDTH // 4))

GOLD = (235, 165, 11, .16, 15)
HEAD = (236, 166, 12, .17, 17)
EAR = (245, 181, 16, .081, 20)
MUZZLE = (244, 184, 23, .13, 17)
NOSE = (9, 7, 5, .61, 42)
TONGUE_PINK = (228, 122, 140, .073, 23)
PAD = (177, 103, 49, .06, 30)
DARK_PAD = (21, 22, 15, .05, 20)
PALM_PAD = (0, -.096, -.005)
PRESS_YAW = -.40
PAW_PRESSES = {
    -1: (.06, .30),
    1: (.075, .40),
}
TAG = (245, 239, 224, .17, 28)
BRASS = (239, 178, 65, .50, 25)
COVER = (178, 48, 27, .17, 26)
SPINE = (103, 36, 27, .26, 26)
PAPER = (249, 228, 184, .10, 36)
TYPE = (165, 135, 101, .02, 24)
BONE = (254, 235, 184, .18, 24)
KEY_CASE = (183, 173, 152, .10, 21)
KEY_TOP = (247, 234, 202, .10, 21)
KEY_BACK_TOP = (233, 194, 126, .11, 19)
KEY_INK = (65, 59, 48, .04, 16)
PAD_CASE = (150, 145, 130, .12, 21)
PAD_BACK = (119, 113, 102, .09, 20)
PAD_RED = (223, 59, 24, .13, 18)
PAD_GREEN = (63, 169, 68, .10, 18)
SHORT_KEYS = {"KeyEnter", "KeyBackspace", "KeyCopy", "KeyPaste"}


def vec(x, y, z):
    return np.array([x, y, z], dtype=np.float64)


def unit(value):
    return value / np.linalg.norm(value)


def rx(angle):
    c, s = cos(angle), sin(angle)
    return np.array([[1, 0, 0], [0, c, -s], [0, s, c]])


def ry(angle):
    c, s = cos(angle), sin(angle)
    return np.array([[c, 0, s], [0, 1, 0], [-s, 0, c]])


def rz(angle):
    c, s = cos(angle), sin(angle)
    return np.array([[c, -s, 0], [s, c, 0], [0, 0, 1]])


def along(start, end):
    up = unit(end - start)
    right = np.cross(up, vec(0, 0, 1))
    if np.linalg.norm(right) < .10:
        right = np.cross(up, vec(1, 0, 0))
    right = unit(right)
    return np.column_stack((right, up, np.cross(right, up)))


def mix(a, b, weight):
    return a + (b - a) * weight


def cue(time, start, full, hold, end):
    return ease((time - start) / (full - start)) * (1 - ease((time - hold) / (end - hold)))


BOOK_TILT = rx(-.77) @ ry(-.25) @ rz(.13)
CAMERA = unit(vec(0, .23, 1))
VIEW_Y = vec(0, CAMERA[2], -CAMERA[1])
VIEW = np.array([vec(1, 0, 0), VIEW_Y, CAMERA])
KEY = unit(vec(-.28, .835, .765))
FILL = unit(vec(.66, .22, .58))
HALF = unit(KEY + CAMERA)


class Scene:
    def __init__(self, yaw):
        self.root = ry(yaw)
        self.shapes = []

    def ell(self, center, dims, material, axes=None):
        self.primitive(center, dims, material, axes, ELLIPSOID)

    def box(self, center, dims, material, axes):
        self.primitive(center, dims, material, axes, BOX)

    def skin(self, center, dims, material, join, axes=None, part=PART_PLAIN):
        self.primitive(center, dims, material, axes, FUR, join, part)

    def primitive(self, center, dims, material, axes, kind, join=0., part=PART_PLAIN):
        dims = np.array(dims)
        orientation = self.root if axes is None else self.root @ axes
        transform = orientation * dims
        self.shapes.append((self.root @ center, transform, transform, material, kind, join, np.zeros(12), part))

    def limb(self, start, end, width, depth, material, join, overhang=1.45, kind=FUR, part=PART_PLAIN):
        dims = (width, np.linalg.norm(end - start) * overhang / 2, depth)
        self.primitive((start + end) / 2, dims, material, along(start, end), kind, join, part)

    def swept_limb(self, shoulder, joint, paw, radii, join):
        """Make a single rounded taper through the shoulder, joint, and paw."""
        handle = 2 * joint - .5 * (shoulder + paw)
        controls = np.array([shoulder, handle, paw])
        lower, upper = controls.min(axis=0), controls.max(axis=0)
        center = (lower + upper) / 2
        extent = (upper - lower) / 2 + max(radii)
        a, b, c = radii
        curve = np.concatenate((shoulder - center, 2 * (handle - shoulder), shoulder - 2 * handle + paw,
                                [a, 2 * (b - a), a - 2 * b + c]))
        self.shapes.append((self.root @ center, self.root, self.root * extent, GOLD, CURVE, join, curve, PART_PLAIN))

    def render(self, head, head_axes, head_scale, band, band_axes, expression, live_eyes, floor_y):
        centers, transforms, limits, colors, types, joins, curves, parts = map(np.array, zip(*self.shapes))
        sizes = VIEW @ limits
        box_bounds = np.sum(np.abs(sizes), axis=2)
        ellipsoid_bounds = np.sqrt(np.sum(sizes ** 2, axis=2))
        use_boxes = (types == BOX) | (types == CURVE)
        bounds = np.where(use_boxes[:, None], box_bounds, ellipsoid_bounds)
        # The ray bounds include the maximum outward growth from a smooth joint.
        bounds += np.where(((types == FUR) | (types == CURVE) | (types == EAR_SHAPE))[:, None], .161, 0)
        inverses = np.linalg.inv(transforms)
        origins = (inverses @ (7 * CAMERA - centers)[:, :, None])[:, :, 0]
        return raster(WIDTH * STORAGE_SCALE, HEIGHT * STORAGE_SCALE, round(floor_y * STORAGE_SCALE), PIXELS_PER_UNIT * STORAGE_SCALE,
                      VIEW, KEY, FILL, HALF, origins, inverses, inverses @ VIEW.T, colors, types,
                      joins, centers @ VIEW.T, bounds, curves, parts, self.root @ head, self.root @ head_axes,
                      self.root @ band, self.root @ band_axes, head_scale, expression, live_eyes)


def make_paw(scene, center, axes, pads=False, size=1., length=1., pad_material=PAD):
    def at(x, y, z):
        return center + axes @ (size * vec(x, y, z * length))

    scene.skin(center, size * np.array([.138, .065, .167 * length]), GOLD, .119, axes)
    for toe, width in ((-1, .053), (0, .052), (1, .047)):
        scene.skin(at(toe * .079, -.012, .146 - abs(toe) * .017), size * np.array([width, .047, .066 * length]),
                   GOLD, .014, axes)
    if pads:
        scene.ell(at(*PALM_PAD), size * np.array([.069, .017, .069]), pad_material, axes)
        for toe in (-1, 0, 1):
            scene.ell(at(toe * .066, -.071, .144 - abs(toe) * .015), size * np.array([.026, .015, .028]), pad_material, axes)


def ear_tip(side, fold, folded_ears, sniff_pose):
    return vec(side * ((.640 if side < 0 else .516) + .158 * fold + .050 * folded_ears),
               (-.297 - .028 * sniff_pose if side < 0 else -.312) + .133 * fold + .162 * folded_ears,
               .035 + .21 * fold)


def make_face(scene, center, axes, scale, swing, pant, lick, hanging_tongue, flick, folded_ears, turned, sniff_pose):
    def at(x, y, z):
        return center + axes @ (scale * vec(x, y, z))

    def skin(x, y, z, dims, material, join, turn=0.):
        scene.skin(at(x, y, z), scale * np.array(dims), material, scale * join, axes @ rx(turn), part=PART_HEAD)

    skin(0, .027, -.040, (.417, .374, .360), HEAD, .149)
    skin(0, .154, .191, (.249, .178, .181), HEAD, .142)
    for side in (-1, 1):
        skin(side * .144, -.057, .198, (.269, .221, .238), HEAD, .129)
    skin(0, -.082, .370, (.336, .173, .249), MUZZLE, .137, -.124)
    skin(0, -.176 - .074 * pant, .328, (.292, .105, .217), MUZZLE, .112, .09 * pant)
    scene.ell(at(0, .030, .602), scale * vec(.172, .102, .140), NOSE, axes @ rx(.237))
    if max(lick, hanging_tongue) > .025:
        root = at(0, -.290, .522)
        curl = at(-.010, -.270 + .120 * lick - .065 * hanging_tongue, .603 + .150 * lick)
        tip = at(-.013, -.258 + .560 * lick - .140 * hanging_tongue, .640 + .150 * lick)
        scale_width = .75 + .25 * max(lick, hanging_tongue)
        scene.limb(root, curl, scale * scale_width * (.140 + .048 * lick), scale * .065, TONGUE_PINK, 0., 1.52, TONGUE)
        scene.limb(curl, tip, scale * scale_width * (.158 + .060 * lick), scale * .060, TONGUE_PINK, 0., 1.33, TONGUE)
    elif pant > .54:
        extension = ease((pant - .54) / .44)
        scene.primitive(at(-.012, -.246 - .029 * extension, .575),
                        scale * vec(.095 + .058 * extension, .056 + .061 * extension, .058),
                        TONGUE_PINK, axes @ rx(-.21) @ rz(-.08), TONGUE)

    for side in (-1, 1):
        # One ear hangs closer to the cheek. The other falls diagonally away.
        fold = swing * (.88 + side * .13) + (flick if side < 0 else 0.)
        root = at(side * .357, .220, -.060)
        hinge = center + axes @ vec(side * (.430 - side * .014), .170, -.035 - .08 * fold)
        edge = center + axes @ vec(side * ((.602 if side < 0 else .494) + .128 * fold), -.074 - .008 * side + .075 * fold,
                                  -.012 + .18 * fold)
        tip = center + axes @ ear_tip(side, fold, folded_ears, sniff_pose)
        breadth = 1 + .20 * turned
        scene.limb(root, hinge, .092 * breadth, .062, EAR, .052, 1.66, EAR_SHAPE)
        scene.limb(hinge, edge, (.116 if side < 0 else .097) * breadth, .057, EAR, .055, 1.53, EAR_SHAPE)
        tip_width = .140 + .013 * sniff_pose if side < 0 else .106
        scene.limb(edge, tip, tip_width * breadth, .049, EAR, .052, 1.43, EAR_SHAPE)


def add_book(scene, center, scale, leaf):
    tilt = BOOK_TILT
    scene.box(center, (.041 * scale, .064 * scale, .277 * scale), SPINE, tilt)
    for side in (-1, 1):
        angle = .318 * side
        axes = tilt @ rz(angle)
        origin = center + axes @ vec(side * .247 * scale, 0, 0)
        scene.box(origin, scale * np.array([.257, .060, .277]), COVER, axes)
        scene.box(origin + axes @ vec(0, .077 * scale, 0), scale * np.array([.235, .023, .257]), PAPER, axes)
        scene.box(origin + axes @ vec(0, .004 * scale, .278 * scale), scale * np.array([.232, .007, .003]), BRASS, axes)
        for index in range(5):
            scene.box(origin + axes @ (scale * vec(-.012, .103, -.160 + index * .066)),
                      scale * np.array([.16 - .019 * (index % 3), .002, .007]), TYPE, axes)
    if .03 < leaf < .97:
        turning = tilt @ rz(mix(.30, pi - .30, leaf))
        scene.box(center + turning @ (scale * vec(.231, .023, 0)) + tilt @ vec(0, .092 * scale, 0),
                  scale * np.array([.227, .008, .252]), PAPER, turning)


def add_bone(scene, center, scale, angle):
    scene.ell(center, (.275 * scale, .061 * scale, .052 * scale), BONE, angle)
    for end in (-1, 1):
        for bump in (-1, 1):
            scene.ell(center + angle @ (scale * vec(end * .236, bump * .045, 0)),
                      (.082 * scale, .070 * scale, .066 * scale), BONE, angle)


def add_keyboard(scene, amount, frame):
    size = amount ** .55
    center = vec(-.008, .240, 1.01 + .225 * (1 - amount))
    axes = rx(.26) @ ry(.10)
    scene.box(center, size * np.array([.643, .055, .283]), KEY_CASE, axes)
    scene.box(center + axes @ (size * vec(0, .046, 0)), size * np.array([.61, .019, .254]), KEY_TOP, axes)
    for row in range(3):
        for col in range(8):
            x = -.493 + col * .141
            down = (frame in (1, 4) and col == 2 or frame == 2 and col == 5 or frame == 3 and col in (2, 5)) and row == 1
            lift = .064 if down else .087
            scene.box(center + axes @ (size * vec(x, lift, -.165 + .119 * row)),
                      size * np.array([.052, .018, .043]), TYPE if down else KEY_TOP, axes)
            if not down and (row + col) % 2 == 0:
                scene.box(center + axes @ (size * vec(x, lift + .019, -.165 + .119 * row)),
                          size * np.array([.014, .004, .009]), TYPE, axes)
    scene.box(center + axes @ (size * vec(-.035, .087, .190)),
              size * np.array([.23, .015, .035]), KEY_TOP, axes)


def gamepad_pose(amount, frame):
    size = amount ** .48
    roll = .11 if frame == 1 else -.11 if frame == 2 else 0.
    pitch = mix(-.47, -1.28, amount) + (.085 if frame == 3 else -.08 if frame == 4 else 0.)
    center = vec(-.012, mix(.337, .735, amount), mix(.972, 1.115, amount))
    return size, center, rx(pitch) @ rz(roll)


def add_gamepad(scene, pose, frame):
    size, center, axes = pose
    scene.ell(center, size * np.array([.505, .077, .238]), PAD_CASE, axes)
    for side in (-1, 1):
        grip = center + axes @ (size * vec(.319 * side, -.006, -.118))
        scene.ell(grip, size * np.array([.142, .072, .169]), PAD_CASE, axes @ ry(-.30 * side))
    back = center + axes @ (size * vec(0, -.071, -.018))
    scene.box(back, size * np.array([.235, .014, .118]), PAD_BACK, axes)
    cross = center + axes @ (size * vec(-.238, .083, .018))
    scene.box(cross, size * np.array([.112, .017, .032]), KEY_INK, axes)
    scene.box(cross, size * np.array([.033, .017, .106]), KEY_INK, axes)
    for x, z, color in ((.177, .064, PAD_GREEN), (.322, -.040, PAD_RED)):
        height = .072 if frame == 5 and color == PAD_RED else .096
        scene.ell(center + axes @ (size * vec(x, height, z)), size * np.array([.063, .025, .054]), color, axes)
    scene.box(center + axes @ (size * vec(0, .085, -.035)), size * np.array([.045, .011, .019]), KEY_INK, axes)


def add_short_key(scene, state, amount, time):
    size = amount ** .6
    if state in ("KeyEnter", "KeyBackspace"):
        shift = -.161 * ease((time - .44) / .32) if state == "KeyBackspace" else 0.
        center = vec(.145 + shift, .215 + .023 * (1 - amount), 1.13)
        axes = rx(.36) @ ry(.16)
        scene.box(center, size * np.array([.225, .063, .175]), KEY_CASE, axes)
        top = KEY_TOP if state == "KeyEnter" else KEY_BACK_TOP
        scene.box(center + axes @ (size * vec(0, .048, 0)), size * np.array([.210, .037, .157]), top, axes)
        scene.box(center + axes @ (size * vec(-.021, .088, .085)), size * np.array([.092, .005, .019]), KEY_INK, axes)
        scene.box(center + axes @ (size * vec(-.101, .088, .085)), size * np.array([.017, .005, .037]), KEY_INK, axes @ ry(.66))
        if state == "KeyEnter":
            scene.box(center + axes @ (size * vec(.064, .088, .039)), size * np.array([.019, .005, .054]), KEY_INK, axes)
    else:
        # Keep the paper clearly visible in front of the paw at 1×.
        center = vec(.105, .230 + .043 * (1 - amount), 1.07)
        axes = rx(.44) @ ry(-.17)
        scene.box(center, size * np.array([.224, .014, .171]), PAPER, axes)
        if state == "KeyCopy" and time >= .46:
            offset = size * vec(-.246, .038, .133) * ease((time - .40) / .22)
            second_axes = rx(.36) @ ry(.28)
            second = center + axes @ offset
            scene.box(second, size * np.array([.206, .012, .162]), KEY_TOP, second_axes)
            scene.box(second + second_axes @ (size * vec(0, .013, .067)),
                      size * np.array([.125, .005, .014]), TYPE, second_axes)
        for z in (-.061, .007, .075):
            scene.box(center + axes @ (size * vec(.018, .015, z)), size * np.array([.124, .003, .008]), TYPE, axes)


def pose_amount(state, name, time, full, hold, end=1., start=0.):
    return cue(time, start, full, hold, end) if state == name else 0.


def depth_paw(scene, point, state, perspective, cycle, phase, stride, floor_y):
    """Keep each support point in screen coordinates while the sprite scales."""
    world = scene.root @ point
    height = floor_y - DEPTH_GROUND
    fixed = np.array((PIXELS_PER_UNIT * world[0], height - PIXELS_PER_UNIT * (VIEW_Y @ world)))
    path = np.array((DEPTH_X * WIDTH, DEPTH_Y * HEIGHT))
    step = phase % 1
    anchor_cycle = cycle - step + STANCE / 2

    def anchor(at_cycle):
        scale = depth_scale_at(state, at_cycle)
        return fixed * scale + path * ((1 - scale) / DEPTH_SHRINK)

    grounded = anchor(anchor_cycle)
    swing, lift = paw_step(step, 1., .34 if state == "Arrive" else .23)
    if step >= STANCE:
        grounded = mix(grounded, anchor(anchor_cycle + 1), swing + .5)
    local = (grounded - (perspective.x * WIDTH, perspective.y * HEIGHT)) / perspective.scale
    z = ((height - local[1]) / PIXELS_PER_UNIT - VIEW_Y[1] * world[1]) / VIEW_Y[2]
    target = scene.root.T @ vec(local[0] / PIXELS_PER_UNIT, world[1] + lift, z)
    return mix(point, target, stride)


def stepped_paw(scene, start, target, yaw, phase, lift, floor_y, target_floor):
    """Move a single paw between two planted world positions while the torso turns."""
    before, after = ry(SIT_YAW) @ start, ry(yaw) @ target
    foot = mix(before, after, phase)
    ground = mix(GROUND, target_floor, phase)
    foot[1] += lift * sin(pi * phase) + (floor_y - ground) / (PIXELS_PER_UNIT * VIEW_Y[1])
    return scene.root.T @ foot


def soften_fur(rgba, coat_mask):
    """Blur coat colors with normalized coverage at silhouettes and face details."""
    coat = coat_mask != 0
    fur = rgba.copy()
    fur[~coat] = 0
    blurred = np.asarray(Image.fromarray(fur).filter(ImageFilter.GaussianBlur(.8 * STORAGE_SCALE)), dtype=np.float32)
    coverage = np.maximum(1., blurred[coat, 3, None])
    color = 255. * blurred[coat, :3] / coverage
    rgba[coat, :3] = np.clip(np.rint(mix(rgba[coat, :3], color, .72)), 0, 255).astype(np.uint8)


def compose(state, time, live_eyes=False):
    blink = cue(time, .06, .31, .55, .86) if state in ("Blink", "RestBlink") else 0.
    wink = pose_amount(state, "Wink", time, .30, .63, .91, .09)
    flick = pose_amount(state, "EarFlick", time, .28, .46, .91, .10)
    tilt = pose_amount(state, "Tilt", time, .23, .69)
    greet = pose_amount(state, "Paw", time, .20, .71)
    wag = pose_amount(state, "Wag", time, .22, .74)
    bow = pose_amount(state, "Wag", time, .28, .64, .93)
    bark = pose_amount(state, "Bark", time, .31, .48, .86, .12)
    lick_mouth = pose_amount(state, "Lick", time, .34, .65, .84, .22)
    lick = pose_amount(state, "Lick", time, .46, .57, .78, .30)
    hanging_tongue = pose_amount(state, "Lick", time, .28, .32, .40, .20) * (1 - lick)
    sniff = pose_amount(state, "Sniff", time, .27, .77, .95, .072)
    high_sniff = pose_amount(state, "HighSniff", time, .26, .76, .94, .073)
    printing = pose_amount(state, "PawPrints", time, .20, .74, .98, .05)
    scratch = cue(time, 0., .13, .32, .47) + cue(time, .51, .64, .83, 1.) if state == "Scratch" else 0.
    read = pose_amount(state, "Read", time, .20, .82, 1., .05)
    treating = state == "Treat"
    treat = pose_amount(state, "Treat", time, .28, .63, .94, .08)
    collect = pose_amount(state, "Treat", time, .22, .28, .48, 0.)
    put_back = pose_amount(state, "Treat", time, .85, .91, 1., .67)
    look = pose_amount(state, "Look", time, .218, .35, .55, .074)
    look_up = pose_amount(state, "Look", time, .635, .845, 1., .483)
    eye_lead = pose_amount(state, "Look", time, .126, .378, .55, .025)
    behind = pose_amount(state, "LookBehind", time, .28, .72, 1., .045)
    ear_lag = pose_amount(state, "Look", time, .307, .44, .62, .135) - look
    page_turn = pose_amount(state, "Read", time, .47, .572, .69, .40)
    key_pose = ease(time) if state == "KeysIn" else float(state == "KeysHold")
    pad_pose = ease(time) if state == "PadIn" else float(state == "PadHold")
    key_frame = round(time * 4) if state == "KeysHold" else 0
    pad_frame = round(time * 5) if state == "PadHold" else 0
    pad = gamepad_pose(pad_pose, pad_frame) if pad_pose else None
    short_key = cue(time, 0., .48, .72, 1.) if state in SHORT_KEYS else 0.
    phase = hold_phase(state, time * (STATES[state] - 1)) if state in HOLDS else 0.
    sniff_wave = (3 if state == "HighSniff" else 2) * phase
    read_wave = sin(phase)

    rest = ease(time) if state in ("LieDown", "Settle") else float(state in ("Rest", "RestBlink", "Drowse", "Sleep"))
    sleep = (ease((time - .39) / .61) if state == "Settle" else ease(time) if state == "Drowse" else float(state == "Sleep"))
    stand = ease(time) if state == "Stand" else float(state == "Walk")
    peeing = state == "Pee"
    checking = lift_leg = relief = 0.
    if peeing:
        checking = cue(time, .012, .075, .105, .174) - .86 * cue(time, .119, .177, .212, .298)
        lift_leg = cue(time, .272, .413, .694, .826)
        relief = cue(time, .704, .783, .862, .974)
    if state in ("Sniff", "HighSniff"):
        stand = cue(time, 0, .17, .85, 1)
    elif state == "Lick":
        stand = cue(time, 0., .26, .77, 1.)
    elif treating:
        stand = collect
    elif state == "Wag":
        stand = .86 * wag
    elif peeing:
        stand = cue(time, .107, .342, .788, .982)
    depart_turn = ease((time - .11) / (DEPART_TURN_END - .11)) if state == "Depart" else 0.
    approach = 1 - ease((time - .67) / .33) if state == "Arrive" else 0.
    arrive_heading = 1 - ease((time - .77) / .23) if state == "Arrive" else 0.
    if state == "Depart":
        stand = ease(time / .23)
    elif state == "Arrive":
        stand = approach
    perspective = depth_pose(state, time) if state in DEPTH_STATES else None
    cycle = depth_cycle(state, perspective.scale) if perspective else time if state == "Walk" else 0.
    gait = 2 * pi * cycle
    crossing_desktop = state in ("Walk", "Stand")
    walk_pose = stand if crossing_desktop else 0.
    stride = walk_pose
    if state == "Depart":
        stride = ease((time - DEPART_TURN_END) / .08)
    elif state == "Arrive":
        stride = 1 - ease((time - .63) / .17)
    floor_y = GROUND + (3 * stand if crossing_desktop else 0)
    stepping_up = state in STEP_UP_STATES
    rising = ease(time / DEPART_TURN_END) if state == "Depart" else stand
    raised_yaw = {"Stand": WALK_YAW, "Depart": DEPART_YAW, "Arrive": ARRIVE_YAW,
                  "Lick": -.12, "Pee": PEE_YAW}.get(state, SIT_YAW)
    lowering = state in ("LieDown", "Settle")

    # One shared skeleton keeps the low, planted sit continuous with the walks.
    side_on = stand if crossing_desktop or state == "Depart" else 0.
    yaw = mix(SIT_YAW, WALK_YAW, side_on) - .10 * rest + .10 * greet + .07 * scratch
    if state == "Lick":
        yaw = mix(yaw, -.12, stand)
    elif state == "Arrive":
        yaw = mix(yaw, ARRIVE_YAW, arrive_heading)
    elif peeing:
        yaw = mix(yaw, PEE_YAW, stand)
    yaw = mix(yaw, PRESS_YAW, printing)
    yaw = mix(yaw, DEPART_YAW, depart_turn)
    scene = Scene(yaw)
    # Keep the shorter crouch from the round-ten bone pickup local to Treat.
    hip_z, shoulder_z, rear_z, front_z = (-.38, .31, -.38, .45) if treating else (-.458, .356, -.450, .494)
    hip = mix(vec(-.017, .350, -.322), vec(0, .862, hip_z), stand)
    hip = mix(hip, vec(0, .239, -.33), rest)
    hip[1] -= .266 * (stand if state in DEPTH_STATES else walk_pose)
    shoulder = mix(vec(0, .868, .295), vec(0, .844, shoulder_z), stand)
    shoulder = mix(shoulder, vec(0, .468, .555), max(sniff, .86 * bow, .90 * collect))
    shoulder = mix(shoulder, vec(0, .269, .432), rest)
    if stride:
        hip[1] += (.050 if state == "Arrive" else .018) * cos(2 * gait) * stride
        shoulder[1] += (.050 if state == "Arrive" else .023) * cos(2 * gait + .9) * stride
    shoulder[1] += .028 * bark
    hip[1] += .06 * high_sniff
    shoulder[1] += .26 * high_sniff
    if peeing:
        hip += vec(-.060, -.037, -.023) * lift_leg
        shoulder += vec(-.038, .018, .006) * lift_leg
    shoulder_drop = 0.
    if state == "Depart":
        # Keep the torso's rise on screen consistent with the opposite heading on arrival.
        torso = shoulder - hip
        depart_rise = VIEW_Y @ (scene.root @ torso)
        arrive_rise = VIEW_Y @ (ry(ARRIVE_YAW) @ torso)
        shoulder_drop = .5 * stand * (depart_rise - arrive_rise) / VIEW_Y[1]
        hip[1] += shoulder_drop
        shoulder[1] -= shoulder_drop
    head = mix(vec(-.013, 1.523, .423), vec(-.005, 1.512, .432), stand)
    head = mix(head, vec(-.024, .606 + .037 * sin(sniff_wave), .731 + .035 * sin(sniff_wave - .60)), sniff)
    head = mix(head, vec(-.005, .817 + .043 * sin(sniff_wave), .660), high_sniff)
    head = mix(head, vec(-.037, .951, .754), .68 * bow)
    head = mix(head, mix(vec(-.020, .942, .702), vec(-.025, .421, .790), sleep), rest)
    head += vec(.037 * greet + .064 * scratch, -.048 * read - .030 * treat + .047 * look_up + .047 * bark - .046 * scratch,
                .029 * wag + .060 * treat + .040 * lick)
    head = mix(head, vec(.004, .563, .720), collect)
    head += vec(.05, .02, -.06) * put_back
    head[1] -= shoulder_drop
    head[2] += .072 * approach
    pitch = .027 + .045 * stand + .540 * sniff + .607 * high_sniff + .216 * read + .04 * treat
    pitch += .029 * page_turn + .030 * treat * sin(17 * pi * time) - .115 * greet - .228 * look_up
    pitch += .50 * collect + .30 * put_back
    pitch += .164 * sleep - .154 * bark - .103 * lick + .081 * printing + .034 * bow
    head_yaw = .297 + .190 * stand + .119 * sniff + .190 * rest + .144 * wag
    head_yaw += .160 * scratch + read * (-.198 + .027 * read_wave) - .56 * look + .108 * look_up + 1.15 * behind
    if state == "Lick":
        head_yaw = mix(head_yaw, -yaw, stand)
    elif state == "Arrive":
        head_yaw = mix(head_yaw, .018, arrive_heading)
    head_yaw = mix(head_yaw, -yaw, .84 * treat) - 1.9 * put_back
    head_yaw = mix(head_yaw, .06, depart_turn)
    roll = -.017 + .116 * greet - .263 * scratch + .194 * tilt - .084 * look_up - .106 * sleep
    if peeing:
        head_yaw += .40 * checking + .26 * lift_leg + .13 * relief
        pitch += .092 * lift_leg - .127 * relief
        roll += .067 * checking - .074 * relief
    pitch += .10 * key_pose + .054 * pad_pose + (.19 if state == "KeyEnter" else .062) * short_key
    roll += .13 * short_key * (state == "KeyBackspace") + .032 * (pad_frame == 1) - .032 * (pad_frame == 2)
    head_axes = ry(head_yaw) @ rx(pitch) @ rz(roll)
    head_scale = HEAD_SCALE * (1 - .078 * stand) * (1 - .182 * depart_turn)
    ears = .38 * greet * sin(12 * pi * time - .26) + .21 * wag * sin(10 * pi * time - .45)
    ears += .17 * sniff * sin(sniff_wave - .48) + .23 * scratch * sin(28 * pi * time) + .14 * stride * sin(2 * gait)
    ears += .39 * ear_lag + .20 * behind - .21 * sleep - .24 * depart_turn

    # A thin taper falls toward the paws in the sit and points upward in a bow.
    tail_start = hip + vec(0, -.050 + .104 * stand + .034 * rest, -.233)
    waggle = .342 * wag * sin(10 * pi * time) + .148 * scratch * sin(12 * pi * time)
    waggle += .090 * read * sin(4 * pi * time) + .115 * stride * sin(gait) - .640 * depart_turn
    tail_rise = .51 * stand - .10 * high_sniff + .106 * bow + .17 * sniff + .170 * depart_turn
    if peeing:
        waggle += (.050 * lift_leg + .34 * relief) * sin(19 * pi * time)
        tail_rise += .13 * lift_leg + .12 * relief
    tail_length = 1 - .55 * stand - .13 * sniff - .35 * rest
    lateral = 1 - .22 * stand - .19 * sniff
    tail = [tail_start, tail_start + vec(.065 * lateral + waggle * .14, -.113 + .24 * tail_rise + .027 * rest, -.183 * tail_length),
            tail_start + vec(.151 * lateral + waggle * .36, -.211 + .48 * tail_rise + .053 * rest, -.374 * tail_length),
            tail_start + vec(.237 * lateral + waggle * .63, -.282 + .72 * tail_rise + .087 * rest, -.559 * tail_length),
            tail_start + vec(.322 * lateral + waggle * .79, -.343 + tail_rise + .127 * rest, -.752 * tail_length)]
    for start, end, width, join in zip(tail, tail[1:], (.048, .035, .027, .019), (.043, .049, .046, .037)):
        scene.limb(start, end, width, width * .89, GOLD, join, 1.64)

    body_axes = along(hip, shoulder)
    seated = (1 - stand) * (1 - rest)
    scene.skin(mix(hip, shoulder, .49), (.262, np.linalg.norm(shoulder - hip) / 2 + .198, .271), GOLD, .151, body_axes)
    scene.skin(hip + vec(0, .007, -.064), (.226 * (1 - .19 * seated) * (1 - .20 * depart_turn), .214 - .043 * rest, .236), GOLD, .133)
    scene.skin(shoulder + vec(0, -.070 - .047 * stand, .061),
               (.232 + .014 * stand, .252 + .063 * stand - .065 * rest, .215 + .012 * stand), GOLD, .132, body_axes)
    scene.skin(shoulder + vec(0, -.124 - .032 * stand, .172 - .045 * rest),
               (.199 + .017 * stand, .159 + .019 * stand - .033 * rest, .115), GOLD, .116, body_axes)
    neck_top = head + head_axes @ (head_scale * vec(0, -.222, -.109))
    neck_base = shoulder + vec(0, .015, .026)
    neck_axes = along(neck_base, neck_top)
    scene.limb(neck_base, neck_top, .208, .206, GOLD, .173, 1.61, part=PART_NECK)
    band = mix(neck_base, neck_top, .435)
    tag = band + neck_axes @ vec(-.097, -.082, .263)
    scene.ell(tag + neck_axes @ vec(0, .061, -.013), (.023, .032, .016), BRASS, neck_axes)
    scene.ell(tag, (.065, .065, .024), TAG, neck_axes @ ry(-.13))

    volume = vec(-.24 * read, .184 + .76 * read + .033 * page_turn, .936 + .05 * read)
    grip = ease(read / .63)
    leg_radii = (.164 + .012 * walk_pose, .123 + .009 * walk_pose, .121 + .004 * walk_pose)
    contact = []
    print_spots = []
    for side in (-1, 1):
        phase, fore_phase = limb_phases(cycle, side)
        shift = lift = fore_shift = fore_lift = 0.
        if crossing_desktop:
            shift, lift = paw_step(phase, WALK_STRIDE, .165)
            fore_shift, fore_lift = paw_step(fore_phase, WALK_STRIDE, .165)
            # Offset the camera tilt so planted paws also hold their screen height.
            lift += .23 * cos(WALK_YAW) * shift
            fore_lift += .23 * cos(WALK_YAW) * fore_shift
        hip_width = (.151 if side < 0 else .116 - .022 * seated) * (1 - .30 * depart_turn)
        haunch = hip + vec(side * hip_width, .049, -.005)
        seated_rear = vec(-.466, .076, .265) if side < 0 else vec(.149, .085, -.158)
        stand_turn = 1. if state == "Depart" else 0.
        standing_rear = vec(side * (.198 - .031 * stand_turn), .093 + lift, rear_z + shift)
        resting_rear = vec(side * .230, .085, -.297)
        if stepping_up:
            phase_up = ease((rising - (.08 if side < 0 else .38)) / .42)
            rear = stepped_paw(scene, seated_rear, standing_rear, raised_yaw, phase_up, .15,
                               floor_y, GROUND + (3 if state == "Stand" else 0))
        elif lowering:
            phase_down = ease((rest - (.37 if side < 0 else .46)) / .44)
            rear = stepped_paw(scene, seated_rear, resting_rear, REST_YAW, phase_down, .13, floor_y, GROUND)
        else:
            rear = mix(mix(seated_rear, standing_rear, stand), resting_rear, rest)
        if perspective and stride:
            rear = depth_paw(scene, rear, state, perspective, cycle, phase, stride, floor_y)
        knee = haunch + vec(side * (.106 if side < 0 else .022), -.105, .151 if side < 0 else .104)
        far_scratch = scratch if side > 0 else 0.
        rear_size = mix(1.09, 1.04, stand)
        rear_length = mix(1.58 if side < 0 else 1.13, 1.07, max(stand, rest, .74 * far_scratch))
        rear_axes = ry(side * mix(.40, .089, max(stand, rest)) + .32 * far_scratch) @ rx(-1.06 * far_scratch)
        if far_scratch:
            ear = head + head_axes @ ear_tip(1, 1.01 * ears, 0., 0.)
            lift_tap = .5 + .5 * sin(22 * pi * time)
            toe = rear_axes @ (rear_size * vec(0, -.012, .201 * rear_length))
            touch = ear + vec(.019, -.125 * (1 - lift_tap), .022)
            rear = mix(rear, touch - toe, far_scratch)
            knee = mix(knee, vec(.422, .618, .203), far_scratch)
        seated_radii = (.164, .115, .108) if side < 0 else (.134 - .007 * seated, .100, .104)
        seated_root = haunch + (vec(0, .056, -.074) if side < 0 else vec(0, .029, -.097))
        standing_root = hip + vec(side * (.174 - .021 * depart_turn), .098, -.045)
        rear_start = mix(seated_root, standing_root, stand)
        raised_rear = lift_leg if side > 0 else 0.
        if raised_rear:
            rear = mix(rear, vec(.604, .638, -.574), raised_rear)
            rear_axes = rear_axes @ ry(.49 * raised_rear) @ rz(.74 * raised_rear) @ rx(-.39 * raised_rear)
        rear_end = rear + vec(0, .032, -.052)
        # A centered sweep forms a straight taper as the rear leg bears weight.
        knee = mix(knee, (rear_start + rear_end) / 2, stand)
        if raised_rear:
            knee = mix(knee, rear_start + vec(.234, -.124, -.137), raised_rear)
        rear_radii = tuple(mix(seated_radius, standing_radius, stand)
                           for seated_radius, standing_radius in zip(seated_radii, leg_radii))
        scene.swept_limb(rear_start, knee, rear_end, rear_radii, mix(.104, .106, stand))
        make_paw(scene, rear, rear_axes, size=rear_size, length=rear_length)
        contact.append(rear)

        upper = shoulder + vec(side * .149, -.039, .060 - .120 * walk_pose)
        seated_front = vec(side * .171, .090, .712 - .057 * side)
        standing_front = vec(side * (.179 - .015 * stand_turn), .092 + fore_lift, front_z + fore_shift)
        sniff_front = vec(side * .252, .090, .941 - .022 * side)
        resting_front = vec(side * .217, .078, 1.232 - side * .076)
        if state == "Sniff":
            standing_front = sniff_front
        if stepping_up:
            phase_up = ease((rising - (.52 if side < 0 else .30)) / .40)
            front = stepped_paw(scene, seated_front, standing_front, raised_yaw, phase_up, .12,
                                floor_y, GROUND + (3 if state == "Stand" else 0))
        elif lowering:
            phase_down = ease((rest - (.10 if side < 0 else .23)) / .46)
            front = stepped_paw(scene, seated_front, resting_front, REST_YAW, phase_down, .14, floor_y, GROUND)
        else:
            front = mix(mix(mix(seated_front, standing_front, stand), sniff_front, max(.77 * bow, .90 * collect)),
                        resting_front, rest)
        if perspective and stride:
            front = depth_paw(scene, front, state, perspective, cycle, fore_phase, stride, floor_y)
        if side < 0:
            hand = vec(BOOK_SCALE * (-.390 + .053 * page_turn) - .034, volume[1] + BOOK_SCALE * (-.160 + .198 * page_turn),
                       volume[2] + BOOK_SCALE * (-.060 + .026 * page_turn))
        else:
            hand = volume + BOOK_TILT @ rz(.318) @ (BOOK_SCALE * vec(.450, -.133, -.270))
        wrist = mix(front, hand, grip)
        raised_palm = vec(side * .34, .86, .73)
        pressed_palm = vec(side * .34, .82, .92)
        start, stamp = PAW_PRESSES[side]
        paw_lift = pose_amount(state, "PawPrints", time, .22, .53, .78, start)
        press = pose_amount(state, "PawPrints", time, stamp, stamp + .03, stamp + .11, stamp - .08)
        wrist = mix(mix(wrist, raised_palm, paw_lift), pressed_palm, press)
        palm_pitch = -1.05 * paw_lift - .30 * press
        palm_axes = ry(side * (.15 + .18 * grip)) @ rx(-.52 * grip + palm_pitch)
        if side == 1:
            wrist = mix(wrist, vec(.410 + .061 * sin(13 * pi * time), .732 + .048 * sin(12 * pi * time), .831), greet)
            palm_axes = ry(side * .125) @ rz(-.24 * greet) @ rx(-1.20 * greet - .24 * grip + palm_pitch)
        if key_pose:
            hit = key_frame == 3 or key_frame in ((1, 4) if side < 0 else (2,))
            reach = vec(.273 * side, .421 - .094 * hit, 1.009 + .062 * hit - .097 * (key_frame == 4 and side < 0))
            wrist = mix(wrist, reach, key_pose)
            palm_axes = ry(side * .109) @ rx(-(.30 + .29 * hit) * key_pose)
        if pad is not None:
            pad_size, pad_center, pad_axes = pad
            grip_point = vec(.433 * side, .016, -.104)
            if side < 0 and 1 <= pad_frame <= 4:
                dx = -.032 if pad_frame == 1 else .036 if pad_frame == 2 else 0.
                dz = .026 if pad_frame == 3 else -.030 if pad_frame == 4 else 0.
                grip_point = vec(-.337 + dx, .072, -.024 + dz)
            elif side > 0 and pad_frame == 5:
                grip_point = vec(.362, .075, -.019)
            reach = pad_center + pad_axes @ (pad_size * grip_point)
            wrist = mix(wrist, reach, pad_pose)
            palm_axes = pad_axes @ ry(-side * .64 * pad_pose) @ rx(.48 * (1 - pad_pose))
        if short_key and side > 0:
            press = cue(time, .17, .49, .70, .96)
            slide = .150 * ease((time - .44) / .33) if state == "KeyBackspace" else 0.
            reach = vec(.195 - slide, .405 - .108 * press, 1.012 + .042 * press)
            wrist = mix(wrist, reach, short_key)
            palm_axes = ry(-.19 * short_key) @ rx(-.41 * short_key)
        elbow = mix(upper + vec(side * .014, -.282, .050 if side < 0 else .081), (upper + wrist) / 2 + vec(side * .027, -.041, .012),
                    max(stand, rest, grip, greet, paw_lift, .75 * key_pose, pad_pose, .69 * short_key * (side > 0)))
        scene.swept_limb(upper, elbow, wrist + palm_axes @ vec(0, .028, -.040), leg_radii, .106)
        make_paw(scene, wrist, palm_axes, (side == 1 and greet > .60) or paw_lift > .35,
                 size=mix(1.15, 1.08, stand), pad_material=DARK_PAD if state == "PawPrints" else PAD)
        if state == "PawPrints" and time >= stamp:
            pressed_axes = ry(side * (.15 if side < 0 else .125)) @ rx(-1.35)
            print_spots.append(ry(PRESS_YAW) @ (pressed_palm + pressed_axes @ (1.15 * np.array(PALM_PAD))))
        contact.append(wrist)

    if read > .024:
        leaf = ease((time - .423) / .174)
        add_book(scene, volume, BOOK_SCALE * read ** .45, leaf)
    if key_pose > .01:
        add_keyboard(scene, key_pose, key_frame)
    if pad is not None and pad_pose > .01:
        add_gamepad(scene, pad, pad_frame)
    if short_key > .01:
        add_short_key(scene, state, short_key, time)
    if treating and 0 < time < 1:
        pick = ease((time - .16) / .20)
        release = ease((time - .86) / .07)
        presence = cue(time, 0., .08, .93, 1.)
        mouth = head + head_axes @ (head_scale * vec(0, -.235, .555))
        carried = pick * (1 - release)
        center = mix(mix(vec(0, .11, 1.10), mouth, pick), vec(-.42, .11, -.12), release)
        angle = ry(head_yaw * carried) @ rx(pitch * carried) @ rz(mix(.16, roll, carried))
        if presence > .004:
            add_bone(scene, center, 1.17 * presence ** .35, angle)

    blink = max(blink, .96 * scratch, .62 * collect, sleep, sniff * (.68 + .12 * sin(sniff_wave)), high_sniff * .64,
                read * (.368 + .042 * page_turn))
    if state == "Look":
        blink = max(blink, .87 * cue(time, .327, .417, .52, .72))
    gaze_x = NEUTRAL_GAZE[0] - .40 * eye_lead + .269 * behind + read * (-.473 + .038 * read_wave) - .099 * printing
    gaze_y = NEUTRAL_GAZE[1] + .563 * look_up - .385 * read - .518 * sniff - .500 * high_sniff - .05 * treat
    gaze_y += -.45 * collect + .09 * greet - .32 * printing
    gaze_y -= .25 * key_pose + .13 * pad_pose + .30 * short_key
    gaze_x += .11 * (pad_frame == 2) - .11 * (pad_frame == 1)
    pant = max(wag * (.26 + .74 * cue(time, .21, .38, .65, .87)), greet * .18, treat * .41, bark * .49, lick_mouth * .92)
    if peeing:
        gaze_x += .49 * checking + .25 * relief
        gaze_y += -.33 * lift_leg + .09 * relief
        blink = max(blink, .24 * lift_leg)
        wink = cue(time, .766, .813, .842, .908)
    expression = np.array([blink, gaze_x, gaze_y, .08 + .87 * max(wag, greet), pant, wink])
    make_face(scene, head, head_axes, head_scale, ears, pant, lick, hanging_tongue, .58 * flick * sin(5 * pi * time),
              max(sleep, .48 * sniff), depart_turn, max(sniff, high_sniff))

    rgba, eyes, coat_mask = scene.render(head, head_axes, head_scale, band, neck_axes, expression, live_eyes, floor_y)
    soften_fur(rgba, coat_mask)
    bias = (ORDERED / 4.4).repeat(STORAGE_SCALE, axis=0).repeat(STORAGE_SCALE, axis=1)
    steps = np.array([6, 6, 5])
    rgba[:, :, :3] = np.clip(steps * np.rint((rgba[:, :, :3] + bias[:, :, None]) / steps), 0, 255)
    rgba[rgba[:, :, 3] == 0] = 0
    image = Image.fromarray(rgba)

    yy, xx = np.ogrid[:HEIGHT * STORAGE_SCALE, :WIDTH * STORAGE_SCALE]
    ys, xs = yy / STORAGE_SCALE, xx / STORAGE_SCALE
    stripe = ((xs - WIDTH / 2 + (7 * stand + 4 * rest) / 2) / (20 + 5 * stand + 6 * rest)) ** 2
    shadow = np.exp(-(stripe + ((ys - floor_y - 1.2) / 3.7) ** 2) * 1.42) * 24
    for paw in contact:
        foot = scene.root @ vec(paw[0], 0, paw[2] + .043)
        x = WIDTH / 2 + PIXELS_PER_UNIT * foot[0]
        y = floor_y - PIXELS_PER_UNIT * (VIEW_Y @ foot)
        patch = ((xs - x) / 7.3) ** 2 + ((ys - y) / 1.8) ** 2
        shadow += 18 * np.exp(-patch) * max(0., 1 - 6 * (paw[1] - .10))
    floor = Image.new("RGBA", image.size, (39, 19, 8, 0))
    floor.putalpha(Image.fromarray(np.maximum(0, shadow - 5).astype(np.uint8)))
    if peeing:
        paint_pee(floor, scene.root @ (hip + vec(.126, -.307, -.145)), time, floor_y)
    floor.alpha_composite(image)
    if bark > .19:
        paint_bark(floor, scene.root @ (head + head_axes @ (head_scale * vec(0, -.236, .615))), time)
    if print_spots:
        paint_pawprints(floor, time, print_spots, floor_y)
    return floor, eyes


def paint_bark(image, muzzle, time):
    layer = Image.new("RGBA", image.size)
    draw = ImageDraw.Draw(layer)
    travel = ease((time - .30) / .58)
    u = WIDTH / 2 + PIXELS_PER_UNIT * muzzle[0]
    v = GROUND - PIXELS_PER_UNIT * (VIEW_Y @ muzzle)
    for x, y, radius in ((0, 0, 3.6), (2.6, -.8, 2.6), (-2.1, .5, 2.1)):
        cx = u - 5.4 - x - 8.7 * travel
        cy = v + y - 2.6 * travel
        size = radius * (1 + .25 * travel)
        bounds = ((cx - size) * STORAGE_SCALE, (cy - size) * STORAGE_SCALE,
                  (cx + size) * STORAGE_SCALE, (cy + size) * STORAGE_SCALE)
        draw.ellipse(bounds, fill=(255, 255, 255, round(245 * (1 - travel ** 2))))
    image.alpha_composite(layer)


def paint_pawprints(image, time, spots, floor_y):
    layer = Image.new("RGBA", image.size)
    draw = ImageDraw.Draw(layer)
    opacity = round(248 * (1 - ease((time - .83) / .17)))
    for spot in spots:
        x = WIDTH / 2 + PIXELS_PER_UNIT * spot[0]
        y = floor_y - PIXELS_PER_UNIT * (VIEW_Y @ spot)
        for dx, dy, r in [(0, 1.0, 2.6), (-2.9, -1.4, 1.2), (-.7, -2.7, 1.24), (1.5, -2.4, 1.2), (3.1, -1.0, .98)]:
            dx, dy, r = dx * 1.60, dy * 1.60, r * 1.60
            square = [part * STORAGE_SCALE for part in (x + dx - r, y + dy - r * .8, x + dx + r, y + dy + r * .8)]
            draw.ellipse(square, fill=(12, 14, 10, opacity), outline=(60, 190, 70, opacity), width=STORAGE_SCALE)
    image.alpha_composite(layer)


def paint_pee(image, origin, time, floor_y):
    start, stop, spacing, flight = .389, .654, .016, .088
    if time < start or time >= .988:
        return
    u = WIDTH / 2 + PIXELS_PER_UNIT * origin[0]
    v = floor_y - PIXELS_PER_UNIT * (VIEW_Y @ origin)
    landing_x, landing_y = 98., floor_y + 3.2
    layer = Image.new("RGBA", image.size)
    draw = ImageDraw.Draw(layer)

    def pixel(x, y):
        return round(x * STORAGE_SCALE), round(y * STORAGE_SCALE)

    growth = ease((time - start - flight) / .145)
    fade = 1 - ease((time - .895) / .093)
    if growth:
        radius_x, radius_y = 5.3 * growth, 1.65 * growth
        draw.ellipse((pixel(landing_x - radius_x, landing_y - radius_y),
                      pixel(landing_x + radius_x, landing_y + radius_y)),
                     fill=(171, 118, 33, round(166 * fade)))
        draw.line((pixel(landing_x - 2.8 * growth, landing_y - .35),
                   pixel(landing_x + 2.3 * growth, landing_y - .35)),
                  fill=(253, 217, 93, round(193 * fade)), width=STORAGE_SCALE)

    for index in range(int((stop - start) / spacing) + 1):
        age = (time - start - index * spacing) / flight
        if 0 <= age <= 1:
            x = mix(u, landing_x, age ** 1.14)
            y = mix(v, landing_y, .23 * age + .77 * age ** 1.48)
            draw.line((pixel(x - .56, y - .46), pixel(x + .50, y + .43)),
                      fill=(255, 215, 76, 226), width=2 * STORAGE_SCALE)
            draw.point(pixel(x - .43, y - .47), fill=(255, 245, 168, 254))

    sprout = ease((time - .702) / .102)
    if sprout:
        top = landing_y - 6.3 * sprout
        sway = sin(26 * pi * (time - .70)) * sprout * (1 - .65 * sprout)
        draw.line((pixel(landing_x, landing_y), pixel(landing_x + sway, top)),
                  fill=(53, 114, 51, round(247 * fade)), width=STORAGE_SCALE)
        for dx, dy in ((-3.5, -.8), (3.5, -1.9)):
            leaf = landing_x + sway + dx * sprout
            tip = top + dy * sprout
            draw.line((pixel(landing_x + sway, top + 1.6 * sprout), pixel(leaf, tip)),
                      fill=(60, 190, 70, round(250 * fade)), width=2 * STORAGE_SCALE)
    image.alpha_composite(layer)


@lru_cache(maxsize=1)
def retro_palette():
    # Fixed ramps keep animated surfaces on the same palette from frame to frame.
    fur = [(22, 13, 5), (77, 39, 6), (135, 69, 5), (178, 105, 6),
           (219, 147, 8), (246, 181, 12), (254, 203, 25), (255, 222, 71)]
    palette = [np.rint(np.linspace(a, b, {2: 6, 4: 7}.get(i, 5))[:-1]).astype(np.int16)
               for i, (a, b) in enumerate(zip(fur, fur[1:]))]
    extras = np.array([fur[-1], (255, 236, 124), (255, 246, 173), (40, 26, 15), (72, 49, 22), (104, 69, 29),
                       (131, 95, 49), (171, 125, 70), (197, 161, 101), (218, 186, 133), (232, 210, 162),
                       (7, 6, 4), (27, 25, 22), (61, 57, 47), (91, 85, 73), (130, 126, 111),
                       (167, 163, 148), (190, 186, 176), (213, 209, 198), (233, 229, 216), (251, 247, 236), (255, 255, 255),
                       (70, 17, 9), (104, 23, 12), (144, 27, 9), (187, 35, 9), (216, 43, 10), (247, 53, 15),
                       (124, 42, 43), (163, 65, 61), (198, 91, 83), (226, 113, 104), (247, 148, 130), (228, 124, 137),
                       (12, 14, 10), (10, 23, 12), (23, 61, 23), (32, 84, 33), (53, 114, 51), (92, 145, 87),
                       (60, 190, 70)], dtype=np.int16)
    palette = np.concatenate([*palette, extras])
    grid = (np.indices((32, 32, 32), dtype=np.int16).reshape(3, -1).T * 8 + 4).astype(np.float32)
    delta = grid[:, None, :] - palette[None, :, :]
    indices = np.argmin(np.sum(delta * delta * np.array([.94, 1.22, .91], dtype=np.float32), axis=2), axis=1)
    return palette[indices].reshape(32, 32, 32, 3).astype(np.uint8)


def retro_sprite(sprite):
    rgba = np.array(sprite.resize((WIDTH, HEIGHT), Image.Resampling.BOX))
    levels = np.clip(rgba[:, :, :3] + ORDERED[:, :, None] * .65, 0, 255).astype(np.uint8) >> 3
    rgba[:, :, :3] = retro_palette()[levels[:, :, 0], levels[:, :, 1], levels[:, :, 2]]
    alpha = rgba[:, :, 3]
    rgba[:, :, 3] = np.where(alpha >= 145, 255, np.rint(alpha * .81 / 12) * 12).astype(np.uint8)
    rgba[rgba[:, :, 3] == 0] = 0
    return Image.fromarray(rgba)


def eye_pixels(eyes, scale):
    if not eyes.size:
        return b""
    if scale == 1:
        tiles = eyes.reshape(HEIGHT, 2, WIDTH, 2, 4).transpose(0, 2, 1, 3, 4).reshape(HEIGHT, WIDTH, 4, 4)
        strength = tiles[:, :, :, 2]
        strongest = strength.argmax(axis=2)
        sides = np.take_along_axis(tiles[:, :, :, 3], strongest[:, :, None], axis=2)[:, :, 0]
        weight = strength * (tiles[:, :, :, 3] == sides[:, :, None])
        total = weight.sum(axis=2)
        uv = (tiles[:, :, :, :2] * weight[:, :, :, None].astype(np.int32)).sum(axis=2) / np.maximum(total[:, :, None], 1)
        eyes = np.dstack((np.rint(uv), np.rint(total / 4), sides)).astype(np.uint8)
    ys, xs = np.nonzero(eyes[:, :, 2] >= 12)
    return np.column_stack((xs.astype(np.uint8), ys.astype(np.uint8), eyes[ys, xs])).tobytes()


def eye_anchor(eyes):
    centers = []
    for side in (0, 1):
        y, x = np.nonzero((eyes[:, :, 2] >= 128) & (eyes[:, :, 3] == side))
        centers.append(np.array([x.mean() + .5, y.mean() + .5]) / STORAGE_SCALE)
    return np.mean(centers, axis=0)


def alpha_bottom(sprite):
    rows = np.flatnonzero(np.any(np.asarray(sprite.getchannel("A")) >= 160, axis=1))
    return int(rows[-1]) + 1


def pack_frames(frames):
    bounds = []
    for smooth, _, _ in frames:
        left, top, right, bottom = smooth.getbbox()
        bounds.append((max(0, left // 2 - 1), max(0, top // 2 - 1),
                       min(WIDTH, (right + 1) // 2 + 1), min(HEIGHT, (bottom + 1) // 2 + 1)))
    width, padding = 768, 2
    positions = [None] * len(bounds)
    x, y, row_height = padding, padding, 0
    for index in sorted(range(len(bounds)), key=lambda i: bounds[i][1] - bounds[i][3]):
        left, top, right, bottom = bounds[index]
        w, h = right - left, bottom - top
        if x + w + padding > width:
            x, y, row_height = padding, y + row_height + padding, 0
        positions[index] = (x, y, w, h, left, top)
        x += w + padding
        row_height = max(row_height, h)
    height = y + row_height + padding
    for scale, name in ((1, "rover_retro.png"), (STORAGE_SCALE, "rover.png")):
        atlas = Image.new("RGBA", (width * scale, height * scale))
        for (smooth, retro, _), rect, (x, y, _, _, _, _) in zip(frames, bounds, positions):
            sprite = retro if scale == 1 else smooth
            atlas.paste(sprite.crop(tuple(value * scale for value in rect)), (x * scale, y * scale))
        atlas.save(ASSETS / name, optimize=True)
    return positions


def write_icon(image, path):
    head = image.crop((0, 0, WIDTH * STORAGE_SCALE, 56 * STORAGE_SCALE))
    head = head.crop(head.getbbox())
    icon = Image.new("RGBA", (64, 64))
    head.thumbnail((63, 59), Image.Resampling.LANCZOS)
    icon.alpha_composite(head, ((64 - head.width) // 2, (64 - head.height) // 2))
    icon.save(path, sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64)])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--samples", type=Path, help="Render a contact sheet of selected poses.")
    args = parser.parse_args()
    warmup, _ = compose("Idle", 0.)
    if args.samples:
        selection = [("Idle", 0.), ("Wink", .45), ("Blink", .45), ("Look", .71), ("Wag", .48),
                     ("Sniff", .45), ("HighSniff", .48), ("Read", .53), ("Lick", .48), ("Scratch", .45),
                     ("Walk", .26), ("Rest", 1.), ("Sleep", 1.), ("Depart", .72), ("PawPrints", .58)]
        sheet = Image.new("RGB", (5 * WIDTH * STORAGE_SCALE, 3 * (HEIGHT * STORAGE_SCALE + 20)), (54, 125, 151))
        for index, (state, time) in enumerate(selection):
            sprite, _ = compose(state, time)
            x, y = index % 5 * sprite.width, index // 5 * (sprite.height + 20)
            sheet.paste(sprite, (x, y), sprite)
            ImageDraw.Draw(sheet).text((x + 16, y + sprite.height), f"{state} {time:.2f}", fill="white")
        sheet.save(args.samples)
        return

    ASSETS.mkdir(parents=True, exist_ok=True)
    manifest = []
    schedule = []
    for state, count in STATES.items():
        delay = WALK_DELAY if state == "Walk" else BLINK_DELAY if state in ("Blink", "RestBlink") else FRAME_MS
        row = (state, len(schedule), count, delay, *HOLDS.get(state, ()))
        manifest.append(",".join(map(str, row)))
        divisor = count if state in LOOPS else max(1, count - 1)
        schedule.extend((state, index / divisor) for index in range(count))
    def render_entry(entry):
        state, time = entry
        smooth, eyes = compose(state, time, state in LIVE_EYES)
        return smooth, retro_sprite(smooth), eyes

    retro_palette()
    with ThreadPoolExecutor(max_workers=min(8, os.cpu_count() or 1)) as pool:
        frames = list(pool.map(render_entry, schedule))
    planted = alpha_bottom(warmup) / STORAGE_SCALE
    ex, ey = eye_anchor(frames[0][2])
    gaze_x, gaze_y = NEUTRAL_GAZE
    manifest.insert(0, f"{WIDTH},{HEIGHT},{planted:g},{ex:.3f},{ey:.3f},{gaze_x:g},{gaze_y:g},{WALK_TRAVEL},{DEPTH_GROUND}")
    for position, (smooth, retro, _), (state, time) in zip(pack_frames(frames), frames, schedule):
        fields = (*position, alpha_bottom(retro), alpha_bottom(smooth))
        if state in DEPTH_STATES:
            scale, x, y, opacity = depth_pose(state, time)
            fields += (round(scale * 10000), round(x * 10000), round(y * 10000), round(opacity * 255))
        manifest.append("@frame," + ",".join(map(str, fields)))
    with (ASSETS / "rover.eyes").open("wb") as eye_file:
        for scale in (1, STORAGE_SCALE):
            for _, _, mask in frames:
                encoded = eye_pixels(mask, scale)
                eye_file.write(struct.pack("<H", len(encoded) // 6))
                eye_file.write(encoded)
    (ASSETS / "rover.csv").write_text("\n".join(manifest) + "\n", encoding="ascii")
    write_icon(warmup, ASSETS / "rover.ico")
    print(f"Rendered {len(schedule)} frames across {len(STATES)} clips.")


if __name__ == "__main__":
    main()

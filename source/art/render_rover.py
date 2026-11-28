"""Render the original Rover-inspired dog and its motion library to a bitmap atlas."""

from concurrent.futures import ThreadPoolExecutor
from functools import lru_cache
from math import cos, pi, sin
from pathlib import Path
import argparse
import os
import struct

import numpy as np
from PIL import Image, ImageDraw

from gaze import NEUTRAL_GAZE
from motion_design import (PIXELS_PER_UNIT, READ_CLOSE, READ_FRAMES, READ_OPEN, READ_TURN, WALK_DELAY, WALK_FRAMES,
                           WALK_STRIDE, WALK_TRAVEL, WALK_YAW, limb_phases, paw_step)
from render_surfaces import BOX, CURVE, EAR_SHAPE, ELLIPSOID, FUR, TONGUE, PART_PLAIN, PART_HEAD, PART_NECK, raster


WIDTH, HEIGHT, GROUND = 112, 96, 83
STORAGE_SCALE = 2
HEAD_SCALE = .94
FRAME_MS = 100
ASSETS = Path(__file__).resolve().parent.parent / "assets"
STATES = {
    "Idle": 1, "Blink": 7, "Wink": 7, "EarFlick": 8, "Tilt": 10, "TailIdle": 12,
    "Look": 23, "LookBehind": 18, "Paw": 18, "Wag": 20, "Bark": 11, "Lick": 24,
    "Sniff": 30, "HighSniff": 29, "PawPrints": 21, "Scratch": 24, "Read": READ_FRAMES, "Treat": 22,
    "Stand": 9, "Walk": WALK_FRAMES, "LieDown": 14, "Rest": 1, "RestBlink": 7,
    "Settle": 15, "Drowse": 9, "Sleep": 1, "Depart": 30, "Arrive": 26,
}
LOOPS = {"Walk"}
LIVE_EYES = {"Idle", "Blink", "Wink", "EarFlick", "Tilt", "TailIdle", "Rest", "RestBlink"}
BAYER = np.array([[0, 8, 2, 10], [12, 4, 14, 6], [3, 11, 1, 9], [15, 7, 13, 5]])
ORDERED = np.tile(BAYER - 7.5, (HEIGHT // 4, WIDTH // 4))

GOLD = (235, 165, 11, .16, 15)
HEAD = (236, 166, 12, .17, 17)
EAR = (245, 181, 16, .081, 20)
MUZZLE = (249, 198, 45, .105, 17)
NOSE = (9, 7, 5, .61, 42)
TONGUE_PINK = (241, 139, 148, .105, 26)
PAD = (177, 103, 49, .06, 30)
TAG = (245, 239, 224, .17, 28)
BRASS = (239, 178, 65, .50, 25)
COVER = (178, 48, 27, .17, 26)
SPINE = (103, 36, 27, .26, 26)
PAPER = (249, 228, 184, .10, 36)
TYPE = (165, 135, 101, .02, 24)
BONE = (254, 235, 184, .18, 24)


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


def ease(value):
    value = min(max(value, 0), 1)
    return value * value * (3 - 2 * value)


def cue(time, start, full, hold, end):
    return ease((time - start) / (full - start)) * (1 - ease((time - hold) / (end - hold)))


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


def make_paw(scene, center, axes, pads=False, size=1., length=1.):
    def at(x, y, z):
        return center + axes @ (size * vec(x, y, z * length))

    scene.skin(center, size * np.array([.138, .065, .167 * length]), GOLD, .107, axes)
    for toe, width in ((-1, .053), (0, .052), (1, .047)):
        scene.skin(at(toe * .079, -.012, .146 - abs(toe) * .017), size * np.array([width, .047, .066 * length]),
                   GOLD, .014, axes)
    if pads:
        scene.ell(at(0, -.096, -.005), size * np.array([.069, .017, .069]), PAD, axes)
        for toe in (-1, 0, 1):
            scene.ell(at(toe * .066, -.071, .144 - abs(toe) * .015), size * np.array([.026, .015, .028]), PAD, axes)


def make_face(scene, center, axes, scale, swing, pant, lick, flick, folded_ears, turned):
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
    scene.ell(at(0, .056, .603), scale * vec(.161, .116, .140), NOSE, axes @ rx(.237))
    if lick > .025 or pant > .67:
        peek = ease((pant - .67) / .28) * (1 - lick)
        root = at(0, -.284, .529)
        tip = at(-.023, -.296 + .456 * lick - .033 * peek, .591 + .211 * lick + .057 * peek)
        scene.limb(root, tip, scale * (.083 + .020 * lick), scale * .037,
                   TONGUE_PINK, 0., 1.16, TONGUE)

    for side in (-1, 1):
        # One ear hangs closer to the cheek. The other falls diagonally away.
        fold = swing * (.88 + side * .13) + (flick if side < 0 else 0.)
        root = at(side * .357, .220, -.060)
        hinge = at(side * (.438 - side * .016), .173, -.035 - .08 * fold)
        edge = at(side * ((.594 if side < 0 else .532) + .128 * fold + .038 * turned),
                  -.069 - .012 * side + .075 * fold, -.012 + .18 * fold)
        tip = at(side * ((.670 if side < 0 else .564) + .158 * fold + .050 * folded_ears + .065 * turned),
                 (-.260 if side < 0 else -.352) + .133 * fold + .162 * folded_ears, .035 + .21 * fold - .055 * turned)
        breadth = scale * (1 + .11 * turned)
        scene.limb(root, hinge, .091 * breadth, .062 * scale, EAR, .052 * scale, 1.66, EAR_SHAPE)
        scene.limb(hinge, edge, (.097 if side < 0 else .126) * breadth, .058 * scale, EAR, .055 * scale, 1.53, EAR_SHAPE)
        scene.limb(edge, tip, (.104 if side < 0 else .143) * breadth, (.049 if side < 0 else .067) * scale,
                   EAR, .052 * scale, 1.43 if side < 0 else 1.57, EAR_SHAPE)


BOOK_AXES = ry(.28) @ rx(.45) @ rz(.065)


def book_wing(center, scale, side, fold):
    axes = BOOK_AXES @ rz(side * mix(-.22, 1.48, fold))
    return center + axes @ vec(side * .247 * scale, 0, 0), axes


def add_book(scene, center, scale, leaf, fold):
    scene.box(center, (.041 * scale, .064 * scale, .277 * scale), SPINE, BOOK_AXES)
    for side in (-1, 1):
        origin, axes = book_wing(center, scale, side, fold)
        scene.box(origin, scale * np.array([.257, .060, .277]), COVER, axes)
        scene.box(origin + axes @ vec(0, .077 * scale, 0), scale * np.array([.235, .023, .257]), PAPER, axes)
        scene.box(origin + axes @ vec(0, .004 * scale, .278 * scale), scale * np.array([.232, .007, .003]), BRASS, axes)
        for index in range(5):
            scene.box(origin + axes @ (scale * vec(-.012, .103, -.160 + index * .066)),
                      scale * np.array([.16 - .019 * (index % 3), .002, .007]), TYPE, axes)
    if .03 < leaf < .97:
        turning = BOOK_AXES @ rz(mix(.018, pi - .018, leaf))
        scene.box(center + turning @ (scale * vec(.231, .023, 0)) + BOOK_AXES @ vec(0, .105 * scale, 0),
                  scale * np.array([.227, .008, .252]), PAPER, turning)


def add_bone(scene, center, scale):
    angle = rz(.16)
    scene.ell(center, (.275 * scale, .061 * scale, .052 * scale), BONE, angle)
    for end in (-1, 1):
        for bump in (-1, 1):
            scene.ell(center + angle @ (scale * vec(end * .236, bump * .045, 0)),
                      (.082 * scale, .070 * scale, .066 * scale), BONE, angle)


def pose_amount(state, name, time, full, hold, end=1., start=0.):
    return cue(time, start, full, hold, end) if state == name else 0.


def compose(state, time, live_eyes=False, landmarks=None, show_tail=True):
    blink = pose_amount(state, "Blink", time, .358, .51, .84, .14)
    wink = pose_amount(state, "Wink", time, .30, .63, .91, .09)
    flick = pose_amount(state, "EarFlick", time, .28, .46, .91, .10)
    tilt = pose_amount(state, "Tilt", time, .23, .69)
    greet = pose_amount(state, "Paw", time, .20, .71)
    wag = pose_amount(state, "Wag", time, .22, .74)
    bow = pose_amount(state, "Wag", time, .28, .64, .93)
    bark = pose_amount(state, "Bark", time, .31, .48, .86, .12)
    lick = pose_amount(state, "Lick", time, .51, .59, .77, .32)
    lick_open = pose_amount(state, "Lick", time, .37, .70, .86, .20)
    sniff = pose_amount(state, "Sniff", time, .27, .77, .95, .072)
    high_sniff = pose_amount(state, "HighSniff", time, .26, .74, .94, .073)
    tracks = pose_amount(state, "PawPrints", time, .26, .63, .94, .08)
    scratch = pose_amount(state, "Scratch", time, .22, .76)
    read = pose_amount(state, "Read", time, READ_OPEN / (READ_FRAMES - 1), READ_CLOSE / (READ_FRAMES - 1), 1., .016)
    treat = pose_amount(state, "Treat", time, .28, .63, .94, .08)
    look = pose_amount(state, "Look", time, .218, .35, .55, .074)
    look_up = pose_amount(state, "Look", time, .635, .845, 1., .483)
    eye_lead = pose_amount(state, "Look", time, .126, .378, .55, .025)
    behind = pose_amount(state, "LookBehind", time, .28, .72, 1., .045)
    ear_lag = pose_amount(state, "Look", time, .307, .44, .62, .135) - look
    leaf = ease((time * (READ_FRAMES - 1) - READ_TURN) / (READ_CLOSE - READ_TURN)) if state == "Read" else 0.
    page_turn = 4 * leaf * (1 - leaf)
    tail_idle = pose_amount(state, "TailIdle", time, .37, .57, .89, .16)

    rest = ease(time) if state in ("LieDown", "Settle") else float(state in ("Rest", "RestBlink", "Drowse", "Sleep"))
    sleep = (ease((time - .39) / .61) if state == "Settle" else ease(time) if state == "Drowse" else float(state == "Sleep"))
    stand = ease(time) if state == "Stand" else float(state == "Walk")
    if state in ("Sniff", "HighSniff"):
        stand = cue(time, 0, .17, .85, 1)
    elif state == "Wag":
        stand = .86 * wag
    elif state == "Lick":
        stand = cue(time, 0., .26, .77, 1.)
    depart_turn = ease((time - .14) / .26) if state == "Depart" else 0.
    walk_out = max(0., (time - .27) / .73) if state == "Depart" else 0.
    approach = 1 - ease((time - .63) / .37) if state == "Arrive" else 0.
    cycle = time if state == "Walk" else 3.7 * walk_out
    if state == "Depart":
        stand = ease(time / .23)
    elif state == "Arrive":
        cycle = 4.2 * min(time, .77)
        stand = approach
    gait = 2 * pi * cycle
    stepping = state in ("Walk", "Stand", "Depart", "Arrive")
    stride = stand if stepping else 0.
    if state == "Depart":
        stride *= ease(walk_out / .17)

    # One shared skeleton keeps the low, planted sit continuous with the walks.
    yaw = mix(-.55, WALK_YAW, stand) - .39 * rest + .10 * greet + .07 * scratch
    yaw += .38 * bow + .40 * lick_open + .91 * approach
    yaw = mix(yaw, -2.71, depart_turn)
    scene = Scene(yaw)
    seated = (1 - stand) * (1 - rest)
    hip = mix(vec(.020, .316, -.302), vec(0, .862, -.458), stand)
    hip = mix(hip, vec(0, .239, -.424), rest)
    hip[1] += .067 * sniff - .039 * depart_turn + .033 * approach
    shoulder = mix(vec(0, .868, .295), vec(0, .844, .356), stand)
    shoulder = mix(shoulder, vec(0, .422, .543), sniff)
    shoulder = mix(shoulder, vec(0, .495, .578), .90 * bow)
    shoulder[2] -= .075 * depart_turn
    shoulder = mix(shoulder, vec(0, .269, .432), rest)
    if stepping:
        hip[1] += .018 * cos(2 * gait) * stride
        shoulder[1] += .023 * cos(2 * gait + .9) * stride
    shoulder[1] += .028 * bark
    head = mix(vec(-.013, 1.523, .423), vec(-.005, 1.512, .432), stand)
    snuffle = (.5 - .5 * cos(18 * pi * time)) ** 2
    head = mix(head, vec(-.024, .508 - .025 * snuffle, .780 + .032 * snuffle), sniff)
    head = mix(head, vec(-.005, .917 - .038 * snuffle, .633 + .035 * snuffle), high_sniff)
    head = mix(head, vec(-.037, .951, .754), .68 * bow)
    head = mix(head, mix(vec(-.020, .942, .702), vec(-.025, .421, .790), sleep), rest)
    head += vec(.037 * greet + .046 * scratch, -.048 * read - .190 * treat + .047 * look_up + .047 * bark,
                .029 * wag + .060 * treat + .040 * lick)
    pitch = .027 + .045 * stand + .532 * sniff + .522 * high_sniff + .228 * read + .31 * treat
    pitch += .029 * page_turn + .107 * treat * sin(17 * pi * time) - .115 * greet - .228 * look_up
    pitch += .164 * sleep - .154 * bark - .103 * lick + .081 * tracks + .034 * bow
    head_yaw = .297 + .190 * stand + .119 * sniff + .190 * rest + .144 * wag
    head_yaw += .085 * scratch - .241 * read + .036 * page_turn - .56 * look + .108 * look_up + 1.15 * behind
    head_yaw = mix(head_yaw, -yaw + .025, max(approach, lick_open, .72 * bow))
    head_yaw = mix(head_yaw, .06, depart_turn)
    roll = -.017 + .116 * greet - .202 * scratch + .194 * tilt - .084 * look_up - .106 * sleep
    head_axes = ry(head_yaw) @ rx(pitch) @ rz(roll)
    head_scale = HEAD_SCALE * (1 - .078 * stand) * (1 - .146 * depart_turn)

    # A thin taper falls toward the paws in the sit and points upward in a bow.
    tail_start = hip + vec(0, -.035 + .089 * stand + .019 * rest, -.229)
    waggle = .455 * wag * sin(10 * pi * time) + .148 * scratch * sin(12 * pi * time)
    waggle += .115 * stride * sin(gait) - .562 * depart_turn
    tail_rise = .51 * stand + .18 * high_sniff + .284 * bow + .170 * depart_turn + .071 * seated
    tail_length = .70 + .13 * stand + .26 * rest - .13 * bow
    lateral = 1 - .40 * seated - .20 * bow
    tail = [tail_start, tail_start + vec(.065 * lateral + waggle * .14, -.113 + .24 * tail_rise + .027 * rest, -.183 * tail_length),
            tail_start + vec(.151 * lateral + waggle * .36, -.211 + .48 * tail_rise + .053 * rest, -.374 * tail_length),
            tail_start + vec(.237 * lateral + waggle * .68 - .032 * tail_idle,
                             -.282 + .72 * tail_rise + .087 * rest + .023 * tail_idle, -.559 * tail_length),
            tail_start + vec(.322 * lateral + waggle * .97 - .089 * tail_idle,
                             -.343 + tail_rise + .127 * rest + .044 * tail_idle, -.752 * tail_length + .069 * tail_idle)]
    if show_tail:
        for start, end, width, join in zip(tail, tail[1:], (.048, .035, .027, .019), (.043, .049, .046, .037)):
            scene.limb(start, end, width, width * .89, GOLD, join, 1.64)

    body_axes = along(hip, shoulder)
    scene.skin(mix(hip, shoulder, .49), (.262, np.linalg.norm(shoulder - hip) / 2 + .198, .271), GOLD, .106, body_axes)
    scene.skin(hip + vec(0, .007, -.064), (.226 * (1 + .12 * seated) * (1 - .20 * depart_turn),
               .214 + .025 * seated - .043 * rest, .236 + .022 * seated), GOLD, .096)
    scene.skin(shoulder + vec(0, -.070 - .047 * stand, .061),
               (.232 + .014 * stand, .252 + .063 * stand - .065 * rest, .215 + .012 * stand), GOLD, .104, body_axes)
    scene.skin(shoulder + vec(0, -.124 - .032 * stand, .172 - .045 * rest),
               (.199 + .017 * stand, .159 + .019 * stand - .033 * rest, .115), GOLD, .087, body_axes)
    neck_top = head + head_axes @ (head_scale * vec(0, -.222, -.109))
    neck_base = shoulder + vec(0, .015, .026)
    neck_axes = along(neck_base, neck_top)
    scene.limb(neck_base, neck_top, .208, .206, GOLD, .141, 1.61, part=PART_NECK)
    band = mix(neck_base, neck_top, .435)
    tag = band + neck_axes @ vec(-.097, -.082, .263)
    scene.ell(tag + neck_axes @ vec(0, .061, -.013), (.023, .032, .016), BRASS, neck_axes)
    scene.ell(tag, (.065, .065, .024), TAG, neck_axes @ ry(-.13))

    volume = vec(-.066 * read, .164 + .581 * read, .904 + .143 * read)
    book_scale = 1.05 * read ** .45
    book_fold = 1 - ease((read - .31) / .66)
    grip = ease(read / .63)
    contact = []
    palms = []
    for side in (-1, 1):
        phase, fore_phase = limb_phases(cycle, side)
        depth_stride = mix(WALK_STRIDE, .72, max(depart_turn, approach))
        height = mix(.18, .29, max(depart_turn, approach))
        shift, lift = paw_step(phase, depth_stride * stride, height * stride)
        fore_shift, fore_lift = paw_step(fore_phase, depth_stride * stride, height * stride)
        if state in ("Walk", "Stand"):
            # Keep the planted paw at the same screen height under the tilted camera.
            lift += .23 * cos(yaw) * shift
            fore_lift += .23 * cos(yaw) * fore_shift
        hip_width = (.151 if side < 0 else .116 - .022 * seated) * (1 - .30 * depart_turn)
        haunch = hip + vec(side * hip_width, .049, -.005)
        seated_rear = vec(-.458, .083, .278) if side < 0 else vec(.313, .063, .145)
        rear = mix(seated_rear, vec(side * (.211 - .013 * depart_turn), .093 + lift, -.450 + shift), stand)
        rear = mix(rear, vec(side * .230, .085, -.297), rest)
        knee = mix(haunch + vec(side * (.106 if side < 0 else .022), -.105, .151 if side < 0 else .104),
                   haunch + vec(side * .051, -.307, .145), stand)
        if side == 1:
            rear = mix(rear, vec(.571, 1.157 + .135 * sin(22 * pi * time), .419), scratch)
            knee = mix(knee, vec(.446, .497, .204), scratch)
        rear_radii = (.164, .115, .108) if side < 0 else (.134 - .007 * seated, .100, .104)
        rear_start = haunch + (vec(0, .056, -.074) if side < 0 else vec(0, .029, -.097)) + vec(0, 0, .068 * depart_turn)
        scene.swept_limb(rear_start, knee, rear + vec(0, .032, -.052), rear_radii, .074)
        rear_length = mix(1.50 if side < 0 else 1.30, 1.07, max(stand, rest, .74 * scratch))
        rear_axes = ry(side * mix(.40, .089, max(stand, rest))) @ rx(-.70 * scratch if side == 1 else 0.)
        make_paw(scene, rear, rear_axes, size=mix(1.09, 1.04, stand), length=rear_length)
        contact.append(rear)

        upper = shoulder + vec(side * .149, -.039, .060)
        seated_front = vec(-.227, .092, .786) if side < 0 else vec(.154, .075, .785)
        front = mix(seated_front, vec(side * .195, .092 + fore_lift, .494 + fore_shift), stand)
        front = mix(front, vec(side * .274, .090, .899 - .036 * side), sniff)
        front = mix(front, vec(side * .339, .089, .946 + .072 * side), bow)
        front = mix(front, vec(side * .217, .078, 1.232 - side * .076), rest)
        if side > 0:
            pivot = pose_amount(state, "Depart", time, .26, .31, .45, .15)
            front += vec(.047 * pivot, .163 * pivot, .119 * pivot)
        flip = (side > 0) * page_turn
        cover, cover_axes = book_wing(volume, book_scale, side, book_fold)
        hand = cover + cover_axes @ (book_scale * vec(side * (.162 - .172 * flip), -.145 + .235 * flip, .170))
        if side < 0:
            hand = mix(hand, volume + BOOK_AXES @ (book_scale * vec(-.12, -.13, .14)), .48 * book_fold)
        wrist = mix(front, hand, grip)
        wrist = mix(wrist, vec(side * .355, .547 + .068 * sin(10 * pi * time + side), .803), tracks)
        turn_palm = side * (.15 + .28 * seated * (side < 0) - .39 * grip)
        turn_palm += side * (.23 * sniff + .28 * bow)
        palm_axes = ry(turn_palm) @ rx(.27 * grip - .97 * tracks - .10 * flip)
        if side == 1:
            wrist = mix(wrist, vec(.410 + .061 * sin(13 * pi * time), .732 + .048 * sin(12 * pi * time), .831), greet)
            palm_axes = palm_axes @ rz(-.24 * greet) @ rx(-1.20 * greet)
        elbow = mix(upper + vec(side * .070, -.265, .080 if side < 0 else .148), (upper + wrist) / 2 + vec(side * .027, -.041, .012),
                    max(stand, rest, grip, greet, tracks))
        elbow = mix(elbow, upper + vec(side * .088, -.197, -.081), sniff)
        elbow = mix(elbow, upper + vec(side * .112, -.212, .071), bow)
        scene.swept_limb(upper, elbow, wrist + palm_axes @ vec(0, .028, -.040), (.164, .116, .115), .064)
        palm_size = mix(1.15, 1.08, stand)
        make_paw(scene, wrist, palm_axes, side == 1 and greet > .60, size=palm_size)
        contact.append(wrist)
        palms.append((wrist, palm_axes * palm_size))

    if read > .024:
        add_book(scene, volume, book_scale, leaf, book_fold)
    if treat > .023:
        add_bone(scene, vec(0, .150 + .765 * treat, 1.152), treat ** .35)

    blink = max(blink, sleep, sniff * (.68 + .12 * sin(18 * pi * time)), high_sniff * .64,
                read * (.368 + .042 * page_turn), treat * .68 * cue(time, .34, .42, .62, .71))
    if state in ("Look", "RestBlink"):
        blink = max(blink, cue(time, .327, .417, .52, .72) * (.87 if state == "Look" else 1.0))
    ears = .38 * greet * sin(12 * pi * time - .26) + .21 * wag * sin(10 * pi * time - .45)
    ears += .13 * (sniff + .65 * high_sniff) * sin(18 * pi * time - .83)
    ears += .10 * pose_amount(state, "Sniff", time, .82, .87, 1., .72) * sin(18 * pi * time - 1.3)
    ears += .07 * pose_amount(state, "HighSniff", time, .82, .87, 1., .72) * sin(18 * pi * time - 1.3)
    ears += .23 * scratch * sin(28 * pi * time) + .16 * stride * sin(2 * gait - .40)
    ears += .39 * ear_lag + .20 * behind - .21 * sleep - .24 * depart_turn
    gaze_x = NEUTRAL_GAZE[0] - .40 * eye_lead + .269 * behind - .225 * read + .083 * page_turn - .099 * tracks
    gaze_y = NEUTRAL_GAZE[1] + .459 * look_up - .467 * read - .364 * sniff - .346 * high_sniff - .210 * treat
    gaze_y += .09 * greet - .32 * tracks
    wag_pant = .30 * wag + .55 * cue(time, .34, .44, .48, .57) * wag
    pant = max(wag_pant, greet * .18, treat * .41, bark * .49, lick_open * .92)
    expression = np.array([blink, gaze_x, gaze_y, .28 + .67 * max(wag, greet), pant, wink])
    make_face(scene, head, head_axes, head_scale, ears, pant, lick, .58 * flick * sin(5 * pi * time),
              max(sleep, .48 * sniff), depart_turn)

    # The sideways standing pose puts its forepaws deeper than the seated pose.
    floor_y = GROUND + (3 * stand if state in ("Stand", "Walk") else 0)
    if landmarks is not None:
        nose = head + head_axes @ (head_scale * vec(0, .056, .603))
        landmarks["nose"] = project(scene.root @ nose, floor_y)
        landmarks["paws"] = [project(scene.root @ paw, floor_y) for paw in contact]
    rgba, eyes = scene.render(head, head_axes, head_scale, band, neck_axes, expression, live_eyes, floor_y)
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
        x, y = project(foot, floor_y)
        patch = ((xs - x) / 7.3) ** 2 + ((ys - y) / 1.8) ** 2
        shadow += 18 * np.exp(-patch) * max(0., 1 - 6 * (paw[1] - .10))
    floor = Image.new("RGBA", image.size, (39, 19, 8, 0))
    floor.putalpha(Image.fromarray(np.maximum(0, shadow - 5).astype(np.uint8)))
    floor.alpha_composite(image)
    if bark > .19:
        paint_bark(floor, scene.root @ (head + head_axes @ (head_scale * vec(0, -.236, .615))), time)
    if tracks > .08:
        paint_pawprints(floor, scene, palms, tracks)
    return floor, eyes


def project(point, floor_y=GROUND):
    return WIDTH / 2 + PIXELS_PER_UNIT * point[0], floor_y - PIXELS_PER_UNIT * (VIEW_Y @ point)


def paint_bark(image, muzzle, time):
    layer = Image.new("RGBA", image.size)
    draw = ImageDraw.Draw(layer)
    travel = ease((time - .30) / .58)
    u, v = project(muzzle)
    for x, y, radius in ((0, 0, 3.6), (2.6, -.8, 2.6), (-2.1, .5, 2.1)):
        cx = u - 5.4 - x - 8.7 * travel
        cy = v + y - 2.6 * travel
        size = radius * (1 + .25 * travel)
        bounds = ((cx - size) * STORAGE_SCALE, (cy - size) * STORAGE_SCALE,
                  (cx + size) * STORAGE_SCALE, (cy + size) * STORAGE_SCALE)
        draw.ellipse(bounds, fill=(255, 255, 255, round(245 * (1 - travel ** 2))))
    image.alpha_composite(layer)


def paint_pawprints(image, scene, palms, amount):
    layer = Image.new("RGBA", image.size)
    draw = ImageDraw.Draw(layer)
    opacity = round(242 * ease((amount - .34) / .54))
    for wrist, axes in palms:
        for x, z, width, length in ((0, .016, .062, .056), (-.075, .135, .026, .032),
                                    (0, .159, .029, .036), (.075, .135, .024, .030)):
            points = []
            for angle in np.linspace(0, 2 * pi, 18, endpoint=False):
                p = scene.root @ (wrist + axes @ vec(x + width * cos(angle), -.112, z + length * sin(angle)))
                points.append(tuple(value * STORAGE_SCALE for value in project(p)))
            draw.polygon(points, fill=(64, 37, 16, opacity))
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
                       (124, 42, 43), (163, 65, 61), (198, 91, 83), (226, 113, 104), (247, 148, 130),
                       (10, 23, 12), (23, 61, 23), (32, 84, 33), (53, 114, 51), (92, 145, 87)], dtype=np.int16)
    palette = np.concatenate([*palette, extras])
    grid = (np.indices((32, 32, 32), dtype=np.int16).reshape(3, -1).T * 8 + 4).astype(np.float32)
    delta = grid[:, None, :] - palette[None, :, :]
    indices = np.argmin(np.sum(delta * delta * np.array([.94, 1.22, .91], dtype=np.float32), axis=2), axis=1)
    return palette[indices].reshape(32, 32, 32, 3).astype(np.uint8)


def retro_sprite(sprite):
    rgba = np.array(sprite.resize((WIDTH, HEIGHT), Image.Resampling.BOX))
    levels = np.clip(rgba[:, :, :3] + ORDERED[:, :, None] * .39, 0, 255).astype(np.uint8) >> 3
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
        delay = WALK_DELAY if state == "Walk" else FRAME_MS
        manifest.append(f"{state},{len(schedule)},{count},{delay}")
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
    manifest.insert(0, f"{WIDTH},{HEIGHT},{planted:g},{ex:.3f},{ey:.3f}")
    manifest.append(f"@walk,{WALK_TRAVEL}")
    manifest.append(f"@read,{READ_OPEN},{READ_TURN},{READ_CLOSE}")
    for position, (smooth, retro, _) in zip(pack_frames(frames), frames):
        fields = (*position, alpha_bottom(retro), alpha_bottom(smooth))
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

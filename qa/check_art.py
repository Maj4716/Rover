"""Check representative Rover poses and the full packed atlas."""

from argparse import ArgumentParser
from concurrent.futures import ThreadPoolExecutor
from io import BytesIO
from pathlib import Path
import struct
import sys

import numpy as np
from PIL import Image, ImageDraw, ImageOps


ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "source" / "art"))

from gaze import NEUTRAL_GAZE
from make_preview import draw_pupils, panel_text
from motion_design import READ_CLOSE, READ_FRAMES, READ_OPEN, READ_TURN, STANCE, WALK_FRAMES, WALK_TRAVEL, limb_phases
from render_rover import HEIGHT, STATES, WIDTH, compose, eye_pixels, retro_sprite


def sample(state, time, live=False, show_tail=True):
    marks = {}
    smooth, eyes = compose(state, time, live, marks, show_tail)
    frame = retro_sprite(smooth)
    if live:
        mask = np.frombuffer(eye_pixels(eyes, 1), dtype=np.uint8).reshape(-1, 6)
        assert len(mask) > 20 and set(mask[:, 5]) == {0, 1}, "Both open eyes have runtime masks."
        frame = draw_pupils(frame, mask, NEUTRAL_GAZE)
    return frame, marks


def nose_clearance(frame, nose):
    pixels = np.asarray(frame)
    alpha = pixels[:, :, 3] >= 160
    y, x = np.ogrid[:HEIGHT, :WIDTH]
    dark = np.max(pixels[:, :, :3], axis=2) < 75
    black_nose = alpha & dark & (abs(x + .5 - nose[0]) < 6) & (abs(y + .5 - nose[1]) < 5)
    body_rows = np.where(alpha)[0]
    nose_rows = np.where(black_nose)[0]
    assert len(nose_rows) >= 4, "The dark nose is visible at 1×."
    return (body_rows.max() - nose_rows.max()) / (body_rows.max() - body_rows.min() + 1)


def walk_drift(frames):
    maximum = 0.
    for direction in (-1, 1):
        planted = [None] * 4
        for step in range(2 * WALK_FRAMES + 1):
            index = step % WALK_FRAMES
            paws = frames[index][1]["paws"]
            phase = (*limb_phases(index / WALK_FRAMES, -1), *limb_phases(index / WALK_FRAMES, 1))
            anchor = direction * round(step * WALK_TRAVEL / WALK_FRAMES)
            for paw, ((x, y), position) in enumerate(zip(paws, phase)):
                if position % 1 >= STANCE:
                    planted[paw] = None
                    continue
                x = anchor + (x if direction < 0 else WIDTH - x)
                if planted[paw] is None:
                    planted[paw] = (x, y)
                delta = np.hypot(x - planted[paw][0], y - planted[paw][1])
                maximum = max(maximum, delta)
    assert maximum <= 2, f"1× planted paw drift {maximum:.2f} px exceeds 2 px."
    return maximum


def silhouette(frame):
    result = Image.new("RGBA", frame.size, "#202520")
    result.putalpha(frame.getchannel("A").point(lambda a: 255 if a >= 160 else 0))
    return result


def review_sheet(path, poses, paws):
    cards = [
        ("站着嗅闻", "Standing sniff", poses["high"]), ("贴地嗅闻", "Ground sniff", poses["low"]),
        ("拿起书", "Picking up the book", poses["pick"]), ("摊开读书", "Reading", poses["open"]),
        ("翻过一页", "Turning a page", poses["page"]), ("合上书", "Closing the book", poses["close"]),
        ("嘴里露出舌根", "Starting a lick", poses["lick_start"]), ("舌尖卷过鼻头", "Licking the nose", poses["lick_peak"]),
        ("收舌回座", "Finishing a lick", poses["lick_end"]), ("面朝观众跑近", "Returning face first", poses["arrive"]),
        ("端坐含尾剪影", "Seated with tail", silhouette(poses["idle"])),
        ("端坐躯干剪影", "Seated body", silhouette(poses["no_tail"])),
    ]
    sheet = Image.new("RGBA", (976, 418), "#f4f1e9")
    for index, (chinese, english, frame) in enumerate(cards):
        x, y = 8 + index % 6 * 161, 40 + index // 6 * 182
        draw = ImageDraw.Draw(sheet)
        panel_text(draw, (x + 8, y), chinese, english, 14, "#203842")
        draw.rounded_rectangle((x, y + 25, x + 153, y + 171), radius=5, fill="#33788e")
        solid = frame.getchannel("A").point(lambda a: 255 if a >= 160 else 0).getbbox()
        crop = frame.crop(solid)
        enlarged = crop.resize(tuple(v * 2 for v in crop.size), Image.Resampling.NEAREST)
        if enlarged.width > 150 or enlarged.height > 142:
            enlarged.thumbnail((150, 142), Image.Resampling.NEAREST)
        left, top = x + (154 - enlarged.width) // 2, y + 167 - enlarged.height
        sheet.alpha_composite(enlarged, (left, top))
        if index == len(cards) - 1:
            for px, py in (paws[i] for i in (1, 3, 2)):
                px = left + (px - solid[0]) * enlarged.width / crop.width
                py = top + (py - solid[1]) * enlarged.height / crop.height
                draw.ellipse((px - 2, py - 2, px + 2, py + 2), fill="#f4e9a7")
    panel_text(ImageDraw.Draw(sheet), (16, 12), "Rover 1.6 · 动作关键帧与坐姿剪影", "Rover 1.6 · Motion keyframes", 18, "#203842")
    sheet.convert("RGB").save(path, optimize=True)


def check_poses(sheet):
    sample("Idle", 0, True)  # Warm the renderer before the workers start.
    selected = {
        "idle": ("Idle", 0, True, True), "no_tail": ("Idle", 0, True, False),
        "high": ("HighSniff", .48), "low": ("Sniff", .52),
        "pick": ("Read", 7 / (READ_FRAMES - 1)), "open": ("Read", READ_OPEN / (READ_FRAMES - 1)),
        "hold": ("Read", (READ_TURN - 1) / (READ_FRAMES - 1)),
        "page": ("Read", (READ_TURN + 5) / (READ_FRAMES - 1)),
        "exit": ("Read", READ_CLOSE / (READ_FRAMES - 1)), "close": ("Read", (READ_CLOSE + 5) / (READ_FRAMES - 1)),
        "lick_start": ("Lick", .39), "lick_peak": ("Lick", .56), "lick_end": ("Lick", .83),
        "arrive": ("Arrive", .41), "stand": ("Stand", 1.), "tail": ("TailIdle", .47, True),
    }
    entries = list(selected.values()) + [("Walk", index / WALK_FRAMES) for index in range(WALK_FRAMES)]
    with ThreadPoolExecutor(max_workers=6) as pool:
        results = list(pool.map(lambda entry: sample(*entry), entries))
    samples = dict(zip(selected, results))
    poses = {name: frame for name, (frame, _) in samples.items()}
    ratios = [nose_clearance(poses[name], samples[name][1]["nose"]) for name in ("high", "low")]
    assert .24 <= ratios[0] <= .37 and .02 <= ratios[1] <= .10 and ratios[0] - ratios[1] >= .18, ratios
    assert poses["open"].tobytes() == poses["hold"].tobytes() == poses["exit"].tobytes()
    assert poses["page"].tobytes() != poses["open"].tobytes()
    assert samples["idle"][1]["paws"] == samples["tail"][1]["paws"] and poses["idle"].tobytes() != poses["tail"].tobytes()
    walk = results[len(selected):]
    assert poses["stand"].tobytes() == walk[0][0].tobytes(), "Stand and Walk must meet on the same frame."
    drift = walk_drift(walk)
    if sheet:
        review_sheet(sheet, poses, samples["idle"][1]["paws"])
    print(f"Pose checks passed. Nose-to-ground gaps {ratios[0]:.0%}/{ratios[1]:.0%}. Planted-paw drift {drift:.2f} px at 1× in two cycles each way.")


def check_atlas():
    assets = ROOT / "source" / "assets"
    header, *rows = (assets / "rover.csv").read_text(encoding="ascii").splitlines()
    assert tuple(map(int, header.split(",")[:2])) == (WIDTH, HEIGHT)
    clips, frames, annotations = {}, [], {}
    for name, *fields in (row.split(",") for row in rows):
        values = tuple(map(int, fields))
        if name == "@frame":
            frames.append(values)
        elif name.startswith("@"):
            annotations[name] = values
        else:
            clips[name] = values
    assert tuple(clips) == tuple(STATES) and len(frames) == sum(STATES.values())
    assert annotations == {"@walk": (WALK_TRAVEL,), "@read": (READ_OPEN, READ_TURN, READ_CLOSE)}
    first = 0
    for name, (index, count, delay) in clips.items():
        assert index == first and count == STATES[name] and delay == (50 if name == "Walk" else 100)
        first += count
    masks = BytesIO((assets / "rover.eyes").read_bytes())
    for scale, name in ((1, "rover_retro.png"), (2, "rover.png")):
        atlas = Image.open(assets / name)
        for index, (x, y, w, h, dx, dy, retro_bottom, smooth_bottom) in enumerate(frames):
            assert 0 <= dx < WIDTH and 0 <= dy < HEIGHT and dx + w <= WIDTH and dy + h <= HEIGHT
            assert (x + w) * scale <= atlas.width and (y + h) * scale <= atlas.height
            crop = atlas.crop((x * scale, y * scale, (x + w) * scale, (y + h) * scale))
            solid = crop.getchannel("A").point(lambda a: 255 if a >= 160 else 0).getbbox()
            assert solid is not None, index
            assert solid[0] + dx * scale > 0 and solid[2] + dx * scale < WIDTH * scale, (name, index, solid)
            bottom = solid[3] + dy * scale
            assert bottom == (retro_bottom if scale == 1 else smooth_bottom) and bottom < HEIGHT * scale
            count, = struct.unpack("<H", masks.read(2))
            mask = np.frombuffer(masks.read(count * 6), dtype=np.uint8).reshape(count, 6)
            assert (mask[:, 0] < WIDTH * scale).all() and (mask[:, 1] < HEIGHT * scale).all()
            assert (mask[:, 5] <= 1).all()
    assert masks.read() == b""
    with Image.open(ROOT / "Rover-Preview.gif") as preview:
        assert preview.is_animated and preview.n_frames >= 200
    print(f"Atlas checks passed. {len(clips)} clips, {len(frames)} frames in both modes, and the animated release preview.")


if __name__ == "__main__":
    parser = ArgumentParser(description=__doc__)
    parser.add_argument("--atlas", action="store_true", help="Also check all packed frames after a full build.")
    parser.add_argument("--sheet", type=Path, help="Write an image of the representative frames.")
    args = parser.parse_args()
    check_poses(args.sheet)
    if args.atlas:
        check_atlas()

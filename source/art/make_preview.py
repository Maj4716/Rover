"""Make the preview or demo from the same frame atlas embedded in Rover.exe."""

import argparse
from functools import lru_cache
import os
from pathlib import Path
import struct

import numpy as np
from PIL import Image, ImageDraw, ImageFilter, ImageFont, ImageOps

from gaze import LEGACY_NEUTRAL_GAZE, PUPIL_RADIUS, gaze_at, pupil_center


ROOT = Path(__file__).resolve().parents[2]
WIDTH, HEIGHT = 608, 318
WINDOWS = os.environ.get("WINDIR") or os.environ.get("SystemRoot")
WINDOWS_FONTS = Path(WINDOWS) / "Fonts" if WINDOWS else None


@lru_cache(maxsize=None)
def find_font(names, size):
    for name in names:
        candidates = [WINDOWS_FONTS / name, name] if WINDOWS_FONTS else [name]
        for candidate in candidates:
            try:
                return ImageFont.truetype(str(candidate), size)
            except OSError:
                continue
    return None


def panel_text(draw, origin, chinese, english, size, color):
    cjk = find_font(("msyh.ttc", "simhei.ttf", "NotoSansCJK-Regular.ttc", "PingFang.ttc"), size)
    font = cjk or find_font(("SegoeUI.ttf", "DejaVuSans.ttf"), size) or ImageFont.load_default()
    draw.text(origin, chinese if cjk else english, font=font, fill=color)


def field():
    yy, xx = np.mgrid[:HEIGHT, :WIDTH]
    light = np.exp(-((xx - 125) / 400) ** 2 - ((yy - 192) / 173) ** 2)
    sky = np.array([37, 103, 184]) + light[:, :, None] * np.array([93, 92, 66])
    cloud = Image.new("L", (WIDTH, HEIGHT))
    draw = ImageDraw.Draw(cloud)
    for x, y, radius in [(442, 51, 26), (475, 43, 35), (513, 55, 26), (535, 65, 16),
                         (565, 107, 15), (586, 101, 20), (609, 110, 19), (343, 77, 14), (364, 78, 10)]:
        draw.ellipse((x - radius, y - radius * .5, x + radius, y + radius * .50), fill=160)
    cloud = np.asarray(cloud.filter(ImageFilter.GaussianBlur(5))) / 255
    sky += (np.array([234, 247, 255]) - sky) * cloud[:, :, None]

    ridge = 224 - 43 * np.exp(-((xx - 114) / 260) ** 2) - 24 * np.exp(-((xx - 588) / 127) ** 2)
    hill = 262 - 56 * np.exp(-((xx - 454) / 241) ** 2) - 17 * np.exp(-((xx + 5) / 112) ** 2)
    rng = np.random.default_rng(37)
    grain = rng.normal(0, .72, sky.shape[:2]) + .5 * np.sin(.33 * xx + 1.39 * yy)
    for horizon, base, slope in [(ridge, [120, 169, 65], [-34, -49, -20]), (hill, [147, 194, 66], [-105, -105, -37])]:
        depth = np.clip((yy - horizon) / (HEIGHT - horizon), 0, 1)
        grass = np.array(base) + depth[:, :, None] * np.array(slope)
        cover = np.clip((yy - horizon) * .8, 0, 1)
        sky = sky + (grass - sky) * cover[:, :, None]
    pixels = np.uint8(np.clip(sky + grain[:, :, None], 0, 255))
    background = Image.fromarray(pixels).convert("RGBA")
    draw = ImageDraw.Draw(background)
    for _ in range(82):
        x, y = int(rng.integers(8, WIDTH - 8)), int(rng.integers(245, HEIGHT - 5))
        if rng.random() < .07 and x > 288:
            draw.line((x, y, x - 1, y - 4), fill="#5b842c")
            draw.ellipse((x - 3, y - 6, x + 1, y - 3), fill="#e3e7b7")
            draw.point((x - 1, y - 5), fill="#eca127")
        else:
            draw.line((x, y, x + 1, y - 2), fill="#779e40" if y < 280 else "#476e27")
    return background


def panel(background, label, english, demo):
    overlay = Image.new("RGBA", background.size)
    draw = ImageDraw.Draw(overlay)
    draw.rounded_rectangle((37, 75, 266, 239), radius=12, fill=(24, 54, 78, 75))
    draw.rounded_rectangle((34, 71, 261, 233), radius=11, fill="#f7f8ee", outline="#315c83", width=1)
    for yy in range(73, 103):
        phase = (yy - 73) / 30
        v = .25 + .75 * max(0., 1 - abs(phase - .12) * 2.4)
        left = 36 + max(0, 5 - (yy - 73))
        draw.line((left, yy, 295 - left, yy), fill=(int(30 + 61 * v), int(76 + 57 * v), int(169 + 68 * v)))
    heading = ("桌宠演示", "Desktop pet demo") if demo else ("动作预览", "Animation preview")
    panel_text(draw, (50, 78), *heading, 14, "#ffffff")
    title = find_font(("msyhbd.ttc", "tahomabd.ttf", "DejaVuSans-Bold.ttf"), 46) or ImageFont.load_default()
    draw.text((49, 111), "Rover", font=title, fill="#16315a")
    panel_text(draw, (53, 171), "XP 风格桌宠", "Desktop pet", 15, "#3d5571")
    draw.line((51, 197, 239, 197), fill="#d2dbdf")
    draw.ellipse((53, 209, 62, 218), fill="#8ab94d", outline="#65903a")
    panel_text(draw, (72, 203), label, english, 15, "#1b4369")
    return Image.alpha_composite(background, overlay)


def smooth(amount):
    value = min(max(0., amount), 1.)
    return value * value * (3 - 2 * value)


def dreams(pet, step):
    layer = Image.new("RGBA", pet.size)
    draw = ImageDraw.Draw(layer)
    for index in range(3):
        age = ((step + index * 10) % 30) / 30
        fade = min(1, age * 7, (1 - age) * 4.5)
        x = round(pet.width * (.77 + .14 * age))
        y = round(pet.height * (.70 - .27 * age))
        size = round(3 * (4.5 + age * 4))
        points = [(x, y), (x + size, y), (x, y + size), (x + size, y + size)]
        draw.line(points, fill=(26, 57, 105, round(205 * fade)), width=6, joint="curve")
        draw.line(points, fill=(192, 226, 255, round(242 * fade)), width=3, joint="curve")
    pet.alpha_composite(layer)


def draw_pupils(pet, mask, gaze):
    if not len(mask):
        return pet
    x, y, u, v, reveal, _ = mask.astype(np.float64).T
    centers = np.array([pupil_center(*gaze, side) for side in (-1, 1)])
    dx, dy = centers[mask[:, 5]].T
    u, v = (u - 128) / 112 - dx, (v - 128) / 112 - dy
    ink = np.clip((1.12 - (u * u + v * v) / (PUPIL_RADIUS * PUPIL_RADIUS)) * 6.4, 0, 1) * reveal / 255
    pigment = np.array([10, 8, 5])
    rgba = np.array(pet)
    x, y = x.astype(np.intp), y.astype(np.intp)
    base = rgba[y, x, :3]
    rgba[y, x, :3] = np.rint(base + (pigment - base) * ink[:, None]).astype(np.uint8)
    return Image.fromarray(rgba)


def main(demo=False):
    art = ROOT / "source" / "assets"
    atlas = Image.open(art / "rover_retro.png").convert("RGBA")
    raw_size, *entries = (art / "rover.csv").read_text(encoding="ascii").splitlines()
    header = raw_size.split(",")
    width, height, _, eye_x, eye_y = map(float, header[:5])
    width, height = int(width), int(height)
    neutral = tuple(map(float, header[5:7])) if len(header) >= 7 else LEGACY_NEUTRAL_GAZE
    walk_travel = int(header[7]) if len(header) >= 8 else 0
    depth_ground = float(header[8]) if len(header) >= 9 else None
    clips, frames, masks = {}, [], []
    for name, *fields in (line.split(",") for line in entries):
        if name == "@frame":
            frames.append(tuple(map(int, fields)))
        else:
            clips[name] = tuple(map(int, fields))
    with (art / "rover.eyes").open("rb") as eyes:
        for _ in frames:
            count, = struct.unpack("<H", eyes.read(2))
            masks.append(np.frombuffer(eyes.read(count * 6), dtype=np.uint8).reshape(count, 6))
    planted = frames[clips["Idle"][0]][6]
    landscape = field()
    images, delays = [], []

    def add(name, label, english, indices=None, hold=0, cursor_positions=(), reverse=False, zoom=3):
        backdrop = panel(landscape, label, english, demo)
        first, count, delay, *loop = clips[name]
        sequence = list(range(count)) if indices is None else indices
        if indices is None and loop:
            left, right, repeats = loop
            sequence = sequence[:left] + sequence[left:right + 1] * repeats + sequence[right + 1:]
        display_w, display_h = width * zoom, height * zoom
        x_base = (WIDTH + 266 - display_w) // 2
        y_base = 12 if zoom == 3 else (HEIGHT - display_h) // 2
        if name == "Walk":
            ruler = ImageDraw.Draw(backdrop)
            y = y_base + planted + 5
            left, right = x_base - 40, x_base + width + 40
            ruler.line((left, y, right, y), fill="#e1ecbc")
            for x in range(left, right + 1, 8):
                ruler.line((x, y, x, y + (5 if (x - left) % 32 == 0 else 3)), fill="#e1ecbc")
            x_base += -walk_travel if reverse else walk_travel
        for step, index in enumerate(sequence):
            x, y, w, h, dx, dy, _, _, *depth = frames[first + index]
            pet = Image.new("RGBA", (width, height))
            pet.paste(atlas.crop((x, y, x + w, y + h)), (dx, dy))
            look = neutral
            if cursor_positions:
                px, py = cursor_positions[step]
                horizontal = min(1, max(-1, (px - x_base - eye_x * zoom) / (.66 * display_w)))
                vertical = min(1, max(-1, (py - y_base - eye_y * zoom) / (.55 * display_h)))
                look = gaze_at(horizontal, vertical, neutral)
            pet = draw_pupils(pet, masks[first + index], look)
            origin = (x_base, y_base)
            size = (display_w, display_h)
            if name == "Walk":
                offset = round(step * walk_travel / count)
                origin = (x_base + (offset if reverse else -offset), y_base)
            if depth or name == "Depart":
                if depth:
                    factor, offset_x, offset_y = (value / 10000 for value in depth[:3])
                    opacity = depth[3] / 255
                else:
                    progress = index / (count - 1)
                    travel = smooth((progress - .23) / .77)
                    factor, offset_x, offset_y = 1 - .73 * travel, -.27 * travel, -.39 * travel
                    opacity = 1 - smooth((progress - .76) / .24)
                logical = (round(width * factor), round(height * factor))
                size = (logical[0] * zoom, logical[1] * zoom)
                pivot = depth_ground if depth_ground is not None else planted
                x_pos = (display_w - size[0]) // 2 + round((-1 if reverse else 1) * display_w * offset_x)
                y_pos = round((display_h - size[1]) * pivot / height + display_h * offset_y)
                origin = (x_base + x_pos, y_base + y_pos)
                pet.putalpha(pet.getchannel("A").point(lambda alpha: round(alpha * opacity)))
                pet = pet.resize(logical, Image.Resampling.BILINEAR)
            pet = pet.resize(size, Image.Resampling.NEAREST)
            if reverse:
                pet = ImageOps.mirror(pet)
            if name == "Sleep":
                dreams(pet, step)
            image = backdrop.copy()
            image.alpha_composite(pet, origin)
            if cursor_positions:
                px, py = cursor_positions[step]
                points = [(0, 0), (0, 17), (4, 13), (9, 21), (12, 19), (8, 12), (15, 12)]
                ImageDraw.Draw(image).polygon([(px + dx, py + dy) for dx, dy in points], fill="white", outline="#1d2a32")
            images.append(image.convert("RGB"))
            delays.append(hold or delay)

    if demo:
        add("Arrive", "启动 · 从远处跑进", "Start · running in")
        stops = [(324, 72), (540, 69), (522, 225), (340, 142)]
        cursor = [stops[0]] * 7
        for start, end in zip(stops, stops[1:]):
            for step in range(1, 11):
                amount = smooth(step / 10)
                cursor.append(tuple(round(a + (b - a) * amount) for a, b in zip(start, end)))
            cursor.extend([end] * 5)
        add("Idle", "眼睛跟随鼠标", "Following the cursor", [0] * len(cursor), hold=50,
            cursor_positions=cursor)
        add("Paw", "单击 · 抬爪问好", "Click · waving")
        add("Wag", "双击 · 摇尾巴", "Double-click · wagging")
        add("Read", "双爪捧书", "Reading")
        add("Treat", "叼起骨头", "Picking up a bone")
        add("PawPrints", "交替留下爪印", "Leaving paw prints")
        add("Depart", "退出 · 转身走远", "Exit · walking away")
        add("Depart", "退出 · 转身走远", "Exit · walking away", [clips["Depart"][1] - 1], hold=400)
    else:
        add("Idle", "端坐待机", "Sitting", hold=850)
        if walk_travel:
            count = clips["Walk"][1]
            two_cycles = [step % count for step in range(2 * count + 1)]
            add("Walk", "原寸散步 · 向左", "1× walk left", two_cycles, zoom=1)
            add("Walk", "原寸散步 · 向右", "1× walk right", two_cycles, reverse=True, zoom=1)
        add("Idle", "眼睛跟随鼠标", "Following the cursor", [0, 0, 0], hold=530,
            cursor_positions=[(316, 68), (548, 65), (540, 236)])
        blink = list(range(clips["Blink"][1]))
        double_blink = blink + [0] * round(300 / clips["Blink"][2]) + blink
        add("Blink", "两连眨", "Double blink", double_blink, cursor_positions=[(540, 68)] * len(double_blink))
        add("Look", "抬头张望", "Looking around")
        add("Read", "双爪捧书", "Reading")
        add("HighSniff", "站着嗅闻", "Sniffing")
        add("Sniff", "贴地嗅闻", "Sniffing the ground")
        add("Treat", "叼起骨头", "Picking up a bone")
        add("Scratch", "挠两下痒", "Scratching twice")
        add("Wag", "伏低摇尾", "Play bow")
        add("Bark", "扩展动作 · 汪一声", "Bonus bark")
        add("Lick", "舔一下", "Licking")
        add("PawPrints", "交替留下爪印", "Alternating paw prints")
        add("Rest", "趴一会儿", "Resting", hold=850)
        add("Depart", "转身走远", "Walking away")
        if "Arrive" in clips:
            add("Arrive", "从斜上方跑回来", "Running back diagonally")
        else:
            add("Depart", "从远处跑回来", "Coming back", list(reversed(range(clips["Depart"][1]))))
        add("Settle", "趴下打盹", "Settling down", reverse=True)
        add("Sleep", "趴下打盹", "Napping", [0] * 20, reverse=True)
    color_sample = Image.new("RGB", (WIDTH, HEIGHT * 8))
    for index in range(8):
        color_sample.paste(images[index * (len(images) - 1) // 7], (0, index * HEIGHT))
    palette = color_sample.quantize(colors=248, method=Image.Quantize.MEDIANCUT)
    gifs = [image.quantize(palette=palette, dither=Image.Dither.NONE) for image in images]
    output = ROOT / ("Rover-Demo.gif" if demo else "Rover-Preview.gif")
    gifs[0].save(output, save_all=True, append_images=gifs[1:], duration=delays, loop=0, optimize=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--demo", action="store_true", help="Make Rover-Demo.gif for the README and release")
    main(demo=parser.parse_args().demo)

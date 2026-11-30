"""Render the dog's continuous fur surface, facial features, and separate props."""

from math import sin, sqrt

import numpy as np
from numba import njit
from numba.extending import register_jitable

from gaze import PUPIL_RADIUS, pupil_center

pupil_center = register_jitable(pupil_center)


ELLIPSOID, BOX, FUR, TONGUE, CURVE, EAR_SHAPE = range(6)
PART_PLAIN, PART_HEAD, PART_NECK = range(3)
SCLERA = (235., 231., 219.)
PUPIL = (10., 8., 5.)
LID_RIM = (164., 151., 128.)
LID_LINE = (140., 86., 24.)
LIP = (119., 59., 20.)
COLLAR = (225., 30., 10.)


@njit(cache=True, nogil=True, inline="always")
def clamp(value, low, high):
    return min(high, max(low, value))


@njit(cache=True, nogil=True)
def ellipsoid_hit(x, y, z, dx, dy, dz):
    a = dx * dx + dy * dy + dz * dz
    b = x * dx + y * dy + z * dz
    c = x * x + y * y + z * z - 1
    discriminant = b * b - a * c
    if discriminant < 0:
        return 1000.
    return (-b - sqrt(discriminant)) / a


@njit(cache=True, nogil=True)
def box_hit(position, direction):
    near, far = -1000., 1000.
    face = 0
    for axis in range(3):
        value, delta = position[axis], direction[axis]
        if abs(delta) < 1e-9:
            if abs(value) > 1:
                return 1000., 0
            continue
        low, high = (-1 - value) / delta, (1 - value) / delta
        if low > high:
            low, high = high, low
        if low > near:
            near, face = low, axis
        far = min(far, high)
    if near > far:
        return 1000., 0
    return near, face


@njit(cache=True, nogil=True, inline="always")
def distance_to_ellipsoid(x, y, z, metric):
    squared = x * x + y * y + z * z
    if squared < 1e-14:
        return -1 / sqrt(max(metric[0], metric[1], metric[2]))
    scaled = x * x * metric[0] + y * y * metric[1] + z * z * metric[2]
    return (sqrt(squared) - 1) * sqrt(squared / scaled)


@njit(cache=True, nogil=True, inline="always")
def coat_shape(kind):
    return kind == FUR or kind == CURVE or kind == EAR_SHAPE


@njit(cache=True, nogil=True, inline="always")
def tube_at(x, y, z, curve, t):
    dx = x - (curve[0] + t * (curve[3] + t * curve[6]))
    dy = y - (curve[1] + t * (curve[4] + t * curve[7]))
    dz = z - (curve[2] + t * (curve[5] + t * curve[8]))
    radius = curve[9] + t * (curve[10] + t * curve[11])
    return sqrt(dx * dx + dy * dy + dz * dz) - radius, dx, dy, dz


@njit(cache=True, nogil=True)
def tube_surface(x, y, z, curve):
    # Bracket the closest part of the sweep before refining. The endpoints
    # remain candidates for paws and for sharply bent scratching poses.
    best = 1000.
    best_t = 0.
    nx, ny, nz = 0., 0., 0.
    for t in (0., .25, .5, .75, 1.):
        distance, dx, dy, dz = tube_at(x, y, z, curve, t)
        if distance < best:
            best, best_t, nx, ny, nz = distance, t, dx, dy, dz
    left = max(0., best_t - .25)
    right = min(1., best_t + .25)
    a = right - (right - left) * .61803398875
    b = left + (right - left) * .61803398875
    da, ax, ay, az = tube_at(x, y, z, curve, a)
    db, bx, by, bz = tube_at(x, y, z, curve, b)
    for _ in range(11):
        if da < db:
            right = b
            b, db, bx, by, bz = a, da, ax, ay, az
            a = right - (right - left) * .61803398875
            da, ax, ay, az = tube_at(x, y, z, curve, a)
        else:
            left = a
            a, da, ax, ay, az = b, db, bx, by, bz
            b = left + (right - left) * .61803398875
            db, bx, by, bz = tube_at(x, y, z, curve, b)
    if da < best:
        best, nx, ny, nz = da, ax, ay, az
    if db < best:
        best, nx, ny, nz = db, bx, by, bz
    return best, nx, ny, nz


@njit(cache=True, nogil=True, inline="always")
def coat_distance(x, y, z, metric, kind, curve):
    if kind == CURVE:
        value, _, _, _ = tube_surface(x, y, z, curve)
        return value
    return distance_to_ellipsoid(x, y, z, metric)


@njit(cache=True, nogil=True, inline="always")
def blend_distance(a, b, size):
    # Polynomial smooth minimum. Each blend is local to a joint's radius.
    weight = clamp(.5 + .5 * (b - a) / size, 0., 1.)
    return b + (a - b) * weight - size * weight * (1 - weight), weight


@njit(cache=True, nogil=True)
def fur_distance(t, rays, active, count, metric, join, kinds, curves):
    distance = 1000.
    for slot in range(count):
        i = active[slot]
        x = rays[slot, 0] + t * rays[slot, 3]
        y = rays[slot, 1] + t * rays[slot, 4]
        z = rays[slot, 2] + t * rays[slot, 5]
        local = coat_distance(x, y, z, metric[i], kinds[i], curves[i])
        distance, _ = blend_distance(distance, local, join[i])
    return distance


@njit(cache=True, nogil=True)
def trace_fur(near, far, rays, active, count, metric, join, kinds, curves):
    if count == 0 or near >= far:
        return 1000.
    t = near
    for _ in range(86):
        distance = fur_distance(t, rays, active, count, metric, join, kinds, curves)
        if distance <= .0029:
            return t
        t += max(.004, min(.17, .76 * distance))
        if t >= far:
            break
    return 1000.


@njit(cache=True, nogil=True, inline="always")
def transpose_multiply(matrix, x, y, z):
    return (matrix[0, 0] * x + matrix[1, 0] * y + matrix[2, 0] * z,
            matrix[0, 1] * x + matrix[1, 1] * y + matrix[2, 1] * z,
            matrix[0, 2] * x + matrix[1, 2] * y + matrix[2, 2] * z)


@njit(cache=True, nogil=True)
def fur_surface(t, rays, active, count, inverse, metric, join, colors, kinds, curves, parts):
    distance = 1000.
    nx, ny, nz = 0., 0., 0.
    red, green, blue, gloss, roughness = 0., 0., 0., 0., 0.
    head, neck = 0., 0.
    for slot in range(count):
        i = active[slot]
        x = rays[slot, 0] + t * rays[slot, 3]
        y = rays[slot, 1] + t * rays[slot, 4]
        z = rays[slot, 2] + t * rays[slot, 5]
        if kinds[i] == CURVE:
            local, dx, dy, dz = tube_surface(x, y, z, curves[i])
        else:
            local = distance_to_ellipsoid(x, y, z, metric[i])
            dx, dy, dz = x, y, z
        distance, weight = blend_distance(distance, local, join[i])
        if weight >= 1:
            continue
        x, y, z = transpose_multiply(inverse[i], dx, dy, dz)
        length = sqrt(x * x + y * y + z * z)
        gain = (1 - weight) / max(length, 1e-9)
        nx, ny, nz = nx * weight + x * gain, ny * weight + y * gain, nz * weight + z * gain
        r, g, b, gspec, power = colors[i]
        red, green, blue = r + (red - r) * weight, g + (green - g) * weight, b + (blue - b) * weight
        gloss, roughness = gspec + (gloss - gspec) * weight, power + (roughness - power) * weight
        head = head * weight + (1 - weight) * (parts[i] == PART_HEAD)
        neck = neck * weight + (1 - weight) * (parts[i] == PART_NECK)
    return nx, ny, nz, red, green, blue, gloss, roughness, head, neck


@njit(cache=True, nogil=True)
def coat_sample(u, v, depth, origins, axes, kinds, screen, bounds, metric, joins, curves):
    distance = 1000.
    for i in range(len(kinds)):
        if kinds[i] != FUR and kinds[i] != CURVE:
            continue
        if (abs(screen[i, 0] - u) > bounds[i, 0] or abs(screen[i, 1] - v) > bounds[i, 1]
                or abs(screen[i, 2] - depth) > bounds[i, 2]):
            continue
        x = origins[i, 0] + u * axes[i, 0, 0] + v * axes[i, 0, 1] + (depth - 7) * axes[i, 0, 2]
        y = origins[i, 1] + u * axes[i, 1, 0] + v * axes[i, 1, 1] + (depth - 7) * axes[i, 1, 2]
        z = origins[i, 2] + u * axes[i, 2, 0] + v * axes[i, 2, 1] + (depth - 7) * axes[i, 2, 2]
        local = coat_distance(x, y, z, metric[i], kinds[i], curves[i])
        distance, _ = blend_distance(distance, local, joins[i])
    return distance


@njit(cache=True, nogil=True)
def coat_shadows(u, v, depth, normal_x, normal_y, normal_z, light_axis,
                 origins, axes, kinds, screen, bounds, metric, joins, curves):
    """Sample the joined surface along the key light for soft cast shadows."""
    shade = 0.
    for reach, weight in ((.146, .26), (.268, .49), (.410, .25)):
        su = u + .051 * normal_x + reach * light_axis[0]
        sv = v + .051 * normal_y + reach * light_axis[1]
        sd = depth + .051 * normal_z + reach * light_axis[2]
        distance = coat_sample(su, sv, sd, origins, axes, kinds, screen, bounds, metric, joins, curves)
        shade += weight * clamp((.020 - distance) / .088, 0., 1.)
    return shade


@njit(cache=True, nogil=True)
def coat_occlusion(u, v, depth, nx, ny, nz, origins, axes, kinds, screen, bounds, metric, joins, curves):
    occlusion = 0.
    for step, weight in ((.048, 1.), (.104, .77), (.174, .61)):
        distance = coat_sample(u + step * nx, v + step * ny, depth + step * nz,
                               origins, axes, kinds, screen, bounds, metric, joins, curves)
        occlusion += weight * max(0., step - distance - .006)
    return clamp(2.45 * occlusion, 0., .53)


@njit(nogil=True)
def eye_color(x, y, z, eye_depth, expression, red, green, blue, live_eyes):
    if z < .161 or y < .054 or y > .436 or abs(x) > .313:
        return red, green, blue, 0., 0., 0., 0
    blink, gaze_x, gaze_y, _, _, wink = expression
    side = 1 if x >= 0 else -1
    blink = max(blink, wink if side == 1 else 0.)
    eye_y = (y - .236 + side * .010) / (.142 * .95)
    width = .145 * .95 * (1 - clamp(-side * eye_depth * .37, 0., .116))
    eye_x = (x - side * .153 - side * .020 * (z - .360)) / width
    oval = eye_x * eye_x + eye_y * eye_y
    front = clamp((z - .161) / .083, 0., 1.)
    edge = clamp((1.04 - oval) * 7.5, 0., 1.) * front
    outer_drop = .46 * blink * (1 - clamp((blink - .76) / .24, 0., 1.))
    upper = 1.07 - 1.79 * blink + .047 * eye_x * eye_x - outer_drop * side * eye_x
    lower = -.99 + .33 * blink + .18 * eye_x * eye_x
    reveal = clamp(min(upper - eye_y, eye_y - lower) * 12 + .24, 0., 1.) * edge
    shade = 1.035 - .202 * clamp(oval, 0., 1.) + .039 * eye_y - .022 * eye_x
    r, g, b = SCLERA[0] * shade, SCLERA[1] * shade, SCLERA[2] * shade
    if not live_eyes and reveal > 0:
        dx, dy = pupil_center(gaze_x, gaze_y, side)
        pupil_x, pupil_y = eye_x - dx, eye_y - dy
        pupil = (pupil_x * pupil_x + pupil_y * pupil_y) / (PUPIL_RADIUS * PUPIL_RADIUS)
        ink = clamp((1.12 - pupil) * 6.4, 0., 1.)
        catch = clamp(1.05 - ((pupil_x + .130) / .154) ** 2 - ((pupil_y - .131) / .122) ** 2, 0., 1.)
        r += (PUPIL[0] + 204 * catch - r) * ink
        g += (PUPIL[1] + 204 * catch - g) * ink
        b += (PUPIL[2] + 198 * catch - b) * ink
    red, green, blue = red + (r - red) * reveal, green + (g - green) * reveal, blue + (b - blue) * reveal
    lid_trace = clamp(1 - abs(eye_y - upper - .028) / .115, 0., 1.)
    lid_trace *= edge * clamp(blink * 1.41, 0., 1.) * (1 - clamp((blink - .75) * 4.8, 0., 1.))
    shut = clamp((blink - .76) * 4.8, 0., 1.)
    seam_y = -.635 + .155 * eye_x * eye_x
    seam = clamp(1 - abs(eye_y - seam_y) / .132, 0., 1.)
    seam *= clamp((.88 - abs(eye_x)) * 6, 0., 1.) * shut * front
    rim = .56 * lid_trace
    red, green, blue = red + (LID_RIM[0] - red) * rim, green + (LID_RIM[1] - green) * rim, blue + (LID_RIM[2] - blue) * rim
    lid = .62 * seam
    return (red + (LID_LINE[0] - red) * lid, green + (LID_LINE[1] - green) * lid,
            blue + (LID_LINE[2] - blue) * lid, eye_x, eye_y, reveal * (1 - rim) * (1 - lid), side)


@njit(cache=True, nogil=True)
def collar_color(x, y, z, red, green, blue):
    if abs(y) > .108 or abs(x) > .316 or abs(z) > .316:
        return red, green, blue
    band = clamp((.078 - abs(y)) / .017 + .5, 0., 1.)
    band *= clamp((.105 - (x * x + z * z)) / .024, 0., 1.)
    rim = clamp((y - .046) / .031, 0., 1.)
    lower_edge = 1 - .29 * clamp((-.049 - y) / .029, 0., 1.)
    red += ((COLLAR[0] + 26 * rim) * lower_edge - red) * band
    green += ((COLLAR[1] + 19 * rim) * lower_edge - green) * band
    blue += ((COLLAR[2] + 10 * rim) * lower_edge - blue) * band
    return red, green, blue


@njit(cache=True, nogil=True)
def muzzle_color(x, y, z, expression, red, green, blue):
    if z < .426 or y > -.126 or y < -.487:
        return red, green, blue
    smile, pant = expression[3], expression[4]
    width = .289 + .031 * smile
    lateral = x / width
    if abs(lateral) > 1.06:
        return red, green, blue
    dent = max(0., 1 - lateral * lateral)
    center = -.181 - .044 * pant + (.009 + smile * .044) * lateral * lateral + .008 * sin(3.2 * lateral)
    gap = (.025 + .088 * pant) * sqrt(dent)
    front = clamp((z - .426) / .072, 0., 1.)
    underlip = clamp(1 - abs(y - (center - gap - .029)) / .044, 0., 1.) * dent * front
    red, green, blue = red + 35 * underlip, green + 45 * underlip, blue + 15 * underlip
    lip = clamp((gap - abs(y - center)) / .026 + .48, 0., 1.) * front
    return red + (LIP[0] - red) * lip, green + (LIP[1] - green) * lip, blue + (LIP[2] - blue) * lip


@njit(inline="always")
def mix_color(red, green, blue, r, g, b, amount):
    return red + (r - red) * amount, green + (g - green) * amount, blue + (b - blue) * amount


# Compile the projected gaze again when running the renderer so edits to gaze.py are picked up.
@njit(nogil=True)
def raster(width, height, ground, ppu, view, key, fill, half,
           origins, inverse, axes, colors, kinds, joins, screen, bounds, curves, parts,
           head_origin, head_axes, collar_origin, collar_axes, head_scale, expression, live_eyes):
    metric = np.sum(inverse ** 2, axis=2)
    active = np.empty(len(kinds), dtype=np.int32)
    fur_rays = np.empty((len(kinds), 6), dtype=np.float64)
    row_indices = np.empty(len(kinds), dtype=np.int32)
    row_origins = np.empty((len(kinds), 3), dtype=np.float64)
    direction = -axes[:, :, 2].copy()
    rgba = np.zeros((height, width, 4), dtype=np.uint8)
    eyes = np.zeros((height if live_eyes else 0, width, 4), dtype=np.uint8)
    coat_mask = np.zeros((height, width), dtype=np.uint8)
    light_axis = view @ key
    eye_depth = view[2, 0] * head_axes[0, 0] + view[2, 1] * head_axes[1, 0] + view[2, 2] * head_axes[2, 0]
    for py in range(height):
        v = (ground - py - .5) / ppu
        row_count = 0
        minimum, maximum = width, 0
        for i in range(len(kinds)):
            if abs(v - screen[i, 1]) > bounds[i, 1]:
                continue
            row_indices[row_count] = i
            row_count += 1
            row_origins[i] = origins[i] + v * axes[i, :, 1]
            minimum = min(minimum, int(width / 2 + (screen[i, 0] - bounds[i, 0]) * ppu))
            maximum = max(maximum, 1 + int(width / 2 + (screen[i, 0] + bounds[i, 0]) * ppu))

        for px in range(max(0, minimum), min(width, maximum)):
            u = (px + .5 - width / 2) / ppu
            near, far = 1000., 0.
            fur_count = 0
            closest, winner = 1000., -1
            ix, iy, iz, bx, by, bz = 0., 0., 0., 0., 0., 0.
            for slot in range(row_count):
                i = row_indices[slot]
                if abs(u - screen[i, 0]) > bounds[i, 0]:
                    continue
                x = row_origins[i, 0] + u * axes[i, 0, 0]
                y = row_origins[i, 1] + u * axes[i, 1, 0]
                z = row_origins[i, 2] + u * axes[i, 2, 0]
                dx, dy, dz = direction[i]
                if coat_shape(kinds[i]):
                    active[fur_count] = i
                    fur_rays[fur_count, 0], fur_rays[fur_count, 1], fur_rays[fur_count, 2] = x, y, z
                    fur_rays[fur_count, 3], fur_rays[fur_count, 4], fur_rays[fur_count, 5] = dx, dy, dz
                    fur_count += 1
                    near = min(near, 7 - screen[i, 2] - bounds[i, 2])
                    far = max(far, 7 - screen[i, 2] + bounds[i, 2])
                    continue
                hit, face = 1000., 0
                if kinds[i] == BOX:
                    hit, face = box_hit(np.array([x, y, z]), direction[i])
                else:
                    hit = ellipsoid_hit(x, y, z, dx, dy, dz)
                if hit >= closest:
                    continue
                closest, winner = hit, i
                ix, iy, iz = x + hit * dx, y + hit * dy, z + hit * dz
                if kinds[i] == BOX:
                    sign = -1 if direction[i, face] > 0 else 1
                    bx, by, bz = inverse[i, face] * sign

            t_fur = trace_fur(near, min(far, closest), fur_rays, active, fur_count, metric, joins, kinds, curves)
            if t_fur < closest:
                t = t_fur
                nx, ny, nz, red, green, blue, gloss, power, head_weight, neck_weight = fur_surface(
                    t, fur_rays, active, fur_count, inverse, metric, joins, colors, kinds, curves, parts)
                wy = v * view[1, 1] + (7 - t) * view[2, 1]
                wz = v * view[1, 2] + (7 - t) * view[2, 2]
                soften = True
                if neck_weight > 0:
                    cx, cy, cz = transpose_multiply(collar_axes, u - collar_origin[0], wy - collar_origin[1], wz - collar_origin[2])
                    r, g, b = collar_color(cx, cy, cz, red, green, blue)
                    red, green, blue = mix_color(red, green, blue, r, g, b, neck_weight)
                    soften = abs(cy) > .111 or cx * cx + cz * cz > .111
                if head_weight > 0:
                    fx, fy, fz = transpose_multiply(head_axes, u - head_origin[0], wy - head_origin[1], wz - head_origin[2])
                    fx, fy, fz = fx / head_scale, fy / head_scale, fz / head_scale
                    r, g, b = muzzle_color(fx, fy, fz, expression, red, green, blue)
                    r, g, b, eye_x, eye_y, reveal, eye_side = eye_color(fx, fy, fz, eye_depth, expression, r, g, b, live_eyes)
                    red, green, blue = mix_color(red, green, blue, r, g, b, head_weight)
                    eye_region = fz > .153 and .043 < fy < .450 and abs(fx) < .332
                    mouth_region = fz > .418 and -.499 < fy < -.119 and abs(fx) < .350
                    soften = soften and not (eye_region or mouth_region)
                    reveal *= head_weight
                    if live_eyes and reveal > .01:
                        eyes[py, px, 0] = np.uint8(clamp(round(128 + 112 * eye_x), 0, 255))
                        eyes[py, px, 1] = np.uint8(clamp(round(128 + 112 * eye_y), 0, 255))
                        eyes[py, px, 2] = np.uint8(round(255 * reveal))
                        eyes[py, px, 3] = 1 if eye_side > 0 else 0
                if soften:
                    coat_mask[py, px] = 255
            elif winner >= 0:
                t = closest
                red, green, blue, gloss, power = colors[winner]
                if kinds[winner] == BOX:
                    nx, ny, nz = bx, by, bz
                else:
                    nx, ny, nz = transpose_multiply(inverse[winner], ix, iy, iz)
                    if kinds[winner] == TONGUE:
                        cleft = clamp((.18 - abs(ix)) / .18, 0., 1.) * clamp((iy + .52) / .41, 0., 1.)
                        red, green, blue = red - 22 * cleft, green - 19 * cleft, blue - 15 * cleft
            else:
                continue

            length = max(sqrt(nx * nx + ny * ny + nz * nz), 1e-9)
            nx, ny, nz = nx / length, ny / length, nz / length
            ground_bounce = clamp((v * view[1, 1] + (7 - t) * view[2, 1]) * .24, 0., .065)
            lambert = max(0., nx * key[0] + ny * key[1] + nz * key[2])
            bounce = max(0., nx * fill[0] + ny * fill[1] + nz * fill[2])
            peak = max(0., nx * half[0] + ny * half[1] + nz * half[2]) ** power
            contact, shadow, occlusion = 0., 0., 0.
            if t_fur == t:
                contact = .050 * max(0., 1 - length) ** 2
                _, vy, vz = transpose_multiply(view.T, nx, ny, nz)
                occlusion = coat_occlusion(u, v, 7 - t, nx, vy, vz, origins, axes, kinds, screen, bounds, metric, joins, curves)
                if lambert > .045:
                    shadow = coat_shadows(u, v, 7 - t, nx, vy, vz, light_axis,
                                          origins, axes, kinds, screen, bounds, metric, joins, curves)
            broad = .356 + ground_bounce + .752 * lambert * (1 - .36 * shadow) + .167 * bounce - contact
            light = (.50 + .50 * broad) * (1 - occlusion) if t_fur == t else broad
            glint = 165 * gloss * peak * (1 - .59 * shadow) * (1 - occlusion)
            warm = 0.
            if t_fur == t:
                gold = clamp((red - green - 27) / 28, 0., 1.) * clamp((green - 89) / 45, 0., 1.)
                gold *= clamp((112 - blue) / 53, 0., 1.)
                warm = gold * clamp((.88 - light) / .32, 0., 1.) * (1 - .65 * occlusion)
            rgba[py, px, 0] = np.uint8(clamp(red * light + 10 * warm + glint + 5 * lambert, 0., 255.))
            rgba[py, px, 1] = np.uint8(clamp(green * light - 5 * warm + .90 * glint + 2 * lambert, 0., 255.))
            rgba[py, px, 2] = np.uint8(clamp(blue * light - 5 * warm + .71 * glint + 3 * bounce, 0., 255.))
            rgba[py, px, 3] = 255
    return rgba, eyes, coat_mask

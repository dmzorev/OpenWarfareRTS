"""Bake the original tileable albedo and micro-relief textures for RidgePass."""

import math
from pathlib import Path
import struct
import zlib

SIZE = 256
OUTPUT = Path(__file__).resolve().parents[1] / "sandbox3d/content/terrain/materials"


def hash01(x, y, period, seed):
    value = ((x % period) * 0x9E3779B1 + (y % period) * 0x85EBCA77 + seed) & 0xFFFFFFFF
    value ^= value >> 16
    value = (value * 0x7FEB352D) & 0xFFFFFFFF
    return (value ^ (value >> 15)) / 0xFFFFFFFF


def mix(a, b, weight):
    return a + (b - a) * weight


def noise(u, v, frequency, seed):
    x, y = u * frequency, v * frequency
    i, j = math.floor(x), math.floor(y)
    fx, fy = x - i, y - j
    s, t = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
    return mix(mix(hash01(i, j, frequency, seed), hash01(i + 1, j, frequency, seed), s),
               mix(hash01(i, j + 1, frequency, seed), hash01(i + 1, j + 1, frequency, seed), s), t)


def clamp(value):
    return max(0.0, min(1.0, value))


def pixel(color, variation, height):
    return bytes([int(max(0, min(255, channel + variation))) for channel in color] +
                 [int(255 * clamp(height))])


def sand(u, v):
    broad = noise(u, v, 6, 37)
    fine = noise(u, v, 31, 106)
    grain = noise(u, v, 109, 96)
    exposed = clamp((noise(u, v, 4, 211) - 0.35) * 2)
    ripple = math.sin(math.tau * (10 * v + 1.65 * noise(u, v, 4, 201)
                                + 0.36 * math.sin(math.tau * u))) * exposed
    return pixel((177, 139, 98), 45 * (broad - 0.5) + 14 * (fine - 0.5) + 6 * ripple + 17 * (grain - 0.5),
                 0.48 + 0.055 * ripple + 0.12 * (fine - 0.5))


def rock(u, v):
    coarse = noise(u, v, 7, 302)
    fine = noise(u, v, 43, 408)
    bedding = (8 * v + 0.66 * noise(u, v, 5, 101) + 0.2 * noise(u, v, 18, 83)) % 1
    ledge = 1 - abs(bedding * 2 - 1)
    seam = clamp((0.13 - min(bedding, 1 - bedding)) / 0.13)
    fissure = clamp((0.073 - abs(noise(u + 0.025 * fine, v, 10, 305) - 0.5)) / 0.073)
    return pixel((147, 119, 96), 49 * (coarse - 0.5) + 12 * ledge - 20 * seam - 14 * fissure
                 + 22 * (fine - 0.5), 0.38 + 0.2 * ledge - 0.13 * seam - 0.1 * fissure + 0.14 * fine)


def rock_cap(u, v):
    count = 7
    x = (u + 0.024 * noise(u, v, 27, 444)) * count
    y = (v + 0.024 * noise(u, v, 25, 167)) * count
    i, j = math.floor(x), math.floor(y)
    nearest, next_nearest = 10.0, 10.0
    slab = 0.0
    for cy in range(j - 1, j + 2):
        for cx in range(i - 1, i + 2):
            dx = x - cx - mix(0.06, 0.94, hash01(cx, cy, count, 723))
            dy = y - cy - mix(0.06, 0.94, hash01(cx, cy, count, 351))
            distance = dx * dx + dy * dy
            if distance < nearest:
                nearest, next_nearest = distance, nearest
                slab = hash01(cx, cy, count, 831)
            elif distance < next_nearest:
                next_nearest = distance
    dust = noise(u, v, 11, 768)
    grit = noise(u, v, 65, 217)
    seam = clamp(1 - (next_nearest - nearest) / 0.108) * (1 - 0.7 * dust)
    return pixel((151, 129, 107), 18 * (slab - 0.5) + 31 * (dust - 0.5)
                 + 22 * (grit - 0.5) - 32 * seam,
                 0.43 + 0.2 * (slab - 0.5) + 0.09 * dust + 0.09 * grit - 0.25 * seam)


def scree(u, v):
    count = 15
    x, y = u * count, v * count
    i, j = math.floor(x), math.floor(y)
    best = 0.0
    stone = 0.0
    for cy in range(j - 1, j + 2):
        for cx in range(i - 1, i + 2):
            dx = x - cx - mix(0.16, 0.84, hash01(cx, cy, count, 431))
            dy = y - cy - mix(0.16, 0.84, hash01(cx, cy, count, 759))
            radius = mix(0.13, 0.43, hash01(cx, cy, count, 180))
            skew = mix(-0.45, 0.45, hash01(cx, cy, count, 597))
            dx += dy * skew
            distance = max(abs(dx) * 0.83, abs(dy), (abs(dx) + abs(dy)) * 0.65)
            dome = clamp(1 - distance / radius)
            if dome > best:
                best = dome
                stone = hash01(cx, cy, count, 349)
    edge = clamp(best * 7)
    grit = noise(u, v, 82, 16)
    dust = noise(u, v, 12, 72)
    return pixel((145, 110, 82), 18 * (dust - 0.5) + 19 * (grit - 0.5) + (12 + 37 * stone) * edge,
                 0.22 + 0.08 * grit + 0.47 * best ** 0.65)


def bake(name, sampler):
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    rows = bytearray()
    for y in range(SIZE):
        rows.append(0)
        for x in range(SIZE):
            rows.extend(sampler((x + 0.5) / SIZE, (y + 0.5) / SIZE))
    contents = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", SIZE, SIZE, 8, 6, 0, 0, 0))
    contents += chunk(b"sRGB", b"\x00") + chunk(b"IDAT", zlib.compress(rows, 9)) + chunk(b"IEND", b"")
    (OUTPUT / f"{name}.png").write_bytes(contents)


if __name__ == "__main__":
    OUTPUT.mkdir(parents=True, exist_ok=True)
    for name, material in (("dry-ground", sand), ("layered-rock", rock), ("rock-cap", rock_cap), ("scree", scree)):
        bake(name, material)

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


def rock_cap(u, v, *, weathered=False):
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
    if weathered:
        stain = clamp((noise(u, v, 5, 687) + .35 * grit - .7) * 4)
        return pixel((127 - 20 * stain, 129 - 13 * stain, 128 - 39 * stain),
                     31 * (slab - .5) + 38 * (dust - .5) + 38 * (grit - .5) - 46 * seam,
                     .32 + .19 * slab + .12 * dust + .11 * grit - .3 * seam)
    return pixel((151, 129, 107), 18 * (slab - 0.5) + 31 * (dust - 0.5)
                 + 22 * (grit - 0.5) - 32 * seam,
                 0.43 + 0.2 * (slab - 0.5) + 0.09 * dust + 0.09 * grit - 0.25 * seam)


def scree(u, v, *, grey=False):
    count = 22 if grey else 15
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
    if grey:
        return pixel((105 + 8 * edge, 96 + 19 * edge, 79 + 37 * edge),
                     29 * (dust - .5) + 31 * (grit - .5) + 38 * stone * edge,
                     .24 + .11 * grit + .45 * best ** .65)
    return pixel((145, 110, 82), 18 * (dust - 0.5) + 19 * (grit - 0.5) + (12 + 37 * stone) * edge,
                 0.22 + 0.08 * grit + 0.47 * best ** 0.65)


def meadow(u, v):
    # Short blades in overlapping tufts. The local angle follows a slower wind pattern.
    clump = noise(u, v, 34, 510)
    direction = noise(u, v, 5, 544) * math.tau
    blade = 0.0
    straw = 0.0
    count = 97
    x, y = u * count, v * count
    for j in range(math.floor(y) - 1, math.floor(y) + 2):
        for i in range(math.floor(x) - 1, math.floor(x) + 2):
            dx = x - i - hash01(i, j, count, 561)
            dy = y - j - hash01(i, j, count, 562)
            angle = direction + hash01(i, j, count, 563) * 2.8
            c, s = math.cos(angle), math.sin(angle)
            along, across = dx * c + dy * s, dy * c - dx * s
            tip = clamp(1.0 - abs(along) - abs(across) * 4.5)
            if tip > blade:
                blade = tip
                straw = hash01(i, j, count, 564)
    grit = noise(u, v, 196, 571)
    dry = clamp(1.6 * clump + blade * straw - 0.43)
    return pixel((78 + 17 * dry, 111 + 11 * dry, 66 - 7 * dry),
                 32 * (grit - 0.5) + 40 * (blade - .27) + 18 * (noise(u, v, 33, 572) - .5),
                 0.35 + .075 * clump + .19 * blade + .08 * grit)


def loam(u, v):
    grain = noise(u, v, 111, 611)
    grit = noise(u, v, 44, 612)
    dry = noise(u, v, 6, 613)
    pebbles = clamp((grit + .27 * grain - .979) * 8)
    return pixel((128, 99, 73), 37 * (dry - .5) + 21 * (grit - .5) + 27 * (grain - .5) + 21 * pebbles,
                 .26 + .32 * dry + .11 * (grit - .5) + .085 * grain + .095 * pebbles)


def slate(u, v):
    grain = noise(u, v, 85, 713)
    broken = noise(u, v, 21, 714)
    stratum = (u * 2 + v * 11 + noise(u, v, 4, 715) + .3 * broken) % 1
    split = clamp((.09 - min(stratum, 1 - stratum)) * 11)
    joint = clamp(1 - 14 * abs(noise(u + .014 * broken, v, 7, 716) - .47))
    light = .52 * noise(u, v, 6, 717) + .26 * broken + .22 * grain
    quartz = clamp((light - .65) * 7)
    return pixel((107, 111, 116), 100 * (light - .5) + 15 * stratum + 22 * quartz - 28 * split - 23 * joint,
                 .23 + .41 * light + .085 * stratum - .13 * split - .13 * joint)


def pasture(u, v):
    # Low-frequency, tileable control fields for coverage, colour and edge displacement.
    def field(seed):
        return sum(weight * noise(u, v, freq, seed + freq)
                   for freq, weight in ((4, .45), (9, .25), (22, .16), (49, .09), (108, .05)))
    return bytes(int(255 * clamp(.5 + 2.2 * (field(seed) - .5))) for seed in (800, 900, 1000)) + b'\xff'


def bake(name, sampler, size=SIZE):
    def chunk(tag, data):
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data))

    rows = bytearray()
    for y in range(size):
        rows.append(0)
        for x in range(size):
            rows.extend(sampler((x + 0.5) / size, (y + 0.5) / size))
    contents = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
    contents += chunk(b"sRGB", b"\x00") + chunk(b"IDAT", zlib.compress(rows, 9)) + chunk(b"IEND", b"")
    (OUTPUT / f"{name}.png").write_bytes(contents)


if __name__ == "__main__":
    OUTPUT.mkdir(parents=True, exist_ok=True)
    for name, material in (("dry-ground", sand), ("layered-rock", rock), ("rock-cap", rock_cap), ("scree", scree)):
        bake(name, material)
    bake("meadow", meadow, size=512)
    bake("loam", loam)
    bake("slate", slate)
    bake("weathered-slate", lambda u, v: rock_cap(u, v, weathered=True))
    bake("talus", lambda u, v: scree(u, v, grey=True))
    bake("pasture", pasture)

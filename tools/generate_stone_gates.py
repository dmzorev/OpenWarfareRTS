"""Bake Stone Gates into standard OpenRtsTerrainData strokes. No runtime generator."""

import argparse
from itertools import accumulate
from math import cos, hypot, sin
from pathlib import Path

# Keep the original canyon coordinates for contours, paint and all eleven passes.
# Translate to positive map coordinates only when writing the strokes.
W, H, MARGIN = 80, 56, 8
CELLS = [(x, y) for y in range(H) for x in range(-MARGIN, W + MARGIN)]
SIDE = [(1, 0), (0, 1), (-1, 0), (0, -1)]


def ease(t):
    t = min(1, max(t, 0))
    return t * t * (3 - 2 * t)


def valley(x):
    return 27 + 3.9 * sin(.207 * x - .72) + 1.3 * sin(.436 * x + 1.1)


def region(x, y):
    # 0 valley, 1 shelves, 2–5 summits (NW, NE, SW, SE), 6 and 7 north and south gorges.
    # Warp the contours before carving the central valley and its two tributaries.
    u = x + 1.1 * sin(.55 * y + .14 * x) + .47 * cos(.89 * x - .8 * y)
    v = y + .73 * sin(.64 * x + .25 * y) + .34 * sin(1.7 * x - .3 * y)
    d = valley(u) - v
    north = d > 0
    mouth = 3.65 + .61 * cos(.37 * u) + 5.6 * ease((abs(u - 39) - 16) / 10)
    # Round off the spur opposite the ramp so vehicles can turn on the canyon floor.
    if abs(d) < mouth or (v > 22 and 39 < u < 49 and north) or (51 < x < 54 and 26 < y < 28):
        return 0
    if north:
        gully = u - 38 - 3.3 * sin(.31 * v + .7) - 1.4 * cos(.69 * v)
        bend = 1.3 * ease((5 - abs(v - 13)) / 4) if gully > 0 else 1.45 * ease((5 - abs(v - 17)) / 3)
        if abs(gully) < 3.27 + bend + .92 * ease((v - 12) / 10):
            return 6
        # Leave room to turn east at the head of the canyon ramp and pass
        # under the north-eastern summit without descending into the basin.
        if (60 < x < 66 and y < 12) or (49 < x < 60 and 13 < y < 17):
            return 1
        if u < 10 + 2.35 * sin(v * .43) + .40 * v or u > 69 + 3 * cos(v * .41) - .24 * v:
            return 0
        if gully < 0 and v < 12 + 2.8 * cos(u * .4) and u > 20 + 1.8 * sin(.36 * v):
            return 2
        if gully > 0 and v < 10 + .42 * (u - 46) + 2.8 * cos(.58 * u) and u < 58 - .12 * v:
            return 3
        return 1
    gully = u - 48 - 3.9 * sin(.235 * v - .65)
    # Round the western ramp landing into the south-west shelf, cutting
    # back the toe of the summit just enough for the turn between cliffs.
    if 39 < y < 46 and 60 < x + y < 69:
        return 1
    # Keep both intermediate landings clear of the southern gorge.
    if (27 < x < 38 and 34 < y < 38) or (55 < x < 60 and 35 < y < 40):
        return 1
    if abs(gully) < 3.5 + .65 * sin(v * .37) + 1.3 * ease((42 - v) / 8):
        return 7
    if u < 11 + 4 * sin(v * .34) + .26 * (H - v) or u > 70 + 3.4 * sin(v * .45) - .32 * (H - v):
        return 0
    if v > 39 + 4.6 * sin(u * .27) + .4 * (u - 33) and 23 + 3 * cos(v * .33) < u and gully < 0:
        return 4
    if v > 42 + 2 * cos(u * .43) and gully > 0 and u < 60 + sin(v * .51):
        return 5
    return 1


def floor_at(x, y):
    return (.73 * ease((x - 19) / 11) - .72 * ease((x - 31) / 10)
            + .92 * ease((x - 42) / 10) - .93 * ease((x - 52) / 10)
            + .58 * ease((16 - y) / 9) + .65 * ease((y - 43) / 10))


# Flat 3x3 summit sites. The transverse coordinates at the ramp exits
# must stay intact, or the shared edges at the upper landings would split.
SUMMITS = {2: (26, 3), 3: (49, 2), 4: (31, 51), 5: (51, 49)}


def terrace(t, center, right):
    offset = t - center - .5
    shoulder = 3 if offset < 0 else right
    return t - offset * ease(1 - (abs(offset) - 1.5) / shoulder)


def level_at(region, x, y):
    # Separable height profiles give every walkable cell an exact plane.
    if not region:
        # Both ends of the canyon open into level, buildable basins.
        return floor_at(x, 27)
    if region == 1:
        # Follow the same crossfall on both sides of the northern passes.
        y = max(y, 16)
    if region in SUMMITS:
        cx, cy = SUMMITS[region]
        x = terrace(x, cx, right=1 if region in (2, 5) else 2)
        y = terrace(y, cy, right=1 if region == 3 else 3)
    h = floor_at(x, y)
    if region == 6:
        return h + 2.42 * ease((17 - y) / 17)
    if region == 7:
        return h + 1.94 * ease((y - 42) / 14)
    h += 1.5 + .5 * ease((x - 21) / 8) - .48 * ease((x - 35) / 9)
    h += .45 * ease((x - 48) / 7) - .63 * ease((x - 59) / 6)
    if region == 2:
        h += 1.48 + 1.56 * ease((13 - y) / 10) + .625 * ease((x - 21) / 8)
    if region == 3:
        h += 1.3 + .8 * ease((13 - y) / 9) + 1.18 * ease((54 - x) / 10)
    if region == 4:
        h += 1.32 + 1.18 * ease((y - 42) / 10) + .4609375 * ease((x - 27) / 8)
    if region == 5:
        h += 1.13 + .9 * ease((y - 47) / 9)
    return h


def plane(r, x, y):
    # Quantize each axis independently to even world units for exact midpoints.
    def corner(x, y):
        return 2 * (round((level_at(r, x, 0) - level_at(r, 0, 0)) * 512) + round(level_at(r, 0, y) * 512))
    a, b, c = corner(x, y), corner(x + 1, y), corner(x, y + 1)
    return (b + c) // 2, b - a, c - a


regions = {(x, y): region(x + .5, y + .5) for x, y in CELLS}
planes = {p: plane(r, *p) for p, r in regions.items()}
ramps = set()
worn = set()
track = set()


def neighbors(p):
    for dx, dy in SIDE:
        q = p[0] + dx, p[1] + dy
        if q in planes:
            yield q


def edge(p, q):
    h, dx, dy = planes[p]
    return h + ((q[0] - p[0]) * dx + (q[1] - p[1]) * dy) // 2, dy if q[0] != p[0] else dx


def walls():
    return {p for p in CELLS if p not in ramps and any(
        edge(p, q) != edge(q, p) and (q in ramps or edge(p, q) > edge(q, p)) for q in neighbors(p))}


def ramp(x, y, dx, dy, lo, hi, banks, grade):
    """Cut an uphill pass. Each cross-section specifies its first lane and width."""
    length = len(banks)
    if not banks or len(grade) != length or min(grade) <= 0 or (dx, dy) not in SIDE:
        raise ValueError(f'Invalid ramp profile at {(x, y)}')

    def at(i, j):
        return x + dx * i + abs(dy) * j, y + dy * i + abs(dx) * j

    def entry(r, i, j):
        h, sx, sy = plane(r, *at(i, j))
        return h - (sx * dx + sy * dy) // 2

    # Heights are separable. Carry the transverse slope through each bend,
    # matching the upper landing even when it is offset from the entrance.
    anchor = banks[-1][0]
    a = entry(lo, 0, anchor)
    rise = entry(hi, length, anchor) - a
    if rise <= 0:
        raise ValueError(f'Expected an uphill pass at {(x, y)}')
    total = sum(grade)
    heights = [a + 2 * round(rise * distance / (2 * total)) for distance in accumulate(grade, initial=0)]
    for i, (first, width) in enumerate(banks):
        start, end = heights[i:i + 2]
        base = plane(lo, *at(i, anchor))[0]
        for j in range(first, first + width):
            p = at(i, j)
            if p not in planes or p in ramps:
                raise ValueError(f'Invalid ramp overlap at {p}')
            h, sx, sy = plane(lo, *p)
            planes[p] = ((start + end) // 2 + h - base,
                         sx if dy else dx * (end - start), sy if dx else dy * (end - start))
            ramps.add(p)

    # Continue the narrow worn centre into the landings. Ease the line through
    # staggered rows to keep the shoulders grassy on the outside of a bend.
    centres = [first + (width - 1) / 2 for first, width in banks]
    for i in range(-2, length + 2):
        k = min(length - 1, max(i, 0))
        first, width = banks[k]
        centre = (centres[max(k - 1, 0)] + 2 * centres[k] + centres[min(k + 1, length - 1)]) / 4
        for j in range(first, first + width):
            p = at(i, j)
            if p not in planes:
                raise ValueError(f'Landing outside map at {p}')
            if not 0 <= i < length and p not in ramps:
                regions[p] = lo if i < 0 else hi
                planes[p] = plane(regions[p], *p)
            distance = abs(j - centre)
            # Let the trail fade into open ground at each end of the pass.
            radius = .60 + .06 * (width - 3) + .13 * sin(i + x)
            if i == 0 or i == length - 1:
                radius *= .58
            if 0 <= i < length and distance < radius:
                track.add(p)
            elif distance < .32 * width:
                worn.add(p)


# Origin, uphill direction, lower/upper region, banks (offset, width) and relative rises.
# Northern passes. The long ascent beside the gorge bends west around a spur.
ramp(10, 6, 1, 0, 0, 1,
     [(1, 5), (1, 4), (0, 4), (-1, 4), (-2, 4), (-2, 3), (-2, 4), (-2, 5)],
     [1, 2, 3, 4, 3, 2, 2, 1])
ramp(15, 15, 1, 0, 0, 1,
     [(0, 5), (0, 4), (1, 4), (1, 5), (1, 5), (0, 5), (0, 5), (-1, 6)],
     [1, 2, 2, 3, 4, 4, 3, 1])
ramp(29, 15, 0, -1, 1, 2,
     [(-1, 4), (-2, 5), (-3, 6), (-3, 6), (-3, 5), (-2, 5), (-2, 6), (-1, 5), (0, 4), (0, 4)],
     [2, 3, 5, 6, 5, 3, 5, 6, 4, 2])
ramp(71, 12, -1, 0, 0, 1,
     [(-1, 5), (0, 5), (0, 6), (0, 6), (1, 5), (1, 4), (0, 5), (-1, 5), (-2, 6)],
     [1, 2, 3, 3, 2, 2, 2, 2, 1])
ramp(45, 23, 0, -1, 0, 1,
     [(1, 5), (1, 5), (1, 5), (0, 6), (-1, 6), (-1, 5), (-1, 5)],
     [1, 3, 4, 3, 2, 2, 1])
ramp(61, 1, -1, 0, 1, 3,
     [(-1, 5), (-1, 5), (0, 4), (0, 5), (0, 5), (0, 4), (-1, 5), (-1, 4), (-1, 4)],
     [2, 3, 5, 6, 4, 4, 5, 4, 2])

# Southern passes, including two flights around the central shoulder.
ramp(13, 34, 1, 0, 0, 1,
     [(-2, 6), (-2, 6), (-1, 6), (0, 6), (1, 5), (1, 5), (1, 5), (0, 6), (0, 6), (-1, 6)],
     [1, 2, 3, 4, 4, 3, 2, 2, 2, 1])
ramp(30, 28, 0, 1, 0, 1,
     [(2, 5), (1, 4), (0, 5), (-1, 5), (-1, 4), (0, 5)],
     [1, 2, 3, 3, 4, 2])
ramp(35, 37, 0, 1, 1, 4,
     [(-2, 5), (-1, 5), (-1, 6), (0, 5), (1, 5), (2, 4), (1, 5), (0, 5)],
     [1, 3, 5, 4, 3, 3, 2, 1])
ramp(69, 39, -1, 0, 0, 1,
     [(1, 5), (0, 5), (-1, 5), (-1, 5), (-2, 5), (-3, 5), (-4, 6)],
     [2, 4, 5, 4, 4, 3, 1])
ramp(56, 39, 0, 1, 1, 5,
     [(0, 4), (-1, 4), (-2, 5), (-2, 5), (-2, 4), (-2, 4), (-2, 5), (-2, 5)],
     [1, 2, 3, 3, 3, 2, 2, 1])


def flood(allowed, start):
    if start not in allowed:
        raise ValueError(f'Blocked start at {start}')
    visited = {start}
    queue = [start]
    for p in queue:
        for q in neighbors(p):
            if q in allowed and q not in visited:
                visited.add(q)
                queue.append(q)
    return visited


cliffs = walls()
walk = flood(set(CELLS) - cliffs, (10, 25))
# Thin spurs can leave isolated cells between two walls. Fill them with stone.
pockets = set(CELLS) - walk - cliffs
if len(pockets) > 10 or not ramps <= walk:
    raise ValueError("Check isolated terraces and ramp landings")
cliffs.update(pockets)


def validate():
    occupied = set()
    for r, (x, y) in SUMMITS.items():
        pad = {(x + i, y + j) for i in (-1, 0, 1) for j in (-1, 0, 1)}
        if not pad <= walk or any(regions[p] != r or planes[p][1:] != (0, 0) for p in pad):
            raise ValueError(f'No level oil site on summit {r}')
        occupied.update(pad)
    for x in (-MARGIN, W + MARGIN - 16):
        for y in (0, H - 16):
            corner = {(x + i, y + j) for i in range(16) for j in range(16)}
            if not corner <= walk or any(planes[p] != (0, 0, 0) for p in corner):
                raise ValueError(f'No level construction area at {(x, y)}')
    for p in walk:
        for q in neighbors(p):
            if q in walk and edge(p, q) != edge(q, p):
                raise ValueError(f'Height discontinuity at {p} / {q}')

    def clearance(size, allowed):
        clear = {(x, y) for x, y in allowed if all(
            (x + dx, y + dy) in allowed for dx in range(size) for dy in range(size))}
        return flood(clear, (9, 24))

    # Check the whole ascent including the narrowest turn with a 2x2 footprint.
    reachable = clearance(2, walk)
    covered = {(x + dx, y + dy) for x, y in reachable for dx in range(2) for dy in range(2)}
    if not ramps <= covered:
        raise ValueError(f'Unreachable ramp cells: {sorted(ramps - covered)}')
    # A 3x3 footprint must fit from the western plain to the exits and south-west shelf.
    reachable = clearance(3, walk - occupied)
    # Exclude the open eastern lowland as a bypass of the upper shelf.
    crossing = flood({p for p in reachable if p[0] < 51 or p[1] < 17}, (44, 24))
    if (80, 7) not in crossing:
        raise ValueError('Narrow turn on the high route to the north-east mine')
    for target in ((68, 29), (39, 0), (46, H - 3), (15, 49)):
        if target not in reachable:
            raise ValueError(f'Narrow passage towards {target}')
    # A large engineer needs a clear 3x3 neighbourhood beside the occupied site.
    for x, y in SUMMITS.values():
        if not any((x - 1 + dx * 3, y - 1 + dy * 3) in reachable for dx, dy in SIDE):
            raise ValueError(f'No approach to oil site at {(x, y)}')


def exposure(x, y):
    return sin(x * .69 + y * .48) + .57 * sin(x * .35 - y * .92) + .35 * cos(1.7 * x - y * .81)


# A worn fork runs from each canyon mouth to the loading sides of both mines.
# Trail coordinates are measured from the expanded map's north-west corner.
FORK = [
    [(13, 24), (10, 21), (9, 15), (6, 12), (5, 7)],
    [(13, 24), (10, 29), (11, 34), (8, 39), (8, 44), (5, 48)],
]
TRAILS = FORK + [[(W + 2 * MARGIN - 1 - x, H - 1 - y) for x, y in branch] for branch in FORK]
TRAILS.append([(13, 24), (17, 24), (22, 26), (27, 26), (32, 23), (38, 24), (44, 26), (48, 26),
               (52, 25), (64, 25), (68, 26), (72, 29), (78, 31), (82, 31)])
SHELF_TRAIL = [
    [(54, 17), (55, 14), (58, 13), (62, 15), (67, 14), (71, 13)],
    [(29, 37), (32, 38), (32, 40), (29, 43), (26, 45), (25, 48)],
]


def mine_trail(x, y, variation, routes):
    # Less traffic in the canyon than on the haul roads near the mines.
    fade = ease(min(x - 15, W - 16 - x) / 8)
    x += MARGIN
    distance = float('inf')
    for branch in routes:
        for (a, b), (c, d) in zip(branch, branch[1:]):
            dx, dy = c - a, d - b
            t = max(0, min(1, ((x - a) * dx + (y - b) * dy) / (dx * dx + dy * dy)))
            distance = min(distance, hypot(x - a - t * dx, y - b - t * dy))
    if distance < .72 - .27 * fade + .17 * variation:
        return 'path'
    return 'worn' if distance < 1.54 - .26 * fade + .32 * variation else None


def paint(p):
    x, y = p
    h, dx, dy = planes[p]
    variation = exposure(x, y)
    if p in cliffs:
        # Match the adjoining crest, with short, broken runs of taller rock.
        heights = [edge(q, p)[0] + abs(edge(q, p)[1]) // 2 for q in neighbors(p) if q in walk]
        top = max([h] + heights)
        if any(q in ramps for q in neighbors(p)) and heights:
            top = max(heights)
        if heights:
            # Erode thin rock fins faster than the shoulders attached to a broad summit.
            top = min(top, max(heights) + 360)
        elif p in pockets:
            top = max(0, top - 570)
        h = top + round(22 + 105 * variation)
        return 'mountains', 'cliff', (h, 0, 0)
    foot = any(q in cliffs and planes[q][0] > h + 400 for q in neighbors(p))
    lip = any(q in cliffs for q in neighbors(p))
    if p in track:
        visual = 'path'
    elif p in worn:
        visual = 'worn'
    elif p in ramps:
        visual = 'scree' if foot and variation < .5 else 'ground'
    elif regions[p] in (0, 1) and (trail := mine_trail(x, y, variation, TRAILS if regions[p] == 0 else SHELF_TRAIL)):
        visual = trail
    elif foot and variation < 1.43:
        visual = 'scree'
    elif (lip and variation > -.21) or (2 <= regions[p] <= 5 and variation > .49):
        visual = 'plateau'
    elif regions[p] == 0 and abs(y + .5 - valley(x + .5)) < 1.25 + .8 * variation and 17 < x < 64:
        visual = 'scree' if variation > 1.38 else 'worn'
    elif regions[p] in (6, 7) and variation < -.22:
        visual = 'scree' if variation < -1 else 'worn'
    elif lip or any(q in ramps for q in neighbors(p)):
        visual = 'worn'
    else:
        visual = 'ground'
    return ('construction-slope' if dx or dy else 'ground'), visual, (h, dx, dy)


def bake(path):
    validate()
    lines = ['[gd_resource type="Resource" script_class="OpenRtsTerrainData" format=3]', '']
    for kind in ('Data', 'Stroke', 'Brush'):
        lines.append(f'[ext_resource type="Script" path="res://addons/map_authoring/Shared/OpenRtsTerrain{kind}.cs" id="{kind}"]')
    strokes = []
    for y in range(0, H, 14):
        for x, width in ((-MARGIN, MARGIN), (0, 40), (40, 40), (W, MARGIN)):
            name = f'shelf_{x + MARGIN}_{y}'
            lines += ['', f'[sub_resource type="Resource" id="brush_{name}"]', 'script = ExtResource("Brush")',
                      f'Size = Vector2i({width}, 14)']
            rows = [[paint((i, j)) for i in range(x, x + width)] for j in range(y, y + 14)]
            for k, field in enumerate(('Terrain', 'Visual', 'Surface')):
                def fmt(value):
                    return f'Vector3i{value}' if k == 2 else f'"{value}"'
                data = ',\n'.join(', '.join(fmt(cell[k]) for cell in row) for row in rows)
                array = f'Array[Vector3i]([\n{data}\n])' if k == 2 else f'PackedStringArray(\n{data}\n)'
                lines.append(f'{field} = {array}')
            lines += ['', f'[sub_resource type="Resource" id="{name}"]', 'script = ExtResource("Stroke")',
                      f'StrokeId = "{name}"', f'Brush = SubResource("brush_{name}")',
                      f'Cells = Array[Vector2i]([Vector2i({x + MARGIN}, {y})])']
            strokes.append(f'SubResource("{name}")')
    lines += ['', '[resource]', 'script = ExtResource("Data")', 'Strokes = Array[ExtResource("Stroke")]([' + ', '.join(strokes) + '])']
    with path.open('x', encoding='utf-8', newline='\n') as output:
        output.write('\n'.join(lines) + '\n')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path, help='New .tres file. Existing terrain is never overwritten.')
    bake(parser.parse_args().output)

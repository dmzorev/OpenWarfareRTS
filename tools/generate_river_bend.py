"""Bake the initial River Bend relief into editable Godot brushes."""
import argparse
from math import cos, sin, hypot, pi
from pathlib import Path

W, H = 160, 112
LEVEL = 3072
# West waterline measured from the left edge. Opposite bank follows a half turn.
BANK = [(0, 52), (7, 57), (12, 63), (16, 64), (20, 64), (24, 62),
        (29, 64), (34, 69), (40, 71), (45, 68), (51, 61), (57, 60),
        (62, 56), (67, 52), (72, 51), (78, 57), (83, 64), (88, 62),
        (92, 64), (96, 64), (101, 62), (107, 57), (112, 55)]


def ease(t):
    t = min(1, max(0, t))
    return t * t * (3 - 2 * t)


def shore(y):
    for (a, left), (b, right) in zip(BANK, BANK[1:]):
        if a <= y < b:
            if left == right:
                return left
            return round(left + (right - left) * ease((y + .5 - a) / (b - a))
                         + .57 * sin(1.05 * y) + .36 * cos(2.36 * y))


def ridge(x, y):
    # Stagger the rock spurs to leave a winding inland road and a concealed
    # north/south path around the back of the tunnel screen.
    u = x + 1.15 * sin(.55 * y + .14 * x) + .41 * cos(.89 * x - .8 * y)
    v = y + .84 * sin(.64 * x + .25 * y) + .42 * sin(1.7 * x - .3 * y)
    peaks = [(1, 6, 12, 6, 2.4), (29, 1, 10, 8, 2.7), (48, 0, 9, 4, 1.7),
             (2, 33, 5, 9, 1.6), (14, 54, 4, 11, 3.1), (12, 61, 4, 6, 1.5),
             (2, 78, 6, 8, 2.1), (1, 107, 12, 8, 2.9), (33, 109, 10, 6, 1.9),
             (49, 112, 8, 6, 2.4), (32, 29, 6, 5, 1.7), (34, 85, 7, 4, 1.5),
             (34, 49, 5, 5, 2), (32, 62, 6, 4, 1.7)]
    return max(h * (1 - hypot((u - cx) / rx, (v - cy) / ry)) for cx, cy, rx, ry, h in peaks)


def upland(x, y):
    # Independent contour profiles keep shared edges exact on the buildable shelves.
    crossfall = .85 * ease((10 - y) / 9) + .75 * ease((y - 102) / 10)
    shoulder = .55 * ease((4 - x) / 4) + .92 * ease((x - 26) / 6) - .92 * ease((x - 32) / 7)
    return LEVEL + 2 * round(512 * crossfall) + 2 * round(512 * shoulder)


def bank_cell(x, y):
    if x >= shore(y):
        return 'water', 'river', (0, 0, 0)
    grain = sin(.48 * x + .69 * y) + .61 * cos(.83 * x - .36 * y) + .36 * sin(1.43 * x + y)
    peak = ridge(x + .5, y + .5)
    # A scalloped floodplain cuts into the plateau. Three staggered descents
    # run to the wide fan, the smaller central cove and the narrow south beach.
    rim = 44 + 4.2 * sin(.24 * y - 1.1) + 1.9 * sin(.55 * y) + .72 * grain
    low = x >= rim and 32 + 1.5 * sin(x * .4) < y < 79 + 1.7 * sin(x * .36)
    height = upland
    if low:
        height = lambda x, y: 0
    ramp = False
    for start, center, width, bend in [(32, 40, 4.8, 2.5), (37, 55, 3.1, -2.3), (28, 71, 4.6, -2)]:
        t = (x + .5 - start) / 16
        if -.24 < t < 1.25 and abs(y + .5 - center - bend * sin(t * pi)) < width + .57 * grain:
            ramp = True
            def height(u, v):
                if u <= start:
                    return upland(u, v)
                return 2 * round(upland(start, v) / 2 * (1 - ease((u - start) / 16)))
            break
    a, b, c = height(x, y), height(x + 1, y), height(x, y + 1)
    if peak > 0 and not ramp:
        return 'mountains', 'cliff', (round(a + 510 + 990 * peak + 168 * grain), 0, 0)
    visual = 'ground'
    if a == 0 and shore(y) - x <= 3.8 + 1.42 * grain:
        visual = 'path' if shore(y) - x <= 2 else 'worn'
    elif grain > 1.18 or ramp and grain > .5:
        visual = 'worn'
    elif a > LEVEL and grain > 0:
        visual = 'plateau'
    return ('ground' if a == b == c else 'construction-slope'), visual, ((b + c) // 2, b - a, c - a)


def cells():
    result = {}
    for y in range(H):
        for x in range(W // 2):
            kind, visual, (h, dx, dy) = bank_cell(x, y)
            result[x, y] = kind, visual, (h, dx, dy)
            result[W - 1 - x, H - 1 - y] = kind, visual, (h, -dx, -dy)

    def neighbors(x, y):
        for u, v in [(x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1)]:
            if (u, v) in result:
                yield u, v

    def edge(p, q):
        h, dx, dy = result[p][2]
        return h + ((q[0] - p[0]) * dx + (q[1] - p[1]) * dy) // 2, dy if q[0] != p[0] else dx

    walls = set()
    for p, (kind, _, plane) in result.items():
        if kind in ('water', 'mountains'):
            continue
        for q in neighbors(*p):
            if result[q][0] != 'mountains' and edge(p, q) > edge(q, p):
                walls.add(p)
    for x, y in walls:
        h = result[x, y][2][0]
        result[x, y] = 'mountains', 'cliff', (h + round(100 + 94 * sin(.8 * y + .43 * x)), 0, 0)
    for y in [16, 92]:
        for j in range(y, y + 4):
            for x in range(64, 96):
                assert result[x, j][0] == 'water'
                result[x, j] = 'water', 'river', (LEVEL, 0, 0)
            for x in (63, 96):
                result[x, j] = 'ground', 'path', (LEVEL, 0, 0)
    # A pass may shave a narrow ledge off a headland. Seal unreachable
    # pockets so a move or a construction preview cannot land inside a crag.
    land = {p for p, (kind, _, _) in result.items() if kind not in ('water', 'mountains')}
    queue = [(14, 24), (145, 87)]
    reached = set(queue)
    for p in queue:
        for q in neighbors(*p):
            if q in land and q not in reached:
                reached.add(q)
                queue.append(q)
    for x, y in ((6, 54), (59, 27), (59, 84), (66, 41), (47, 70), (14, 88), (63, 18), (63, 94)):
        assert (x, y) in reached and (W - 1 - x, H - 1 - y) in reached
    for p in land - reached:
        h = result[p][2][0]
        result[p] = 'mountains', 'cliff', (h + round(250 + 125 * sin(sum(p))), 0, 0)
    for p, (kind, visual, plane) in result.items():
        if kind in ('water', 'mountains'):
            continue
        for q in neighbors(*p):
            if result[q][0] == 'mountains':
                if result[q][2][0] - plane[0] > 400:
                    result[p] = kind, 'scree', plane
            else:
                assert edge(p, q) == edge(q, p), (p, q)
    # Keep fractured rock along the perimeter of each massif. Its broad
    # interior is an impassable cap with a continuous two-axis slope.
    rock = {p for p, (kind, _, _) in result.items() if kind == 'mountains'}
    for x, y in rock:
        if all(q in rock for q in neighbors(x, y)):
            def cap(u, v):
                return LEVEL + 1228 + 2 * (round(214 * cos(.26 * (u - 80))) + round(190 * cos(.35 * (v - 56))))
            a, b, c = cap(x, y), cap(x + 1, y), cap(x, y + 1)
            result[x, y] = 'very-steep-slope', 'plateau', ((b + c) // 2, b - a, c - a)
    return result


def bake(path):
    data = cells()
    lines = ['[gd_resource type="Resource" script_class="OpenRtsTerrainData" format=3]', '']
    for kind in ('Data', 'Stroke', 'Brush'):
        lines.append(f'[ext_resource type="Script" path="res://addons/map_authoring/Shared/OpenRtsTerrain{kind}.cs" id="{kind}"]')
    strokes = []
    for y in range(0, H, 28):
        for x in range(0, W, 40):
            name = f'bank_{x}_{y}'
            lines += ['', f'[sub_resource type="Resource" id="brush_{name}"]', 'script = ExtResource("Brush")',
                      'Size = Vector2i(40, 28)']
            for k, field in enumerate(('Terrain', 'Visual', 'Surface')):
                def fmt(value):
                    return f'Vector3i{value}' if k == 2 else f'"{value}"'
                rows = ',\n'.join(', '.join(fmt(data[i, j][k]) for i in range(x, x + 40)) for j in range(y, y + 28))
                array = f'Array[Vector3i]([\n{rows}\n])' if k == 2 else f'PackedStringArray(\n{rows}\n)'
                lines.append(f'{field} = {array}')
            lines += ['', f'[sub_resource type="Resource" id="{name}"]', 'script = ExtResource("Stroke")',
                      f'StrokeId = "{name}"', f'Brush = SubResource("brush_{name}")',
                      f'Cells = Array[Vector2i]([Vector2i({x}, {y})])']
            strokes.append(f'SubResource("{name}")')
    lines += ['', '[resource]', 'script = ExtResource("Data")', 'Strokes = Array[ExtResource("Stroke")]([' + ', '.join(strokes) + '])']
    with path.open('x', encoding='utf-8', newline='\n') as output:
        output.write('\n'.join(lines) + '\n')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path)
    bake(parser.parse_args().output)

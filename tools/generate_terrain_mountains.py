"""Build rock formations with identical socket geometry along shared cell edges."""

import math
import random
import sys
from pathlib import Path

import bpy
from mathutils import Vector

sys.path.insert(0, str(Path(__file__).resolve().parent))
from generate_terrain_trees import artwork_scene, export_mesh, palette, place_camera, render_atlas


OUTPUT = Path(__file__).resolve().parents[1] / "sandbox/assets/terrain/mountains"
ISOMETRIC_FRAME = 6.25
TOP_DOWN_FRAME = 5.25
PROFILES = {
    "mountain-peak": ([(0, 0), (1, 0), (2, 0), (0, 1), (1, 1)], [1.32, 3.32, 1.72, 1.24, 2.14], 0.24),
    "mountain-massif": ([(0, 0), (1, 0), (0, 1), (1, 1)], [2.28, 2.39, 2.02, 2.19], 0.53),
    "mountain-ridge": ([(0, 0), (1, 0), (2, 0)], [1.32, 2.48, 1.65], 0.36),
    "mountain-shoulder": ([(0, 0)], [1.06], 0.28),
}
LANDSCAPES = {
    # Mask followed by overlapping ridges (center X/Z, horizontal radii, height above the scree).
    "mountain-range":   (["######"] * 6, [(2.8, 2.8, 1.65, 1.6, 3.75), (4.1, 3.65, 1.1, 1.6, 2.8),
                                         (1.1, 1.8, 1.35, 1.6, 2.45), (3.15, 0.9, 1.7, 0.9, 2.55)]),
    "mountain-plateau": (["######"] * 4, [(1.4, 1.5, 1.8, 1.2, 2.85), (3.45, 1.2, 1.6, 1.15, 2.75),
                                         (4.45, 2.4, 1.05, 0.8, 2)]),
    "mountain-saddle":  (["######"] * 2, [(0.95, 0.55, 1.3, 0.9, 1.65), (4.2, 0.55, 1.2, 0.8, 2.3),
                                         (2.65, 0.46, 1.85, 0.85, 0.85)]),
    "mountain-apron":   (["####"] * 2, [(0.95, -0.15, 1.75, 0.85, 1.1), (2.65, 0.2, 0.9, 0.95, 0.75)]),
    "mountain-elbow":   (["#####", "#####", "##ooo", "##ooo"],
                         [(0.65, 1.15, 0.92, 1.95, 2.8), (2.4, 0.53, 1.7, 0.7, 1.85),
                          (3.75, 0.36, 0.9, 0.81, 1.3)]),
    "mountain-cirque":  (["#####", "#####", "##oo#", "##oo#", "##oo#"],
                         [(0.67, 1.85, 0.88, 1.94, 2.9), (2.65, 0.59, 1.54, 0.84, 2.55),
                          (4.02, 2.4, 0.77, 1.45, 2.12)]),
}
BASE = palette("56616c", "5f6670", "666b70", "6a7075", "737678")
SHELF = palette("747b82", "80878d", "89919a", "838787")
CREST = palette("94999d", "a5a9aa", "b0b4b1", "9ea5a8")
SCREE = palette("717376", "788080", "7a7b71", "858279", "777972")
LIGHT = Vector((-0.57, -0.65, 0.74)).normalized()
SOCKET = [0.09, 0.30, 0.71, 0.30, 0.09]


def rock_mesh(name, grid_cells, heights, summit):
    rng = random.Random(name)
    centers = {(x, -z): height for (x, z), height in zip(grid_cells, heights)}
    vertices, faces, colors = [], [], []

    def vertex(x, y, z):
        vertices.append(Vector((x, y, z)))
        return len(vertices) - 1

    def triangle(a, b, c, tones):
        p, q, r = (vertices[i] for i in (a, b, c))
        normal = (q - p).cross(r - p).normalized()
        light = (0.50 + 0.50 * max(0, normal.dot(LIGHT))) * rng.uniform(0.94, 1.06)
        faces.append((a, b, c))
        colors.append((*[value * light for value in rng.choice(tones)], 1))

    def band(outside, inside, tones):
        for i, a in enumerate(outside):
            j = (i + 1) % len(outside)
            triangle(a, outside[j], inside[j], tones)
            triangle(a, inside[j], inside[i], tones)

    # CCW perimeter. External sockets are symmetric and are never jittered.
    corners = [(-0.5, -0.5), (0.5, -0.5), (0.5, 0.5), (-0.5, 0.5)]
    neighbors = [(0, -1), (1, 0), (0, 1), (-1, 0)]
    for (x, y), height in centers.items():
        rim, subgrade, shelf, crest = [], [], [], []
        ox, oy = rng.uniform(-0.16, 0.16), rng.uniform(-0.15, 0.15)
        for side, (dx, dy) in enumerate(neighbors):
            a, b = corners[side], corners[(side + 1) % 4]
            adjacent_height = centers.get((x + dx, y + dy))
            for step in range(4):
                f = step / 4
                u, v = a[0] + (b[0] - a[0]) * f, a[1] + (b[1] - a[1]) * f
                z = SOCKET[step]
                if step != 0 and adjacent_height is not None:
                    z += (0.42 if step == 2 else 0.22) * min(height, adjacent_height)
                rim.append(vertex(x + u, y + v, z))
                subgrade.append(vertex(x + u, y + v, -0.01))
                shelf.append(vertex(x + u * rng.uniform(0.64, 0.80) + ox * 0.30,
                                    y + v * rng.uniform(0.64, 0.80) + oy * 0.30,
                                    max(z + 0.045, height * rng.uniform(0.46, 0.69))))
                crest.append(vertex(x + u * summit * rng.uniform(0.83, 1.12) + ox,
                                    y + v * summit * rng.uniform(0.83, 1.12) + oy,
                                    height * rng.uniform(0.83, 1.0)))
        band(rim, shelf, BASE)
        band(shelf, crest, SHELF)
        summit_center = vertex(x + ox * 1.1, y + oy * 1.1, height)
        for i in range(len(rim)):
            j = (i + 1) % len(rim)
            triangle(crest[i], crest[j], summit_center, CREST)
            dx, dy = neighbors[i // 4]
            if (x + dx, y + dy) not in centers:
                triangle(subgrade[i], subgrade[j], rim[j], BASE)
                triangle(subgrade[i], rim[j], rim[i], BASE)

    return colored_mesh(name, vertices, faces, colors)


def landscape_mesh(name, rows, ridges):
    rng = random.Random(name)
    cells = {(x, z) for z, row in enumerate(rows) for x, tile in enumerate(row) if tile == "#"}
    edges = []
    for x, z in sorted(cells):
        x0, x1, z0, z1 = x - 0.5, x + 0.5, z - 0.5, z + 0.5
        if (x, z - 1) not in cells:
            edges.append(((x1, z0), (x0, z0)))
        if (x - 1, z) not in cells:
            edges.append(((x0, z0), (x0, z1)))
        if (x, z + 1) not in cells:
            edges.append(((x0, z1), (x1, z1)))
        if (x + 1, z) not in cells:
            edges.append(((x1, z1), (x1, z0)))
    vertices, faces, colors, points = [], [], [], {}

    def nearest_edge(x, z):
        best = math.inf
        t = 0.0
        for (u, v), (end_x, end_z) in edges:
            dx, dz = end_x - u, end_z - v
            along = max(0.0, min(1.0, (x - u) * dx + (z - v) * dz))
            distance = (x - u - dx * along) ** 2 + (z - v - dz * along) ** 2
            if distance < best:
                best, t = distance, along
        f = t * 4
        step = min(3, int(f))
        return math.sqrt(best), SOCKET[step] + (SOCKET[step + 1] - SOCKET[step]) * (f - step)

    def point(qx, qz):
        key = (qx, qz)
        if key in points:
            return points[key]
        x, z = qx / 4, qz / 4
        dist, socket = nearest_edge(x, z)
        if dist > 0:
            x += rng.uniform(-0.055, 0.055)
            z += rng.uniform(-0.055, 0.055)
            dist, socket = nearest_edge(x, z)
        blend = min(1.0, dist / 0.66)
        blend = blend * blend * (3 - 2 * blend)
        height = 0.72 + max(
            top * math.exp(-(((x - rx) / sx) ** 2 + ((z - rz) / sz) ** 2) ** 1.3)
            for rx, rz, sx, sz, top in ridges
        )
        height += math.sin(5.4 * x + 2.0 * z) * math.cos(2.5 * z - 1.3 * x) * 0.15 + rng.uniform(-0.065, 0.065)
        index = points[key] = len(vertices)
        vertices.append(Vector((x, -z, socket + (height - socket) * blend)))
        return index

    def triangle(a, b, c):
        p, q, r = (vertices[i] for i in (a, b, c))
        normal = (q - p).cross(r - p).normalized()
        if min(p.z, q.z, r.z) >= 0:
            assert normal.z > 0, f"{name}: top face folded over at {p}"
        light = (0.50 + 0.50 * max(0, normal.dot(LIGHT))) * rng.uniform(0.96, 1.04)
        height = (p.z + q.z + r.z) / 3
        tones = (BASE if height < 0.53 else SCREE if height < 1.16 else CREST if height > 2.7 else SHELF)
        faces.append((a, b, c))
        colors.append((*[value * light for value in rng.choice(tones)], 1))

    for x, z in sorted(cells):
        for iz in range(4 * z - 2, 4 * z + 2):
            for ix in range(4 * x - 2, 4 * x + 2):
                a, b = point(ix, iz), point(ix, iz + 1)
                c, d = point(ix + 1, iz + 1), point(ix + 1, iz)
                if (ix + iz) % 2:
                    triangle(a, b, d)
                    triangle(b, c, d)
                else:
                    triangle(a, b, c)
                    triangle(a, c, d)
    for (x, z), (end_x, end_z) in edges:
        dx, dz = int(end_x - x), int(end_z - z)
        for i in range(4):
            u, v = round(4 * x) + i * dx, round(4 * z) + i * dz
            a, b = point(u, v), point(u + dx, v + dz)
            c, d = len(vertices), len(vertices) + 1
            vertices.extend(Vector((vertices[index].x, vertices[index].y, -0.01)) for index in (a, b))
            triangle(a, c, d)
            triangle(a, d, b)

    return colored_mesh(name, vertices, faces, colors)


def colored_mesh(name, vertices, faces, colors):
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(vertices, [], faces)
    mesh.update()
    attr = mesh.color_attributes.new(name="SceneryColor", type="FLOAT_COLOR", domain="CORNER")
    for face, color in zip(mesh.polygons, colors):
        for i in face.loop_indices:
            attr.data[i].color = color
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.collection.objects.link(obj)
    return obj


def main():
    OUTPUT.mkdir(parents=True, exist_ok=True)
    material, scene, camera = artwork_scene()
    scene.render.resolution_x = scene.render.resolution_y = 256
    for name, profile in (LANDSCAPES if "--large-only" in sys.argv else {**PROFILES, **LANDSCAPES}).items():
        large = name in LANDSCAPES
        obj = (landscape_mesh if large else rock_mesh)(name, *profile)
        scene.render.resolution_x = scene.render.resolution_y = 512 if large else 256
        obj.data.materials.append(material)
        export_mesh(obj, OUTPUT / (name + ".glb"))
        # Match the editor's 2:1 diamonds so adjoining footprints align in the atlas preview.
        place_camera(camera, 16.5 if large else ISOMETRIC_FRAME, pitch=math.pi / 6)
        render_atlas(obj, scene, OUTPUT / (name + "-isometric.png"), 4)
        place_camera(camera, 12.0 if large else TOP_DOWN_FRAME, isometric=False)
        render_atlas(obj, scene, OUTPUT / (name + "-topdown.png"), 4)
        bpy.data.objects.remove(obj, do_unlink=True)


if __name__ == "__main__":
    main()

"""Build original tree meshes and transparent editor thumbnails with Blender."""

import math
import random
import tempfile
from array import array
from pathlib import Path

import bpy
from mathutils import Vector


OUTPUT = Path(__file__).resolve().parents[1] / "sandbox/assets/terrain/trees"
FRAME = 2.25
VIEWS = 8


def linear(channel):
    return channel / 12.92 if channel <= 0.04045 else ((channel + 0.055) / 1.055) ** 2.4


def palette(*values):
    return [tuple(linear(int(value[i:i + 2], 16) / 255) for i in (0, 2, 4)) for value in values]


class Tree:
    def __init__(self, seed):
        self.rng = random.Random(seed)
        self.vertices = []
        self.faces = []
        self.colors = []

    def add(self, vertices, faces, colors, variation=0.11):
        offset = len(self.vertices)
        self.vertices.extend(vertices)
        for face in faces:
            p, q, r = (Vector(vertices[i]) for i in face[:3])
            normal = (q - p).cross(r - p).normalized()
            light = 0.64 + 0.36 * max(0, normal.dot(Vector((-0.44, -0.56, 0.70)).normalized()))
            tone = light * self.rng.uniform(1 - variation, 1 + variation)
            self.faces.append(tuple(i + offset for i in face))
            self.colors.append(tuple(min(1, c * tone) for c in self.rng.choice(colors)) + (1.0,))

    def stem(self, points, radii, colors, sides=8):
        vertices = []
        for i, (point, radius) in enumerate(zip(points, radii)):
            before, after = Vector(points[max(0, i - 1)]), Vector(points[min(len(points) - 1, i + 1)])
            direction = (after - before).normalized()
            axis = direction.cross(Vector((0, 1, 0))).normalized()
            tangent = direction.cross(axis)
            for j in range(sides):
                angle = math.tau * j / sides
                vertices.append(Vector(point) + radius * (math.cos(angle) * axis + math.sin(angle) * tangent))
        faces = [tuple(reversed(range(sides)))]
        for i in range(len(points) - 1):
            for j in range(sides):
                a, b = sides * i + j, sides * i + (j + 1) % sides
                faces.append((a, b, b + sides, a + sides))
        faces.append(tuple(range(len(vertices) - sides, len(vertices))))
        self.add(vertices, faces, colors)

    def crown(self, center, size, colors, detail=2):
        bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=detail)
        sphere = bpy.context.object
        angle = self.rng.uniform(0, math.tau)
        c, s = math.cos(angle), math.sin(angle)
        vertices = []
        for vertex in sphere.data.vertices:
            x, y, z = vertex.co
            noise = self.rng.uniform(0.84, 1.16)
            vertices.append((center[0] + noise * (c*x*size[0] - s*y*size[1]),
                             center[1] + noise * (s*x*size[0] + c*y*size[1]),
                             center[2] + noise * z*size[2]))
        self.add(vertices, [tuple(face.vertices) for face in sphere.data.polygons], colors, 0.09)
        mesh = sphere.data
        bpy.data.objects.remove(sphere, do_unlink=True)
        bpy.data.meshes.remove(mesh)

    def needles(self, height, radius, length, colors):
        sides = 12
        angle = self.rng.uniform(0, math.tau)
        vertices = []
        for j in range(sides):
            a = angle + math.tau * j / sides
            r = radius * self.rng.uniform(0.88, 1.08) * (0.68 if j % 2 else 1)
            vertices.append((math.cos(a) * r, math.sin(a) * r, height + self.rng.uniform(-0.027, 0.022)))
        for j, (x, y, z) in enumerate(vertices[:]):
            vertices.append((x * 0.62, y * 0.62, z + length * (0.36 if j % 2 else 0.52)))
        vertices.extend([(0.025, -0.014, height + length), (0, 0, height - 0.035)])
        faces = []
        for j in range(sides):
            k = (j + 1) % sides
            faces.extend([(j, k, j+sides), (k, k+sides, j+sides),
                          (j+sides, k+sides, 2*sides), (k, j, 2*sides+1)])
        self.add(vertices, faces, colors, 0.08)

    def mesh(self, name):
        mesh = bpy.data.meshes.new(name)
        mesh.from_pydata(self.vertices, [], self.faces)
        mesh.update()
        color = mesh.color_attributes.new(name="SceneryColor", type="FLOAT_COLOR", domain="CORNER")
        for face, rgba in zip(mesh.polygons, self.colors):
            for i in face.loop_indices:
                color.data[i].color = rgba
        obj = bpy.data.objects.new(name, mesh)
        bpy.context.collection.objects.link(obj)
        return obj


def oak():
    tree = Tree(117)
    bark = palette("5a4530", "685137", "725740")
    leaves = palette("39663a", "447740", "4f8041", "5a8946", "67964b")
    tree.stem([(0, 0, 0), (0.015, 0, 0.25), (-0.035, 0.015, 0.66), (-0.06, 0.05, 0.9)],
              [0.091, 0.073, 0.042, 0.017], bark)
    for i, (x, y, z, width) in enumerate([
        (-0.25, -0.05, 0.72, 0.24), (0.22, -0.10, 0.78, 0.24), (-0.15, 0.22, 0.81, 0.22),
        (0.13, 0.22, 0.80, 0.24), (-0.17, -0.20, 0.90, 0.22), (0.13, -0.14, 0.99, 0.22),
        (0.10, 0.12, 1.02, 0.22), (-0.10, 0.06, 1.09, 0.25), (-0.24, 0.08, 0.94, 0.20),
    ]):
        if i < 5:
            tree.stem([(0, 0, 0.32), (x * 0.47, y * 0.48, 0.54), (x, y, z)],
                      [0.048, 0.032, 0.008], bark, 6)
        tree.crown((x, y, z), (width, width * 0.9, width * 0.75), leaves)
    return tree


def birch():
    tree = Tree(278)
    bark = palette("d6d1b3", "e5dbbe", "c0bba0", "d6cdaf")
    leaves = palette("638440", "769546", "8ca847", "9aaf4b", "7c9842")
    tree.stem([(0, 0, 0), (-0.035, 0.015, 0.44), (-0.10, 0.045, 0.95), (-0.12, 0.08, 1.34)],
              [0.043, 0.036, 0.021, 0.007], bark)
    tree.stem([(0.035, 0.012, 0.05), (0.09, 0.04, 0.46), (0.16, 0.08, 1.12)],
              [0.035, 0.029, 0.009], bark)
    for i in range(14):
        z = 0.08 + i * 0.047
        x = -0.080 * z
        y = 0.045 * z
        angle = i * 2.4
        direction = Vector((math.cos(angle), math.sin(angle), 0))
        tangent = Vector((-direction.y, direction.x, 0))
        p = Vector((x, y, z)) + direction * (0.044 - 0.016 * z)
        dark = palette("4c4a3e", "626052")
        tree.add([p - tangent*.018, p + tangent*.017, p + tangent*.014 + Vector((0, 0, .011)),
                  p - tangent*.020 + Vector((0, 0, .007))], [(0, 1, 2, 3)], dark)
    for x, y, z, width in [
        (-0.24, -0.08, 0.86, 0.125), (0.14, -0.16, 0.91, 0.14), (0.22, 0.11, 1.00, 0.15),
        (-0.19, 0.17, 1.01, 0.15), (-0.22, -0.09, 1.15, 0.15), (0.06, -0.05, 1.20, 0.16),
        (0.15, 0.17, 1.24, 0.13), (-0.12, 0.04, 1.39, 0.17),
    ]:
        tree.stem([(-0.03 if x < 0 else 0.08, 0.02, z - 0.36), (x, y, z)],
                  [0.016, 0.004], bark, 5)
        tree.crown((x, y, z), (width, width, width * 1.22), leaves)
    return tree


def pine():
    tree = Tree(489)
    bark = palette("5a4739", "695343", "765a40")
    needles = palette("2e5945", "37664d", "3e7054", "47795a", "4d825f")
    tree.stem([(0, 0, 0), (0.014, 0, 0.36), (0.01, 0.02, 1.30)],
              [0.06, 0.044, 0.013], bark)
    for height, radius, length in [(0.32, 0.36, 0.42), (0.54, 0.34, 0.42), (0.76, 0.28, 0.40),
                                   (0.98, 0.21, 0.34), (1.17, 0.135, 0.33)]:
        tree.needles(height, radius, length, needles)
    return tree


def export_mesh(obj, path):
    bpy.ops.object.select_all(action="DESELECT")
    obj.select_set(True)
    bpy.context.view_layer.objects.active = obj
    bpy.ops.export_scene.gltf(filepath=str(path), use_selection=True,
                              export_materials="NONE", export_vertex_color="ACTIVE",
                              export_normals=False)


def place_camera(camera, frame, isometric=True, pitch=math.asin(1 / math.sqrt(3))):
    camera.data.ortho_scale = frame
    if not isometric:
        camera.location = (0, 0, 8)
        camera.rotation_euler = (0, 0, 0)
        return
    target = Vector((0, 0, frame / (4 * math.cos(pitch))))
    camera.location = target + Vector((6, -6, 6 * math.sqrt(2) * math.tan(pitch)))
    camera.rotation_euler = (target - camera.location).to_track_quat("-Z", "Y").to_euler()


def render_atlas(obj, scene, path, views):
    # Godot's ground-plane turn is clockwise from above. Blender's Z rotation has the opposite sign.
    side = scene.render.resolution_x
    row_length = side * 4
    pixels = array("f", [0]) * (row_length * side * views)
    with tempfile.TemporaryDirectory() as temporary:
        for direction in range(views):
            obj.rotation_euler.z = -direction * math.tau / views
            scene.render.filepath = str(Path(temporary) / f"{direction}.png")
            bpy.ops.render.render(write_still=True)
            image = bpy.data.images.load(scene.render.filepath)
            frame = array("f", [0]) * (row_length * side)
            image.pixels.foreach_get(frame)
            for y in range(side):
                start = (y * views + direction) * row_length
                pixels[start:start + row_length] = frame[y * row_length:(y + 1) * row_length]
            bpy.data.images.remove(image)
    atlas = bpy.data.images.new(path.stem, width=side * views, height=side, alpha=True)
    atlas.pixels.foreach_set(pixels)
    atlas.filepath_raw = str(path)
    atlas.file_format = "PNG"
    atlas.save()
    bpy.data.images.remove(atlas)
    obj.rotation_euler.z = 0


def export(name, generator, material, scene, camera):
    obj = generator().mesh(name)
    obj.data.materials.append(material)
    export_mesh(obj, OUTPUT / (name + ".glb"))
    place_camera(camera, FRAME)
    render_atlas(obj, scene, OUTPUT / (name + "-isometric.png"), VIEWS)
    if name == "pine":
        camera.location = (0, 0, 6)
        camera.rotation_euler = (0, 0, 0)
        camera.data.ortho_scale = 1.0
        scene.render.filepath = str(OUTPUT / "pine-topdown.png")
        bpy.ops.render.render(write_still=True)
        camera.data.ortho_scale = FRAME
    bpy.data.objects.remove(obj, do_unlink=True)


def artwork_scene():
    bpy.ops.object.select_all(action="SELECT")
    bpy.ops.object.delete()
    scene = bpy.context.scene
    scene.render.engine = "CYCLES"
    scene.cycles.device = "CPU"
    scene.cycles.samples = 12
    scene.render.resolution_x = scene.render.resolution_y = 192
    scene.render.resolution_percentage = 100
    scene.render.film_transparent = True
    scene.render.image_settings.file_format = "PNG"
    scene.render.image_settings.color_mode = "RGBA"
    scene.view_settings.view_transform = "Standard"
    camera = bpy.data.objects.new("Camera", bpy.data.cameras.new("Orthographic"))
    bpy.context.collection.objects.link(camera)
    scene.camera = camera
    camera.data.type = "ORTHO"
    camera.data.ortho_scale = FRAME
    material = bpy.data.materials.new("Baked scenery color")
    material.use_nodes = True
    nodes = material.node_tree.nodes
    emission = nodes.new("ShaderNodeEmission")
    colors = nodes.new("ShaderNodeVertexColor")
    colors.layer_name = "SceneryColor"
    material.node_tree.links.new(colors.outputs["Color"], emission.inputs["Color"])
    material.node_tree.links.new(emission.outputs["Emission"], nodes.get("Material Output").inputs["Surface"])
    return material, scene, camera


def main():
    OUTPUT.mkdir(parents=True, exist_ok=True)
    material, scene, camera = artwork_scene()
    for name, generator in (("oak", oak), ("birch", birch), ("pine", pine)):
        export(name, generator, material, scene, camera)


if __name__ == "__main__":
    main()

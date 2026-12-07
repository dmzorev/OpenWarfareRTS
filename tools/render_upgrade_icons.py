"""Render isometric upgrade cards from the GameAssets source models in Blender."""
import argparse
from pathlib import Path
import sys

import bpy
from mathutils import Vector

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("game_assets_models", type=Path)
args = parser.parse_args(sys.argv[sys.argv.index("--") + 1:])
library = args.game_assets_models.resolve()
output = Path(__file__).resolve().parents[1] / "sandbox/assets/icons/upgrades"
output.mkdir(parents=True, exist_ok=True)

bastion = "vehicles/bastion-destroyer"
frigate = "vehicles/faceted-frigate"
tracked = "vehicles/tracked-apc"
bunker = "buildings/infrastructure/bunker"
drones = "vehicles/combat-drones"


def clear_objects():
    for obj in list(bpy.data.objects):
        bpy.data.objects.remove(obj, do_unlink=True)


def import_model(path):
    before = set(bpy.data.objects)
    assert bpy.ops.import_scene.gltf(filepath=str(library / path)) == {"FINISHED"}, path
    added = set(bpy.data.objects) - before
    return added


def assemble(host, modules):
    assembly = import_model(host)
    for path, attachment in modules:
        module = import_model(path)
        root, = (obj for obj in module if obj.parent is None)
        if isinstance(attachment, str):
            root.parent = next(obj for obj in assembly if obj.name == attachment)
        else:
            root.location = attachment
        assembly.update(module)


def mount(path, part):
    return f"{path}/{part}/{part}.glb"


def lamp(name, center, offset, energy, size, color):
    data = bpy.data.lights.new(name, "AREA")
    data.energy, data.size, data.color = energy, size, color
    obj = bpy.data.objects.new(name, data)
    bpy.context.scene.collection.objects.link(obj)
    obj.location = center + Vector(offset)
    obj.rotation_euler = (-Vector(offset)).to_track_quat("-Z","Y").to_euler()


def draw(name, eye):
    scene = bpy.context.scene
    bpy.context.view_layer.update()
    geometry = [obj for obj in scene.objects if obj.type == "MESH" and not obj.hide_render]
    assert geometry, name
    graph = bpy.context.evaluated_depsgraph_get()
    points = [obj.matrix_world @ Vector(vertex) for mesh in geometry
              for obj in [mesh.evaluated_get(graph)] for vertex in obj.bound_box]
    direction = Vector(eye).normalized()
    rotation = (-direction).to_track_quat("-Z","Y")
    local = [rotation.inverted() @ v for v in points]
    low = Vector(tuple(min(v[i] for v in local) for i in range(3)))
    high = Vector(tuple(max(v[i] for v in local) for i in range(3)))
    center = rotation @ ((high + low) / 2)
    span = max(high.x-low.x, high.y-low.y)

    data = bpy.data.cameras.new("Icon camera")
    camera = bpy.data.objects.new("Icon camera", data)
    scene.collection.objects.link(camera)
    camera.location = center + direction * (span + 4)
    camera.rotation_euler = rotation.to_euler()
    data.type, data.ortho_scale = "ORTHO", span * 1.16
    scene.camera = camera

    lamp("Warm key", center, (-3,-4,6), 520, 4, (1,.91,.80))
    lamp("Cool fill", center, (4,-2,4), 390, 4, (.77,.88,1))
    lamp("Rim", center, (1,5,4), 390, 3.5, (.79,.87,1))
    scene.world = bpy.data.worlds.new("Icon studio")
    scene.world.use_nodes = True
    background = next(node for node in scene.world.node_tree.nodes if node.type == "BACKGROUND")
    background.inputs["Color"].default_value = (.61,.72,.90,1)
    background.inputs["Strength"].default_value = .5
    scene.render.engine = "CYCLES"
    scene.cycles.samples = 20
    scene.cycles.use_denoising = True
    scene.view_settings.view_transform = "Standard"
    render = scene.render
    render.resolution_x = render.resolution_y = 192
    render.resolution_percentage = 100
    render.film_transparent = True
    render.image_settings.file_format = "PNG"
    render.image_settings.color_mode = "RGBA"
    render.filepath = str(output / f"{name}.png")
    assert bpy.ops.render.render(write_still=True) == {"FINISHED"}, name


recipes = {
    "bastion-laser": (mount(bastion,"laser"), []),
    "bastion-missiles": (mount(bastion,"missile"), []),
    "bastion-railgun": (mount(bastion,"railgun"), []),
    "bastion-radar": (mount(bastion,"radar-ring"), []),
    "bastion-sonar": (mount(bastion,"radar-bar"), []),
    "bastion-ecm": (mount(bastion,"radar-array"), []),
    "bastion-helipad": (mount(bastion,"hull"), [
        (mount(bastion,"aft-flight-deck"),"AftSocket"), (mount(bastion,"artillery"),"TurretSocket")]),
    "bastion-cic": (mount(bastion,"hull"), [
        (mount(bastion,"aft-utility"),"AftSocket"), (mount(bastion,"artillery"),"TurretSocket")]),
    "torpedo-pods": (f"{frigate}/faceted-frigate-torpedo.glb", []),
    "apc-cannon": (f"{tracked}/tracked-apc-cannon.glb", []),
    "firing-ports": (f"{tracked}/tracked-apc-hull.glb", [(f"{tracked}/tracked-apc-turret.glb","TurretSocket")]),
    "bunker-expanded": (f"{bunker}/bunker.glb", []),
    "bunker-cannon": (f"{bunker}/bunker-cannon-turret.glb", []),
    "bunker-mixed": (f"{bunker}/bunker-mixed-turret.glb", []),
    "bunker-air-defense": ("vehicles/wheeled-artillery/wheeled-artillery-air-defense.glb", []),
    "mine-owned": ("buildings/infrastructure/mine/mine-upgraded.glb", []),
    "drone-grenade": (f"{drones}/quad-drone-hull.glb",
        [(f"{drones}/quad-drone-grenade-module.glb","TurretSocket"), (f"{drones}/drone-grenade.glb","GrenadeSocket")]),
    "drone-machinegun": (f"{drones}/ring-drone-hull.glb", [(f"{drones}/ring-drone-turret.glb","TurretSocket")]),
    "drone-kamikaze": ("vehicles/specialist-drones/kamikaze-drone.glb", []),
}

for icon, (host, modules) in recipes.items():
    clear_objects()
    assemble(host, modules)
    if icon in ("bastion-helipad", "bastion-cic"):
        eye = (-4, 6, 8)
    elif icon in ("apc-cannon", "firing-ports", "drone-machinegun", "drone-grenade"):
        eye = (5, 6, 7)
    else:
        eye = (5, -6, 7)
    draw(icon, eye)

bpy.ops.wm.open_mainfile(filepath=str(library / "buildings/production-buildings/factory/factory.blend"))
annex = bpy.data.objects["Heavy production annex"]
for obj in annex.children_recursive:
    obj.hide_render = False
    obj.hide_set(False)
for obj in list(bpy.context.scene.objects):
    if obj.type in ("CAMERA", "LIGHT"):
        bpy.data.objects.remove(obj, do_unlink=True)
bpy.context.scene.frame_set(1)
draw("factory-heavy", (5, -6, 7))

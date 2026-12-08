"""Install the GameAssets naval color/height atlases and generate SpriteFrames."""
import argparse
import hashlib
import json
from pathlib import Path
import shutil
import struct

ROOT = Path(__file__).resolve().parents[1]
ASSETS = "assets/units/isometric/naval"
RESOURCES = "resources/units/isometric/naval"
SOURCES = {
    "bow-ramp-ferry": "vehicles/transport-hovercraft/bow-ramp-ferry",
    "stern-ramp-shuttle": "vehicles/transport-hovercraft/stern-ramp-shuttle",
    "escort-corvette": "vehicles/corvettes/escort-monohull",
    "faceted-corvette": "vehicles/corvettes/faceted-low-profile-corvette",
    "corvette-turret": "vehicles/corvettes/deck-turret",
    "corvette-rocket-pod": "vehicles/corvettes/rocket-module",
    "low-profile-submarine": "vehicles/low-profile-submarine",
    "faceted-destroyer": "vehicles/faceted-destroyer/faceted-flush-deck-destroyer",
    "destroyer-turret": "vehicles/faceted-destroyer/destroyer-bow-turret",
    "naval-shipyard": "buildings/infrastructure/naval-shipyard",
    "naval-mine": "vehicles/naval-deployables/naval-mine",
    "sensor-buoy": "vehicles/naval-deployables/sensor-buoy",
    "naval-asw-tiltrotor": "vehicles/asw-tiltrotor/landed",
    "naval-asw-tiltrotor-hover": "vehicles/asw-tiltrotor/hover",
    "faceted-frigate-hull-torpedo": "vehicles/faceted-frigate/hull-torpedo",
    "naval-engineering-catamaran": "vehicles/engineering-catamaran/assembled",
    "naval-engineering-catamaran-hull": "vehicles/engineering-catamaran/hull",
    "naval-engineering-catamaran-crane": "vehicles/engineering-catamaran/crane",
    "naval-engineering-drone": "vehicles/engineering-catamaran/drone-flight",
}
CASCADE_PARTS = ("hull", "salvo", "ballistic", "cruise", "mast", "radar-base", "radar-head")
SOURCES.update({f"cascade-{part}": f"vehicles/cascade-cruiser/game-{part}" for part in CASCADE_PARTS})

# These atlases already start with the game's north-facing frame.
NORTH_FIRST = {
    "naval-shipyard",
    "naval-asw-tiltrotor",
    "naval-asw-tiltrotor-hover",
    "naval-engineering-catamaran",
    "naval-engineering-catamaran-hull",
    "naval-engineering-catamaran-crane",
    "naval-engineering-drone",
    *(f"cascade-{part}" for part in CASCADE_PARTS),
}

MODULES = {
    "escort-frigate": ("hull", "t-mast", "radar-base", "radar-antenna",
                       "aft-utility", "aft-flight-deck", "aa-turret"),
    "faceted-frigate": ("hull", "bow-turret", "mine-deck", "torpedo-pod", "survey-float"),
    "bastion-destroyer": ("hull", "railgun", "laser", "missile", "artillery",
                         "radar-ring", "radar-bar", "radar-array", "aft-utility", "aft-flight-deck"),
}
for ship, parts in MODULES.items():
    SOURCES.update({f"{ship}-{part}": f"vehicles/{ship}/{part}" for part in parts})


def png_size(file, color_type):
    data = file.read_bytes()[:29]
    if data[:8] != b"\x89PNG\r\n\x1a\n" or tuple(data[24:26]) != (8, color_type):
        raise ValueError(f"{file}: expected an 8-bit PNG of type {color_type}")
    return struct.unpack_from(">II", data, 16)


def sprite_frames(name, color_path, poses, width, height, fps=10.0):
    frames, animations = [], []
    for pose, rectangles in poses.items():
        count = len(rectangles)
        resource_prefix = pose.replace("-", "_")
        # Older vehicle source files face +Z at index zero. Game direction zero faces -Z.
        directions = rectangles if name in NORTH_FIRST else rectangles[count // 2:] + rectangles[:count // 2]
        for direction, facing in enumerate(directions):
            sequence = facing if isinstance(facing[0], list) else [facing]
            textures = []
            for phase, (x, y, w, h) in enumerate(sequence):
                if not (0 <= x < x+w <= width and 0 <= y < y+h <= height):
                    raise ValueError(f"{name}/{pose}-{direction} is outside the atlas")
                ident = f"{resource_prefix}_{direction}"
                if len(sequence) > 1:
                    ident = f"{ident}_{phase}"
                frames.append(f'[sub_resource type="AtlasTexture" id="{ident}"]\n'
                              f'atlas = ExtResource("1")\nregion = Rect2({x}, {y}, {w}, {h})\nfilter_clip = true\n')
                textures.append(f'{{"duration": 1.0, "texture": SubResource("{ident}")}}')
            animations.append('{"frames": [' + ', '.join(textures) + '], "loop": true, '
                              f'"name": &"{pose}-{direction}", "speed": {float(fps)}}}')
    return ('[gd_resource type="SpriteFrames" format=3]\n\n'
            f'[ext_resource type="Texture2D" path="res://{color_path}" id="1"]\n\n'
            + '\n'.join(frames) + '\n[resource]\nanimations = [' + ',\n'.join(animations) + ']\n')


def install(library, selected=()):
    assets = ROOT / "sandbox" / ASSETS
    resources = ROOT / "sandbox" / RESOURCES
    assets.mkdir(parents=True, exist_ok=True)
    resources.mkdir(parents=True, exist_ok=True)
    manifest_path = ROOT / "docs/assets/naval-art.json"
    manifest = json.loads(manifest_path.read_text()) if selected else {}
    for name, folder in SOURCES.items():
        if selected and name not in selected:
            continue
        source = library / folder
        layout = json.loads((source / "isometric.json").read_text())
        color, height = (source / layout[key] for key in ("color", "height"))
        size = png_size(color, 6)
        if png_size(height, 0) != size:
            raise ValueError(f"{name}: mismatched height and color atlases")
        poses = layout["frames"]
        if isinstance(poses, list):
            poses = {"stand": poses}
        elif name == "low-profile-submarine":
            poses = {"stand": poses["surface"], "submerged": poses["submerged"]}
        elif name == "naval-shipyard":
            poses = {"stand": poses["idle"], "working": poses["working"]}
        count = 4 if name == "naval-shipyard" else 32
        if any(len(frames) != count for frames in poses.values()):
            raise ValueError(f"{name}: expected {count} directions per pose")
        color_path = f"{ASSETS}/{name}.png"
        height_path = f"{ASSETS}/{name}-height.png"
        if name == "naval-shipyard":
            color_path = "assets/buildings/isometric/naval-shipyard-isometric.png"
            height_path = "assets/buildings/isometric/naval-shipyard-height.png"
        primary = {pose: frames for pose, frames in poses.items() if pose in ("stand", "working", "open")}
        for pose in ("recoil-left", "recoil-right"):
            if pose in poses:
                primary[pose] = [[stand, recoil, stand] for stand, recoil in zip(poses["stand"], poses[pose])]
        resource = sprite_frames(name, color_path, primary, *size, fps=layout.get("fps", 10.0))
        shutil.copyfile(color, ROOT / "sandbox" / color_path)
        shutil.copyfile(height, ROOT / "sandbox" / height_path)
        (resources / f"{name}.tres").write_text(resource)
        for pose, suffix in (("load", "ramp"), ("submerged", "submerged")):
            if pose in poses:
                alternate = sprite_frames(name, color_path, {"stand": poses[pose]}, *size)
                (resources / f"{name}-{suffix}.tres").write_text(alternate)
        metadata = source / "model.json"
        if not metadata.is_file():
            metadata = source.parent / "model.json"
        model = json.loads(metadata.read_text())
        manifest[name] = {
            "source": folder,
            "color_sha256": hashlib.sha256(color.read_bytes()).hexdigest(),
            "height_sha256": hashlib.sha256(height.read_bytes()).hexdigest(),
            "size": layout["sprite_size"],
            "pivot": layout["pivot"],
            "waterDraft": layout["water_draft"],
            "turretSocket": model.get("mount_in_blender"),
        }
        if layout.get("fps") is not None:
            manifest[name]["fps"] = layout["fps"]
            manifest[name]["framesPerFacing"] = len(poses["stand"][0])
        if layout.get("height_range", 2) != 2:
            manifest[name]["heightRange"] = layout["height_range"]
        if sockets := model.get("sockets_blender"):
            manifest[name]["sockets"] = sockets
    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_assets_models", type=Path, help="GameAssets/general-models")
    parser.add_argument("--asset", action="append", choices=SOURCES, default=[],
                        help="Install only these atlases and preserve the other manifest entries.")
    options = parser.parse_args()
    install(options.game_assets_models, options.asset)

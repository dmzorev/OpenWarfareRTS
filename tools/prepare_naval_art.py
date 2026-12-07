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
}


def png_size(file, color_type):
    data = file.read_bytes()[:29]
    if data[:8] != b"\x89PNG\r\n\x1a\n" or tuple(data[24:26]) != (8, color_type):
        raise ValueError(f"{file}: expected an 8-bit PNG of type {color_type}")
    return struct.unpack_from(">II", data, 16)


def sprite_frames(name, color_path, poses, width, height):
    frames, animations = [], []
    for pose, rectangles in poses.items():
        count = len(rectangles)
        # Vehicle source files face +Z at index zero. Game direction zero faces -Z.
        directions = rectangles if name == "naval-shipyard" else rectangles[count // 2:] + rectangles[:count // 2]
        for direction, rect in enumerate(directions):
            x, y, w, h = rect
            if not (0 <= x < x+w <= width and 0 <= y < y+h <= height):
                raise ValueError(f"{name}/{pose}-{direction} is outside the atlas")
            ident = f"{pose}_{direction}"
            frames.append(f'[sub_resource type="AtlasTexture" id="{ident}"]\n'
                          f'atlas = ExtResource("1")\nregion = Rect2({x}, {y}, {w}, {h})\nfilter_clip = true\n')
            animations.append('{"frames": [{"duration": 1.0, '
                              f'"texture": SubResource("{ident}")}}], "loop": true, '
                              f'"name": &"{pose}-{direction}", "speed": 10.0}}')
    return ('[gd_resource type="SpriteFrames" format=3]\n\n'
            f'[ext_resource type="Texture2D" path="res://{color_path}" id="1"]\n\n'
            + '\n'.join(frames) + '\n[resource]\nanimations = [' + ',\n'.join(animations) + ']\n')


def install(library):
    assets = ROOT / "sandbox" / ASSETS
    resources = ROOT / "sandbox" / RESOURCES
    assets.mkdir(parents=True, exist_ok=True)
    resources.mkdir(parents=True, exist_ok=True)
    manifest = {}
    for name, folder in SOURCES.items():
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
        primary = {pose: frames for pose, frames in poses.items() if pose in ("stand", "working")}
        resource = sprite_frames(name, color_path, primary, *size)
        for file, path in ((color, color_path), (height, height_path)):
            shutil.copyfile(file, ROOT / "sandbox" / path)
        (resources / f"{name}.tres").write_text(resource)
        for pose, suffix in (("load", "ramp"), ("submerged", "submerged")):
            if pose in poses:
                alternate = sprite_frames(name, color_path, {"stand": poses[pose]}, *size)
                (resources / f"{name}-{suffix}.tres").write_text(alternate)
        model = json.loads((source / "model.json").read_text())
        manifest[name] = {
            "source": folder,
            "color_sha256": hashlib.sha256(color.read_bytes()).hexdigest(),
            "height_sha256": hashlib.sha256(height.read_bytes()).hexdigest(),
            "size": layout["sprite_size"],
            "pivot": layout["pivot"],
            "waterDraft": layout["water_draft"],
            "turretSocket": model.get("mount_in_blender"),
        }
    (ROOT / "docs/assets/naval-art.json").write_text(json.dumps(manifest, indent=2) + "\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("game_assets_models", type=Path, help="GameAssets/general-models")
    install(parser.parse_args().game_assets_models)

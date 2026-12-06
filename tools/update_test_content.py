#!/usr/bin/env python3
"""Refresh the test catalogs intentionally, keeping the curated maps and manifests."""
from pathlib import Path
import shutil

ROOT = Path(__file__).resolve().parents[1]
CONTENT = ROOT / "sandbox" / "content"
TEST = CONTENT / "test"


def copy_tree(source: Path, destination: Path) -> None:
    if destination.exists():
        shutil.rmtree(destination)
    shutil.copytree(source, destination)


def main() -> None:
    copy_tree(CONTENT / "common" / "settings", TEST / "settings")

    for mode in ("topdown", "isometric"):
        source, snapshot = CONTENT / mode, TEST / mode
        for directory in ("units", "weapons", "ai", "start-sets"):
            copy_tree(source / directory, snapshot / directory)
        for name in ("terrain.yaml", "armor.yaml"):
            shutil.copy2(source / name, snapshot / name)

    copy_tree(CONTENT / "topdown" / "models", TEST / "topdown" / "models")
    print(f"Updated catalogs under {TEST.relative_to(ROOT)}")


if __name__ == "__main__":
    main()

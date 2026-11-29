#!/usr/bin/env python3
"""Regenerate the stable test snapshot in sandbox/content/test.

The snapshot is intentionally independent of live game content. Run this script
only when tests are meant to adopt new game definitions or maps; then review the
snapshot diff and the affected test expectations.
"""
from pathlib import Path
import shutil

ROOT = Path(__file__).resolve().parents[1]
CONTENT = ROOT / "sandbox" / "content"
TEST = CONTENT / "test"

MAPS = (
    "fixture.yaml",
    "skirmish.yaml",
    "crossroads.yaml",
    "riverside-station.yaml",
    "aviation.yaml",
    "compilation-fixture.mapsource.json",
)


def copy_file(source: Path, destination: Path) -> None:
    destination.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy2(source, destination)


def copy_tree(source: Path, destination: Path) -> None:
    if destination.exists():
        shutil.rmtree(destination)
    shutil.copytree(source, destination)


def write(path: Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def match_yaml(mode: str) -> str:
    start_set = f"test/{mode}/start-sets/infantry.yaml"
    return f"""Match:
  DefaultMap: test/common/maps/skirmish.yaml
  DefaultStartSet: test/common/start-sets/supply.yaml
  AiConfig: test/common/ai/skirmish-ai.yaml
  AiProfile: combined-arms-skirmish
  Maps:
    - Path: test/common/maps/fixture.yaml
      Title: Fixture
    - Path: test/common/maps/skirmish.yaml
      Title: Valley
    - Path: test/common/maps/crossroads.yaml
      Title: Crossroads
    - Path: test/common/maps/riverside-station.yaml
      Title: Riverside Station
    - Path: test/common/maps/aviation.yaml
      Title: Aviation
  StartingSets:
    - Path: test/common/start-sets/supply.yaml
      Title: Supply
    - Path: {start_set}
      Title: Infantry
"""


def main() -> None:
    if TEST.exists():
        shutil.rmtree(TEST)
    TEST.mkdir(parents=True)

    copy_tree(CONTENT / "common" / "units", TEST / "common" / "units")
    copy_tree(CONTENT / "common" / "models", TEST / "common" / "models")
    copy_tree(CONTENT / "common" / "weapons", TEST / "common" / "weapons")
    copy_file(CONTENT / "common" / "terrain.yaml", TEST / "common" / "terrain.yaml")
    for name in ("simulation.yaml", "sensor-ranges.yaml"):
        copy_file(CONTENT / "common" / "settings" / name, TEST / "common" / "settings" / name)
    copy_file(CONTENT / "common" / "ai" / "skirmish-ai.yaml", TEST / "common" / "ai" / "skirmish-ai.yaml")
    copy_file(CONTENT / "common" / "start-sets" / "supply.yaml", TEST / "common" / "start-sets" / "supply.yaml")
    for name in MAPS:
        copy_file(CONTENT / "common" / "maps" / name, TEST / "common" / "maps" / name)

    for mode in ("topdown", "isometric"):
        copy_tree(CONTENT / mode / "units", TEST / mode / "units")
        copy_file(CONTENT / mode / "start-sets" / "infantry.yaml", TEST / mode / "start-sets" / "infantry.yaml")
        write(TEST / mode / "settings" / "match.yaml", match_yaml(mode))
    copy_tree(CONTENT / "isometric" / "weapons", TEST / "isometric" / "weapons")

    write(TEST / "topdown" / "game.yaml", """Version: 1
Title: OpenWarfare RTS Test Topdown
Rules:
  - test/common/units
  - test/topdown/units
Terrain: [test/common/terrain.yaml]
Weapons: [test/common/weapons]
Models: [test/common/models]
Settings:
  - test/common/settings
  - test/topdown/settings
""")
    write(TEST / "isometric" / "game.yaml", """Version: 1
Title: OpenWarfare RTS Test Isometric
Rules:
  - test/common/units
  - test/isometric/units
Terrain: [test/common/terrain.yaml]
Weapons: [test/common/weapons, test/isometric/weapons]
Settings:
  - test/common/settings
  - test/isometric/settings
""")
    write(TEST / "README.md", """# Stable test content

This directory is a frozen snapshot of the content required by unit tests and
fast headless checks. Game changes under `common`, `topdown` or `isometric` do
not affect these files.

- `topdown/game.yaml` — full test catalog with models, for the bulk of unit tests.
- `isometric/game.yaml` — unit/weapon/terrain snapshot for isometric-specific tests;
  it intentionally has no Models because it is used by headless hosts.
- `common/` — copied rules, terrain, weapons, models, selected maps, start sets
  and the AI profile.
- `topdown/` and `isometric/` — copied mode-specific rules and start sets.

Regenerate deliberately with:

```sh
python3 tools/update_test_content.py
```

Then review the snapshot diff; tests may need new expectations when intentionally
adopting changed game data. Load a snapshot explicitly with:

```sh
./tools/dev.sh headless --mod=res://content/test/topdown/game.yaml --buildings --ticks=24
```
""")
    print(f"Updated {TEST.relative_to(ROOT)}")


if __name__ == "__main__":
    main()

# Stable test content

These frozen catalogs and maps support unit tests and fast headless checks.

- `topdown/` holds the test rules, weapons, models, terrain, AI and starting sets for the main test suite.
- `isometric/` holds a separate catalog for isometric gameplay checks.
- `settings/` holds the simulation and sensor settings used by both test catalogs.
- `maps/` holds curated map fixtures.

To deliberately adopt live catalog changes, run:

```sh
python3 tools/update_test_content.py
```

Review the snapshot diff and update the affected expectations. Edit the map fixtures separately. To launch a snapshot:

```sh
./tools/dev.sh headless --mod=res://content/test/topdown/game.yaml --buildings --ticks=24
```

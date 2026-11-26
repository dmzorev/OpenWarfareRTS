# Stable test content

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

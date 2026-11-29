# Проверка 054: режимы контента

Дата: 26 ноября 2026 года.

| Проверка | Результат |
| --- | --- |
| `mods.yaml` | `Default: isometric`, объявлены `isometric` и `topdown`; манифесты и файлы существуют |
| Изоляция | источники изометрического и top-down манифестов лежат только в `common/` и собственной директории |
| Gameplay fingerprint | top-down `6C777255CB20E11B0DDEB4ACE06331BEA147D6806BC89D9F18A0290ADF5A6DD8`, isometric `82A683DDC2C40837DACCF00A124BFD84F9C86B61CD9DBF6DBCDDB19CFDE85D46` — совпали с baseline |
| Headless «Долина», тик 3 | top-down `3F1947C25B2E1A7EB4E676F4221A762B934897AF8740B556FCB1DBDD39B5FFFC`, isometric `169BF7F5F58FAF0A70C7F47D4FECD89CE7EC4FEF8E284838976A678B6EF0C346` |
| `--mod` | `--mod=topdown`, `--mod=isometric`, `res://content/labs/...` и отсутствие `--mod` разрешаются корректно |
| Sandbox `--verify` | без `--mod` печатает изометрический fingerprint; с `--mod=topdown` — прежний |
| Scene maps | bundles и обе compiled-карты «Базальтовых террас» переизданы; `--check-scene-maps` проходит полностью |
| Tests | `tools/dev.sh test`: 394 OpenWarfare RTS, 88 Network, 20 DeclarativeContent; 8 AI-проверок падали и до изменения |
| Godot-проверки | `--verify-buildings`, `--verify-presentation`, `--verify-sensors`, `--verify-fog`, `--verify-fog-match`, `--verify-skirmish`, `--verify-rts-controls`, `--verify-ramps`, `--verify-aviation`, `--verify-match-setup`, scene-map и authoring-проверки проходят в изометрии; top-down повторно проверен для buildings/presentation/skirmish/fog/sensors |
| Известный долг | `--verify-actions` и AI-проверки падали до изменения контента; они не относятся к раскладке режимов |

Команды:

```sh
./tools/dev.sh run --verify
./tools/dev.sh run --mod=topdown --verify
./tools/dev.sh headless --mod=isometric --map=common/maps/skirmish.yaml --ticks=3
./tools/dev.sh headless --mod=topdown --map=common/maps/skirmish.yaml --ticks=3
./tools/dev.sh run --check-scene-maps
./tools/dev.sh verify-authoring
./tools/dev.sh test
```

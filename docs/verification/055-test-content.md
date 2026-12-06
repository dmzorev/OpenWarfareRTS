# Проверка 055: стабильный тестовый контент

Дата: 26 ноября 2026 года.

| Проверка | Результат |
| --- | --- |
| Снимок | `test/topdown/game.yaml` загружает units/models; `test/isometric/game.yaml` загружает units/weapons без Models |
| Изоляция | все источники тестовых манифестов начинаются с `test/`; живой `common` не участвует |
| Тестовая карта | `test/test/maps/skirmish.yaml` + `test/isometric/start-sets/supply.yaml` дают 14 сущностей |
| Моды | `test` отсутствует в `mods.yaml`; playable-режимы остаются `isometric` и `topdown` |
| Headless | `--mod=res://content/test/topdown/game.yaml --buildings --ticks=2` и изометрический `--showcase` проходят |
| Unit tests | `tools/dev.sh test`: 394 OpenWarfare RTS, 88 Network, 20 DeclarativeContent; 8 AI-проверок падали и до изменения |

Команды:

```sh
python3 tools/update_test_content.py
./tools/dev.sh headless --mod=res://content/test/topdown/game.yaml --buildings --ticks=2
./tools/dev.sh headless --mod=res://content/test/isometric/game.yaml --showcase --ticks=1
./tools/dev.sh test
```

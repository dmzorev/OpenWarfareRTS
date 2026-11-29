# Проверка 056: туннели и порталы

Дата: 27 ноября 2026 года. [Решение](../decisions/056-tunnels-and-portals.md).

| Проверка | Результат |
| --- | --- |
| Сборка | `./tools/dev.sh build` — без ошибок и предупреждений |
| Транзитные unit-тесты | `dotnet run --project tests/OpenWarfareRTS.Tests -- --filter=Transit` — 8 проверок пройдено |
| Сеть по умолчанию и карта | `TransitMapChecks` проверяет `tunnels`/`portals`, все `SpeedMode`, независимые сети, round-trip формата 7 и отказ неверной сети |
| Скорость и маршрут | `Transit: speed, route choice, ownership, chained group moves, destruction and snapshot` — 52/13/13/2 тика, цепочка двух сетей на группе |
| Фиксированные тики | Портал `FixedTicks` с `Speed: 5` проходит за 5 тиков при расстоянии 2 и 14 клеток; `tickPassTicks = 5` |
| Headless | `./tools/dev.sh headless --transit --workers=1` и `--workers=4 --reverse-jobs` дают одинаковые `Hash` |
| Снимок | В сценарии снимок восстанавливает скрытую поездку, оба разрушенных конца и продолжение после ремонта |
| Godot статический | `./tools/dev.sh run --verify` — `OPENRTS_PREVIEW:10000`, content fingerprint `0F1167CB240C5B6DAC0946B1CF69F522372DD19CDBFFD0CBD4158EB6611A9711` |
| Godot skirmish UI | `./tools/dev.sh run --verify-skirmish` — `OPENRTS_SKIRMISH:players, capture bar, construction, supply truck, mine blueprint, layout parity and camera focus passed` |
| Godot main menu | `./tools/dev.sh verify-menu` — `OPENRTS_MENU_PASS: main, skirmish, multiplayer, map catalog, advanced/settings, start exchange, AI and closed slots` |
| Полный набор | 402 OpenRTS-проверки пройдено, 8 AI-проверок падали и до изменения (зафиксировано в [055](055-test-content.md)); транзитные проверки в полном прогоне проходят |

Команды сценария:

```sh
./tools/dev.sh headless --transit --workers=1
./tools/dev.sh headless --transit --workers=4 --reverse-jobs
dotnet run --project tests/OpenWarfareRTS.Tests --no-build --no-launch-profile -- --filter=Transit
```

Headless-вывод:

```text
{"normalTicks":52,"boostedTicks":13,"fixedTicks":13,"portalTicks":2,"tickPassTicks":5,"Hash":"1B8F9C42B008A66440033135365E3760C2E6EF7866917E4F25FC1E9FB2063119"}
```

Для фиксированного прохода на существующем портале достаточно задать в YAML:

```yaml
Transit: { Network: portals, Kind: Portal, SpeedMode: FixedTicks, Speed: 5 }
```

Godot при первом запуске может писать ошибки сохранения `editor_settings`/лога в пользовательский каталог при ограниченном доступе к `~/Library`; движок, загрузка контента и проверка при этом завершаются успешно.

Новые `basalt-terraces*.ortmap.json` и scene-map артефакты пересобраны из-за смены fingerprint каталога после добавления `tunnel-entrance`. Старые артефакты сохранены для существующих повторов.

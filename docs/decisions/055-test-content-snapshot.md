# 055. Стабильный тестовый контент

Дата: 26 ноября 2026 года. Статус: реализовано.

`sandbox/content/test/` — намеренно замороженный снимок данных, нужных unit-тестам и быстрым headless-прогонам. Живые `common`, `topdown` и `isometric` могут меняться, не ломая ожидания тестов.

```text
sandbox/content/test/
  topdown/game.yaml      # полный top-down каталог с Models
  isometric/game.yaml    # headless-каталог: units/weapons/terrain/settings
  settings/              # Simulation и SensorRanges для обоих снимков
  maps/                  # зафиксированные тестовые карты
  topdown/ isometric/    # отдельные правила, terrain, броня, оружие, стартовые наборы и ИИ
```

`test/topdown/game.yaml` используется большинством unit-тестов и включает `Models`, поэтому проверки привязок моделей работают на стабильном снимке. `test/isometric/game.yaml` не содержит `Models`: он предназначен для headless-проверок каталога и не изображает игровую сцену. Effects не копируются; unit-тестам они не нужны.

Снимок не объявлен в [mods.yaml](../../sandbox/content/mods.yaml) и не является игровым режимом. Для явного запуска:

```sh
./tools/dev.sh headless --mod=res://content/test/topdown/game.yaml --buildings --ticks=24
./tools/dev.sh headless --mod=res://content/test/isometric/game.yaml --showcase --ticks=1
```

## Генерация

`tools/update_test_content.py` обновляет каталоги снимков из одноимённых игровых режимов и копирует настройки симуляции. Тестовые карты и манифесты обновляются вручную.

```sh
python3 tools/update_test_content.py
```

После обновления нужно просмотреть diff снимка и при необходимости поправить ожидания тестов. Снимок не подстраивается под игру автоматически.

## Разделение тестов

- `tests/OpenWarfareRTS.Tests/TestContent.cs` и `tests/OpenWarfareRTS.Network.Tests/TestContent.cs` читают `sandbox/content/test/...`.
- `tests/OpenWarfareRTS.Tests/LiveContent.cs` читает живой `sandbox/content` и используется только проверками самих игровых манифестов: `ConfigurationChecks` про mods, Presentation/ModelOverrides, live-каталоги и эффекты.
- Остальные тесты, которым нужен полный каталог, карты или AI, используют `TestContent`.

Configuration check проверяет, что все источники тестовых манифестов начинаются с `test/`, snapshot-каталоги загружаются, тестовая карта со стартовым набором даёт прежние 14 сущностей, а `test` отсутствует среди playable-модов.

## Совместимость

На момент создания снимок совпадал с живым контентом: top-down fingerprint `6C7772…`, isometric `82A683…`. Это не обязательство на будущее: после изменения игры fingerprints тестового снимка остаются прежними, пока его не перегенерируют.

[Проверка](../verification/055-test-content.md).

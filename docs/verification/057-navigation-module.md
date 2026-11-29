# 057. Модуль навигации: проверки

27 ноября 2026 года. Проверка [ADR 057](../decisions/057-navigation-module.md) и [исследования границы](../research/navigation-layers/module-boundary.md). Изменение структурное: игровые правила и форматы не менялись.

## Сборка и тесты

| Проверка | Результат |
| --- | --- |
| `./tools/dev.sh build` | Успех, 0 предупреждений, 0 ошибок |
| `./tools/dev.sh test` | **442 OpenWarfare RTS passed, 0 failed**; 88 network, 20 DeclarativeContent |
| `./tools/dev.sh test --filter='Navigation'` | 19/19 navigation-проверок, включая новые module checks |
| Baseline `c2bad75` в отдельном worktree | **402 passed, 8 failed**; те же 8 AI/skirmish-проверок |
| `tools/verify.py` | Остановлен на тех же 8 pre-existing тестах и ошибке записи `user://logs`; не регрессия модуля |

8 падающих проверок относятся к AI/skirmish (дубликат `rocketeer` в тестовом контенте, состав производства, групповой hold) и воспроизводятся на baseline. После выделения модуля добавились две проверки, поэтому passed вырос на 2.

## Границы

Новые проверки `NavigationModuleChecks`:

- сборка `OpenWarfareRTS.Navigation` ссылается только на `OpenWarfareRTS.Core` и рантайм, не на Gameplay/Content/AI/Network/Godot;
- `NavigationProfiles` не принимает `UnitDefinition`.

`OpenWarfareRTS.Navigation` не содержит `using`/типов Gameplay, Content, Godot или AI. Временный `InternalsVisibleTo("OpenWarfareRTS.Gameplay")` описан в ADR как мост для legacy internal API; его сужение — после L1/L2.

## Поведение и форматы

| Проверка | Результат |
| --- | --- |
| Content fingerprint | `F1808D19126ECD920B02C05D35B3CA3A77CC2DCBA49688ED339BFD20C4090047` — текущий после `Pathfinding: AirDirect`; baseline до air-профиля — `0F1167CB…A9711` |
| Headless navigation 10 000 / 256 ticks, 1 worker | `StateHash 0B736F5930BDFF36B9C7008BC180A6B7CE9178948B6D3709AA39D532E05F2E2A` |
| То же, 4 workers + `--reverse-jobs` | Тот же хеш |
| Godot `--verify-simulation --fps=120 --workers=4` | Тот же хеш |
| Snapshot/replay/network tests | 88 network checks, включая runtime snapshot/rejoin, прошли |
| 10 000 navigation parity | 1/2/4 workers и reverse execution совпали |

Форматы `catalog10/direct10/nav14` (21 для зарегистрированного планировщика) не менялись; golden traces/snapshot-проверки прошли.

## Ограничения

- Полный `tools/verify.py` не завершён из-за 8 pre-existing AI-проверок и ошибки записи пользовательских настроек Godot в текущем окружении; это не относится к навигационному модулю.
- `scene-map-pack` также остановился на записи `editor_settings-4.7.tres` в `~/Library/Application Support/Godot`; сборка sandbox и загрузка Navigation в Godot headless прошли.
- Сравнительных замеров производительности до/после нет: перенос не меняет алгоритмы/форматы; L0/L1 — отдельная работа.

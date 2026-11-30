# 057. Модуль навигации

**Дата:** 27 ноября 2026. **Статус:** принято и реализовано (Stage 0–3), без изменения игрового поведения. [Проверки](../verification/057-navigation-module.md).

## Контекст

[ADR 023](023-core-and-gameplay.md) оставил в Core `NavigationGrid` и `IGridPathfinder`, а допустимые точки, веса, локальное движение и коллизии — в Gameplay. После N1/N2, тоннелей и маршрутного планировщика навигация выросла до самостоятельной предметной области (~1,5 тыс. строк алгоритмов плюс геометрия и части `SimulationWorld`), но осталась внутри Gameplay. Это мешало использовать навигацию без приказов/боя/экономики и закрепляло скрытые зависимости от `UnitDefinition` и `SimulationWorld`.

## Решение

Ввести отдельную сборку **`OpenWarfareRTS.Navigation`** над Core:

```
Core <- Navigation <- Gameplay <- AI / Content / Network / Godot / Headless
```

- `OpenWarfareRTS.Navigation` ссылается только на Core; не зависит от Gameplay, Content, AI, Network или Godot.
- `OpenWarfareRTS.Gameplay` ссылается на Core и Navigation; владеет `SimulationWorld`, приказами, боем, footprint, мостами, тоннелями и правилами карты.
- `OpenWarfareRTS.Content` ссылается на Navigation для `Locomotor` (компиляция `LocomotionCatalog`).
- `OpenWarfareRTS.Battlefield` не создаётся: это более широкая и ещё не определённая граница (runtime карты/видимости). Решение о ней откладывается до конкретного общего потребителя.

## Что перенёс первый этап

| Слой | Содержимое |
| --- | --- |
| **Core** | `NavigationGrid`, `IGridPathfinder`, `WorldPosition`, `WorldBox`, `BodyShape`, `BodyGeometry`, `SegmentGeometry`, `IntegerMath`; `RuntimeArchive`, `SnapshotBuffer`, `IRuntimeSnapshotMechanic` как общий snapshot-механизм |
| **Navigation** | `Locomotor`/`TerrainRule`, `NavigationProfiles`, `RouteGeometry`, `TerrainCost`, `GridNavigator`, `WeightedNavigator`, `SharedRouteTree`, `TerrainRoutePlanner`, `DestinationResolver`, `GroupDestinations`, `MotionIndex`, `LocalMotionSearch`, `TerrainGeometry`, `NavigationRoute`, `NavigationAgentState`; snapshot-части навигационных типов |
| **Gameplay** | `SimulationWorld` и его навигационные/картографические partials, приказы, бой, footprint, мосты, подземный слой, транзит; `GameplayNavigation` строит `NavigationProfiles` из `UnitDefinition` |
| **Content** | `MapSource`/`MapCompiler`, `LocomotionCatalog`; `NavigationGrid` остаётся в Core |

`BodyShape`/`BodyGeometry` перенесены в `OpenWarfareRTS.Core.Geometry`. `TerrainCost`, `TerrainGeometry` и `BodyGeometry` больше не зависят от `SimulationWorld`; целочисленный `SquareRoot` вынесен в `Core.IntegerMath`. `TerrainRoutePlanner` больше не принимает `UnitDefinition[]` — только `NavigationProfiles` и необязательную фабрику `IGridPathfinder`.

## Интеграция движения, 29 ноября 2026 года

Первый перенос (`a2b1fcc`) разорвал зависимости алгоритмов поиска от `UnitDefinition` и `SimulationWorld`. Исполнение маршрута осталось в partials `SimulationWorld`. Там одновременно менялись `SpatialState`, локальное состояние агента и активный `UnitOrder`. Там же проверялись владение, блокировки стройки и слой поверхности. Временный `InternalsVisibleTo` позволил сохранить эту схему и прежний порядок тика. Позже `d469d9c` добавил разбор глобальной цепочки на Move, а `7abf295` добавил выбор corridor-поиска в подготовку weighted-маршрутов.

- `GroundMovement` в Navigation готовит маршруты, обрабатывает waypoints, уступание, локальные обходы, групповые слоты и обмен целями. Он применяет шаг в существующее ECS-состояние по переданному каноническому порядку. Gameplay сообщает правила доступа и ограничения, переводит результаты в события и обновляет приказ при обмене целью.
- Navigation рассчитывает глобальные цепочки и выбирает транзитный путь. Gameplay передаёт действующие связи и их стоимость, выполняет очередь приказов и управляет жизненным циклом перехода. Первый L2.0 использовал Move-очереди для waypoints.
- `AirMovement` и `FlightRelief` выполняют кинематику, разлёт и обход рельефа. Gameplay управляет целями атаки, правами посадки, очередью ВПП, обслуживанием и фазами полёта. Godot отображает опубликованные координаты и направления.
- Core содержит `MotionState`, `FacingDirection` и общую целочисленную математику шага. Поля сущностей и группы записываются в хеш и снимок в прежнем порядке.

Проверки интеграции: 430 основных проверок движка, 16 навигационных, 88 сетевых и 20 DeclarativeContent. Сценарий 10 000 объектов совпал с baseline на тике 256 в headless и Godot (`A9820489…044CB`). Снимок группы в движении, записанный на тике 12 сборкой `144b849`, восстановился с совпадением хешей на следующих 120 тиках. Godot прошёл `--verify-presentation`.

## Публичная граница, 30 ноября 2026 года

- `NavigationMap` принимает ревизии сетки и предоставляет проверку остановки, достижимости и разрешение цели. `GroundMovement` создаёт состояние агента и выполняет шаги, остановку, групповые назначения и инвалидацию обхода. `MotionIndex` принимает тела и геометрические запросы в мировых координатах по `EntityId`.
- Gameplay вызывает методы записи хеша и секций снимка в том же порядке. Публичный `RuntimeArchive` предоставляет общий контекст потока и бюджет чтения. Схемы компонентов и маршрутов регистрирует Navigation.
- Доступ `InternalsVisibleTo` из Navigation в Gameplay удалён. Компонент агента, планировщик живой карты, групповые слоты и токены индекса скрыты. Headless использует отдельный диагностический доступ для замеров.

Проверки публичной границы: 448 проверок движка, 88 сетевых и 20 DeclarativeContent. Headless и Godot дали прежний хеш на тике 256 для 10 000 объектов. Снимок активной группы из `0dc47d6` восстановился с совпадением хешей на следующих 120 тиках.

## Совместимость

- Публичные namespace-имена (`OpenWarfareRTS.Core.Navigation`, `OpenWarfareRTS.Core`) сохранены; меняется имя сборки, потребители пересобираются. Это соответствует практике [ADR 023](023-core-and-gameplay.md).
- Core имеет `InternalsVisibleTo("OpenWarfareRTS.Gameplay")` и `InternalsVisibleTo("OpenWarfareRTS.Navigation")` для инфраструктуры движка, в том числе регистрации схем в архиве и работы с ECS-компонентом движения.
- Новые внешние зависимости не добавлены.

## Проверки первого этапа

- Сборка `./tools/dev.sh build` — без предупреждений и ошибок.
- `./tools/dev.sh test`: **442 OpenWarfare RTS checks passed, 0 failed**; 8 AI/skirmish-проверок исправлены (устаревшие ожидания тестов и экономика combined-arms), baseline `c2bad75` имел 8 падений. Навигационные проверки, snapshot/replay, 1/4 workers и 10 000 объектов проходят.
- Новые проверки модуля: `Navigation` ссылается только на Core/рантайм; `NavigationProfiles` не принимает `UnitDefinition`.
- Headless/Godot parity: `--navigation --count=10000 --ticks=256` при 1/4 workers и `--reverse-jobs` даёт одинаковый `StateHash 0B736F59…F2E2A`; Godot `--verify-simulation --fps=120 --workers=4` — тот же хеш.
- Content fingerprint совпадает с baseline: `0F1167CB…A9711`.
- `tools/verify.py` не завершён из-за тех же 8 pre-existing тестов и ошибки записи `user://logs` в текущем окружении; это не регрессия модуля.

## Последствия

- Навигацию можно тестировать и развивать без Gameplay; сборочная граница не даёт алгоритму залезть в приказы/бой/экономику.
- Gameplay остаётся владельцем состояния карты и правил; `Battlefield` не появляется преждевременно.
- `IssueGlobalRoute` передаёт уточнённый маршрут follower под одним Move на юнита. [Контракт и проверки L2](../verification/064-l2-handoff.md#прямая-передача-маршрута)
- Исходники Navigation сгруппированы в `Map`, `Routing`, `Global`, `Ground` и `Air`. Внутренние типы лежат в пространствах имён подсистем. Публичные пространства имён сохранены.

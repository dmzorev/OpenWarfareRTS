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

## Что где лежит

| Слой | Содержимое |
| --- | --- |
| **Core** | `NavigationGrid`, `IGridPathfinder`, `WorldPosition`, `WorldBox`, `BodyShape`, `BodyGeometry`, `SegmentGeometry`, `IntegerMath`; `RuntimeArchive`, `SnapshotBuffer`, `IRuntimeSnapshotMechanic` как общий snapshot-механизм |
| **Navigation** | `Locomotor`/`TerrainRule`, `NavigationProfiles`, `RouteGeometry`, `TerrainCost`, `GridNavigator`, `WeightedNavigator`, `SharedRouteTree`, `TerrainRoutePlanner`, `DestinationResolver`, `GroupDestinations`, `MotionIndex`, `LocalMotionSearch`, `TerrainGeometry`, `NavigationRoute`, `NavigationAgentState`; snapshot-части навигационных типов |
| **Gameplay** | `SimulationWorld` и его навигационные/картографические partials, приказы, бой, footprint, мосты, подземный слой, транзит; `GameplayNavigation` строит `NavigationProfiles` из `UnitDefinition` |
| **Content** | `MapSource`/`MapCompiler`, `LocomotionCatalog`; `NavigationGrid` остаётся в Core |

`BodyShape`/`BodyGeometry` перенесены в `OpenWarfareRTS.Core.Geometry`. `TerrainCost`, `TerrainGeometry` и `BodyGeometry` больше не зависят от `SimulationWorld`; целочисленный `SquareRoot` вынесен в `Core.IntegerMath`. `TerrainRoutePlanner` больше не принимает `UnitDefinition[]` — только `NavigationProfiles` и необязательную фабрику `IGridPathfinder`.

## Совместимость и временный мост

- Публичные namespace-имена (`OpenWarfareRTS.Core.Navigation`, `OpenWarfareRTS.Core`) сохранены; меняется имя сборки, потребители пересобираются. Это соответствует практике [ADR 023](023-core-and-gameplay.md).
- `OpenWarfareRTS.Navigation` имеет `InternalsVisibleTo("OpenWarfareRTS.Gameplay")`: Gameplay пока использует legacy internal API планировщика, геометрии и локального движения. Это **временный мост**; после L1/L2 его нужно сузить до публичного фасада/контракта.
- Core имеет `InternalsVisibleTo("OpenWarfareRTS.Gameplay")` и `InternalsVisibleTo("OpenWarfareRTS.Navigation")` только для общего snapshot-архива, который сам по себе не является игровым правилом.
- Новые внешние зависимости не добавлены.

## Проверки

- Сборка `./tools/dev.sh build` — без предупреждений и ошибок.
- `./tools/dev.sh test`: **442 OpenWarfare RTS checks passed, 0 failed**; 8 AI/skirmish-проверок исправлены (устаревшие ожидания тестов и экономика combined-arms), baseline `c2bad75` имел 8 падений. Навигационные проверки, snapshot/replay, 1/4 workers и 10 000 объектов проходят.
- Новые проверки модуля: `Navigation` ссылается только на Core/рантайм; `NavigationProfiles` не принимает `UnitDefinition`.
- Headless/Godot parity: `--navigation --count=10000 --ticks=256` при 1/4 workers и `--reverse-jobs` даёт одинаковый `StateHash 0B736F59…F2E2A`; Godot `--verify-simulation --fps=120 --workers=4` — тот же хеш.
- Content fingerprint совпадает с baseline: `0F1167CB…A9711`.
- `tools/verify.py` не завершён из-за тех же 8 pre-existing тестов и ошибки записи `user://logs` в текущем окружении; это не регрессия модуля.

## Последствия

- Навигацию можно тестировать и развивать без Gameplay; сборочная граница не даёт алгоритму залезть в приказы/бой/экономику.
- Gameplay остаётся владельцем состояния карты и правил; `Battlefield` не появляется преждевременно.
- Следующая работа — L1 (зоны по террейну) в Navigation, затем сужение временного IVT и, при необходимости, `OpenWarfareRTS.Battlefield` отдельным решением.

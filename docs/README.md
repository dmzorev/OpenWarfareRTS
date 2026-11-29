# Документация OpenWarfare RTS

## Как пользоваться движком и полигонами

- [Сборка и проверки](development.md) — окружение, команды, замеры и настройка игрового контента.
- [Создание и запуск карт](map-authoring.md) — YAML, редактор Godot, сборка 2D-карт и 3D bundles, запуск с записью повтора.
- [Игровые полигоны](sandbox.md) — режимы и `mods.yaml`, Skirmish, управление, ИИ и диагностические сценарии.
- [Режимы контента](decisions/054-content-modes.md) — `common`/`isometric`/`topdown`, зависимости и запуск по ID.
- [Стабильный тестовый контент](decisions/055-test-content-snapshot.md) — `content/test`, генератор снимка и разделение live/unit-проверок.
- [Генератор переходов рельефа](../tools/prepare_terrain_transitions.md) — команды и параметры атласов.
- [Сеть и повторы](../src/OpenWarfareRTS.Network/README.md) — lockstep, лобби, WAN, переподключение и поиск матчей.
- [Графика](assets/README.md) — происхождение ассетов, лицензии и подготовка ресурсов.

## Устройство и развитие

- [Архитектура](architecture.md) · [План разработки](plan.md) · [Внешние референсы](references.md).
- [Симуляция и фиксированный тик](decisions/002-simulation.md) · [Граница Core и Gameplay](decisions/023-core-and-gameplay.md) · [ECS](research/ecs-selection/README.md) · [Подключаемые механики](research/mechanic-modularity/README.md).
- [Навигация](research/navigation-layers/README.md) · [Модуль навигации](decisions/057-navigation-module.md) · [L0 baseline](verification/058-navigation-baseline.md) · [L1 zones](verification/059-navigation-zones.md) · [L1.5 chokepoints](verification/060-navigation-chokepoints.md) · [L1.5 cache](verification/061-navigation-cache.md) · [portals](verification/062-portal-navigation.md) · [L1.5b cache/middle](verification/063-l15b.md) · [L2 handoff](verification/064-l2-handoff.md) · [Групповое движение](research/rts-group-navigation/README.md) · [Приказы](decisions/010-orders-and-controls.md) · [Геометрия зданий](decisions/012-buildings-and-geometry.md).
- [Слои карты и переходы](research/layered-maps/README.md) · [Мосты и тоннели](research/bridges-and-tunnels/README.md) · [Транзитные сети](decisions/056-tunnels-and-portals.md).
- [Оружие и снаряды](decisions/011-weapons-and-projectiles.md) · [Авиация](decisions/032-aviation-and-target-categories.md) · [Способности и производство](decisions/013-actions-and-production.md) · [Экономика и захват](decisions/020-players-economy-capture.md).
- [Интеграция Godot](research/godot-integration/README.md) · [Компиляция карт](research/map-compilation/README.md) · [3D-рельеф](research/3d-terrain/README.md) · [Сетевые исследования](research/networking/README.md).

Полные списки хранятся в каталогах [решений](decisions/), [исследований](research/) и [отчётов о проверках](verification/).

## Зависимости и лицензии

OpenWarfare RTS — самостоятельная реализация под [MIT](../LICENSE). Совместимость с API, модами, форматами и реплеями OpenRA вне области проекта. OpenRTSv1 служит исследовательским референсом. GPL-код референсов в ядре OpenWarfare RTS отсутствует.

ECS использует Frent 0.9.1-beta. [Лицензия Frent](vendor/frent-license.txt) · [Решение о внедрении ECS](decisions/014-ecs-foundation.md).

MIT-библиотека DeclarativeContent перенесена из Hyperfleets с тестами и уведомлением о лицензии. Репозиторий содержит библиотеку целиком, вместе с данными о версии импорта. [Исходники](../libs/DeclarativeContent/) · [Происхождение и SHA-256](vendor/declarative-content.json).

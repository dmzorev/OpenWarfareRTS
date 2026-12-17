# Документация OpenWarfare RTS

## Работа с движком

- [Сборка, тесты и замеры](development.md)
- [Создание и запуск карт](map-authoring.md)
- [Ветеранство и модификаторы урона](veterancy.md) · [Состояния от местности](terrain-conditions.md) · [Бонусы оружия](weapon-bonuses.md)
- [Игровые полигоны и управление](sandbox.md)
- [Сеть и повторы](../src/OpenWarfareRTS.Network/README.md)
- [Подготовка, происхождение и лицензии графики](assets/README.md) · [Генератор переходов рельефа](../tools/prepare_terrain_transitions.md)

## Устройство и ближайшие работы

[Архитектура](architecture.md) описывает действующие границы и потоки данных. [Ближайшие работы](plan.md) объединяют подготовку SDK 1.0, навигацию и интеграцию Godot. У каждой работы в общем плане указан проверяемый результат.

| Тема | Контракты и состояние |
| --- | --- |
| Подготовка 1.0 | [Срез после этапа 15](research/release-1.0/status-after-15.md) · [Проверки этапа 15](verification/after-stage-15.md) · [Внешние модули и повторы](verification/stage-16.md) · [Исход партии](verification/stage-17.md) · [Сдача и реванш](verification/stage-18.md) · [Сохранения](verification/stage-19.md) · [Фракции](verification/stage-20.md) · [План с этапа 16](research/release-1.0/roadmap.md) · [Регистрация расширений](../src/OpenWarfareRTS.Game/README.md) |
| Симуляция | [Тик и команды](decisions/002-simulation.md) · [Core и Gameplay](decisions/023-core-and-gameplay.md) · [ECS](decisions/019-ecs-integration.md) |
| Правила игры | [Приказы](decisions/010-orders-and-controls.md) · [Бой](decisions/011-weapons-and-projectiles.md) · [Способности и производство](decisions/013-actions-and-production.md) · [Экономика](decisions/020-players-economy-capture.md) |
| Навигация | [Граница модуля](decisions/057-navigation-module.md) · [Состояние и план](research/navigation-layers/roadmap.md) · [Геометрия](decisions/012-buildings-and-geometry.md) · [Мосты и транзит](decisions/056-tunnels-and-portals.md) · [Исследование и проект локомоторов](research/locomotors/README.md) |
| Карты и данные | [Компиляция карты](decisions/047-map-compilation.md) · [Режимы контента](decisions/054-content-modes.md) · [Тестовый снимок контента](decisions/055-test-content-snapshot.md) |
| Godot | [Bundle сцены](decisions/050-godot-scene-map-bundle.md) · [Canvas-пилот](research/godot-integration/stage-c-plan.md) |

[Архитектурные решения](decisions/) фиксируют принятые контракты. [Отчёты](verification/) содержат сценарии, результаты и условия замеров. [Исследования](research/) и [внешние референсы](references.md) объясняют варианты. [Архив](archive/README.md) содержит материалы завершённых работ.

## Зависимости и лицензии

Движок распространяется под [MIT](../LICENSE). OpenRA и OpenRTSv1 используются как референсы. Лицензия графики и условия атрибуции приведены в [ASSET-LICENSE.md](../ASSET-LICENSE.md).

- Frent используется для ECS. [Лицензия Frent](vendor/frent-license.txt) · [Решение о внедрении](decisions/014-ecs-foundation.md)
- DeclarativeContent импортирован из Hyperfleets под MIT. [Исходники и уведомления](../libs/DeclarativeContent/) · [Происхождение и SHA-256](vendor/declarative-content.json)

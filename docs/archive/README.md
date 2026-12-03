# Архив исследований

Здесь хранятся завершённые исследования и материалы, позволяющие воспроизвести результаты. Текущее устройство движка описано в [архитектуре](../architecture.md), ближайшие работы — в [плане](../plan.md).

| Тема | Материалы | Принятый контракт или итог |
| --- | --- | --- |
| Выбор ECS и перенос состояния | [Выбор Frent](ecs-selection/README.md) · [Миграция](ecs-selection/migration.md) · [Изолированные probes](ecs-selection/probe/README.md) | [Внедрение ECS](../decisions/014-ecs-foundation.md) · [Завершение интеграции](../decisions/019-ecs-integration.md) · [Замеры миграции](../verification/020-ecs-integration.md) |
| Ранний проект собственного ECS | [Составные объекты и traits](actor-composition/README.md) | [Выбор Frent](ecs-selection/README.md) заменил предложение о собственном хранилище. |
| Первые маршруты и групповые места | [Навигация толп](navigation-and-crowds/README.md) · [Назначения группы](group-destinations/README.md) | [Точное движение](../decisions/006-exact-movement.md) · [Модуль Navigation](../decisions/057-navigation-module.md) |

Отчёты ранних этапов навигации сохранены в журнале замеров. [L0 baseline](../verification/058-navigation-baseline.md) · [L1 зоны](../verification/059-navigation-zones.md) · [L1.5 узкие места](../verification/060-navigation-chokepoints.md) · [Кэш](../verification/061-navigation-cache.md) · [Порталы](../verification/062-portal-navigation.md) · [Портальный кэш](../verification/063-l15b.md) · [Передача пути follower](../verification/064-l2-handoff.md)

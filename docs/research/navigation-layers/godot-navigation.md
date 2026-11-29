# Godot Navigation как исполнитель слоёв: границы применимости

27 ноября 2026 года. **Статус: исследование.** Проверены документация Godot 4.7, class reference 4.7.2, исходники `4.7.2-stable`, issues/proposals. Собственных запусков и замеров не было; выводы о производительности — оценки, а не измерения OpenWarfare RTS. Дополняет [двухуровневый поиск](hierarchical-pathfinding.md): можно ли делегировать Godot глобальный или локальный слой.

## Короткий ответ

**Runtime-навигацию нельзя делать авторитетной для симуляции.** Причины архитектурные, а не «Godot медленный»:

1. `OpenWarfareRTS.Headless` — обычный .NET-процесс; `NavigationServer2D` — модуль Godot runtime, отдельной .NET-библиотеки нет. Подключить его в headless-симуляцию без хостинга Godot нельзя.
2. Синхронизация карты по умолчанию асинхронная (`map_set_use_async_iterations`, с 4.4), изменения применяются с переменной задержкой; `map_force_update` объявлен deprecated. Для lockstep и одинакового хеша это плохая основа.
3. Внутри — float (`real_t`), A* по агрегированному графу всех регионов; кросс-платформенный детерминизм не документирован.
4. Нет иерархии (proposal #5635 открыт), нет причины блокировки, нет стоимости на полигон/тип грунта, нет runtime-вырезания navmesh.

**Что делегировать можно:** офлайн-запекание статической геометрии в артефакт карты (с оговорками), отладочную визуализацию зон/маршрутов, вспомогательные запросы адаптера (ближайшая точка, стоимость региона), но не путь, который определяет игровое состояние.

## Что Godot 4.7.2 даёт

| Возможность | API / версия | Ограничение для OpenWarfare RTS |
| --- | --- | --- |
| Запекание 2D из данных | `NavigationServer2D.bake_from_source_geometry_data(NavigationPolygon, NavigationMeshSourceGeometryData2D)` | 2D — плоская поверхность без высоты; радиус агента вшивается в геометрию |
| Асинхронное запекание | `bake_from_source_geometry_data_async` (с 4.2) | Парсинг SceneTree только в main thread; callback — в sync-фазе сервера |
| Выпуклые полигоны, общие рёбра | `NavigationPolygon`; `SAMPLE_PARTITION_CONVEX_PARTITION` | Нет иерархии; граф карты агрегирует все регионы |
| Сшивка регионов | `map_set_edge_connection_margin`, `region_set_use_edge_connections` (с 4.1) | Вершины должны совпадать/быть параллельны в пределах margin; перекрытие не соединяет |
| A* + funnel | `query_path`, `map_get_path`; postprocessing `CORRIDORFUNNEL` (default), `EDGECENTERED`/`NONE` (с 4.4) | A* по полигонам, не по клеткам; нет выбора «эвристика vs маршрут» |
| Стоимость региона/линка | `NavigationRegion2D.travel_cost`, `enter_cost`; `NavigationLink2D.travel_cost`, `enter_cost` | Нет стоимости на полигон/terrain type; вода/грязь/болото — отдельные регионы/карты |
| Слои | `navigation_layers` (1..32) | Фильтр доступа, не разделение наложенных поверхностей |
| Ссылки между поверхностями | `NavigationLink2D` (bidirectional, enabled, cost) | В 2D обе позиции — `Vector2`; мост и дорога под ним неразличимы |
| Агент | `NavigationAgent2D`: path, `get_next_path_position`, `path_max_distance` | Node на юнита; 10 000 таких узлов — не RTS-паттерн |
| Avoidance | RVO2: `avoidance_enabled`, `velocity`, `radius`, `max_neighbors` | RVO не знает navmesh, может вытолкнуть за край; «significant performance cost» |
| Препятствия | `NavigationObstacle2D`: `affect_navigation_mesh`/`carve_navigation_mesh` | Carving только при bake; в runtime pathfinding препятствие не учитывает |
| Инвалидация | `map_get_iteration_id`, `region_get_iteration_id`, `link_get_iteration_id` | Готовые пути/кэши не инвалидируются автоматически |
| Лимиты поиска | `path_search_max_polygons` (default 4096), `path_search_max_distance` (с 4.5) | При срабатывании путь строится до ближайшего полигона; качество падает |
| Потоки запросов | `navigation/pathfinding/max_threads` (default 4) на карту | 5-й запрос ждёт слот; `query_path` синхронный, async-запроса нет (proposal #12700) |
| Причина отказа | только `path`/`path_types`/`path_rids` в результате | Нельзя узнать «мост разрушен» или «проход занят» |

Ссылки: [NavigationServer2D 4.7](https://docs.godotengine.org/en/4.7/classes/class_navigationserver2d.html), [NavigationPolygon 4.7](https://docs.godotengine.org/en/4.7/classes/class_navigationpolygon.html), [path queries](https://docs.godotengine.org/en/4.7/tutorials/navigation/navigation_using_navigationpathqueryobjects.html), [obstacles](https://docs.godotengine.org/en/4.7/tutorials/navigation/navigation_using_navigationobstacles.html), [different actor types](https://docs.godotengine.org/en/4.7/tutorials/navigation/navigation_different_actor_types.html), [proposal #5635 (hierarchy)](https://github.com/godotengine/godot-proposals/issues/5635), [proposal #12700 (async queries)](https://github.com/godotengine/godot-proposals/issues/12700).

## Четыре варианта делегирования

### A. Авторитетный runtime-поиск в Godot — отклонён

Даже если адаптер получает путь из `NavigationServer2D`, симуляция обязана выдавать одинаковый результат в headless, в Godot и на разных машинах. Для этого нужны: фиксированные единицы, детерминированный tie-break, отсутствие зависимости от async-синхронизации и одинаковая геометрия. Godot этого не обещает; к тому же headless-процесс не может использовать сервер без хостинга движка. Этот вариант противоречит [границе Core/Gameplay](../../decisions/023-core-and-gameplay.md) и текущей модели хешей.

### B. Офлайн-запекание зон/порталов в артефакт карты — возможен, но не первый выбор

Идея: на этапе компиляции карты (B/MC pipeline) запустить Godot-инструмент, запечь 2D/3D navmesh, извлечь полигоны и порталы, сохранить как секцию артефакта; Core читает готовые зоны.

Плюсы: проверенная геометрия, крупные выпуклые зоны, эрозия радиусом, чанки/`border_size`, сшивка рёбер.

Ограничения:

- **2D** не различает мост и дорогу под ним, не знает высоты и уклона; для 2.5D с переправами нужен 3D или собственный level-graph.
- **3D** разделяет поверхности по высоте, но не даёт семантического «уровня»; переходы всё равно задаются линками, а линк в 2D неоднозначен при совпадении XY.
- **Радиус вшит в зону**: для пехоты/танка/амфибии нужны отдельные запекания/карты. Стоимость грунта — только `travel_cost` региона, не по клеткам.
- **Динамика**: здания и разрушенные мосты не входят в статическую запечку; их придётся накладывать как состояния/причины поверх зон (как в [zones-and-reasons.md](zones-and-reasons.md)), а не перепекать.
- **Зависимость сборки**: Godot-процесс/редактор в pipeline компиляции карт; артефакт нужно версионировать и проверять.
- **Детерминизм**: результат запечки должен быть побайтово стабилен; это надо проверять, а не предполагать.

Против этого варианта: у OpenWarfare RTS уже есть сетка клеток, terrain IDs и footprint; генерация секторов/прямоугольников на C# проще, детерминированнее и не тянет Godot в сборку. Godot-запечка оправдана, если появится сложная авторская геометрия (мосты, эстакады, произвольные полигоны), которую неудобно описывать клетками.

### C. Вспомогательный coarse-path в адаптере — только вне симуляции

Можно представить, что Godot считает «красивый» путь для предпросмотра курсора или для отладочной линии, а симуляция идёт своим путём. Это допустимо, если результат **не влияет** на приказы, хеш и события. Как только предпросмотр начнёт влиять на доступность цели, появится второй источник истины. Не рекомендуется для игрового поведения.

### D. Отладочная визуализация — да

Godot хорошо подходит, чтобы рисовать зоны, порталы, состояния рёбер, маршрут и причины поверх карты. Это не влияет на симуляцию и помогает проверять L1–L4. Реализация — в адаптере, по опубликованным данным, без обратного влияния.

## 2.5D, мосты и тоннели

- **2D navmesh**: мост и дорога под ним — одна плоскость; регионы сливаются/пересекаются, слои доступа не разделяют наложенные поверхности. Для переправ это неверная модель.
- **3D navmesh**: воксельная запечка с `agent_height`/`agent_max_climb`/`agent_max_slope` может разделить поверхности по высоте, но это следствие параметров, а не готовая семантика «это мост, это тоннель». Переходы — линки; линк не хранит уровень и при совпадении XY неоднозначен.
- **Вывод**: для OpenWarfare RTS многоуровневость должна оставаться явным графом поверхностей/переходов (как в [056](../../decisions/056-tunnels-and-portals.md)), независимо от того, запекается ли геометрия Godot. Godot может дать геометрию поверхности, но не семантику перехода и не причину закрытия.

## Масштаб

Официальной цифры «10 000 агентов с avoidance» для Godot 4.7 нет. Факты:

- avoidance RVO распараллелен по агентам, но синхронно ждёт завершения в physics frame;
- path queries — 4 слота на карту по умолчанию, `query_path` синхронный; async-запроса нет;
- `NavigationAgent2D` — Node на агента; 10 000 узлов с индивидуальным путём — не RTS-паттерн;
- community-демо на 15k агентов — swarm без боя/формаций/pathfinding на каждого; не доказательство для RTS;
- сообщения о hitch при ~100 path-запросах в тике — сигнал, что бюджет запросов обязателен.

Для OpenWarfare RTS это подтверждает: даже если использовать Godot, нужны group-level paths/flow fields и собственный local steering, а не per-unit navmesh.

## Детерминизм и headless

- `OpenWarfareRTS.Headless` не может сослаться на `Godot.NavigationServer2D`; нужен отдельный Godot-процесс, что меняет архитектуру хостинга.
- Async-синхронизация карты (4.4+) вносит переменную задержку; для lockstep её пришлось бы отключать и фиксировать ревизии, но кросс-платформенная воспроизводимость не документирована.
- Float-арифметика и внутренние tie-break'и Godot не обязаны совпадать с целочисленной моделью OpenWarfare RTS.
- Следовательно, Godot-путь не может входить в `StateHash` и влиять на приказы.

## Что делать

1. **Оставить Core/Gameplay владельцем навигации.** Godot — адаптер представления и, возможно, инструмент подготовки.
2. **Не подключать `NavigationServer` к симуляции.** Даже «только для дальних путей»: это второй источник истины и зависимость headless от движка.
3. **Рассмотреть офлайн-запечку только при появлении сложной геометрии.** Критерий: ручная/клеточная разметка перестаёт справляться, а артефакт запечки воспроизводим и проверяем. До этого — C#-генерация секторов/прямоугольников.
4. **Визуализацию зон/порталов/причин делать в адаптере** по опубликованным данным, без обратного влияния.
5. **Если нужен эксперимент** — отдельный Godot 4.7.2 headless-инструмент: запечь 2D-navmesh из маски карты, экспортировать полигоны/порталы, сравнить с C#-секторами по числу зон, покрытию, clearance, времени и стабильности. Это исследование, а не runtime-интеграция; критерий отказа — нестабильный артефакт или необходимость второго источника истины.

## Открытые вопросы

1. Допустима ли Godot-зависимость в pipeline компиляции карт, или сборка карт должна оставаться чисто .NET?
2. Нужна ли авторская navmesh-разметка в редакторе (сложные мосты/эстакады), или клеточной модели достаточно?
3. Можно ли гарантировать побайтовую стабильность запечки между машинами/версиями Godot?
4. Есть ли смысл в 3D-navmesh для 2.5D, или собственный level-graph дешевле и точнее?
5. Кто владеет переходами мост/тоннель: карта (автор) или симуляция (разрушение/ремонт)?
6. Нужен ли «предпросмотр пути» в Godot как отдельная диагностика, и как не дать ему влиять на игру?

## Связанные источники

- [Godot 4.7 NavigationServer2D](https://docs.godotengine.org/en/4.7/classes/class_navigationserver2d.html), [NavigationPolygon](https://docs.godotengine.org/en/4.7/classes/class_navigationpolygon.html), [навигационные меши](https://docs.godotengine.org/en/4.7/tutorials/navigation/navigation_using_navigationmeshes.html), [соединение регионов](https://docs.godotengine.org/en/4.7/tutorials/navigation/navigation_connecting_navmesh.html), [разные типы актёров](https://docs.godotengine.org/en/4.7/tutorials/navigation/navigation_different_actor_types.html).
- Исходники: [nav_mesh_queries_2d.cpp](https://github.com/godotengine/godot/blob/4.7.2-stable/modules/navigation_2d/2d/nav_mesh_queries_2d.cpp), [nav_map_builder_2d.cpp](https://github.com/godotengine/godot/blob/4.7.2-stable/modules/navigation_2d/2d/nav_map_builder_2d.cpp), [nav_mesh_generator_2d.cpp](https://github.com/godotengine/godot/blob/4.7.2-stable/modules/navigation_2d/2d/nav_mesh_generator_2d.cpp).
- Proposals: [#5635 hierarchy](https://github.com/godotengine/godot-proposals/issues/5635), [#12700 async path queries](https://github.com/godotengine/godot-proposals/issues/12700), [#5116 navigation areas/terrain](https://github.com/godotengine/godot-proposals/issues/5116), [#7504 full 3D flight](https://github.com/godotengine/godot-proposals/issues/7504).

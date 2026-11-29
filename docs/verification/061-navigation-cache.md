# L1.5. Кэш глобальных графов: первый расчёт и переиспользование

27 ноября 2026 года. **Статус: прототип `GlobalNavigationCache` реализован и измерен; в Gameplay не внедрён.** Отвечает на вопрос: сколько стоит первичная разметка/маршрут и сколько — повторное использование для групп и состояний карты.

## Что реализовано

- `GlobalNavigationCache` в `OpenWarfareRTS.Navigation`:
  - стабильные `ZoneGraph` по ключу `(grid revision, Locomotor rules/body, size class, maxZoneCells, chokepointClearance)`;
  - кэш маршрутов `(graph, startCell, goalCell)`;
  - счётчики `GraphBuilds/GraphHits/RouteMisses/RouteHits`;
  - `Prewarm` для загрузки карты и `QueryStates` для ИИ: current + potential состояния;
  - старые revision/состояния не удаляются при изменении карты.
- `GlobalRouteState` — именованное состояние (`current`, `broken`, `repaired`), `Current` для игрока.
- Тесты: `GlobalNavigationCacheChecks` — 10/10; LRU проверен: pinned current сохраняется, старый potential-граф и старейшая route-пара вытесняются; owner/network/portal state входят в ключ. Middle-cache проверен в `GlobalNavigationChecks` на разных endpoints с общим портальным middle. Глобальные и локальные наборы разделены:
  - `GlobalNavigationChecks` — зоны/порталы/S-M-L/chokepoints;
  - `GlobalNavigationCacheChecks` — кэш;
  - `LocalNavigationChecks` — группы, уступание, обход, коллизии.
- Headless: `--navigation-cache`; сырые данные — [navigation-cache.json](navigation-cache.json).
- Команда: `dotnet run --project tools/OpenWarfareRTS.Headless -c Release --no-build --no-launch-profile -- --navigation-cache`.

## Результаты (Apple M3 Max, Release, TieredCompilation=0, прогрев перед серией)

| Серия | Графов | Prewarm, мс | Первый route, мс | p50, мс | p95, мс | Route hits/misses |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| repeated-group, 1 цель × 1001 | 1 | 0,57 | 6,14 | 0,0013 | 0,0029 | 1000 / 1 |
| bridge-states, 3 состояния | 3 | 1,96 | 0,61 | 0,0013 | 0,0040 | 31 / 3 |
| profile-size, 4 комбинации | 4 | 11,00 | 0,67 | 0,0013 | 0,65 | 28 / 3 |
| building-revision, 2 revision | 2 | 0,95 | 0,72 | 0,0013 | 0,0025 | 99 / 2 |

`repeated-group` — один и тот же `start/goal` для 1000 «групп»; после первого route cache hit стоит доли микросекунды. `profile-size` включает первый route для четвёртой комбинации (max 5,4 мс) и поэтому p95 выше.

## Что это значит

1. **Первичная цена разделяется на три части:** построение топологии (prewarm), первый маршрут (Dijkstra/портальный поиск) и повторный маршрут. В repeated-group prewarm 0,57 мс, первый route 6,14 мс, повторный p50 0,0013 мс. Кэш убирает почти всю стоимость повторного запроса, но не первый маршрут.
2. **Группы с одинаковой целью — идеальный потребитель.** 1000 запросов дали 1000 попаданий; для реальной группы все юниты идут по одному маршруту, и кэш должен быть общим по `(state, profile, size, start, goal)`, а не по юниту.
3. **Разные Locomotor/size class не должны делить веса.** Profile-size серия строит 4 графа; стоимость первого запроса для новой комбинации снова велика. Кэш ключуется правилами и телом, а не только `Id`.
4. **Состояния моста дешевы в кэше.** Три состояния (current/broken/repaired) строятся за 1,96 мс и остаются доступны одновременно; ИИ видит current+potential, игрок — текущее. Это подтверждает модель «не сбрасывать, а добавлять состояние».
5. **Revision здания не стирает старый маршрут.** Новый revision строит граф, старый остаётся в кэше; 99/100 запросов — hits. Для ИИ это потенциальный маршрут «до/после здания».
6. **Уникальные цели кэш не спасает.** Route cache работает только для повторяющихся `start/goal`. Для 32 разных целей нужны поля/деревья или кэш порталов, а не route-hit. Это ограничение нельзя скрывать.

## Ограничения

- Кэш живёт в `OpenWarfareRTS.Navigation` и не подключён к `SimulationWorld`/AI; это прототип.
- LRU реализован для potential/revision и route-пар; текущий граф pinned и должен явно `Unpin` при замене current. Полный бюджет памяти и автоматическая смена current ещё не подключены.
- Нет инвалидации по рёбрам: новый revision строит весь граф заново.
- Нет реальных мостов/зданий из Gameplay; состояния синтетические, через `NavigationGrid.WithBlocked`.
- Первый route всё ещё 5–6 мс на 64×48; для загрузки карты это надо amortize/precompute, для динамического здания — разрешить один всплеск.
- Тесты не проверяют сетевую/многопоточную гонку кэша; `lock` есть, но конкурентная сборка одного ключа может дублироваться (лишний build, не ошибка).
- Полный `./tools/dev.sh test`: **442 passed, 0 failed**; AI/skirmish-падения устранены отдельно.

## Middle-cache

Середина маршрута кэшируется отдельно: `ZoneGraph.TryPortalRoute`/`TryRouteViaPortals` ключуются порталами, а не мировыми `start/goal`. `TryRoute` запоминает middle для пары зон и использует его для следующих endpoint; тест `GlobalNavigationChecks` проверяет `MiddleRouteHits=1`. Детали и ограничения — [063](063-l15b.md).

## Следующее

- L1.5b: prewarm при загрузке; слияние/лимит порталов; кэш внутризонных расстояний; LRU уже реализован и проверен (current pinned + eviction potential/revision), осталось подключить к Gameplay и добавить бюджет памяти.
- L2: current/potential API в Gameplay; передача порталов/точек в локальный слой; не сбрасывать кэш при динамике.
- L3: инвалидация по рёбрам и причинам; отличать «маршрут устарел» от «локально заблокирован».

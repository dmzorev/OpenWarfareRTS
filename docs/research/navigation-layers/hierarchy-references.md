# Иерархия поиска пути в RTS: что подтверждено референсами

[Повторное исследование от 6 декабря](rts-navigation-refactor-research.md) уточняет поведение текущей ветки Warzone 2100, включая управление встречными потоками и цены трафика, и сравнивает его с актуальными замерами OpenWarfare.

27 ноября 2026 года. **Статус: исследование.** Дополняет [обзор движков](engine-references.md) (OpenRA/0 A.D./Recoil: профили, стоимость, clearance) и [групповые паттерны](../rts-group-navigation/engine-patterns.md) новыми данными о **глобальных зонах, порталах, иерархии, инвалидации и причинах**. Исходники GPL-движков читались как поведение; код не переносился в MIT-ядро. Вторичные пересказы помечены отдельно.

## Главный вывод

Предлагаемая схема «глобальные выпуклые зоны → срединный поиск → локальное расталкивание» жизнеспособна, но **выпуклые зоны как единственное глобальное представление — не мейнстрим**. Продакшн-движки чаще используют один из трёх вариантов:

1. **Компоненты связности в клеточных чанках** (OpenRA 10×10, 0 A.D. 96, Spring 16/32, Factorio 32) — глобальный слой отвечает «есть ли путь и через какие районы», без геометрической выпуклости.
2. **Авторские сектора/порталы** (Supreme Commander 2, Warzone 2100) — глобальный граф порталов, внутри сектора — поле/коридор.
3. **Navmesh** (SC2 по вторичным источникам, Recast/Detour) — выпуклые полигоны, A* + funnel, но без встроенной иерархии.

Выпуклость действительно полезна, но её место — **срединный слой** (funnel/точный коридор) или внутренняя геометрия зоны, а не обязательный контракт глобального графа. Это совпадает с выводом [zones-and-reasons.md](zones-and-reasons.md): контракт «порталы + посчитанная стоимость» важнее геометрии.

**Выбор OpenWarfare RTS (27 ноября):** два уровня — глобальные зоны по типу террейна с графом/порталами по профилям и локальное динамическое движение; срединный слой условен. Этот выбор согласуется с референсами: Generals/OpenRA строят глобальный слой по связности, SupCom 2 — по секторам/порталам, 0 A.D. — по чанкам только для связности; выпуклые оболочки остаются свойством среднего/короткого слоя. [Рабочая основа](hierarchical-pathfinding.md#рабочая-основа-27-ноября-2026).

## Что подтверждено по движкам

| Движок | Представление | Как используется иерархия | Динамика | Причины блокировки | Группы/локально |
| --- | --- | --- | --- | --- | --- |
| **Generals / Zero Hour** | Клетки; зоны по типу terrain; иерархические блоки 10×10 | A* по зонам/блокам (`findHierarchicalPath`, `processHierarchicalCell`, `buildHierachicalPath`); слои мостов | `markZonesDirty`, `updateZonesForModify(bounds)`, `changeBridgeState` | **Да:** `findBrokenBridge(... bridgeID)` возвращает ID сломанного моста; UI/ИИ может чинить | `moveAllies`, `Path::optimize`, очередь поиска 512 |
| **Supreme Commander 2** | Сектора ~10×10 м + порталы; 8-битная цена клетки | A* по графу порталов, затем integration field и общее flow-поле на группу | «Грязные» сектора пересчитываются в очереди с бюджетом времени | Нет данных; поле — проходимость/цена | Общее поле направлений; steering |
| **OpenRA** | Клетки; абстрактный граф 10×10 клеток | **Эвристика** для подробного A*, не маршрут; `abstractDomains` для «пути нет» | `dirtyGridIndexes`, пересборка затронутых квадратов | Нет; только `NoPath`/домены | Кооперативное выталкивание союзников |
| **Spring / Recoil** | Клетки; HPA*-блоки 16 и 32 (max-res A*) | Три уровня по дистанции; предрасчёт стоимостей блоков и связей; QTPFS как альтернатива | `updatedBlocks`, отложенное обновление; файловый кэш `pe/pe2` | Нет | Общие пути/кэш; flow/heat map как добавка |
| **0 A.D.** | navcell-сетка; JPS | Иерархия (чанки 96) только для связности и `MakeGoalReachable`, маршрут — JPS | dirtiness grid | Нет | VertexPathfinder для коротких обходов |
| **AoE2 (openage)** | mip-map + клетки + выпуклые оболочки | Дальний mip-map, клеточный A*, **выпуклые оболочки для среднего/короткого** | Обновление mip-map при постройке | Нет | Расступание/распад строя |
| **Warzone 2100** | Клетки; «континенты»/gateway-зоны | Исторически A* по гейтвеям; сейчас — проверка континентов + A* | Проверка континентов | Нет | Пул потоков; «когорты» для детерминизма |
| **SC2** | navmesh (по пересказу доклада) + pathing-слой в редакторе | Не подтверждена | Не подтверждена | Нет | Steering/collision/push priority |
| **Company of Heroes** | ~метровые клетки + «sectors» (по интервью) | Иерархия: верхний путь гарантирует нижний | При разрушении геометрии | Нет | Отрядные формации |
| **Planetary Annihilation** | Flow fields (вторично) | Не подтверждена | Не подтверждена | Нет | Мягкая коллизия |

Пометка: Generals, OpenRA, Spring, 0 A.D., AoE2 (openage), Warzone — по коду/документации; SC2, CoH, PA — по вторичным источникам (доклад/интервью/сообщество), что отмечено в таблице.

Источники и оговорки — в конце. Ключевые первичные ссылки: [Generals AIPathfind.h](https://raw.githubusercontent.com/electronicarts/CnC_Generals_Zero_Hour/main/GeneralsMD/Code/GameEngine/Include/GameLogic/AIPathfind.h), [OpenRA HierarchicalPathFinder.cs](https://github.com/OpenRA/OpenRA/blob/bleed/OpenRA.Mods.Common/Pathfinder/HierarchicalPathFinder.cs), [Spring PathEstimator.h](https://github.com/spring/spring/blob/develop/rts/Sim/Path/Default/PathEstimator.h), [0 A.D. HierarchicalPathfinder.h](https://github.com/0ad/0ad/blob/master/source/simulation2/helpers/HierarchicalPathfinder.h), [Emerson, Game AI Pro гл. 23](http://www.gameaipro.com/GameAIPro/GameAIPro_Chapter23_Crowd_Pathfinding_and_Steering_Using_Flow_Field_Tiles.pdf), [openage AoE2 pathfinding](https://github.com/SFTtech/openage/blob/master/doc/reverse_engineering/game_mechanics/pathfinding.md), [Warzone gatewayroute.c (историческая версия)](https://github.com/Warzone2100/warzone2100/blob/3a6bfab317b49faee36aab450e813d8b81e9a614/src/gatewayroute.c).

## Три поучительных случая

### Generals: зоны как first-class, причины как ID

Класс `PathfindZoneManager` делит карту на зоны «одного связного типа terrain» и хранит для них таблицы эквивалентности для мета-зон (амфибия, crusher). Комментарий в заголовке прямо формулирует правило: внутри одной зоны путь существует; между разными — может существовать через несколько типов. Зоны считаются блоками 10×10 клеток для иерархического поиска (константа `ZONE_BLOCK_SIZE = 10`; комментарий рядом упоминает 20×20 — противоречие в исходнике, нужно проверять по коду расчёта); `markZonesDirty`/`updateZonesForModify` обновляют только затронутую область. Слои мостов — `PathfindLayer` с `m_connectsToLayer`, а `changeBridgeState` переклассифицирует слой; `findBrokenBridge` возвращает **ID сломанного моста**, а не просто «пути нет».

Это ближайший к идее пользователя продакшн-пример: зоны, порталы/связи, иерархия по блокам, локальная инвалидация и **причина, пригодная для действия**. Важное отличие: зоны Generals — это связные области по terrain, а не обязательно выпуклые полигоны; выпуклость не нужна, потому что поиск идёт по клеткам.

### SupCom 2: глобальный граф + общее поле

Сектора ~10×10 м, порталы, A* по графу порталов, 8-битная цена клетки (255 = стена), integration field от цели, общее поле направлений для многих юнитов, пересчёт «грязных» секторов с бюджетом. Это ближайший пример **производительности на массы**: глобальный слой мал, срединный — поле, локальный — steering.

Урок для OpenWarfare RTS: глобальный граф и поле — разные слои; поле считает не глобальный маршрут, а направление внутри сектора/к цели. Наши общие деревья групп — родственник этого подхода, но строятся на всю карту.

### OpenRA: иерархия как эвристика, а не маршрут

В финальной реализации `HierarchicalPathFinder` строит абстрактный граф (10×10 клеток, узлы — связные области внутри квадрата, домены — компоненты) и использует его как **эвристику** для подробного A*: сам путь идёт по настоящим клеткам, но поиск «подтягивается» к абстрактному маршруту. В раннем PR был вариант «gateway» — A* по порталам и ленивое уточнение; его заменили. Причины: абстрактный путь может вести в занятый проход, а эвристика деградирует мягче. Плюс — сохраняется оптимальность подробного поиска при весе эвристики 100%.

Урок: портальный маршрут быстрее, но требует fallback и честной деградации; эвристика безопаснее, но выигрыш меньше. Это два разных режима, и их стоит измерять отдельно (L2 vs L3 в [плане](hierarchical-pathfinding.md)).

## Общие паттерны

1. **Глобальный слой игнорирует мобильную занятость.** OpenRA строит граф с `BlockedByActor.None`, 0 A.D. и AoE2 игнорируют юнитов на дальнем слое. Это позволяет переиспользовать граф и не пересчитывать его каждый тик. Совпадает с текущим правилом OpenWarfare RTS «глобальные данные игнорируют мобильную занятость».
2. **Компоненты связности — базовый примитив дешевле выпуклости.** Почти все сначала отвечают «есть ли путь», и только потом ищут геометрию.
3. **Порталы соединяют соседние регионы.** Не «любые видимые», а границы; это ограничивает степень графа и упрощает инвалидацию.
4. **Инвалидация гранулярная.** Dirty-блоки/чанки/сектора и отложенная очередь; полный пересчёт на каждое здание — антипаттерн (Spring, OpenRA, 0 A.D., Generals, SupCom 2).
5. **Кэш обязателен, но с ключом и TTL.** Spring: до 200 записей, TTL 6 с, ключ (стартовый блок, целевой блок, радиус, pathType). Кэш без версии карты — источник устаревших путей.
6. **Иерархия может быть маршрутом, эвристикой или только связностью.** Три роли, три разных контракта; смешивать их в одном «слое» опасно.
7. **Для групп — общее поле/дерево, а не N индивидуальных путей.** SupCom 2, наши общие деревья; индивидуальные перепутья дают каскадные заторы (это прямо отмечает Emerson).
8. **Узкие проходы не решаются глобальным графом.** Нужны резервирование/очередь/приоритет/локальные правила; OpenRA документирует деградацию при занятом gateway, Warzone вводит очередь, PA — мягкую коллизию.
9. **Недостижимая цель → ближайшая достижимая точка.** 0 A.D. `MakeGoalReachable`, OpenRA domains, текущий `DestinationResolver` OpenWarfare RTS. Это дешевле и полезнее, чем «NoRoute» без альтернативы.
10. **Детерминизм — отдельная работа.** Warzone группирует задания в «когорты», чтобы повторное использование контекста не меняло выбор равного пути; SC2, по пересказу, не использует динамическую память в горячем поиске. Для OpenWarfare RTS это означает: порядок обхода, tie-break по ID, фиксированные единицы и отсутствие зависимости от завершения потоков.

## Мифы и неподтверждённое

- **«SC2 — это простой grid A*»** — вторичные источники говорят о constrained Delaunay navmesh; официальных слайдов нет. Корректно: navmesh по пересказу + pathing-слой в редакторе.
- **«SC2 держит 200 юнитов из-за pathfinding»** — 200 это supply cap, дизайнерское ограничение, а не технический лимит.
- **«OpenRA использует портальный граф»** — финальная версия использует абстрактный граф как эвристику; портальный вариант был в PR.
- **«0 A.D. ищет путь по графу регионов»** — нет, регионы/чанки только для связности и `MakeGoalReachable`; маршрут — JPS по navcell.
- **«Unity NavMesh умеет иерархию»** — нет; Detour делает полный поиск по полигонам (с ограничением node pool), иерархию нужно строить самим. Это подтверждается отсутствием кластерного графа в API Detour и описанием tiled navmesh как «позволяющего» надстроить иерархию, а не реализующего её.
- **«Flow field решает любые толпы»** — поле на цель; разные цели = много полей; узкие проходы всё равно требуют локальных правил.
- **«Достаточно хорошего A*, чтобы юниты не застревали»** — все движки добавляют локальный слой.
- **Числа 10 000+ юнитов** ни один публичный движок не подтверждает; это наша цель, а не перенесённый факт.

## Что из этого следует для OpenWarfare RTS

- Глобальный слой строить как **граф связности/порталов по террейну**, а не как набор выпуклых полигонов. Выпуклость — свойство срединного уточнения (funnel) или внутренней геометрии, не контракт.
- Иметь **два режима** использования графа: эвристика (сохраняет оптимальность, безопаснее) и маршрут (быстрее, требует fallback). Выбор — по измерениям; выбранная основа — маршрут, эвристика остаётся fallback/сравнением.
- Инвалидация — по блокам/зонам с очередью и ревизией, а не полный сброс.
- Причины — наш дифференциатор: Generals подтверждает пользу ID сломанного моста; остальные движки обычно отдают только «нет пути».
- Группы — общий маршрут/поле; локальные правила и резервирование порталов; не обещать deadlock-free.
- Многоуровневость — отдельные графы поверхностей + явные link-рёбра; OpenRA custom layers, Generals bridge layers, Detour off-mesh links.

## Источники и оговорки

Первичные (код/документация):
- Generals: [AIPathfind.h](https://raw.githubusercontent.com/electronicarts/CnC_Generals_Zero_Hour/main/GeneralsMD/Code/GameEngine/Include/GameLogic/AIPathfind.h), [AIPathfind.cpp](https://github.com/electronicarts/CnC_Generals_Zero_Hour/blob/main/GeneralsMD/Code/GameEngine/Source/GameLogic/AI/AIPathfind.cpp), [BridgeBehavior.cpp](https://github.com/electronicarts/CnC_Generals_Zero_Hour/blob/main/GeneralsMD/Code/GameEngine/Source/GameLogic/Object/Behavior/BridgeBehavior.cpp).
- SupCom 2: [Emerson, Game AI Pro гл. 23 (PDF)](http://www.gameaipro.com/GameAIPro/GameAIPro_Chapter23_Crowd_Pathfinding_and_Steering_Using_Flow_Field_Tiles.pdf), [Taylor & Francis](https://www.taylorfrancis.com/chapters/edit/10.1201/9780429055096-7/crowd-pathfinding-steering-using-flow-field-tiles-elijah-emerson).
- OpenRA: [HierarchicalPathFinder.cs](https://github.com/OpenRA/OpenRA/blob/bleed/OpenRA.Mods.Common/Pathfinder/HierarchicalPathFinder.cs), [PR #19591](https://github.com/OpenRA/OpenRA/pull/19591), [Locomotor.cs](https://github.com/OpenRA/OpenRA/blob/bleed/OpenRA.Mods.Common/Traits/World/Locomotor.cs).
- Spring: [PathManager.cpp](https://github.com/spring/spring/blob/develop/rts/Sim/Path/Default/PathManager.cpp), [PathEstimator.h](https://github.com/spring/spring/blob/develop/rts/Sim/Path/Default/PathEstimator.h), [PathCache.cpp](https://github.com/spring/spring/blob/develop/rts/Sim/Path/Default/PathCache.cpp), [QTPFS](https://github.com/spring/spring/blob/develop/rts/Sim/Path/QTPFS/PathManager.hpp).
- 0 A.D.: [HierarchicalPathfinder.h](https://github.com/0ad/0ad/blob/master/source/simulation2/helpers/HierarchicalPathfinder.h), [LongPathfinder.cpp](https://github.com/0ad/0ad/blob/master/source/simulation2/helpers/LongPathfinder.cpp), [VertexPathfinder.h](https://github.com/0ad/0ad/blob/master/source/simulation2/helpers/VertexPathfinder.h).
- AoE2: [openage pathfinding.md](https://github.com/SFTtech/openage/blob/master/doc/reverse_engineering/game_mechanics/pathfinding.md).
- Warzone: [gatewayroute.c (истор.)](https://github.com/Warzone2100/warzone2100/blob/3a6bfab317b49faee36aab450e813d8b81e9a614/src/gatewayroute.c), [fpath.cpp](https://github.com/Warzone2100/warzone2100/blob/master/src/fpath.cpp), [gateway.h](https://github.com/Warzone2100/warzone2100/blob/master/src/gateway.h).
- Factorio: [FFF-317 (chunk components/contraction)](https://factorio.com/blog/post/fff-317).
- Recast/Detour: [репозиторий](https://github.com/recastnavigation/recastnavigation), [DetourNavMesh.h](https://github.com/recastnavigation/recastnavigation/blob/main/Detour/Include/DetourNavMesh.h).

Вторичные (пересказ/интервью, не первоисточник):
- SC2 GDC 2011: [расписание](https://www.blizzplanet.com/blog/comments/gdc-2011-reveals-blizzard-developers-schedule), [конспект HowToRts](http://howtorts.github.io/2014/01/06/pathing-literature-review.html), [supply cap](https://news.blizzard.com/en-us/article/4488314/game-guide-supply).
- CoH: [GDC 2007 program](https://archive.org/download/gdc-2007-program-guide/GDC%202007%20Program%20Guide_text.pdf), [интервью C. Jurney (транскрипт)](https://drive.google.com/file/d/15ptkIv0VGAtUVbHgd5zZnHzR5YX2UEv5/view), [RPS об Essence](https://www.rockpapershotgun.com/how-company-of-heroes-made-a-destructible-battlefield). Все утверждения о «sectors» — пересказ интервью, не код.
- Planetary Annihilation: [Shacknews](https://www.shacknews.com/article/77126/most-anticipated-2013-johns-picks), [HowToRts](http://howtorts.github.io/2014/01/06/pathing-literature-review.html).
- Warzone — ссылки выше; Factorio — FFF-317 (там же, в первичных).
- Warcraft III: только вторичный аудит реимплементации ([open-realm](https://github.com/corepunch/open-realm/blob/ab60234fb6e1a9a6f272744e2b9b92a752768d78/docs/games/warcraft-3/pathfinding.md)); алгоритм Blizzard не подтверждён, в таблицу не включён.

Ограничения: движки не запускались, сравнительных замеров нет; публичные детали SC2/CoH/PA неполны; исторические версии (Warzone 2007) не равны текущим. Числа и выводы о производительности не переносятся на OpenWarfare RTS без собственных измерений.

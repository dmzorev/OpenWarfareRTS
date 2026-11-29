# Модуль навигации: Core, Gameplay или отдельная сборка

27 ноября 2026 года. **Статус: Stage 0–3 реализованы, [ADR 057](../../decisions/057-navigation-module.md) принят; L1-прототип `ZoneGraph`/S/M/L проверен ([059](../../verification/059-navigation-zones.md)); L1.5 chokepoint/gate-зоны проверены ([060](../../verification/060-navigation-chokepoints.md)); стабильный кэш графов/маршрутов и multi-state проверены ([061](../../verification/061-navigation-cache.md)), в Gameplay не внедрены.** Вопрос: выделить ли симуляцию карты, map layers и поиск пути в `OpenWarfareRTS.Navigation` (или шире `OpenWarfareRTS.Battlefield`), вернуть в `OpenWarfareRTS.Core` или оставить в `OpenWarfareRTS.Gameplay`.

## Реализованный срез (27 ноября 2026)

Сделано:

- создан `src/OpenWarfareRTS.Navigation` (Core → Navigation), в него перенесены алгоритмы, профили, локальное движение, `MotionIndex`, поверхностная геометрия и snapshot-части навигации;
- `BodyShape`/`BodyGeometry` перенесены в `OpenWarfareRTS.Core.Geometry`; `SegmentGeometry` и `IntegerMath` выделены в Core; `BodyGeometry` больше не зависит от `TerrainGeometry`, `TerrainCost` — от `SimulationWorld`;
- `TerrainRoutePlanner` больше не принимает `UnitDefinition[]`: Gameplay строит `NavigationProfiles` (профили + индексы по типам) и передаёт необязательную фабрику `IGridPathfinder`;
- `RuntimeArchive`, `SnapshotBuffer`, `IRuntimeSnapshotMechanic` перенесены в Core как общий snapshot-механизм; snapshot-части `GridNavigator`/`WeightedNavigator`/`TerrainRoutePlanner` — в Navigation;
- Gameplay ссылается на Navigation; Content — на Navigation для `Locomotor`; AI/Network/Godot не меняли направление зависимостей;
- в Navigation добавлен L1-прототип `ZoneGraph`/`NavigationSizeClass` (зоны, порталы, intra-zone costs); публичный API пока не фасад Gameplay;
- namespace-имена сохранены (`OpenWarfareRTS.Core.Navigation`), чтобы не ломать исходники; имя сборки — `OpenWarfareRTS.Navigation`.

Отклонение от исходного предложения: для сохранения legacy internal API добавлен **временный** `InternalsVisibleTo("OpenWarfareRTS.Gameplay")` из Navigation (и Core → Gameplay/Navigation для snapshot-архива). Его нужно сузить до публичного фасада после L1/L2; это записано в ADR 057.

Проверки: build без предупреждений; `./tools/dev.sh test` — 442 passed / 0 failed; прежние 8 AI/skirmish-проверок исправлены; новый тест модуля проверяет отсутствие ссылок на Gameplay/Content/AI/Network/Godot и отсутствие `UnitDefinition` в `NavigationProfiles`; headless/Godot 10 000 навигационных объектов дают одинаковый `StateHash 0B736F59…F2E2A`; content fingerprint `0F1167CB…A9711` совпадает.

## Короткий ответ

- **В Core — нет.** Core намеренно мал (до выделения — 11 исходных файлов, ~970 строк) и по контракту зависит только от .NET и Frent. Полноценная навигация принесёт туда `Locomotor`, геометрию тел, профили, локальное движение и политику маршрутов; часть кода уже сейчас завязана на `UnitDefinition`, `Footprint`/`Flight` и `SimulationWorld`. Вернуть это в Core можно только раздув ядро или протащив в него игровые определения — то есть нарушив [границу 023](../../decisions/023-core-and-gameplay.md).
- **В Gameplay — допустимо как временное состояние, но это не лучшая целевая граница.** До выделения Gameplay — 136 файлов и ~14,5 тыс. строк; навигация ~1,5–2 тыс. строк плюс `BodyShape/BodyGeometry` и части `SimulationWorld`. Она уже смешана с приказами, боем, стройкой и транзитом. AI/Content, которым нужны навигационные запросы, вынуждены зависеть от всего Gameplay.
- **Целевая архитектура — `OpenWarfareRTS.Navigation` над Core:** `Core <- Navigation <- Gameplay`. Это отдельная сборка с чистой навигационной предметной областью; она может использовать Core, но не Gameplay/Content/Godot, и не владеет игровым состоянием.
- **`OpenWarfareRTS.Battlefield` — не сейчас.** «Шире» означает карту, слои, видимость, сенсоры и, возможно, владение runtime-состоянием карты. Это легко превращается во второй Gameplay и перекладывает игровые правила (разрушение, владение, ремонт) в «поле боя». `Battlefield` имеет смысл только при конкретном общем потребителе, а не как более общее имя для навигации.
- **Практический порядок:** сначала убрать скрытые зависимости навигации от Gameplay (sqrt, `UnitDefinition`, `BodyShape`), затем создать `OpenWarfareRTS.Navigation` перед L1, когда появится граф зон. Большой одномоментный перенос не нужен.

Главное техническое уточнение: **настоящей «взаимозависимости» Core и Navigation в C# быть не может** — граф сборок ацикличен. Нужно выбрать направление: Navigation над Core (навигация использует ядро) или Navigation под Core (ядро использует примитивы карты/геометрии). Второй вариант требует вынести в Navigation `WorldPosition`, `BodyShape`, `NavigationGrid` и лишить навигацию `EntityId`/`SpatialState`; это отдельный, более дорогой слой. Для pathfinding естественен первый.

## Что где лежит сейчас

| Слой | Навигационно-картографическое содержимое | Зависимости |
| --- | --- | --- |
| **Core** (11 файлов) | `NavigationGrid`, `IGridPathfinder`, `WorldPosition`, `WorldBox`, `SpatialState`, `EntityId`, `Simulation`/session | Только .NET + Frent; csproj-проверка запрещает другие ссылки |
| **Gameplay** (136 файлов) | `Navigation/` (15 файлов: planner, weighted/field navigator, shared tree, local search, MotionIndex, terrain geometry, cost, destinations, agent state), `Geometry/BodyShape` (+`BodyGeometry`), `SimulationWorld.Navigation/Footprints/Bridges/Underpasses/Transit`, компоненты | Core; частично Content definitions (через `UnitDefinition`), `SimulationWorld` |
| **Content** | `MapSource`, `MapCompiler`, `TerrainLayout`, `LocomotionCatalog` (компилирует `Locomotor`) | Gameplay + AI |
| **AI** | Запросы к `NavigationGrid`, площадки, достижимость | Gameplay (и через него Core/Navigation) |
| **Network / Godot / Headless** | Команды/кадры, чтение навигации | Gameplay (косвенно Content/Network) |

Скрытые связи, которые мешают «просто перенести папку»:

1. `TerrainCost` использует `SimulationWorld.SquareRoot` — игровой статический метод.
2. `TerrainRoutePlanner` принимает `UnitDefinition[]` и различает `Footprint`/`Flight` — игровые определения.
3. `BodyShape`/`BodyGeometry` лежат в Gameplay, но в namespace `OpenWarfareRTS.Core.Navigation`; их использует не только навигация, но и бой, стройка, транспорт, трансформация (94 упоминания).
4. `NavigationAgentState` — ECS-компонент Frent; он живёт в Gameplay, хотя описывает навигационное состояние.
5. `TerrainGeometry` и `BodyGeometry` вызывают друг друга (`IntersectsBox`), поэтому их нельзя механически разнести по разным сборкам без выноса общей геометрии.
6. `MotionIndex` использует `EntityId` (Core) и `BodyShape`; это нормально для Navigation над Core, но не для Navigation под Core.

## Критерии выбора

| Критерий | Что означает |
| --- | --- |
| Направление зависимостей | Нет циклов; Core не зависит от Gameplay; навигация не зависит от приказов/боя/экономики/UI |
| Владение состоянием | Навигация владеет алгоритмами/производными структурами, но не игровым состоянием карты (владение, разрушение, ремонт) |
| Повторное использование | AI/Content/headless/внешняя игра могут использовать навигацию без всего Gameplay |
| Стабильность API | Перенос сборки меняет identity типов; публичные типы должны быть осознанно ограничены |
| Стоимость изменений | Массовые правки using/namespace/тестов/экспорта; риск регрессии |
| Детерминизм | Перенос не меняет поведение и хеши; parity-проверки обязательны |
| Упаковка | Новый проект в solution, export pack Godot, NuGet/пакет внешней игры |
| Преждевременность | Не создавать пустой модуль/универсальный интерфейс без потребителя |

## Варианты

### A. Вернуть в Core

**Плюсы:** навигация ближе к ядру; Core уже содержит `NavigationGrid`/`IGridPathfinder`; один слой для «базовой симуляции».

**Минусы/риски:**

- Core станет большим и перестанет быть минимальным framework: pathfinding, профили, локальное движение, геометрия тел.
- Появятся зависимости от `UnitDefinition`/`Footprint`/`Flight`/`SimulationWorld`; либо Core начнёт знать игровые определения, либо потребуется большая инверсия.
- Нарушение [ADR 023](../../decisions/023-core-and-gameplay.md): Core определяет только сетку/контракт, а Gameplay — допустимые точки, веса, локальное движение и коллизии.
- `IGridPathfinder` уже даёт точку расширения; перенос алгоритмов в Core не добавляет новых возможностей, только связывает ядро.

**Вердикт:** не выбирать. Оставить в Core `NavigationGrid` и `IGridPathfinder` как данные/контракт; алгоритмы — выше.

### B. Оставить в Gameplay

**Плюсы:** ноль переносов; навигация может напрямую использовать `UnitDefinition`, `Footprint`, `Flight`, `SimulationWorld`; быстрее для L0/L1; меньше публичного API.

**Минусы/риски:**

- Gameplay уже большой; навигация тонет в приказах/бое/экономике.
- AI/Content зависят от всего Gameplay ради навигационных запросов.
- Скрытые связи (sqrt, BodyShape, UnitDefinition) закрепляются; выделить позже дороже.
- Граница «алгоритмы vs игровые правила» не enforced; любой код может залезть в nav.

**Вердикт:** допустимо как временное состояние, особенно пока L1 — прототип. Но целевая граница должна быть явной.

### C. Отдельный `OpenWarfareRTS.Navigation` над Core

```
Core (Frent, EntityId, SpatialState, WorldPosition/WorldBox, NavigationGrid, IGridPathfinder)
  <- Navigation (Locomotor/profile, terrain cost, fields/trees, route planner, local search, MotionIndex, zones/portals)
  <- Gameplay (SimulationWorld, orders, combat, footprints/bridges/transit state, adapters)
  <- AI / Content / Network / Godot / Headless
```

**Плюсы:**

- Чистая предметная область: навигация не знает приказов/боя/экономики.
- AI/Content/инструменты могут ссылаться на Navigation, не весь Gameplay.
- Assembly boundary не даст случайно использовать `SimulationWorld`/`UnitDefinition` в алгоритме.
- Легче тестировать зоны/маршруты/локальный поиск отдельно; проще будущая внешняя игра.
- Core остаётся минимальным; ADR 023 сохраняется (навигация по-прежнему не в Core).

**Минусы/риски:**

- Нужно убрать скрытые зависимости: sqrt, `UnitDefinition`, `BodyShape/BodyGeometry`, `NavigationAgentState`, `TerrainRoutePlanner`.
- `Locomotor` переезжает → Content тоже должен ссылаться на Navigation (или Gameplay реэкспортирует).
- `BodyShape/BodyGeometry` используются боем/стройкой; их дом надо выбрать отдельно (Core или Navigation), иначе Navigation станет «модулем коллизий».
- Публичные типы (`GridNavigator`, `WeightedNavigator`, `Locomotor`, `NavigationGrid`) меняют сборку; бинарные потребители пересобираются, source-совместимость сохраняется при тех же namespace.
- Многие навигационные типы сейчас `internal` (`TerrainRoutePlanner`, `RouteGeometry`, `TerrainCost`, `TerrainGeometry`, `MotionIndex`, `LocalMotionSearch`, `SharedRouteTree`, `GridNeighbors`). После разделения Gameplay их не увидит; нужен узкий публичный API (или адаптер в Navigation), а не `InternalsVisibleTo` на весь Gameplay.
- Новый проект/экспорт/тесты; риск регрессии при переносе.

**Вердикт:** рекомендуемая целевая архитектура, но поэтапно.

### D. `OpenWarfareRTS.Battlefield` над Core

**Что могло бы войти:** terrain runtime, слои/поверхности, мосты/тоннели, навигация, возможно видимость/сенсоры и общая геометрия.

**Плюсы:** сильная связность «карта + пространство + навигация»; один владелец runtime-карты для Gameplay/AI/инструментов.

**Минусы/риски:**

- Неясная граница: где заканчивается «поле боя» и начинаются правила игры (владение, разрушение, ремонт, урон, туман)?
- Легко превращается во второй Gameplay или в «модуль всего».
- Видимость/сенсоры имеют собственные решения (033/034) и ещё не готовы к общей runtime-модели.
- Нет второго потребителя, который оправдал бы такую ширину.

**Вердикт:** отложить. Вернуться, если появится общий потребитель карты/видимости вне Gameplay и будет ясно, какие правила остаются в Gameplay.

### E. Navigation под Core (примитивы карты внизу)

```
Navigation/Battlefield (WorldPosition, BodyShape, NavigationGrid, geometry)
  <- Core (EntityId, SpatialState, commands, Frent)
  <- Gameplay
```

**Плюсы:** Core может использовать примитивы карты/геометрии; навигация становится фундаментальной.

**Минусы:** навигационные алгоритмы не могут использовать `EntityId`/`SpatialState`; `MotionIndex`/локальный поиск требуют ID; придётся либо делать их generic, либо держать два слоя; `EntityId` — не навигационное понятие. Это самый дорогой вариант с неясной выгодой.

**Вердикт:** не выбирать сейчас.

## Где размещать спорные типы

| Тип | Предлагаемое место | Почему |
| --- | --- | --- |
| `NavigationGrid`, `IGridPathfinder` | Core (пока) | Данные/контракт, не алгоритмы; Content/AI уже используют; ADR 023 |
| `WorldPosition`, `WorldBox` | Core | Базовые координаты/геометрия |
| `BodyShape`, `BodyGeometry` | Core `Geometry` (предпочтительно) или Navigation | Используются боем/стройкой; это не только навигация. При переносе в Core убрать зависимость `BodyGeometry` от `TerrainGeometry.IntersectsBox` (вынести общий segment/box helper) |
| `Locomotor`, `TerrainRule` | Navigation | Профиль движения/цена; Content компилирует и ссылается на Navigation |
| `TerrainCost`, `RouteGeometry`, `GridNeighbors` | Navigation | Чистая навигационная математика; sqrt вынести в Core |
| `GridNavigator`, `WeightedNavigator`, `SharedRouteTree` | Navigation | Поиск по сетке/полям |
| `TerrainRoutePlanner` | Navigation с adapter-контрактом | Заменить `UnitDefinition[]` на `NavigationProfile[]` + `unitType -> profile`; Gameplay строит mapping |
| `DestinationResolver`, `GroupDestinations` | Navigation | Навигационные запросы/места; используют `EntityId` из Core |
| `MotionIndex`, `LocalMotionSearch`, `TerrainGeometry` | Navigation | Локальные тела/геометрия; `MotionIndex` использует `EntityId` из Core |
| `NavigationAgentState`, `NavigationRoute` | Gameplay (пока) или Navigation | ECS-состояние; можно оставить в Gameplay, чтобы не смешивать компоненты с алгоритмами |
| `SimulationWorld.Navigation/Footprints/Bridges/Underpasses/Transit` | Gameplay | Игровые правила/владение/разрушение; вызывают Navigation |
| `MapSource`, `MapCompiler` | Content | Пайплайн карт; `NavigationGrid` уже в Core |
| `Battlefield` (map runtime/visibility) | Не создавать | Нет конкретного потребителя/границы |

## Поэтапный план выделения

**Stage 0. Инвентаризация и защита границы (без изменения поведения).**
- Список типов/файлов и их зависимостей; отметить `UnitDefinition`, `SimulationWorld`, `BodyShape`, `TerrainGeometry` циклы.
- Architecture test/скрипт: навигационные файлы не используют `OpenWarfareRTS.Core.Orders`, `Combat`, `Economy`, `Construction`, `Godot`, `SimulationWorld`.
- Parity: сохранить текущие хеши/traces; перенос не должен менять поведение.

**Stage 1. Убрать скрытые зависимости и определить API.**
- `SquareRoot` → Core `IntegerMath` (или Navigation internal); убрать `SimulationWorld` из `TerrainCost`.
- `TerrainRoutePlanner`: принимать `NavigationProfile[]`/`NavigationSetup` + `int[] profileByType`; Gameplay строит из `UnitCatalog`/definitions.
- `BodyShape/BodyGeometry`: перенести в Core `Geometry` (generic) или в Navigation; разорвать цикл с `TerrainGeometry` через общий helper.
- `NavigationAgentState`: решить, остаётся ли в Gameplay; если в Navigation — проверить Frent-компонентную совместимость и сериализацию.
- Определить узкий публичный API Navigation (planner, profile, grid queries) и не расширять его без потребителя; не использовать `InternalsVisibleTo` на весь Gameplay.

**Stage 2. Создать `OpenWarfareRTS.Navigation`.**
- Новый csproj `net10.0`, reference только Core; solution; тесты; export pack.
- Перенести чистые файлы: `Locomotor`, `TerrainCost`, `RouteGeometry`, `GridNeighbors`, `GridNavigator`, `WeightedNavigator`, `SharedRouteTree`, `DestinationResolver`, `GroupDestinations`, `MotionIndex`, `LocalMotionSearch`, `TerrainGeometry`, `TerrainRoutePlanner` (после Stage 1).
- На первом шаге сохранить namespace `OpenWarfareRTS.Core.Navigation` для source-совместимости; имя сборки — `OpenWarfareRTS.Navigation`. Позже можно переименовать namespace отдельным решением.
- Gameplay: `ProjectReference` на Navigation; `SimulationWorld` — адаптер; Content/AI — ссылки по необходимости.

**Stage 3. Проверки.**
- `./tools/dev.sh build`, `test`, `verify`; parity хешей/traces; 1/4 workers/reverse; Godot export pack; headless.
- Убедиться, что Navigation не ссылается на Gameplay/Content/Godot; публичный API не шире нужного.

**Stage 4. `Battlefield` — только по триггеру.**
- Если появится общий runtime-карты/видимости вне Gameplay: вынести terrain/map layers/visibility в отдельный модуль, но сохранить правила разрушения/владения в Gameplay. Иначе не создавать.

## Триггеры решения

**Выделять Navigation сейчас/перед L1, если:**
- L1 добавляет зоны/порталы, и хочется, чтобы они сразу не залезали в Gameplay;
- появился второй потребитель навигации без Gameplay (AI-инструмент, headless nav-only, внешняя игра);
- нужна отдельная сборка/пакет/тесты навигации;
- скрытые зависимости уже мешают (sqrt/UnitDefinition/BodyShape).

**Оставить в Gameplay, если:**
- L1 — ещё прототип, API зон будет меняться;
- нет второго потребителя, а перенос добавляет риск без выгоды;
- команда предпочитает сначала измерить, потом делить.

В обоих случаях **не возвращать в Core** и **не создавать `Battlefield` без конкретного потребителя**.

## Рекомендация

1. **Зафиксировать целевую границу:** `Core <- Navigation <- Gameplay`; `Battlefield` — отложенная опция.
2. **Сделать Stage 0/1 сейчас:** убрать `SimulationWorld`/`UnitDefinition` из навигационного ядра, решить судьбу `BodyShape`; это полезно даже без нового проекта.
3. **Создать `OpenWarfareRTS.Navigation` перед L1** (или в начале L1), когда появится код зон; переносить только чистые алгоритмы, Gameplay оставить владельцем состояния/правил.
4. **Не менять namespace в первом переносе** (`OpenWarfareRTS.Core.Navigation`), чтобы не ломать исходники; переименование — отдельным решением после стабилизации.
5. **Проверять parity** на каждом этапе; новый модуль не должен менять хеши/поведение.

## Открытые вопросы

1. `BodyShape/BodyGeometry` — Core или Navigation? От этого зависит, станет ли Navigation также модулем коллизий.
2. `NavigationAgentState` — оставить ECS-компонентом в Gameplay или перенести в Navigation?
3. Нужен ли `IGridPathfinder` в Core после выделения, или контракт переезжает в Navigation?
4. Сохранять ли namespace `OpenWarfareRTS.Core.Navigation` навсегда или переименовать в `OpenWarfareRTS.Navigation` (ломает исходники)?
5. Нужен ли отдельный пакет/сборка для внешней игры, или достаточно project reference?
6. Есть ли реальный второй потребитель, оправдывающий `Battlefield`? Пока нет.
7. Кто владеет map runtime (terrain/footprints/bridges) — Gameplay или будущий Battlefield? Сейчас Gameplay.

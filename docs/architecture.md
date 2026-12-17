# Архитектура OpenWarfare RTS

OpenWarfare RTS — C#-движок для desktop RTS с независимой симуляцией наземного мира 2.5D. Godot, headless и сетевой матч используют общие игровые правила. Цель по масштабу — большие карты и 10 000+ объектов. Нагрузочные отчёты описывают конкретные сценарии, составы и бюджеты.

## Границы модулей

| Модуль | Ответственность и вход |
| --- | --- |
| [Core](../src/OpenWarfareRTS.Core/) | Frent, жизненный цикл сущностей, domain `EntityId`, фиксированный тик, команды, потоковая сессия. Здесь же базовая геометрия, `NavigationGrid` и `IGridPathfinder`. Зависимости ограничены .NET и Frent. |
| [Navigation](../src/OpenWarfareRTS.Navigation/) | Профили движения, доступность грунта, маршруты и групповые места, наземное и воздушное движение, пространственный индекс и навигационное состояние снимка. Зависит от Core. |
| [Gameplay](../src/OpenWarfareRTS.Gameplay/) | `SimulationWorld`, конкретные приказы и правила, живые мосты и транзит, footprint, бой, видимость, экономика, производство и проекции состояния. Зависит от Core и Navigation, использует публичный API Navigation. Публичные пространства имён по-прежнему начинаются с `OpenWarfareRTS.Core`. |
| [AI](../src/OpenWarfareRTS.AI/) | Планирование skirmish поверх Gameplay. ИИ выдаёт команды через игровой контракт. |
| [Content](../src/OpenWarfareRTS.Content/) | Компиляция YAML в типизированные каталоги Gameplay, Navigation и AI. Компиляция карт через `MapCompiler`. Чтение YAML использует DeclarativeContent. |
| [Game](../src/OpenWarfareRTS.Game/) | Сборка игры и подготовка матча поверх Content, Gameplay и AI. [Регистрация расширений C#](../src/OpenWarfareRTS.Game/README.md). В рецепте хранятся места, правила и параметры ботов. Каждый локальный запуск создаёт мир и планировщики заново. [Контракт и этапы перехода](research/release-1.0/game-builder.md). |
| [Network](../src/OpenWarfareRTS.Network/) | Прямой lockstep поверх Gameplay, лобби, повторы, восстановление и переподключение. Каталог матчей — отдельный сервис. |
| [Game.Network](../src/OpenWarfareRTS.Game.Network/) | [Адаптер лобби](../src/OpenWarfareRTS.Game.Network/MatchDocument.cs) для MatchRecipe v1–v3, лобби v6, старых журналов v2–v5 и CLI Replay. Зависит от Game и Network. |
| [Godot](../src/OpenWarfareRTS.Godot/README.md) | Провайдер ресурсов и координаты маркеров в DLL. Отдельно подключаются скрипты карт, отображения и управления. Библиотека зависит от Game и GodotSharp. |
| [Sandbox](../sandbox/) и [Sandbox3D](../sandbox3d/) | Сцены, выбор игры и настройка матча. [Изометрия](../sandbox/Controls/Sandbox.LocalMatch.cs), [авторские карты](../sandbox3d/Sandbox3DMap.cs) и [встроенный матч](../sandbox3d/BaseMatchScenario.cs) используют PreparedMatch. Сетевой адаптер подключает только изометрия. |
| [Samples](../src/OpenWarfareRTS.Samples/) | Лабораторные сценарии, проверки и проба редактора из `sandbox/Scenarios`. Сборка общая для потребителей репозитория и исключена из SDK. |
| [Headless](../tools/OpenWarfareRTS.Headless/) | Запуск и измерение симуляции без графики. Обычный запуск карты с манифестом использует Game. Для специальных сценариев сохранены фабрики из `sandbox/Scenarios`. |

[Core и Gameplay](decisions/023-core-and-gameplay.md) · [Navigation](decisions/057-navigation-module.md) · [Конфигурация игры](decisions/035-game-manifest.md) · [Сеть и повторы](../src/OpenWarfareRTS.Network/README.md)

## Тик и владение состоянием

[Core](../src/OpenWarfareRTS.Core/Simulation/Simulation.cs) принимает пакет команд на следующий фиксированный тик. [SimulationWorld](../src/OpenWarfareRTS.Gameplay/Simulation/SimulationWorld.cs) применяет правила и задаёт порядок фаз. Движение и обзор обновляются перед боем, производство выполняется после боя, затем публикуется кадр. Пауза и скорость воспроизведения меняют реальное расписание тиков.

У каждой изменяемой величины один владелец. Состояние юнитов хранится в компонентах Frent, а структуры вроде пространственных индексов производны. Domain `EntityId` сохраняет порядок команд, разрешения конфликтов, хеша и публикации. Порядок внутренних слотов ECS и завершения рабочих задач исключён из игровых решений. Последовательное выполнение служит проверкой параллельных фаз. [Фиксированный тик](decisions/002-simulation.md) · [Интеграция ECS](decisions/019-ecs-integration.md) · [Сменные механики](decisions/027-registered-transport-and-construction.md)

При активном [условии победы](../src/OpenWarfareRTS.Game/README.md#условия-победы) мир после последней фазы тика и синхронизации видимости одновременно проверяет всех оставшихся участников. [MatchProgress](../src/OpenWarfareRTS.Gameplay/Simulation/Victory.cs) хранит выбывание и итог. Итог входит в хеш, снимок, кадр и отчёт, а событие отмечает переход. Локальная сессия прекращает шаги и планирование на этом тике. Сам по себе конец записи или лимит исполнения не означает победу.

## Карта и навигация

Террейн, проходимость и поверхность заданы в сетке с собственным размером клетки. Движение проверяет точные мировые координаты и форму тела вдоль траектории. Gameplay компонирует карту из живых объектов. Navigation планирует по эффективной карте и профилю движения, а локальное исполнение учитывает соседние тела. Штатные приказы используют прямой отрезок, поля и групповые деревья. Экспериментальный L2 для наземных приказов включается явно через `GameplayMechanics.UseGlobalRoutes` и предусматривает штатный fallback. [Тела и footprint](decisions/012-buildings-and-geometry.md) · [Мосты и транзит](decisions/056-tunnels-and-portals.md) · [Состояние и план навигации](research/navigation-layers/roadmap.md)

[Боезапас и снабжение](ammunition.md) используют отдельные компоненты Gameplay. `AmmoState` хранит остатки по именам, `AmmoServiceState` — заявку, назначенного поставщика и ход обслуживания. Оружие и способности списывают стоимость в момент успешного действия. После боевой фазы выжившие юниты запрашивают пополнение. Полевые поставщики, аэродромы и ангары обслуживают запасы через один API.

## Хосты, кадры и восстановление

Хосты отправляют команды и читают [кадры и события](../src/OpenWarfareRTS.Gameplay/Hosting/FrameExchange.cs). Представление получает семантические позы, состояния и анимации, в том числе выборку с учётом видимости конкретного игрока. Models, ресурсы Godot и локальный ввод принадлежат хосту. Игровая геометрия и результаты вычисляются в симуляции. [Представление](decisions/007-presentation.md) · [Видимость](decisions/033-fog-of-war.md)

Кадр обслуживает отрисовку, хеш обнаруживает расхождения, а [runtime-снимок](../src/OpenWarfareRTS.Gameplay/Recovery/SimulationWorld.Snapshot.cs) восстанавливает каноническое состояние в совместимом мире на границе тика. Журнал команд и снимки используются для повторов и возврата в сетевой матч. [Восстановление по журналу](decisions/042-net4-replay-recovery.md) · [Снимки и переподключение](decisions/043-net4-runtime-snapshot-rejoin.md)

Для YAML и сцен Godot доступен общий [компилятор карт](../src/OpenWarfareRTS.Content/Maps/MapCompiler.cs). Симуляция получает независимый артефакт `.ortmap.json`. Bundle сцены указывает на ту же игровую проекцию, которую может загрузить headless. [Создание и запуск карт](map-authoring.md) · [Контракт bundle](decisions/050-godot-scene-map-bundle.md)

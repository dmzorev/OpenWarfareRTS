# Что проверено перед предложением о версии 1.0

[Выводы и приоритеты](README.md) · [Проект SDK](sdk.md)

Срез OpenWarfare `bef047e2f71f0df2cc08ad1ace79c1cd21817a9f`, 14 декабря 2026 года. В начале обзора изменения к `2ef1b049` были в индексе, затем HEAD перешёл на указанный коммит. Основные запуски выполнены после этого перехода. Во время исследования продолжались отдельные правки полигонов и адаптера Godot. Выводы и прогоны не удостоверяют эти последующие правки. Сравнение с соседней игрой ограничено способом подключения библиотек. Код сторонних проектов не заимствовался.

## Что запущено

На macOS 27.2.1 arm64, 14 логических процессоров, SDK 10.0.400, runtime .NET 10.0.11. Из корня проекта выполнены следующие команды.

```sh
./tools/dev.sh test --filter='Mechanic registration'
./tools/dev.sh test --filter='Configuration:'
./tools/dev.sh test --main
./tools/dev.sh benchmark --ecs-benchmark --count=10000 --ticks=128
```

Оба фильтра прошли. Основной набор прошёл с 598 проверками движка, 20 DeclarativeContent и 9 сетевыми. При сборке были предупреждения NU1900 о недоступности сведений NuGet и CS0649 об `OpenRtsMapGizmos.MarkerHeight`. Успешные проверки не подтверждают актуальность сведений о зависимостях. Отдельные интеграционные наборы, оконный Godot, экспорт, матч между компьютерами и Steam не запускались.

### Внешний YAML и выбор ИИ

Временный каталог за пределами проекта, без `mods.yaml`. Манифест содержит `Version: 1`, `Title: Sample`, `Rules: [rules]`. Файл `rules/base.yaml` содержит два объявления.

```yaml
^base: {Health: {HP: 100}}
scout: {Inherits: ^base}
```

Запуск Release headless с `--mod=<абсолютный путь к game.yaml>` дал один конкретный тип. Добавление `rules/addon.yaml` с `scout: {Health: {HP: 120}}` дало ошибку с координатами обоих объявлений. Замена содержимого addon на `beacon: {Health: {HP: 120}, Beacon: {Score: 2}}` дала ошибку о неизвестном трейте и список допустимых. Проверялась только компиляция каталога.

Для следующего опыта скопирован [исходный набор](../../../sandbox/content/isometric/start-sets/supply.yaml) с единственной заменой строки `id: supply` на `id: custom`. В Debug после основной сборки запущен один и тот же headless.

```sh
dir=$(mktemp -d)
sed 's/^id: supply$/id: custom/' sandbox/content/isometric/start-sets/supply.yaml > "$dir/custom.yaml"
for start in isometric/start-sets/supply.yaml "$dir/custom.yaml"; do
  dotnet tools/OpenWarfareRTS.Headless/bin/Debug/net10.0/OpenWarfareRTS.Headless.dll \
    --mod=isometric --skirmish-ai --start-set="$start" --ticks=100
done
```

Оба раза 92 определения, профиль `combined-arms-skirmish`, версия политики 8, одна команда, 15 сущностей на тике 100. Конечный StateHash совпал полностью.

```text
9614C4BF8F85BC43E8940CB9B2763C98FA23639920882C162449F9EB0CDC2C49
```

В отдельном временном .NET 10 приложении вызвана фактическая [логика лобби](../../../src/OpenWarfareRTS.Game.Network/MatchSetupOptions.cs), которую включает [сборка сетевых тестов](../../../tests/OpenWarfareRTS.Network.Tests/OpenWarfareRTS.Network.Tests.csproj). Загружены `isometric/game.yaml` и его карта по умолчанию. Для каждого набора созданы четыре места со стартами 0–3. Первое — человек, второе — человек или бот, последние закрыты. Параметры `Fog=0`, `Delay=2`, `TickRate=25`, `Local=false`. Последовательность вызовов — `Bind(map, set)`, `Serialize()`, `MatchSetupOptions.Parse(...).Prepare(map, set)`.

| Старт | Два человека | Человек и бот |
| --- | --- | --- |
| supply | 14 начальных объектов | 14 начальных объектов |
| custom | 14 начальных объектов | «Недоступные места или ИИ для этой карты/режима.» |

Окно лобби не открывалось. Ограничение повторяется в [доступности элементов меню](../../../sandbox/Controls/MatchSetupScreen.cs#L253). Сам [бот](../../../src/OpenWarfareRTS.AI/SkirmishAi.cs#L95) умеет проверять наличие нужного типа и доступность начальных рецептов. Это основание заменить проверку по имени проверкой совместимости. Равный хеш мира не делает стартовые наборы взаимозаменяемыми для старого повтора. [Отпечаток набора включает ID](../../../src/OpenWarfareRTS.Content/Maps/StartingSet.cs#L31).

### Проходимость

Отдельные запуски Release на одном worker без явного флага регулирования потока. Подсчитаны суммы по группам из JSON, служебные объекты и охрана в знаменатель не входят.

```sh
for scenario in bridge-head-on map-bridge-head-on base-clear base-bypass; do
  DOTNET_TieredCompilation=0 dotnet tools/OpenWarfareRTS.Headless/bin/Release/net10.0/OpenWarfareRTS.Headless.dll \
    --benchmark --navigation-local="$scenario" --workers=1
done
```

| Сценарий, 1 280 тиков при 25 Гц | Группа | Вошли | Пересекли середину | Вышли | Прибыли |
| --- | ---: | ---: | ---: | ---: | ---: |
| bridge-head-on | 80 | 59 | 9 | 0 | 0 |
| map-bridge-head-on | 80 | 80 | 80 | 80 | 78 |
| base-clear | 32 | 32 | 32 | 32 | 32 |
| base-bypass | 32 | 25 | 0 | 0 | 0 |

В картовом варианте действует механизм допуска на мост, в обычном сценарии он отсутствует. У картового варианта другое устройство мира. Это сравнение двух сценариев, не изолированный эффект одного переключателя. [Ветвление стенда](../../../tools/OpenWarfareRTS.Headless/LocalNavigationBenchmark.cs#L30) · [определения метрик](../../verification/069-local-navigation-traffic.md). За заданное окно у `base-bypass` ни один из пяти охранников не сдвинулся. Нужен отдельный выбор поведения для разрешённого уступания и намеренного удержания позиции. Данные не означают, что все игровые мосты заблокированы.

### Сбой общего навигационного примера

Запуск Release headless без указания мода с `--navigation --workers=1 --count=10000 --ticks=64` из [руководства](../../development.md#L72) завершился с кодом 1 после успешного чтения 92 определений. Сообщение — `Initial terrain does not permit stopping`. Во внешней пробе с ростом количества от 1 первая ошибка на шестой сущности `escort-corvette`. У её профиля `naval-corvette` первая поверхность запрещает остановку. [Отбор типов](../../../sandbox/Scenarios/NavigationScenario.cs#L20) учитывает подвижность, полёт и габариты, [проверка старта](../../../src/OpenWarfareRTS.Gameplay/Simulation/SimulationWorld.cs#L178) учитывает также грунт. Стенд выиграет от собственного фиксированного набора типов и отдельной проверки актуального контента на совместимой карте. Ослаблять проверку симуляции не следует.

## Стоимость тика

### Эталонный синтетический профиль

После первого запуска через dev.sh повторён прямой запуск той же Release-сборки трижды с `DOTNET_TieredCompilation=0` и `--benchmark --ecs-benchmark --count=10000 --ticks=128`. Ниже медианы **трёх повторов**. Для каждого профиля итоговый хеш совпал между повторами. [Методика стенда](../../../tools/OpenWarfareRTS.Headless/EcsBenchmark.cs) исключает первый тик из p95, прогревается на меньшем мире, копирует позы и считает отчёт однократно в конце каждого мира.

| Профиль | Итоговое число | p95 Step, мс | CopyPoses, мс | Report, мс | Выделено в Step за 128 тиков, байт |
| --- | ---: | ---: | ---: | ---: | ---: |
| units | 10 000 | 1,83 | 1,63 | 4,62 | 5 041 920 |
| mixed | 13 872 | 4,27 | 2,28 | 8,65 | 7 033 488 |
| production | 13 872 | 4,35 | 2,26 | 17,95 | 39 352 296 |

Поле `SnapshotMilliseconds` здесь означает копирование поз. Сохранение мира и публикация полного кадра — другие операции. Нет сравнения двух реализаций ECS. Исторический [отчёт E4c → E5](../../verification/020-ecs-integration.md) также сравнивал стадии интеграции с разными оптимизациями. Использовать разницу этих чисел для оценки замены библиотеки нельзя.

### Пошаговая проверка с навигацией, хешем и публикацией

Временное .NET-приложение с прямыми ссылками на Release DLL из headless. Вместо несовместимого игрового каталога взято [одно определение из штатного теста на 10 000](../../../tests/OpenWarfareRTS.Tests/NavigationChecks.cs#L484). Мир прогрет отдельным запуском на 500 объектах. Затем в одном процессе созданы четыре новых мира в порядке строк таблицы. В каждом 64 тика. Один групповой приказ на первом тике. Отрисовки, сети, ботов и конкурентных читателей кадров нет. Использованы `Stopwatch.GetTimestamp()`, `Stopwatch.GetElapsedTime`, `GC.GetAllocatedBytesForCurrentThread()` вокруг отчёта. Ниже существенная часть методики.

```csharp
var catalog = UnitCatalog.Load([new("test","unit: {Health: {HP: 100}}")]);
var commands = NavigationScenario.Commands(count, 64);
using var world = NavigationScenario.Create(catalog, count, workers, reverse);
var frames = new FrameExchange();
for (int i = 0; i < 64; i++)
{
    world.Step(i == 0 ? commands : []);
    var hash = world.Report().StateHash;
    if (!frames.TryPublish(world)) throw new Exception();
}
```

Время в миллисекундах. Для p95 каждого столбца взята 60-я величина из 63 отсортированных наблюдений после первого тика. Полный интервал измерялся отдельно от отдельных фаз.

| Workers и порядок | Первый полный тик | p95 Step | p95 Report | p95 TryPublish | p95 полного интервала |
| --- | ---: | ---: | ---: | ---: | ---: |
| 1 обычный | 138,97 | 3,98 | 9,43 | 1,91 | 14,13 |
| 4 обратный | 137,24 | 4,04 | 9,49 | 1,50 | 14,68 |
| 1 обычный | 138,70 | 4,05 | 9,49 | 1,64 | 14,20 |
| 4 обратный | 142,10 | 4,11 | 9,66 | 1,83 | 14,79 |

Конечный хеш всех четырёх запусков — `CDB1A8344D67193AC6E9D8896BA8BBA32BACB8E9EC6211901355A20C1A6FEDFC`. За вызов Report в среднем выделялось 9 110 240–9 110 360 байт на текущем потоке. Счётчик учитывает и временные объекты. Объём удерживаемой памяти здесь не измерялся. [Report](../../../src/OpenWarfareRTS.Gameplay/Simulation/SimulationWorld.cs#L432) включает синхронизацию, сортировку, запись определений, сущностей и карты в MemoryStream и SHA-256. Доля отдельных операций не измерялась. Сам [первый шаг](../../../src/OpenWarfareRTS.Gameplay/Simulation/SimulationWorld.cs#L202) дополнительно фиксирует исходный хеш. У [сетевого хоста](../../../src/OpenWarfareRTS.Network/StarSession.Host.cs#L430) после шага есть ещё журнал и рассылка. При 25 Гц бюджет составляет 40 мс. Первая итерация выходит за этот бюджет, остальные результаты не гарантируют производительность полноценного матча. Раздельные замеры поиска пути, локального движения, боя, сетевого ожидания и GPU нужны на целевой смеси юнитов.

## Карта доказательств

Ссылки на код относятся к срезу выше. Статические выводы ограничены указанными точками входа.

| Вывод | Основание и границы |
| --- | --- |
| C01. Существующий мод выбирает манифест, независимые правки требуют нового слоя | S01. [ModCatalog](../../../src/OpenWarfareRTS.Content/Configuration/ModCatalog.cs#L39), [GameManifest](../../../src/OpenWarfareRTS.Content/Configuration/GameManifest.cs#L48), [Definitions](../../../libs/DeclarativeContent/Definitions.cs#L47), [UnitCatalog](../../../src/OpenWarfareRTS.Content/Catalogs/UnitCatalog.cs#L63). Реестр доступен в библиотеке, в каталоге он создаётся локально. Подтверждено пробой YAML |
| C02. Хосты могут приготовить разные условия | S02. [Настройки](../../../src/OpenWarfareRTS.Content/Configuration/GameSettings.cs#L8) допускают 1–1000 Гц, [headless](../../../tools/OpenWarfareRTS.Headless/Program.cs#L249) передаёт настройку, [меню](../../../sandbox/Controls/MatchSetupScreen.cs#L66) выбирает из 15/25/40, исходно 25. [Загрузка AI](../../../sandbox/Controls/Sandbox.MatchSetup.cs#L114) выполняется и для сетевого режима с людьми. При [пересборке лобби](../../../sandbox/Controls/Sandbox.Network.cs#L61) проверить смену уже выбранного профиля при переходе на море. Это гипотеза для теста, случай смены карты не запускался |
| C03. Смена конкретной механики доступна, полная композиция ограничена | S03. [Регистрации](../../../src/OpenWarfareRTS.Gameplay/Simulation/GameplayMechanics.cs#L10), [обёртки приказов](../../../src/OpenWarfareRTS.Gameplay/Orders/OrderHandler.cs#L4), [реальный пример](../../../tests/OpenWarfareRTS.Tests/DroneEscortChecks.cs#L131), [проверки транспорта](../../../tests/OpenWarfareRTS.Tests/TransportConstructionMechanicChecks.cs#L12), [ограничения wire](../../../src/OpenWarfareRTS.Network/Wire.cs#L13). Внешний вызов BuiltIn для Move вернул MoveOrder. Публичный Create у регистрации захвата отсутствует |
| C04. Frent входит в контракты расширений | S04. [Захват](../../../src/OpenWarfareRTS.Gameplay/Capture/ICaptureMechanic.cs#L6), [транспорт](../../../src/OpenWarfareRTS.Gameplay/Transport/ITransportMechanic.cs#L5), [стройка](../../../src/OpenWarfareRTS.Gameplay/Construction/IConstructionMechanic.cs#L6), [снимки](../../../src/OpenWarfareRTS.Core/IRuntimeSnapshotMechanic.cs#L7), [движение](../../../src/OpenWarfareRTS.Navigation/Ground/GroundMovement.cs#L12). Прямой using Frent в 76 исходниках под src, из них 3 Core, 65 Gameplay и 8 Navigation. Счётчик не измеряет трудоёмкость переноса |
| C05. Восстановление зависит от вида механики | S05. [Проверка поддержки](../../../src/OpenWarfareRTS.Gameplay/Recovery/SimulationWorld.Snapshot.cs#L87), [специальная ветка TimedCapture](../../../src/OpenWarfareRTS.Gameplay/Recovery/CaptureSystem.Snapshot.cs#L6), [пример расширения](../../../tests/OpenWarfareRTS.Network.Tests/RuntimeSnapshotChecks.cs#L111). Обёртке недостаточно просто переслать Advance |
| C06. Граница игры проходит через демонстрационные проекты | S06. [2D](../../../sandbox/OpenWarfareRTS.Sandbox.csproj#L9), [3D](../../../sandbox3d/OpenWarfareRTS.Sandbox3D.csproj#L8), [headless](../../../tools/OpenWarfareRTS.Headless/OpenWarfareRTS.Headless.csproj#L4), [тест экспорта](../../../tools/dev_maps.py#L181). Соседний OpenRTS.CnC, срез 6076917, game/OpenRTS.CnC.csproj и Main.Match.cs, использует старые имена, подключение исходников, сменную скорость и EndOfTick. Не собирался |
| C07. Сессия умеет закончиться технически, общего игрового исхода в исследованном skirmish нет | S07. [EndTick=0](../../../src/OpenWarfareRTS.Game.Network/MatchSetupOptions.cs), [финал хоста](../../../src/OpenWarfareRTS.Network/StarSession.Host.cs#L442), [сетевые ограничения](../../../src/OpenWarfareRTS.Network/README.md), [локальный запуск](../../../sandbox/Sandbox.cs#L441), [меню](../../../sandbox/Controls/Sandbox.TerminalHud.cs#L104), [состояние бота](../../../src/OpenWarfareRTS.AI/SkirmishAi.cs#L14). Внешняя игра может определить собственный исход |
| C08. У Godot уже есть редактор и компиляция, требуется поставка для потребителя | S08. [Ветвление 2D и 3D](../../../sandbox/addons/openrts_editor/OpenRtsEditorPlugin.cs#L258), [зависимость от Sandbox](../../../sandbox/addons/openrts_editor/PlaytestProcess.cs#L57), [привязки актёров](../../../sandbox3d/Sandbox3D.ActorView.cs#L65), [узлы 3D](../../../sandbox3d/Sandbox3D.cs#L468). Риск масштабирования по числу актёров, без оценки FPS |

Временная внешняя сборка через `Assembly.GetExportedTypes()` насчитала в Debug 30 типов Core, 143 Gameplay, 37 Navigation, 64 Content, 14 AI, 49 Network. Число охватывает все публичные типы, включая инфраструктуру. У Core, Gameplay и Navigation включён Pack, у Content, AI и Network — нет. Версия Frent [закреплена в Core](../../../src/OpenWarfareRTS.Core/OpenWarfareRTS.Core.csproj#L10). Указанный в [README](../../../README.md) ориентир SDK 10.0.105 уже расходится с [global.json](../../../global.json), задающим 10.0.400 и latestFeature. Синхронизацию требований установки стоит включить в проверку чистого проекта.

Внешние источники — официальная документация Valve, Microsoft и Godot, просмотрены соответствующие разделы 14 декабря 2026 года. Прямые ссылки стоят рядом с рекомендациями в [проекте SDK](sdk.md). Документация подтверждает поведение API поставщиков. Работоспособность конкретной интеграции, сроки выпуска и доступность функций для конкретного приложения требуют отдельного пилота.

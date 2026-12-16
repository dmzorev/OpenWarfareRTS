# OpenWarfare для Godot .NET

Для небольшой игры достаточно библиотеки `OpenWarfareRTS.Godot`. Она подключает `Game` и работает с ресурсами проекта. Камера, выбор юнитов, визуальные модели, сцена и жизненный цикл сессии принадлежат игре. Пример минимального подключения — соседний OpenWarfareSDK3D.

## Подключение

В корне движка выполните `./tools/dev.sh verify-sdk` или `pwsh -File .\tools\dev.ps1 verify-sdk`. Добавьте абсолютный путь к `artifacts/packages` в источники NuGet проекта. Можно скопировать каталог на другую машину. Для Frent, YamlDotNet и Godot .NET SDK нужен обычный источник зависимостей или локальный кэш. В проекте Godot .NET 4.7.2 с `net10.0` добавьте

```xml
<ItemGroup>
  <PackageReference Include="OpenWarfareRTS.Godot" Version="0.1.0-preview.10" />
</ItemGroup>
```

NuGet сам подключит [файл сборки](OpenWarfareRTS.Godot.targets). Для разработки из исходников замените ссылку на пакет следующими элементами. Задайте `OpenWarfareRoot` до запуска редактора.

```xml
<ItemGroup>
  <ProjectReference Include="$(OpenWarfareRoot)/src/OpenWarfareRTS.Godot/OpenWarfareRTS.Godot.csproj" />
</ItemGroup>
<Import Project="$(OpenWarfareRoot)/src/OpenWarfareRTS.Godot/OpenWarfareRTS.Godot.targets" />
```

В OpenWarfareSDK3D и HyperverseFrontierWarfare уже настроены оба варианта. По умолчанию используется соседний checkout движка. Для перехода на пакеты задайте в окружении `OpenWarfareVersion=0.1.0-preview.10` и `RestoreAdditionalProjectSources` с абсолютным путём к каталогу пакетов. При повторной упаковке той же версии используйте новый каталог `NUGET_PACKAGES`, чтобы NuGet не взял предыдущую сборку. Скрипты сверки с headless в обоих проектах требуют исходников CLI.

## Первый матч

```csharp
using OpenWarfareRTS.Game;
using OpenWarfareRTS.Godot;

var content = new GodotContent("res://content/");
var manifest = content.LoadManifest("game.yaml");
var game = GameBuilder.Standard("willow").Build(manifest);
var inputs = game.LoadDefaultMatch();
var request = MatchRequest.ForMap(inputs.Map, seed: 1);
var match = game.Prepare(inputs, request).Require();
var session = match.StartLocal();
```

Сохраните сессию в узле сцены и вызовите `Dispose` при выходе. Для перезапуска можно снова вызвать `match.StartLocal()`. Загружайте ресурсы и считывайте узлы на потоке сцены. Добавьте YAML и данные карт в фильтр экспорта. ID игры должен сохраняться при воспроизведении рецепта.

- [GodotContent](Runtime/GodotContent.cs) читает манифест относительно корня. Для уже скомпилированной сцены используйте `content.LoadMatch(game, compiled, mapPath, startSetPath)`. Для Skirmish по умолчанию берётся набор из настроек. Фиксированная расстановка не принимает набора.
- [GodotMap.Position](Runtime/GodotMap.cs) переводит локальные XZ в мировые единицы с округлением. Для маркера под трансформированным родителем сначала вызовите `board.ToLocal(marker.GlobalPosition)`. Высоту задаёт сетка. `inputs.WithOpponent(startId, rally)` рассчитан на дуэль с глобальными XZ в клетках, как в 3D-полигоне.
- `MatchRequest.ForMap` назначает людей по порядку стартов и проверяет права игроков. Третьим аргументом можно передать функцию выбора места. Для своего лобби с перестановками, командами и неполным списком стартов создайте `MatchRequest` явно.

[PlanarCamera](Runtime/PlanarCamera.cs) доступна из DLL в пространстве имён `OpenWarfareRTS.Godot.Controls`. Для плоской карты используйте `PlanarCamera.GroundPoint`, для высоты в клетках — `GodotMap.SurfaceHeight(grid, cell)`. В SDK3D выбор по лучу на склоне остаётся в Board. [ImpactMaterials](Runtime/ImpactMaterials.cs) даёт звуку и визуальным эффектам единый выбор материала поверхности.

Варианты запуска, замены и обёртки планировщика и производства регистрируются в [модуле игры](../OpenWarfareRTS.Game/README.md). Настройки отображения не входят в игровой хеш.

## Подключаемые скрипты

Профиль Hyperverse и Sandbox3D добавляет в проект следующие свойства до импорта файла сборки.

```xml
<PropertyGroup>
  <OpenWarfareMapScripts>src/Maps/Shared</OpenWarfareMapScripts>
  <OpenWarfareAudio>true</OpenWarfareAudio>
  <OpenWarfareRendering>3D</OpenWarfareRendering>
  <OpenWarfareControls>src/UI/Shared</OpenWarfareControls>
  <OpenWarfareVerification>true</OpenWarfareVerification>
</PropertyGroup>
```

| Свойство | Что подключает |
| --- | --- |
| `OpenWarfareMapScripts` | Узлы карты, геометрию предпросмотра, рельеф, сбор данных сцены и gizmo. Плагин редактора и кнопки сборки определяет игра. |
| `OpenWarfareRendering` | Профиль `3D` можно использовать со своим HUD. Внутренний профиль `Isometric` опирается на сцены и узлы изометрического полигона. |
| `OpenWarfareControls` | Управление, HUD, миникарта и их графические ресурсы. Путь задаёт каталог копирования скриптов. |
| `OpenWarfareAudio` | Звук и сэмплы. Значение `true` подключает их отдельно. С профилем отрисовки звук включён по умолчанию для совместимости с предыдущей версией. Для своего звука укажите `false`. |
| `OpenWarfareVerification` | Добавляет демонстрационные проверки для 3D. Для обычной игры свойство можно пропустить. |

После смены путей или отключения модуля уберите из проекта его старые генерируемые копии. Каталоги `Shared` выделите под генерируемые файлы и исключите из Git. Во время сборки MSBuild обновляет скрипты с путями `res://` и компилирует остальные исходники модуля в сборке игры. Не редактируйте копии и не меняйте пути у существующих сцен без переноса ссылок. Сборка из исходников читает часть узлов и графики из `sandbox`. В пакет эти файлы и [уведомления о лицензиях](../../ASSET-LICENSE.md) входят напрямую.

Для своей сети добавьте `OpenWarfareRTS.Network`. Адаптер `OpenWarfareRTS.Game.Network` нужен для формата лобби изометрического полигона и его повторов. В Hyperverse собственные правила лобби. Примеры независимых проверок — [локальная запись и повтор](../../tests/PackageConsumer/Program.cs) и [сборка Godot](../../tests/GodotPackageConsumer/GodotPackageConsumer.csproj).

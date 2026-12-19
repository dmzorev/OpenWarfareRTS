# OpenWarfare для Godot .NET

Для небольшой игры достаточно библиотеки `OpenWarfareRTS.Godot`. Она подключает `Game` и работает с ресурсами проекта. Камера, выбор юнитов, визуальные модели, сцена и жизненный цикл сессии принадлежат игре. Пример минимального подключения — соседний OpenWarfareSDK3D.

## Подключение

В корне движка выполните `./tools/dev.sh verify-sdk` или `pwsh -File .\tools\dev.ps1 verify-sdk`. Добавьте абсолютный путь к `artifacts/packages` в источники NuGet проекта. Можно скопировать каталог на другую машину. Для Frent, YamlDotNet и Godot .NET SDK нужен обычный источник зависимостей или локальный кэш. В проекте Godot .NET 4.7.2 с `net10.0` добавьте

```xml
<ItemGroup>
  <PackageReference Include="OpenWarfareRTS.Godot" Version="0.1.0-preview.20" />
</ItemGroup>
```

NuGet сам подключит [файл сборки](OpenWarfareRTS.Godot.targets). Для разработки из исходников замените ссылку на пакет следующими элементами. Задайте `OpenWarfareRoot` до запуска редактора.

```xml
<ItemGroup>
  <ProjectReference Include="$(OpenWarfareRoot)/src/OpenWarfareRTS.Godot/OpenWarfareRTS.Godot.csproj" />
</ItemGroup>
<Import Project="$(OpenWarfareRoot)/src/OpenWarfareRTS.Godot/OpenWarfareRTS.Godot.targets" />
```

В OpenWarfareSDK, OpenWarfareSDK3D и HyperverseFrontierWarfare уже настроены оба варианта. По умолчанию используется соседний checkout движка. Для перехода на пакеты задайте в окружении `OpenWarfareVersion=0.1.0-preview.20` и `RestoreAdditionalProjectSources` с абсолютным путём к каталогу пакетов. При повторной упаковке той же версии используйте новый каталог `NUGET_PACKAGES`, чтобы NuGet не взял предыдущую сборку. Скрипты сверки с headless через стандартный CLI требуют исходников движка.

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

## Расширение Warfare-MCP из игры

Публичные [WarfareMcpRegistry](Runtime/WarfareMcpRegistry.cs) и [WarfareMcpHost](Runtime/WarfareMcpHost.cs) находятся в `OpenWarfareRTS.Godot.Automation`. Адаптер игры создаёт реестр при запуске локальной сессии с флагом `--warfare-mcp`. Launcher передаёт флаг с путём к своему приватному сокету.

- `RegisterTool` принимает имя, описание, JSON Schema аргументов и обработчик. Используйте префикс игры для имени, проверяйте права и игровые ограничения в обработчике. Для приказа вызывайте штатный метод сессии и возвращайте квитанцию постановки в очередь.
- `RegisterResource` принимает постоянный URI вида `warfare://<игра>/<данные>`, имя, описание и функцию чтения. Возвращайте JSON из кадра текущего игрока. Для несовместимого изменения схемы используйте новое имя инструмента или версию в URI ресурса.
- Передайте готовый реестр в `new WarfareMcpHost(socketPath, registry)`. Имена инструментов и URI ресурсов должны быть уникальны. Конструктор фиксирует регистрацию на время жизни хоста. Вызывайте `Process()` в потоке игры после появления первого кадра. Освобождайте хост через `Dispose()` при выходе из сцены.

Launcher из репозитория движка принимает `--project <каталог с project.godot>` и обнаруживает инструменты и данные у запущенной игры через `tools/list` и `resources/list`. Добавьте `--headless` для запросов без графики. Определения и вызовы MCP принадлежат хосту игры и исключены из рецепта и хеша симуляции. [Запуск](../../docs/development.md#локальный-warfare-mcp)

## Сдача и итоги

[MatchResults](Runtime/MatchResults.cs) доступен в `OpenWarfareRTS.Godot`. Родитель владеет слоем интерфейса. Передавайте состояние из текущего кадра, включая кадры после перемотки.

```csharp
var results = new MatchResults(this,
    player => session.SubmitForPlayer(player, WorldCommand.Surrender()), Restart);
// При обработке кадра
results.Update(frame.Match, localPlayer, frame.TickRate);
```

`Restart` должен освободить предыдущую сессию, сбросить представление, вызвать `results.Reset()` и создать новую сессию. При смене сцены новый слой создаётся вместе с ней. Для наблюдателя передавайте номер 0, а для режима просмотра задайте `surrender: null`. Пропускайте игровой ввод, пока `results.Modal` активно. Для локализации своей причины победы передайте `formatReason`. Необязательные действия `watch` и `exit` добавляют кнопки повтора и возврата в меню.

## Кнопки действий

[UnitActionBar](Runtime/UnitActionBar.cs) создаёт обычные кнопки Godot для [действий модуля](../OpenWarfareRTS.Game/README.md#приказы-действия-и-кнопки). Для своего оформления передайте четвёртым аргументом фабрику `Func<ActionButtonBinding, Button>`.

```csharp
var input = new GodotActionInput(match, overlay,
    (owner, command) => session.SubmitForPlayer(owner, command));
var bar = new UnitActionBar(row, match.Actions, request => input.Activate(player, request));
```

Храните оба объекта в сцене матча. При смене кадра или выделения вызовите `bar.Refresh(player, selectedPoses)` и `input.Refresh(frame, player, selectedIds)` для одного наблюдения. Панель объединяет одинаковые команды и отправляет их готовым получателям владельца. Передавайте свободные клавиши в `bar.HandleKey(code, shift)`. Для нажатия кнопки Shift считывается из Godot.

## Режимы ввода и курсоры

[GodotActionInput](Runtime/GodotActionInput.cs) создаёт один дочерний `Control` поверх игрового поля. Он не перехватывает мышь. Зарегистрируйте в модуле оформление для кнопки с курсором `survey.pin` из [примера выбора клетки](../OpenWarfareRTS.Game/README.md#режимы-ввода-и-цели).

```csharp
game.AddCursor("survey.pin", static (canvas, choice) =>
{
    var color = choice.Valid ? Colors.LightGreen : Colors.OrangeRed;
    canvas.DrawArc(Vector2.Zero, 12, 0, Mathf.Tau, 32, color, 2, true);
});
```

Отрисовка идёт в локальных координатах относительно указателя. Адаптер сам рисует текст `choice.Hint`. Проекция на поверхность, поиск модели в кадре и приоритет HUD остаются у сцены.

- Пока `input.Active`, передайте в `input.Hover(frame, player, new(point, entity), pixel, shift)` координаты указателя в области просмотра и результат попадания. Передавайте `null` для отсутствующей точки и `default` для отсутствующего объекта. Над панелями вызовите `input.HideCursor()`.
- ЛКМ повторно определяет цель и вызывает `input.Confirm(frame, player, new(point, entity), shift)`. Обработайте клик даже при отказе. Он не должен одновременно менять выделение.
- ПКМ, Esc, потеря фокуса и перезапуск вызывают `input.Cancel()`. При выходе из сцены вызовите `input.Dispose()`. Отключайте ввод в повторах. Если сцена скрывает системный курсор, при выходе восстановите его.

В SDK3D откройте `Reinforcements.tscn`, выберите ретранслятор и нажмите V. В Hyperverse запустите `--skirmish-ai --renewable-supply`, выберите свою шахту и нажмите K.

## ПКМ и сочетания клавиш

Для [контекстных приказов и горячих клавиш](../OpenWarfareRTS.Game/README.md#контекстные-приказы-и-горячие-клавиши) создайте `GodotActionInput` при `match.Actions.HasInput`. Даже при пустой панели могут существовать эти обработчики.

Для переназначаемых команд подключите общие Controls и инициализируйте `Loc`. [Клиентский профиль](../../docs/player-settings.md) разрешает физическую клавишу в ID из `content/input/`. Для кнопок используйте `ActionButtonBinding.Shortcut`, `UnitActionBar.ShortcutLabel` и `UnitActionBar.HandleShortcut`. Для прежних регистраций с заданным в коде сочетанием остаётся `HandleHotkey`.

Передавайте свободный ввод после меню, чата, отмены активного режима и системных сочетаний. В примере `hit` содержит результат попадания по карте и видимой модели из текущего наблюдения.

```csharp
bool handled = inputEvent switch
{
    InputEventKey { Pressed: true, Echo: false } key => input.HandleShortcut(frame, player, selectedIds,
        Hotkeys.Resolve(key, Hotkeys.Code(key)), GodotActionInput.Modifiers(key), hit),
    InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Right } mouse =>
        input.TryContextOrder(frame, player, selectedIds, hit, GodotActionInput.Modifiers(mouse)),
    _ => false
};
if (handled) GetViewport().SetInputAsHandled();
```

При `true` адаптер уже отправил команду. При `false` продолжайте штатную обработку. Клавиатурный обработчик игнорирует отпускание и автоповтор. Он использует `PhysicalKeycode`, а при его отсутствии — `Keycode`.

Для подсказки вызывайте `input.HoverContext(frame, player, selectedIds, hit, pixel, GodotActionInput.Modifiers())`. Результат `true` означает, что адаптер рисует собственный курсор. При уходе за пределы поля вызовите `input.HideCursor()`. Обрабатывайте ПКМ независимо от результата наведения.

В SDK3D Ctrl+ПКМ и Ctrl+V отправляют ретранслятор к центру клетки. В Hyperverse выберите пополняемую шахту. ПКМ по своему грузовику назначает его на добычу, Ctrl+K выбирает ближайший грузовик.

## Виджеты и визуальные эффекты

Подключите `Godot`, `OpenWarfareRTS.Core`, `OpenWarfareRTS.Core.Orders`, `OpenWarfareRTS.Game` и `OpenWarfareRTS.Godot`. В `IGameModule.Register` вызовите [AddWidget и AddEffect](Runtime/PresentationExtensions.cs). В примере модуль получает канал с числом доставленных единиц и показывает всплывающее число над объектом. Масштаб сцены — одна клетка на единицу Godot.

```csharp
static readonly SimulationEvent<int> Delivered = new("ore.delivered");

public void Register(GameRegistration game)
{
    game.AddEvent(Delivered);
    game.AddWidget("ore.selection", static () => new Label { MouseFilter = Control.MouseFilterEnum.Ignore },
        static (label, view) =>
        {
            label.Visible = !view.Selection.IsEmpty;
            label.Text = $"Выбрано {view.Selection.Length}";
        }, order: 10);

    game.AddEffect("ore.amount", Delivered, static () => new Label3D
        { Billboard = BaseMaterial3D.BillboardModeEnum.Enabled },
        static (label, effect) =>
        {
            var p = effect.Event.Position;
            label.Position = new Vector3(p.X, p.Elevation, p.Y) / WorldPosition.UnitsPerCell
                + Vector3.Up * (1 + effect.Progress);
            if (effect.Progress == 0) label.Text = $"+{effect.Value}";
            label.Transparency = effect.Progress;
        }, duration: 1.5, capacity: 16);
}
```

Отправляйте `tick.Emit(Delivered, self.Id, amount)` из симуляции. Если канал уже зарегистрировал другой модуль, достаточно передать его в `AddEffect`. Также можно привязаться к встроенному событию, например `game.AddEffect("ore.spawn", WorldEventKind.Spawned, CreateMarker, UpdateMarker, duration: 1)`. У обработчика встроенного события три аргумента — узел, отфильтрованный `WorldEvent` и прогресс.

### Подключение сцены

Создайте один [GodotPresentation](Runtime/GodotPresentation.cs) на локальное представление матча. Передайте узел для интерфейса и узел для эффектов. Обычный `Control` сохраняет заданные координаты дочерних узлов. Контейнер Godot распределяет их в порядке `order`, затем по ID. Для дополнительных областей можно передать четвёртым аргументом словарь `new Dictionary<string, Control> { ["notifications"] = overlay }` и при регистрации указать `slot: "notifications"`. Конструктор проверяет наличие именованных областей до создания виджетов.

```csharp
// После создания сцены и подготовки матча
_display = new GodotPresentation(match, hud, board);

// На потоке сцены при обновлении HUD
using var frame = session.Frames.AcquireLatest(player);
if (frame == null) return;
while (session.TryReadEvent(out var e)) _events.Add(e);
_display.Present(frame, selection, primary,
    System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_events), delta);
_events.Clear();
```

Здесь `_events` — переиспользуемый `List<WorldEvent>`. Если хост уже разбирает очередь, передавайте события из того же цикла. Каждую порцию передавайте один раз. Для смены выделения на том же тике вызовите `Present` с пустыми событиями и нулевым `delta`. В `selection` передайте ID выделенных юнитов, в `primary` — основной ID или `default`. События фильтруются по `frame.Viewer`. Ноль даёт полный обзор, включая приватные уведомления обеих сторон.

- Виджет создаётся при первом показе. `WidgetFrame` содержит текущий lease, выделение, события и шаг времени в секундах. Скопируйте нужные значения в узел. Lease и spans принадлежат хосту. Сигналы контролов подключайте один раз в фабрике. Для кнопок приказов с готовностью и очередями используйте `UnitActionBar`.
- Фабрика возвращает новый узел без родителя. Можно инстанцировать собственную `PackedScene`. Виджет наследует `Control`, эффект может использовать `Node2D`, `Node3D` или другой узел. Размещение и перевод координат задаёт расширение.
- Эффект стартует с нулевого прогресса. Продолжительность задаётся в секундах локального времени, переданного в `Present`. По истечении времени узел отсоединяется и остаётся в пуле. При достижении `capacity` (по умолчанию 32) самое старое воспроизведение уступает место новому. При старте задавайте всё состояние заново. Не вызывайте `QueueFree` или смену родителя у узлов, которыми управляет адаптер.
- Адаптер сам очищает виджеты и эффекты при смене зрителя и уменьшении тика. При перезапуске или явном переходе в повторе вызовите `Reset()` и очистите накопленные хостом события. В `_ExitTree` вызовите `Dispose()`. Родительские узлы остаются у игры.

Рабочие примеры — `OpenWarfareSDK3D/src/RelayPanel.cs` и `HyperverseFrontierWarfare/src/UI/MinePanel.cs`. Первый показывает обратный отсчёт и сигнальные кольца, второй размещает расписание и уведомление в разных областях интерфейса и поднимает число над шахтой.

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

## Слоты локального матча

[LocalSaveControls](Runtime/LocalSaveControls.cs) связывает [API сохранения](../OpenWarfareRTS.Game/README.md#сохранение-локального-матча) с окном Godot. Создайте объект один раз на сцену. Передайте ему узел, функцию доступа к текущей локальной сессии и обработчик замены.

```csharp
_saves = new LocalSaveControls(this, () => _session, StartMatch);
```

В обработчике ввода вызовите `if (_saves.HandleKey(input)) return;` перед игровыми действиями. Из `_Process` вызывайте `_saves.Update(frame.Tick)` для уведомлений и автоматической записи раз в 120 игровых секунд. Для собственных кнопок предусмотрены `Save()`, `Load()` и `Load(automatic: true)`. Пути привязаны к `MatchRecipe.Digest`, по умолчанию в `user://saves`. Тестам задайте отдельный `directory`.

Обработчик `StartMatch(LocalMatchSession loaded)` принимает уже проверенную сессию, очищает старую презентацию и освобождает предыдущую сессию. Для полной смены сцены доступен `LocalSaveControls.ReloadScene`. [Пример в sandbox3d](../../sandbox3d/Sandbox3D.cs). Во время повтора и сетевой игры функция доступа должна возвращать `null`.
